using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class NeighborProbeEngine
{
    public static NeighborProbeResult Probe(string address)
        => ProbeAsync(address, null, CancellationToken.None).GetAwaiter().GetResult();

    public static async Task<NeighborProbeResult> ProbeAsync(
        string address,
        NeighborProbeOptions? options,
        CancellationToken token)
    {
        var text = HelperGuard.NotBlank(address, nameof(address)).Trim();
        if (!IPAddress.TryParse(text, out var ip))
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Neighbor, nameof(ProbeAsync), "address unparsable");
            throw new ArgumentException("Address must be a single IPv4 or IPv6 address.", nameof(address));
        }

        var o = options ?? new NeighborProbeOptions();
        if (o.Timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout must be greater than zero.");

        token.ThrowIfCancellationRequested();
        var started = Stopwatch.StartNew();
        NetworkLog.Pending(HelperLog.Subcategories.Neighbor, $"probeNeighbor address={ip}");

        var targetStr = ip.ToString();
        var family = ip.AddressFamily == AddressFamily.InterNetworkV6 ? RouteFamily.Pv6 : RouteFamily.Pv4;

        // 1. Check current neighbor table first.
        var existing = FindInTable(targetStr, family);
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.MacAddress))
        {
            return new NeighborProbeResult(targetStr, existing.MacAddress, true)
            {
                InterfaceIndex = existing.InterfaceIndex,
                InterfaceName = existing.InterfaceName,
                ElapsedMs = started.ElapsedMilliseconds
            };
        }

        // 2. Windows native resolution via ResolveIpNetEntry2 / SendARP.
        if (OperatingSystem.IsWindows())
        {
            var (mac, ifIdx, denied) = await Task.Run(() => NeighborResolve.ResolveWithInfo(ip), token).ConfigureAwait(false);
            if (denied)
            {
                var route = NetworkElevation.Route(NetworkOperation.ProbeNeighbor, supportedInProcess: true);
                if (route == ElevationRoute.UseProvider)
                {
                    return await NetworkElevation.Current!.ExecuteAsync<ProbeNeighborElevationRequest, NeighborProbeResult>(
                        NetworkOperation.ProbeNeighbor, new ProbeNeighborElevationRequest(targetStr, (int)o.Timeout.TotalMilliseconds), null, token).ConfigureAwait(false);
                }
                return new NeighborProbeResult(targetStr, null, false)
                {
                    ElapsedMs = started.ElapsedMilliseconds,
                    NeedsElevation = true
                };
            }

            if (string.IsNullOrWhiteSpace(mac) && ip.AddressFamily == AddressFamily.InterNetwork)
                mac = await Task.Run(() => SendArp(ip), token).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(mac))
            {
                var entry = FindInTable(targetStr, family);
                return new NeighborProbeResult(targetStr, mac, true)
                {
                    InterfaceIndex = ifIdx ?? entry?.InterfaceIndex,
                    InterfaceName = entry?.InterfaceName,
                    ElapsedMs = started.ElapsedMilliseconds
                };
            }
        }

        // 3. Nudge via UDP datagram and poll neighbor table every 50 ms until resolved or timeout (R-58, R-59).
        Nudge(ip);
        var deadline = o.Timeout;
        while (started.Elapsed < deadline)
        {
            token.ThrowIfCancellationRequested();
            var entry = FindInTable(targetStr, family);
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.MacAddress))
            {
                NetworkLog.Success(HelperLog.Subcategories.Neighbor, $"probeNeighbor address={ip} found=true ms={started.ElapsedMilliseconds}");
                return new NeighborProbeResult(targetStr, entry.MacAddress, true)
                {
                    InterfaceIndex = entry.InterfaceIndex,
                    InterfaceName = entry.InterfaceName,
                    ElapsedMs = started.ElapsedMilliseconds
                };
            }

            var remaining = deadline - started.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;
            var delay = remaining < TimeSpan.FromMilliseconds(50) ? remaining : TimeSpan.FromMilliseconds(50);
            await Task.Delay(delay, token).ConfigureAwait(false);
        }

        token.ThrowIfCancellationRequested();
        NetworkLog.Success(HelperLog.Subcategories.Neighbor, $"probeNeighbor address={ip} found=false ms={started.ElapsedMilliseconds}");
        return new NeighborProbeResult(targetStr, null, false)
        {
            ElapsedMs = started.ElapsedMilliseconds
        };
    }

    private static NetworkNeighbor? FindInTable(string address, RouteFamily family)
    {
        try
        {
            var rows = NetworkStackEngine.GetNeighbors(family);
            foreach (var r in rows)
            {
                if (string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase))
                    return r;
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    private static void Nudge(IPAddress ip)
    {
        try
        {
            using var socket = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.SendTimeout = 50;
            socket.ReceiveTimeout = 50;
            socket.SendTo(new byte[1], new IPEndPoint(ip, 9));
        }
        catch (SocketException)
        {
        }
    }

    private static string? SendArp(IPAddress dest)
    {
        var destBytes = dest.GetAddressBytes();
        if (destBytes.Length != 4)
            return null;
        var destIp = BinaryPrimitives.ReadUInt32LittleEndian(destBytes);
        var mac = new byte[6];
        var length = mac.Length;
        var status = SendARP(destIp, 0, mac, ref length);
        if (status != 0 || length < 6)
            return null;
        if (mac.All(b => b == 0))
            return null;
        return string.Join(':', mac.Take(6).Select(b => b.ToString("X2")));
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref int macAddrLen);
}
