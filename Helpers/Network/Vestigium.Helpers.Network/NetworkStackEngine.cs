using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Vestigium.Helpers.Network;

internal static class NetworkStackEngine
{
    public static IReadOnlyList<NetworkConnection> GetConnections(NetworkConnectionQuery? query)
    {
        var q = query ?? new NetworkConnectionQuery();
        var props = IPGlobalProperties.GetIPGlobalProperties();
        var rows = new List<NetworkConnection>();

        if (q.Protocol is null or TransportProtocol.Tcp)
        {
            if (!q.ListeningOnly)
            {
                foreach (var c in props.GetActiveTcpConnections())
                {
                    if (q.EstablishedOnly && c.State != TcpState.Established)
                        continue;
                    rows.Add(MapTcp(c));
                }
            }

            if (!q.EstablishedOnly)
            {
                foreach (var ep in props.GetActiveTcpListeners())
                    rows.Add(MapListener(TransportProtocol.Tcp, ep, "Listen"));
            }
        }

        if (q.Protocol is null or TransportProtocol.Udp && !q.EstablishedOnly)
        {
            var connectedUdp = OperatingSystem.IsLinux()
                ? NetworkLinuxTables.GetConnectedUdpEndpoints()
                : [];
            var connectedMap = new Dictionary<(AddressFamily, string, int), (string RemoteAddr, int RemotePort)>();
            foreach (var cu in connectedUdp)
                connectedMap[(cu.Family, cu.LocalAddress, cu.LocalPort)] = (cu.RemoteAddress, cu.RemotePort);

            foreach (var ep in props.GetActiveUdpListeners())
            {
                var localAddr = ep.Address.ToString();
                if (connectedMap.TryGetValue((ep.AddressFamily, localAddr, ep.Port), out var rem))
                {
                    rows.Add(new NetworkConnection(
                        TransportProtocol.Udp,
                        ep.AddressFamily,
                        localAddr,
                        ep.Port,
                        rem.RemoteAddr,
                        rem.RemotePort,
                        "Listen",
                        null,
                        null));
                }
                else
                {
                    rows.Add(MapListener(TransportProtocol.Udp, ep, "Listen"));
                }
            }
        }

        EnrichOwners(rows);
        if (rows.Any(r => r.OwnerHidden))
        {
            var route = NetworkElevation.Route(NetworkOperation.GetConnections, supportedInProcess: true);
            if (route == ElevationRoute.UseProvider)
            {
                var elevReq = new GetConnectionsElevationRequest(
                    q.Protocol, q.ListeningOnly, q.EstablishedOnly, q.Family, q.Port, q.ProcessId, q.ProcessName);
                return NetworkElevation.Current!.ExecuteAsync<GetConnectionsElevationRequest, IReadOnlyList<NetworkConnection>>(
                    NetworkOperation.GetConnections, elevReq, null, CancellationToken.None).GetAwaiter().GetResult();
            }
        }
        return FilterConnections(rows, q);
    }

    internal static IReadOnlyList<NetworkConnection> FilterConnections(
        IReadOnlyList<NetworkConnection> rows,
        NetworkConnectionQuery q)
    {
        IEnumerable<NetworkConnection> filtered = rows;

        if (q.Protocol is { } proto)
            filtered = filtered.Where(r => r.Protocol == proto);
        if (q.ListeningOnly)
            filtered = filtered.Where(r => string.Equals(r.State, "Listen", StringComparison.OrdinalIgnoreCase));
        if (q.EstablishedOnly)
            filtered = filtered.Where(r => string.Equals(r.State, "Established", StringComparison.OrdinalIgnoreCase));
        if (q.Family == RouteFamily.Pv4)
            filtered = filtered.Where(r => r.Family == AddressFamily.InterNetwork);
        else if (q.Family == RouteFamily.Pv6)
            filtered = filtered.Where(r => r.Family == AddressFamily.InterNetworkV6);
        if (q.Port is { } port)
            filtered = filtered.Where(r => r.LocalPort == port || r.RemotePort == port);
        if (q.ProcessId is { } pid)
            filtered = filtered.Where(r => r.ProcessId == pid);
        if (!string.IsNullOrWhiteSpace(q.ProcessName))
            filtered = filtered.Where(r => r.ProcessName is not null && r.ProcessName.Contains(q.ProcessName, StringComparison.OrdinalIgnoreCase));

        return filtered.ToList();
    }

    public static NetworkStackStatistics GetStatistics()
    {
        var props = IPGlobalProperties.GetIPGlobalProperties();
        TcpStatisticsSnapshot? tcp4 = null;
        TcpStatisticsSnapshot? tcp6 = null;
        UdpStatisticsSnapshot? udp4 = null;
        UdpStatisticsSnapshot? udp6 = null;
        IpStatisticsSnapshot? ip4 = null;
        IpStatisticsSnapshot? ip6 = null;
        IcmpStatisticsSnapshot? icmp4 = null;
        IcmpStatisticsSnapshot? icmp6 = null;
        var combinedFamilies = false;

        try { tcp4 = MapTcp(props.GetTcpIPv4Statistics()); } catch (Exception) { }
        try { tcp6 = MapTcp(props.GetTcpIPv6Statistics()); } catch (Exception) { }
        try { udp4 = MapUdp(props.GetUdpIPv4Statistics()); } catch (Exception) { }
        try { udp6 = MapUdp(props.GetUdpIPv6Statistics()); } catch (Exception) { }

        if (OperatingSystem.IsWindows())
        {
            try { ip4 = MapIp(props.GetIPv4GlobalStatistics()); } catch (Exception) { }
            try { ip6 = MapIp(props.GetIPv6GlobalStatistics()); } catch (Exception) { }
            try { icmp4 = MapIcmp4(props.GetIcmpV4Statistics()); } catch (Exception) { }
            try { icmp6 = MapIcmp6(props.GetIcmpV6Statistics()); } catch (Exception) { }
        }
        else if (OperatingSystem.IsLinux())
        {
            (ip4, ip6, icmp4, icmp6) = NetworkLinuxTables.GetIpAndIcmpStatistics();
            if (tcp6 is null && tcp4 is not null)
                combinedFamilies = true;
        }
        else if (OperatingSystem.IsMacOS())
        {
            (ip4, ip6, icmp4, icmp6) = NetworkMacTables.GetIpAndIcmpStatistics();
            if (tcp6 is null && tcp4 is not null)
                combinedFamilies = true;
        }

        return new NetworkStackStatistics(tcp4, tcp6, udp4, udp6)
        {
            IpIPv4 = ip4,
            IpIPv6 = ip6,
            IcmpIPv4 = icmp4,
            IcmpIPv6 = icmp6,
            CombinedFamilies = combinedFamilies
        };
    }

    public static IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
        => NetworkPlatform.Dispatch(
            () => NetworkWindowsTables.GetRoutes(family),
            () => NetworkLinuxTables.GetRoutes(family),
            () => NetworkMacTables.GetRoutes(family),
            static () => (IReadOnlyList<NetworkRoute>)[]);

    public static IReadOnlyList<NetworkRoute> GetRoutes(NetworkRouteQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var routes = GetRoutes(query.Family);
        return FilterRoutes(routes, query);
    }

    internal static IReadOnlyList<NetworkRoute> FilterRoutes(
        IReadOnlyList<NetworkRoute> routes,
        NetworkRouteQuery query)
    {
        IEnumerable<NetworkRoute> filtered = routes;

        if (query.Family == RouteFamily.Pv4)
            filtered = filtered.Where(r => r.Family == AddressFamily.InterNetwork);
        else if (query.Family == RouteFamily.Pv6)
            filtered = filtered.Where(r => r.Family == AddressFamily.InterNetworkV6);

        if (query.DefaultOnly)
            filtered = filtered.Where(r => r.PrefixLength == 0);

        if (query.InterfaceIndex is { } ifIdx)
            filtered = filtered.Where(r => r.InterfaceIndex == ifIdx);

        if (!string.IsNullOrWhiteSpace(query.InterfaceName))
            filtered = filtered.Where(r => r.InterfaceName is not null && r.InterfaceName.Contains(query.InterfaceName, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(query.Gateway))
        {
            var gwFilter = query.Gateway.Trim();
            filtered = filtered.Where(r => string.Equals(r.Gateway, gwFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Destination))
        {
            var dstFilter = query.Destination.Trim();
            var isCidr = dstFilter.Contains('/');
            filtered = filtered.Where(r =>
            {
                var routeCidr = $"{r.Destination}/{r.PrefixLength}";
                try
                {
                    return isCidr
                        ? SubnetEngine.Overlaps(routeCidr, dstFilter)
                        : SubnetEngine.Contains(routeCidr, dstFilter);
                }
                catch (Exception)
                {
                    return false;
                }
            });
        }

        return filtered.ToList();
    }

    public static IReadOnlyList<NetworkNeighbor> GetNeighbors(RouteFamily family)
        => NetworkPlatform.Dispatch(
            () => NetworkWindowsTables.GetNeighbors(family),
            () => NetworkLinuxTables.GetNeighbors(family),
            () => NetworkMacTables.GetNeighbors(family),
            static () => (IReadOnlyList<NetworkNeighbor>)[]);

    public static IReadOnlyList<NetworkNeighbor> GetNeighbors(NetworkNeighborQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = GetNeighbors(query.Family);
        return FilterNeighbors(rows, query);
    }

    internal static IReadOnlyList<NetworkNeighbor> FilterNeighbors(
        IReadOnlyList<NetworkNeighbor> rows,
        NetworkNeighborQuery query)
    {
        IEnumerable<NetworkNeighbor> filtered = rows;

        if (query.Family == RouteFamily.Pv4)
            filtered = filtered.Where(r => r.Family == AddressFamily.InterNetwork);
        else if (query.Family == RouteFamily.Pv6)
            filtered = filtered.Where(r => r.Family == AddressFamily.InterNetworkV6);

        if (query.InterfaceIndex is { } ifIdx)
            filtered = filtered.Where(r => r.InterfaceIndex == ifIdx);

        if (!string.IsNullOrWhiteSpace(query.InterfaceName))
            filtered = filtered.Where(r => r.InterfaceName is not null && r.InterfaceName.Contains(query.InterfaceName, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(query.State))
            filtered = filtered.Where(r => string.Equals(r.State, query.State.Trim(), StringComparison.OrdinalIgnoreCase));

        return filtered.ToList();
    }

    private static NetworkConnection MapTcp(TcpConnectionInformation c)
        => new(
            TransportProtocol.Tcp,
            c.LocalEndPoint.AddressFamily,
            c.LocalEndPoint.Address.ToString(),
            c.LocalEndPoint.Port,
            c.RemoteEndPoint.Address.ToString(),
            c.RemoteEndPoint.Port,
            c.State.ToString(),
            null,
            null);

    private static NetworkConnection MapListener(TransportProtocol protocol, IPEndPoint ep, string state)
        => new(
            protocol,
            ep.AddressFamily,
            ep.Address.ToString(),
            ep.Port,
            null,
            null,
            state,
            null,
            null);

    private static TcpStatisticsSnapshot MapTcp(TcpStatistics s)
        => new(
            s.ConnectionsAccepted,
            s.ConnectionsInitiated,
            s.CumulativeConnections,
            s.CurrentConnections,
            s.FailedConnectionAttempts,
            s.ResetConnections,
            s.SegmentsReceived,
            s.SegmentsSent,
            s.ErrorsReceived);

    private static UdpStatisticsSnapshot MapUdp(UdpStatistics s)
        => new(s.DatagramsReceived, s.DatagramsSent, s.IncomingDatagramsDiscarded, s.IncomingDatagramsWithErrors);

    private static IpStatisticsSnapshot MapIp(IPGlobalStatistics s)
        => new(
            s.ReceivedPackets,
            s.OutputPacketRequests,
            s.ReceivedPacketsForwarded,
            s.ReceivedPacketsDiscarded + s.OutputPacketsDiscarded,
            s.ReceivedPacketsWithHeadersErrors + s.ReceivedPacketsWithAddressErrors + s.ReceivedPacketsWithUnknownProtocol);

    [SupportedOSPlatform("windows")]
    private static IcmpStatisticsSnapshot MapIcmp4(IcmpV4Statistics s)
        => new(
            s.MessagesReceived,
            s.MessagesSent,
            s.ErrorsReceived + s.ErrorsSent,
            s.EchoRequestsReceived + s.EchoRequestsSent,
            s.EchoRepliesReceived + s.EchoRepliesSent,
            s.DestinationUnreachableMessagesReceived + s.DestinationUnreachableMessagesSent,
            s.TimeExceededMessagesReceived + s.TimeExceededMessagesSent);

    [SupportedOSPlatform("windows")]
    private static IcmpStatisticsSnapshot MapIcmp6(IcmpV6Statistics s)
        => new(
            s.MessagesReceived,
            s.MessagesSent,
            s.ErrorsReceived + s.ErrorsSent,
            s.EchoRequestsReceived + s.EchoRequestsSent,
            s.EchoRepliesReceived + s.EchoRepliesSent,
            s.DestinationUnreachableMessagesReceived + s.DestinationUnreachableMessagesSent,
            s.TimeExceededMessagesReceived + s.TimeExceededMessagesSent);

    private static void EnrichOwners(List<NetworkConnection> rows)
    {
        IReadOnlyDictionary<ConnectionOwnerKey, ConnectionOwnerInfo>? map = null;
        try
        {
            map = NetworkPlatform.Dispatch(
                static () => NetworkWindowsTables.GetConnectionOwners(),
                static () => NetworkLinuxTables.GetConnectionOwners(),
                static () => NetworkMacTables.GetConnectionOwners(),
                static () => (IReadOnlyDictionary<ConnectionOwnerKey, ConnectionOwnerInfo>)new Dictionary<ConnectionOwnerKey, ConnectionOwnerInfo>());
        }
        catch (Exception)
        {
            return;
        }

        if (map is null || map.Count == 0)
            return;

        // Build secondary port-only lookup for wildcard/dual-stack fallback.
        var byPort = new Dictionary<(TransportProtocol, AddressFamily, int, int), ConnectionOwnerInfo>();
        foreach (var kv in map)
            byPort.TryAdd((kv.Key.Protocol, kv.Key.Family, kv.Key.LocalPort, kv.Key.RemotePort), kv.Value);

        var nameCache = new Dictionary<int, string?>();

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var anyAddr = row.Family == AddressFamily.InterNetworkV6 ? "::" : "0.0.0.0";
            var key = new ConnectionOwnerKey(
                row.Protocol,
                row.Family,
                row.LocalAddress,
                row.LocalPort,
                row.RemoteAddress ?? anyAddr,
                row.RemotePort ?? 0);

            if (!map.TryGetValue(key, out var info))
            {
                if (!byPort.TryGetValue((row.Protocol, row.Family, row.LocalPort, row.RemotePort ?? 0), out info))
                    continue;
            }

            if (info.ProcessId is { } pid and > 0)
            {
                if (!nameCache.TryGetValue(pid, out var name))
                {
                    try
                    {
                        using var proc = Process.GetProcessById(pid);
                        name = proc.ProcessName;
                    }
                    catch (Exception)
                    {
                        name = null;
                    }
                    nameCache[pid] = name;
                }

                var hidden = info.Hidden || (OperatingSystem.IsMacOS() && string.IsNullOrEmpty(name));
                rows[i] = row with { ProcessId = pid, ProcessName = name, OwnerHidden = hidden };
            }
            else if (info.Hidden)
            {
                rows[i] = row with { OwnerHidden = true };
            }
        }
    }
}
