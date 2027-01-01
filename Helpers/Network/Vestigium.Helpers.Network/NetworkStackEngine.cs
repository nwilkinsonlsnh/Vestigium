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

        if (OperatingSystem.IsWindows())
        {
            try { tcp4 = WithWindowsCounters(MapTcp(props.GetTcpIPv4Statistics())); } catch (Exception) { }
            try { tcp6 = WithWindowsCounters(MapTcp(props.GetTcpIPv6Statistics())); } catch (Exception) { }
            try { udp4 = WithWindowsCounters(MapUdp(props.GetUdpIPv4Statistics())); } catch (Exception) { }
            try { udp6 = WithWindowsCounters(MapUdp(props.GetUdpIPv6Statistics())); } catch (Exception) { }
            try { ip4 = MapIp(props.GetIPv4GlobalStatistics()); } catch (Exception) { }
            try { ip6 = MapIp(props.GetIPv6GlobalStatistics()); } catch (Exception) { }
            try { icmp4 = MapIcmp4(props.GetIcmpV4Statistics()); } catch (Exception) { }
            try { icmp6 = MapIcmp6(props.GetIcmpV6Statistics()); } catch (Exception) { }
        }
        else
        {
            var linux = OperatingSystem.IsLinux();
            var tables = new Lazy<LinuxProtocolTables>(() => linux ? NetworkLinuxProtocolStatistics.Read() : new LinuxProtocolTables());
            tcp4 = ReadTcp(TryGet(() => props.GetTcpIPv4Statistics()), linux, tables);
            tcp6 = ReadTcp(TryGet(() => props.GetTcpIPv6Statistics()), linux, tables);
            udp4 = ReadUdp(TryGet(() => props.GetUdpIPv4Statistics()), linux, ipv4: true, tables);
            udp6 = ReadUdp(TryGet(() => props.GetUdpIPv6Statistics()), linux, ipv4: false, tables);

            if (linux)
                (ip4, ip6, icmp4, icmp6) = NetworkLinuxTables.GetIpAndIcmpStatistics();
            else if (OperatingSystem.IsMacOS())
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

    private static TcpStatisticsSnapshot WithWindowsCounters(TcpStatisticsSnapshot snapshot)
        => snapshot with
        {
            NullableCounters = new TcpStatisticsCounters
            {
                ConnectionsAccepted = snapshot.ConnectionsAccepted,
                ConnectionsInitiated = snapshot.ConnectionsInitiated,
                CumulativeConnections = snapshot.CumulativeConnections,
                CurrentConnections = snapshot.CurrentConnections,
                FailedConnectionAttempts = snapshot.FailedConnectionAttempts,
                ResetConnections = snapshot.ResetConnections,
                SegmentsReceived = snapshot.SegmentsReceived,
                SegmentsSent = snapshot.SegmentsSent,
                ErrorsReceived = snapshot.ErrorsReceived,
            }
        };

    private static UdpStatisticsSnapshot WithWindowsCounters(UdpStatisticsSnapshot snapshot)
        => snapshot with
        {
            NullableCounters = new UdpStatisticsCounters
            {
                DatagramsReceived = snapshot.DatagramsReceived,
                DatagramsSent = snapshot.DatagramsSent,
                IncomingDatagramsDiscarded = snapshot.IncomingDatagramsDiscarded,
                IncomingDatagramsWithErrors = snapshot.IncomingDatagramsWithErrors,
            }
        };

    private static T? TryGet<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static TcpStatisticsSnapshot? ReadTcp(TcpStatistics? source, bool linux, Lazy<LinuxProtocolTables> tables)
    {
        long? Read(string counter, Func<TcpStatistics, long> getter)
        {
            if (source is not null)
            {
                try
                {
                    return getter(source);
                }
                catch (PlatformNotSupportedException)
                {
                    if (linux)
                        return NetworkLinuxProtocolStatistics.Tcp(tables.Value, counter);
                    return null;
                }
                catch (Exception)
                {
                    return null;
                }
            }

            return linux ? NetworkLinuxProtocolStatistics.Tcp(tables.Value, counter) : null;
        }

        var counters = new TcpStatisticsCounters
        {
            ConnectionsAccepted = Read("ConnectionsAccepted", s => s.ConnectionsAccepted),
            ConnectionsInitiated = Read("ConnectionsInitiated", s => s.ConnectionsInitiated),
            CumulativeConnections = Read("CumulativeConnections", s => s.CumulativeConnections),
            CurrentConnections = Read("CurrentConnections", s => s.CurrentConnections),
            FailedConnectionAttempts = Read("FailedConnectionAttempts", s => s.FailedConnectionAttempts),
            ResetConnections = Read("ResetConnections", s => s.ResetConnections),
            SegmentsReceived = Read("SegmentsReceived", s => s.SegmentsReceived),
            SegmentsSent = Read("SegmentsSent", s => s.SegmentsSent),
            ErrorsReceived = Read("ErrorsReceived", s => s.ErrorsReceived),
        };

        if (counters.ConnectionsAccepted is null && counters.ConnectionsInitiated is null && counters.CumulativeConnections is null
            && counters.CurrentConnections is null && counters.FailedConnectionAttempts is null && counters.ResetConnections is null
            && counters.SegmentsReceived is null && counters.SegmentsSent is null && counters.ErrorsReceived is null)
            return null;

        return new TcpStatisticsSnapshot(
            counters.ConnectionsAccepted ?? 0,
            counters.ConnectionsInitiated ?? 0,
            counters.CumulativeConnections ?? 0,
            counters.CurrentConnections ?? 0,
            counters.FailedConnectionAttempts ?? 0,
            counters.ResetConnections ?? 0,
            counters.SegmentsReceived ?? 0,
            counters.SegmentsSent ?? 0,
            counters.ErrorsReceived ?? 0)
        {
            NullableCounters = counters
        };
    }

    internal static UdpStatisticsSnapshot? ReadUdp(UdpStatistics? source, bool linux, bool ipv4, Lazy<LinuxProtocolTables> tables)
    {
        long? Read(string counter, Func<UdpStatistics, long> getter)
        {
            if (source is not null)
            {
                try
                {
                    return getter(source);
                }
                catch (PlatformNotSupportedException)
                {
                    if (linux)
                        return NetworkLinuxProtocolStatistics.Udp(tables.Value, ipv4, counter);
                    return null;
                }
                catch (Exception)
                {
                    return null;
                }
            }

            return linux ? NetworkLinuxProtocolStatistics.Udp(tables.Value, ipv4, counter) : null;
        }

        var counters = new UdpStatisticsCounters
        {
            DatagramsReceived = Read("DatagramsReceived", s => s.DatagramsReceived),
            DatagramsSent = Read("DatagramsSent", s => s.DatagramsSent),
            IncomingDatagramsDiscarded = Read("IncomingDatagramsDiscarded", s => s.IncomingDatagramsDiscarded),
            IncomingDatagramsWithErrors = Read("IncomingDatagramsWithErrors", s => s.IncomingDatagramsWithErrors),
        };

        if (counters.DatagramsReceived is null && counters.DatagramsSent is null
            && counters.IncomingDatagramsDiscarded is null && counters.IncomingDatagramsWithErrors is null)
            return null;

        return new UdpStatisticsSnapshot(
            counters.DatagramsReceived ?? 0,
            counters.DatagramsSent ?? 0,
            counters.IncomingDatagramsDiscarded ?? 0,
            counters.IncomingDatagramsWithErrors ?? 0)
        {
            NullableCounters = counters
        };
    }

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
