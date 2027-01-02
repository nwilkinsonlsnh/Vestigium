using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Vestigium.Helpers.Network;

internal interface IActionSupportProbe
{
    bool IsServiceAvailable(string serviceName);
    bool FileExists(string path);
}

internal sealed class DefaultActionSupportProbe : IActionSupportProbe
{
    public static readonly DefaultActionSupportProbe Instance = new();
    public bool IsServiceAvailable(string serviceName) => LinuxDBus.IsServiceAvailable(serviceName);
    public bool FileExists(string path) => File.Exists(path);
}

internal sealed class LinuxNetworkActions : INetworkActionsPlatform
{
    public static readonly LinuxNetworkActions Instance = new();
    internal const string ResolvedVarlinkSocket = "/run/systemd/resolve/io.systemd.Resolve.Monitor";
    private readonly IActionSupportProbe _probe;

    public LinuxNetworkActions() : this(DefaultActionSupportProbe.Instance) { }

    internal LinuxNetworkActions(IActionSupportProbe probe) => _probe = probe;

    public bool SupportsInProcess(NetworkOperation operation) => operation != NetworkOperation.RegisterDns;

    public NetworkActionSupport GetSupport()
    {
        var hasNm = _probe.IsServiceAvailable(LinuxDBus.NmService);
        var hasNd = _probe.IsServiceAvailable(LinuxDBus.NetworkdService);
        var hasDhcpMgr = hasNm || hasNd;
        var hasResolved = _probe.IsServiceAvailable(LinuxDBus.ResolvedService);
        var hasVarlink = hasResolved && _probe.FileExists(ResolvedVarlinkSocket);

        return new NetworkActionSupport(
            ReleaseDhcp: hasDhcpMgr,
            RenewDhcp: hasDhcpMgr,
            FlushDnsCache: hasResolved,
            GetDnsCache: hasVarlink,
            RegisterDns: false,
            ReleaseDhcpReason: hasDhcpMgr ? null : "Neither NetworkManager nor systemd-networkd is running.",
            RenewDhcpReason: hasDhcpMgr ? null : "Neither NetworkManager nor systemd-networkd is running.",
            FlushDnsCacheReason: hasResolved ? null : "systemd-resolved is not running.",
            GetDnsCacheReason: hasVarlink ? null : "systemd-resolved 254 or later (io.systemd.Resolve.Monitor) is not available.",
            RegisterDnsReason: "Dynamic DNS registration is not supported on Linux.");
    }

    public async Task<NetworkActionResult> ReleaseDhcpAsync(NetworkAdapter adapter, CancellationToken token)
    {
        if (adapter.Dhcp.IsEnabled == false)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter.");

        if (LinuxDBus.HasNetworkManager())
            return await LinuxDBus.NetworkManagerDisconnectAsync(adapter.Name, token).ConfigureAwait(false);

        if (LinuxDBus.HasNetworkd())
        {
            if (adapter.InterfaceIndex is not int idx || idx <= 0)
                return new NetworkActionResult(NetworkActionStatus.Failed, adapter.Name, "Adapter has no interface index.");
            return SetLinkState(adapter.Name, idx, up: false);
        }

        return new NetworkActionResult(NetworkActionStatus.NotSupported, adapter.Name, "Neither NetworkManager nor systemd-networkd is running.");
    }

    public async Task<NetworkActionResult> RenewDhcpAsync(NetworkAdapter adapter, CancellationToken token)
    {
        if (adapter.Dhcp.IsEnabled == false)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter.");

        if (LinuxDBus.HasNetworkd())
        {
            if (adapter.InterfaceIndex is not int idx || idx <= 0)
                return new NetworkActionResult(NetworkActionStatus.Failed, adapter.Name, "Adapter has no interface index.");
            SetLinkState(adapter.Name, idx, up: true);
            return await LinuxDBus.NetworkdRenewAsync(adapter.Name, idx, token).ConfigureAwait(false);
        }

        if (LinuxDBus.HasNetworkManager())
            return await LinuxDBus.NetworkManagerActivateAsync(adapter.Name, token).ConfigureAwait(false);

        return new NetworkActionResult(NetworkActionStatus.NotSupported, adapter.Name, "Neither NetworkManager nor systemd-networkd is running.");
    }

    public Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token)
        => LinuxDBus.FlushResolvedCachesAsync(token);

    public async Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || !LinuxDBus.HasResolved() || !File.Exists(ResolvedVarlinkSocket))
            return new DnsCacheResult(NetworkActionStatus.NotSupported, [], "systemd-resolved 254 or later (io.systemd.Resolve.Monitor) is not available.");

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(ResolvedVarlinkSocket), token).ConfigureAwait(false);

            var req = Encoding.UTF8.GetBytes("{\"method\":\"io.systemd.Resolve.Monitor.DumpCache\",\"parameters\":{}}\0");
            await socket.SendAsync(req, SocketFlags.None, token).ConfigureAwait(false);

            using var ms = new MemoryStream();
            var buf = new byte[8192];
            while (true)
            {
                var n = await socket.ReceiveAsync(buf, SocketFlags.None, token).ConfigureAwait(false);
                if (n <= 0)
                    break;
                var nul = Array.IndexOf(buf, (byte)0, 0, n);
                if (nul >= 0)
                {
                    ms.Write(buf, 0, nul);
                    break;
                }
                ms.Write(buf, 0, n);
            }

            var json = Encoding.UTF8.GetString(ms.ToArray());
            return ParseSystemdVarlinkDumpCache(json);
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AccessDenied)
        {
            return new DnsCacheResult(NetworkActionStatus.NeedsElevation, [], "Reading systemd-resolved cache requires administrator rights (org.freedesktop.resolve1.dump-cache).");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new DnsCacheResult(NetworkActionStatus.NeedsElevation, [], ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DnsCacheResult(NetworkActionStatus.Failed, [], ex.Message);
        }
    }

    public Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token)
        => Task.FromResult(new NetworkActionResult(NetworkActionStatus.NotSupported, null, "Dynamic DNS registration is not supported on Linux."));

    /// <summary>
    /// Parses a systemd-resolved io.systemd.Resolve.Monitor.DumpCache Varlink JSON reply (R-72).
    /// Testable with recorded fixtures on every platform (U-49).
    /// </summary>
    internal static DnsCacheResult ParseSystemdVarlinkDumpCache(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new DnsCacheResult(NetworkActionStatus.Failed, [], "Empty response from systemd-resolved.");

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
            {
                var err = errEl.GetString() ?? "";
                if (err.Contains("PermissionDenied", StringComparison.OrdinalIgnoreCase)
                    || err.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase)
                    || err.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase))
                {
                    return new DnsCacheResult(NetworkActionStatus.NeedsElevation, [], $"Polkit authorization required ({err}).");
                }
                return new DnsCacheResult(NetworkActionStatus.Failed, [], err);
            }

            var entries = new List<DnsCacheEntry>();
            if (root.TryGetProperty("parameters", out var parms)
                && parms.TryGetProperty("dump", out var dump)
                && dump.ValueKind == JsonValueKind.Array)
            {
                foreach (var scope in dump.EnumerateArray())
                {
                    if (!scope.TryGetProperty("cache", out var cache) || cache.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var item in cache.EnumerateArray())
                    {
                        var name = "";
                        var type = "";
                        var ttl = 0;
                        var data = "";

                        if (item.TryGetProperty("key", out var key))
                        {
                            if (key.TryGetProperty("name", out var nEl))
                                name = nEl.GetString() ?? "";
                            if (key.TryGetProperty("type", out var tEl))
                                type = tEl.ValueKind == JsonValueKind.Number
                                    ? WindowsNetworkActions.MapDnsType((ushort)tEl.GetInt32())
                                    : (tEl.GetString() ?? "");
                        }

                        if (item.TryGetProperty("ttl", out var ttlEl) && ttlEl.TryGetInt32(out var t))
                            ttl = t;

                        if (item.TryGetProperty("rrs", out var rrs) && rrs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var rr in rrs.EnumerateArray())
                            {
                                var rData = rr.TryGetProperty("address", out var addrEl) && addrEl.ValueKind == JsonValueKind.Array
                                    ? FormatIpArray(addrEl)
                                    : rr.TryGetProperty("name", out var rnEl) ? rnEl.GetString() ?? ""
                                    : rr.TryGetProperty("data", out var rdEl) ? rdEl.GetString() ?? ""
                                    : rr.ToString();
                                entries.Add(new DnsCacheEntry(name, type, ttl, rData));
                            }
                        }
                        else if (!string.IsNullOrEmpty(name))
                        {
                            if (item.TryGetProperty("data", out var dEl))
                                data = dEl.GetString() ?? "";
                            entries.Add(new DnsCacheEntry(name, type, ttl, data));
                        }
                    }
                }
            }

            return new DnsCacheResult(NetworkActionStatus.Succeeded, entries, null);
        }
        catch (JsonException ex)
        {
            return new DnsCacheResult(NetworkActionStatus.Failed, [], ex.Message);
        }
    }

    private static string FormatIpArray(JsonElement arr)
    {
        var len = arr.GetArrayLength();
        if (len is not (4 or 16))
            return arr.ToString();
        var bytes = new byte[len];
        for (var i = 0; i < len; i++)
            bytes[i] = arr[i].GetByte();
        return new IPAddress(bytes).ToString();
    }

    private static NetworkActionResult SetLinkState(string adapterName, int ifIndex, bool up)
    {
        // RTM_NEWLINK (16) with ifinfomsg to toggle IFF_UP (0x1).
        var fd = LinuxSocket(16, 3, 0); // AF_NETLINK, SOCK_RAW, NETLINK_ROUTE
        if (fd < 0)
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapterName, "Could not open netlink socket.");

        try
        {
            // nlmsghdr (16) + ifinfomsg (16) = 32 bytes
            var req = new byte[32];
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(0, 4), 32);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(4, 2), 16); // RTM_NEWLINK
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(6, 2), 0x05); // NLM_F_REQUEST | NLM_F_ACK
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(8, 4), 1);
            BinaryPrimitives.WriteInt32LittleEndian(req.AsSpan(20, 4), ifIndex); // ifi_index
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(24, 4), up ? 1u : 0u); // ifi_flags (IFF_UP)
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(28, 4), 1u); // ifi_change (IFF_UP)

            if (LinuxSend(fd, req, (nuint)req.Length, 0) < 0)
                return new NetworkActionResult(NetworkActionStatus.Failed, adapterName, "Netlink send failed.");

            var resp = new byte[128];
            var n = (int)LinuxRecv(fd, resp, (nuint)resp.Length, 0);
            if (n >= 20)
            {
                var err = BinaryPrimitives.ReadInt32LittleEndian(resp.AsSpan(16, 4));
                if (err == 0)
                    return new NetworkActionResult(NetworkActionStatus.Succeeded, adapterName, up ? "Link brought up." : "Link taken down.");
                if (err == -1 || err == -13) // EPERM / EACCES
                    return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapterName, "Root or CAP_NET_ADMIN is required.");
                return new NetworkActionResult(NetworkActionStatus.Failed, adapterName, $"Netlink error {-err}.");
            }

            return new NetworkActionResult(NetworkActionStatus.Succeeded, adapterName, up ? "Link brought up." : "Link taken down.");
        }
        finally
        {
            LinuxClose(fd);
        }
    }

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static extern int LinuxSocket(int domain, int type, int protocol);

    [DllImport("libc", EntryPoint = "send", SetLastError = true)]
    private static extern nint LinuxSend(int sockfd, byte[] buf, nuint len, int flags);

    [DllImport("libc", EntryPoint = "recv", SetLastError = true)]
    private static extern nint LinuxRecv(int sockfd, byte[] buf, nuint len, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int LinuxClose(int fd);
}
