using System.Globalization;
using System.Net;
using System.Text.Json;
using Tmds.DBus.Protocol;

namespace Vestigium.Helpers.Network;

internal sealed record LinuxAdapterDhcpData(
    DhcpInfo Dhcp,
    IReadOnlyList<string> DnsServers,
    string? DnsSuffix);

internal static class LinuxDBus
{
    private const string SystemBusPath = "/run/dbus/system_bus_socket";
    internal const string NmService = "org.freedesktop.NetworkManager";
    internal const string NetworkdService = "org.freedesktop.network1";
    internal const string ResolvedService = "org.freedesktop.resolve1";

    public static bool HasSystemBus() => OperatingSystem.IsLinux() && File.Exists(SystemBusPath);

    public static bool IsServiceAvailable(string serviceName)
    {
        if (!HasSystemBus())
            return false;

        try
        {
            using var conn = new Connection(Address.System!);
            conn.ConnectAsync().GetAwaiter().GetResult();
            using var writer = conn.GetMessageWriter();
            writer.WriteMethodCallHeader(
                destination: "org.freedesktop.DBus",
                path: "/org/freedesktop/DBus",
                @interface: "org.freedesktop.DBus",
                member: "NameHasOwner",
                signature: "s");
            writer.WriteString(serviceName);
            return conn.CallMethodAsync(writer.CreateMessage(), (m, _) => m.GetBodyReader().ReadBool()).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool HasNetworkManager() => IsServiceAvailable(NmService);
    public static bool HasNetworkd() => IsServiceAvailable(NetworkdService);
    public static bool HasResolved() => IsServiceAvailable(ResolvedService);

    public static LinuxAdapterDhcpData? TryReadAdapterDhcp(string interfaceName, int? interfaceIndex)
    {
        if (!HasSystemBus())
            return null;

        // 1. Try systemd-networkd Link.Describe (JSON).
        if (interfaceIndex is > 0)
        {
            var desc = TryNetworkdDescribe(interfaceIndex.Value);
            if (!string.IsNullOrWhiteSpace(desc))
            {
                var parsed = ParseNetworkdDescribe(desc);
                if (parsed is not null)
                    return parsed;
            }
        }

        // 2. Try NetworkManager Device -> Dhcp4Config / IP4Config.
        var nm = TryReadNetworkManagerDhcp(interfaceName);
        if (nm is not null)
            return nm;

        return null;
    }

    private static string? TryNetworkdDescribe(int interfaceIndex)
    {
        try
        {
            using var conn = new Connection(Address.System!);
            conn.ConnectAsync().GetAwaiter().GetResult();
            using var writer = conn.GetMessageWriter();
            writer.WriteMethodCallHeader(
                destination: NetworkdService,
                path: "/org/freedesktop/network1",
                @interface: "org.freedesktop.network1.Manager",
                member: "DescribeLink",
                signature: "i");
            writer.WriteInt32(interfaceIndex);
            return conn.CallMethodAsync(writer.CreateMessage(), (m, _) => m.GetBodyReader().ReadString()).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static LinuxAdapterDhcpData? TryReadNetworkManagerDhcp(string interfaceName)
    {
        try
        {
            using var conn = new Connection(Address.System!);
            conn.ConnectAsync().GetAwaiter().GetResult();

            ObjectPath devPath;
            using (var w = conn.GetMessageWriter())
            {
                w.WriteMethodCallHeader(NmService, "/org/freedesktop/NetworkManager", NmService, "GetDeviceByIpIface", "s");
                w.WriteString(interfaceName);
                devPath = conn.CallMethodAsync(w.CreateMessage(), (m, _) => m.GetBodyReader().ReadObjectPath()).GetAwaiter().GetResult();
            }

            if (string.IsNullOrEmpty(devPath.ToString()) || devPath.ToString() == "/")
                return null;

            ObjectPath dhcpPath;
            using (var w = conn.GetMessageWriter())
            {
                w.WriteMethodCallHeader(NmService, devPath, "org.freedesktop.DBus.Properties", "Get", "ss");
                w.WriteString("org.freedesktop.NetworkManager.Device");
                w.WriteString("Dhcp4Config");
                dhcpPath = new ObjectPath(conn.CallMethodAsync(w.CreateMessage(), (m, _) => m.GetBodyReader().ReadVariantValue().GetObjectPathAsString()).GetAwaiter().GetResult());
            }

            if (string.IsNullOrEmpty(dhcpPath.ToString()) || dhcpPath.ToString() == "/")
                return null;

            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var w = conn.GetMessageWriter())
            {
                w.WriteMethodCallHeader(NmService, dhcpPath, "org.freedesktop.DBus.Properties", "Get", "ss");
                w.WriteString("org.freedesktop.NetworkManager.DHCP4Config");
                w.WriteString("Options");
                conn.CallMethodAsync(w.CreateMessage(), (m, _) =>
                {
                    var reader = m.GetBodyReader();
                    var variant = reader.ReadVariantValue();
                    if (variant.Type == VariantValueType.Dictionary)
                    {
                        foreach (var kv in variant.GetDictionary<string, VariantValue>())
                        {
                            if (kv.Value.Type == VariantValueType.String)
                                options[kv.Key] = kv.Value.GetString();
                        }
                    }
                    return true;
                }).GetAwaiter().GetResult();
            }

            return ParseNetworkManagerDhcp(options);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses NetworkManager DHCP4Config.Options dictionary (R-68).
    /// Testable with recorded fixtures on every platform (U-47).
    /// </summary>
    internal static LinuxAdapterDhcpData ParseNetworkManagerDhcp(IReadOnlyDictionary<string, string> options)
    {
        options.TryGetValue("dhcp_server_identifier", out var server);
        DateTimeOffset? expires = null;
        DateTimeOffset? obtained = null;
        if (options.TryGetValue("expiry", out var expStr) && long.TryParse(expStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expUnix))
            expires = DateTimeOffset.FromUnixTimeSeconds(expUnix);
        if (expires.HasValue && options.TryGetValue("dhcp_lease_time", out var leaseStr) && long.TryParse(leaseStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var leaseSec))
            obtained = expires.Value.AddSeconds(-leaseSec);

        var dns = new List<string>();
        if (options.TryGetValue("domain_name_servers", out var dnsStr))
        {
            foreach (var part in dnsStr.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (IPAddress.TryParse(part.Trim(), out var ip))
                    dns.Add(ip.ToString());
            }
        }

        options.TryGetValue("domain_name", out var suffix);
        var enabled = options.Count > 0;
        return new LinuxAdapterDhcpData(
            new DhcpInfo(enabled, string.IsNullOrWhiteSpace(server) ? null : server, obtained, expires),
            dns,
            string.IsNullOrWhiteSpace(suffix) ? null : suffix.Trim());
    }

    /// <summary>
    /// Parses systemd-networkd Link.Describe JSON (R-68).
    /// Testable with recorded fixtures on every platform (U-47).
    /// </summary>
    internal static LinuxAdapterDhcpData? ParseNetworkdDescribe(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            bool? dhcpEnabled = null;
            string? server = null;
            DateTimeOffset? obtained = null;
            DateTimeOffset? expires = null;

            if (root.TryGetProperty("DHCPv4Client", out var dhcp) && dhcp.ValueKind == JsonValueKind.Object)
            {
                dhcpEnabled = true;
                if (dhcp.TryGetProperty("Lease", out var lease) && lease.ValueKind == JsonValueKind.Object)
                {
                    if (lease.TryGetProperty("ServerAddress", out var sa) && sa.ValueKind == JsonValueKind.Array && sa.GetArrayLength() == 4)
                    {
                        var bytes = new byte[4];
                        for (var i = 0; i < 4; i++)
                            bytes[i] = sa[i].GetByte();
                        server = new IPAddress(bytes).ToString();
                    }
                    else if (lease.TryGetProperty("ServerAddress", out var saStr) && saStr.ValueKind == JsonValueKind.String)
                    {
                        server = saStr.GetString();
                    }

                    if (lease.TryGetProperty("LifetimeUSec", out var life) && life.TryGetInt64(out var lifeUs) && lifeUs > 0)
                    {
                        obtained = DateTimeOffset.UtcNow;
                        expires = obtained.Value.AddMicroseconds(lifeUs);
                    }
                }
            }

            var dns = new List<string>();
            if (root.TryGetProperty("DNS", out var dnsArr) && dnsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dnsArr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && IPAddress.TryParse(item.GetString(), out var ip))
                        dns.Add(ip.ToString());
                    else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("Address", out var addrEl) && addrEl.ValueKind == JsonValueKind.Array)
                    {
                        var len = addrEl.GetArrayLength();
                        if (len is 4 or 16)
                        {
                            var b = new byte[len];
                            for (var i = 0; i < len; i++)
                                b[i] = addrEl[i].GetByte();
                            dns.Add(new IPAddress(b).ToString());
                        }
                    }
                }
            }

            string? suffix = null;
            if (root.TryGetProperty("SearchDomains", out var sd) && sd.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in sd.EnumerateArray())
                {
                    if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Domain", out var dom))
                    {
                        suffix = dom.GetString();
                        break;
                    }
                    if (d.ValueKind == JsonValueKind.String)
                    {
                        suffix = d.GetString();
                        break;
                    }
                }
            }

            if (dhcpEnabled is null && dns.Count == 0 && suffix is null)
                return null;

            return new LinuxAdapterDhcpData(new DhcpInfo(dhcpEnabled, server, obtained, expires), dns, suffix);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<NetworkActionResult> FlushResolvedCachesAsync(CancellationToken token)
    {
        if (!HasResolved())
            return new NetworkActionResult(NetworkActionStatus.NotSupported, null, "systemd-resolved is not running on this host.");

        try
        {
            using var conn = new Connection(Address.System!);
            await conn.ConnectAsync().ConfigureAwait(false);
            var msg = BuildSimpleCall(conn, ResolvedService, "/org/freedesktop/resolve1", "org.freedesktop.resolve1.Manager", "FlushCaches");
            await conn.CallMethodAsync(msg).WaitAsync(token).ConfigureAwait(false);
            return new NetworkActionResult(NetworkActionStatus.Succeeded, null, "systemd-resolved DNS cache flushed.");
        }
        catch (DBusException ex) when (IsAccessDenied(ex))
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, ex.ErrorMessage ?? ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new NetworkActionResult(NetworkActionStatus.Failed, null, ex.Message);
        }
    }

    public static async Task<NetworkActionResult> NetworkManagerDisconnectAsync(string adapterName, CancellationToken token)
    {
        try
        {
            using var conn = new Connection(Address.System!);
            await conn.ConnectAsync().ConfigureAwait(false);

            var getMsg = BuildStringCall(conn, NmService, "/org/freedesktop/NetworkManager", NmService, "GetDeviceByIpIface", adapterName);
            var devPath = await conn.CallMethodAsync(getMsg, (m, _) => m.GetBodyReader().ReadObjectPath()).WaitAsync(token).ConfigureAwait(false);
            var discMsg = BuildSimpleCall(conn, NmService, devPath, "org.freedesktop.NetworkManager.Device", "Disconnect");
            await conn.CallMethodAsync(discMsg).WaitAsync(token).ConfigureAwait(false);

            return new NetworkActionResult(NetworkActionStatus.Succeeded, adapterName, "Disconnected via NetworkManager.");
        }
        catch (DBusException ex) when (IsAccessDenied(ex))
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapterName, ex.ErrorMessage ?? ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new NetworkActionResult(NetworkActionStatus.Failed, adapterName, ex.Message);
        }
    }

    public static async Task<NetworkActionResult> NetworkManagerActivateAsync(string adapterName, CancellationToken token)
    {
        try
        {
            using var conn = new Connection(Address.System!);
            await conn.ConnectAsync().ConfigureAwait(false);

            var getMsg = BuildStringCall(conn, NmService, "/org/freedesktop/NetworkManager", NmService, "GetDeviceByIpIface", adapterName);
            var devPath = await conn.CallMethodAsync(getMsg, (m, _) => m.GetBodyReader().ReadObjectPath()).WaitAsync(token).ConfigureAwait(false);
            var actMsg = BuildActivateCall(conn, devPath);
            await conn.CallMethodAsync(actMsg).WaitAsync(token).ConfigureAwait(false);

            return new NetworkActionResult(NetworkActionStatus.Succeeded, adapterName, "Activated via NetworkManager.");
        }
        catch (DBusException ex) when (IsAccessDenied(ex))
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapterName, ex.ErrorMessage ?? ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new NetworkActionResult(NetworkActionStatus.Failed, adapterName, ex.Message);
        }
    }

    public static async Task<NetworkActionResult> NetworkdRenewAsync(string adapterName, int interfaceIndex, CancellationToken token)
    {
        try
        {
            using var conn = new Connection(Address.System!);
            await conn.ConnectAsync().ConfigureAwait(false);

            var msg = BuildIntCall(conn, NetworkdService, "/org/freedesktop/network1", "org.freedesktop.network1.Manager", "RenewLink", interfaceIndex);
            await conn.CallMethodAsync(msg).WaitAsync(token).ConfigureAwait(false);
            return new NetworkActionResult(NetworkActionStatus.Succeeded, adapterName, "Renewed via systemd-networkd.");
        }
        catch (DBusException ex) when (IsAccessDenied(ex))
        {
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapterName, ex.ErrorMessage ?? ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new NetworkActionResult(NetworkActionStatus.Failed, adapterName, ex.Message);
        }
    }

    private static MessageBuffer BuildSimpleCall(Connection conn, string dest, string path, string iface, string member)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(dest, path, iface, member);
        return w.CreateMessage();
    }

    private static MessageBuffer BuildStringCall(Connection conn, string dest, string path, string iface, string member, string arg)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(dest, path, iface, member, "s");
        w.WriteString(arg);
        return w.CreateMessage();
    }

    private static MessageBuffer BuildIntCall(Connection conn, string dest, string path, string iface, string member, int arg)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(dest, path, iface, member, "i");
        w.WriteInt32(arg);
        return w.CreateMessage();
    }

    private static MessageBuffer BuildActivateCall(Connection conn, ObjectPath devPath)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(NmService, "/org/freedesktop/NetworkManager", NmService, "ActivateConnection", "ooo");
        w.WriteObjectPath("/");
        w.WriteObjectPath(devPath);
        w.WriteObjectPath("/");
        return w.CreateMessage();
    }

    private static bool IsAccessDenied(DBusException ex)
        => ex.ErrorName.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase)
            || ex.ErrorName.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase)
            || ex.ErrorName.Contains("PermissionDenied", StringComparison.OrdinalIgnoreCase);
}
