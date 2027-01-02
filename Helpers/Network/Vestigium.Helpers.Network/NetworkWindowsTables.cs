using System.Buffers.Binary;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vestigium.Helpers.Network;

internal static class NetworkWindowsTables
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;
    private const int ForwardRow2Size = 104;
    private const int NetRow2Size = 88;
    private const uint ErrorSuccess = 0;
    private const uint ErrorNotSupported = 50;
    private const uint ErrorInsufficientBuffer = 122;
    private const uint ErrorNoData = 232;
    private const int MaxTableReadAttempts = 5;

    internal delegate uint WindowsTableQuery(nint buffer, ref int size);

    public static List<NetworkConnection> GetConnections(TransportProtocol? protocol, RouteFamily family)
    {
        var rows = new List<NetworkConnection>();
        if (!OperatingSystem.IsWindows())
            return rows;

        var wantTcp = protocol is null or TransportProtocol.Tcp;
        var wantUdp = protocol is null or TransportProtocol.Udp;
        var wantV4 = family is RouteFamily.All or RouteFamily.Pv4;
        var wantV6 = (family is RouteFamily.All or RouteFamily.Pv6) && Socket.OSSupportsIPv6;

        if (wantTcp)
        {
            if (wantV4)
            {
                var buf = ReadTableBuffer(static (nint b, ref int s) => GetExtendedTcpTable(b, ref s, false, AfInet, TcpTableOwnerPidAll, 0), allowNotSupported: false);
                if (buf is not null)
                    rows.AddRange(ParseTcpV4Table(buf));
            }

            if (wantV6)
            {
                var buf = ReadTableBuffer(static (nint b, ref int s) => GetExtendedTcpTable(b, ref s, false, AfInet6, TcpTableOwnerPidAll, 0), allowNotSupported: true);
                if (buf is not null)
                    rows.AddRange(ParseTcpV6Table(buf));
            }
        }

        if (wantUdp)
        {
            if (wantV4)
            {
                var buf = ReadTableBuffer(static (nint b, ref int s) => GetExtendedUdpTable(b, ref s, false, AfInet, UdpTableOwnerPid, 0), allowNotSupported: false);
                if (buf is not null)
                    rows.AddRange(ParseUdpV4Table(buf));
            }

            if (wantV6)
            {
                var buf = ReadTableBuffer(static (nint b, ref int s) => GetExtendedUdpTable(b, ref s, false, AfInet6, UdpTableOwnerPid, 0), allowNotSupported: true);
                if (buf is not null)
                    rows.AddRange(ParseUdpV6Table(buf));
            }
        }

        return rows;
    }

    internal static byte[]? ReadTableBuffer(WindowsTableQuery query, bool allowNotSupported)
    {
        var size = 0;
        var err = query(nint.Zero, ref size);
        if (err == ErrorNoData)
            return null;
        if (err == ErrorNotSupported && allowNotSupported)
            return null;
        if (err == ErrorSuccess && size <= 0)
            return null;
        if (err != ErrorInsufficientBuffer && err != ErrorSuccess)
            throw new NetworkInformationException((int)err);
        if (size <= 0)
            return null;

        for (var attempt = 0; attempt < MaxTableReadAttempts; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                err = query(buffer, ref size);
                if (err == ErrorSuccess)
                {
                    if (size <= 0)
                        return null;
                    var managed = new byte[size];
                    Marshal.Copy(buffer, managed, 0, size);
                    return managed;
                }

                if (err == ErrorNoData)
                    return null;
                if (err == ErrorNotSupported && allowNotSupported)
                    return null;
                if (err != ErrorInsufficientBuffer || size <= 0)
                    throw new NetworkInformationException((int)err);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        throw new NetworkInformationException((int)ErrorInsufficientBuffer);
    }

    internal static TcpState MapWindowsTcpState(int state) => state switch
    {
        1 => TcpState.Closed,
        2 => TcpState.Listen,
        3 => TcpState.SynSent,
        4 => TcpState.SynReceived,
        5 => TcpState.Established,
        6 => TcpState.FinWait1,
        7 => TcpState.FinWait2,
        8 => TcpState.CloseWait,
        9 => TcpState.Closing,
        10 => TcpState.LastAck,
        11 => TcpState.TimeWait,
        12 => TcpState.DeleteTcb,
        _ => TcpState.Unknown
    };

    internal static List<NetworkConnection> ParseTcpV4Table(ReadOnlySpan<byte> data)
    {
        const int rowSize = 24;
        var count = ValidateTableHeader(data, rowSize, "Windows TCP IPv4");
        var rows = new List<NetworkConnection>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            var tcpState = MapWindowsTcpState(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)));
            var localAddr = new IPAddress(data.Slice(offset + 4, 4)).ToString();
            var localPort = PortFromNetwork(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 8, 4)));
            var isListen = tcpState == TcpState.Listen;
            var remoteAddr = isListen ? null : new IPAddress(data.Slice(offset + 12, 4)).ToString();
            int? remotePort = isListen ? null : PortFromNetwork(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 16, 4)));
            var pid = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 20, 4));
            rows.Add(CreateWindowsRow(TransportProtocol.Tcp, AddressFamily.InterNetwork, localAddr, localPort, remoteAddr, remotePort, tcpState.ToString(), pid));
        }
        return rows;
    }

    internal static List<NetworkConnection> ParseTcpV6Table(ReadOnlySpan<byte> data)
    {
        const int rowSize = 56;
        var count = ValidateTableHeader(data, rowSize, "Windows TCP IPv6");
        var rows = new List<NetworkConnection>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            var localScope = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 16, 4));
            var localAddr = FormatIpv6(data.Slice(offset, 16), localScope);
            var localPort = PortFromNetwork(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 20, 4)));
            var tcpState = MapWindowsTcpState(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 48, 4)));
            var isListen = tcpState == TcpState.Listen;
            var remoteScope = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 40, 4));
            var remoteAddr = isListen ? null : FormatIpv6(data.Slice(offset + 24, 16), remoteScope);
            int? remotePort = isListen ? null : PortFromNetwork(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 44, 4)));
            var pid = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 52, 4));
            rows.Add(CreateWindowsRow(TransportProtocol.Tcp, AddressFamily.InterNetworkV6, localAddr, localPort, remoteAddr, remotePort, tcpState.ToString(), pid));
        }
        return rows;
    }

    internal static List<NetworkConnection> ParseUdpV4Table(ReadOnlySpan<byte> data)
    {
        const int rowSize = 12;
        var count = ValidateTableHeader(data, rowSize, "Windows UDP IPv4");
        var rows = new List<NetworkConnection>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            var localAddr = new IPAddress(data.Slice(offset, 4)).ToString();
            var localPort = PortFromNetwork(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4)));
            var pid = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 8, 4));
            rows.Add(CreateWindowsRow(TransportProtocol.Udp, AddressFamily.InterNetwork, localAddr, localPort, null, null, null, pid));
        }
        return rows;
    }

    internal static List<NetworkConnection> ParseUdpV6Table(ReadOnlySpan<byte> data)
    {
        const int rowSize = 28;
        var count = ValidateTableHeader(data, rowSize, "Windows UDP IPv6");
        var rows = new List<NetworkConnection>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            var localScope = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 16, 4));
            var localAddr = FormatIpv6(data.Slice(offset, 16), localScope);
            var localPort = PortFromNetwork(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 20, 4)));
            var pid = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 24, 4));
            rows.Add(CreateWindowsRow(TransportProtocol.Udp, AddressFamily.InterNetworkV6, localAddr, localPort, null, null, null, pid));
        }
        return rows;
    }

    private static int ValidateTableHeader(ReadOnlySpan<byte> data, int rowSize, string label)
    {
        if (data.Length < 4)
            throw new InvalidDataException($"Truncated {label} table buffer.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(data[..4]);
        if (count < 0 || 4L + (long)count * rowSize > data.Length)
            throw new InvalidDataException($"Truncated {label} table buffer: expected {count} rows.");
        return count;
    }

    private static string FormatIpv6(ReadOnlySpan<byte> bytes, uint scopeId)
        => scopeId > 0 ? new IPAddress(bytes, scopeId).ToString() : new IPAddress(bytes).ToString();

    private static NetworkConnection CreateWindowsRow(
        TransportProtocol protocol,
        AddressFamily family,
        string localAddress,
        int localPort,
        string? remoteAddress,
        int? remotePort,
        string? state,
        int pid)
    {
        if (pid > 0)
        {
            return new NetworkConnection(protocol, family, localAddress, localPort, remoteAddress, remotePort, state, pid, null)
            {
                OwnerStatus = ConnectionOwnerStatus.Identified,
                OwnerHidden = false
            };
        }

        return new NetworkConnection(protocol, family, localAddress, localPort, remoteAddress, remotePort, state, null, null)
        {
            OwnerStatus = ConnectionOwnerStatus.NoOwner,
            OwnerHidden = false
        };
    }

    public static IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var catalog = RouteInterfaceCatalog.CollectFromSystem();
        var metricCache = new Dictionary<(ushort, int), int?>();
        int? LookupInterfaceMetric(ushort af, int ifIndex)
        {
            var key = (af, ifIndex);
            if (!metricCache.TryGetValue(key, out var val))
            {
                val = ReadWindowsInterfaceMetric(af, ifIndex);
                metricCache[key] = val;
            }
            return val;
        }

        var persistentKeys = ReadPersistentRouteKeys();
        var rows = new List<NetworkRoute>();
        if (family is RouteFamily.All or RouteFamily.Pv4)
            rows.AddRange(ReadRoutes2(AfInet, AddressFamily.InterNetwork, catalog, LookupInterfaceMetric, persistentKeys));
        if (family is RouteFamily.All or RouteFamily.Pv6)
            rows.AddRange(ReadRoutes2(AfInet6, AddressFamily.InterNetworkV6, catalog, LookupInterfaceMetric, persistentKeys));
        return rows;
    }

    public static IReadOnlyList<NetworkNeighbor> GetNeighbors(RouteFamily family = RouteFamily.All)
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var names = InterfaceNames();
        var rows = new List<NetworkNeighbor>();
        if (family is RouteFamily.All or RouteFamily.Pv4)
            rows.AddRange(ReadNeighbors2(AfInet, AddressFamily.InterNetwork, names));
        if (family is RouteFamily.All or RouteFamily.Pv6)
            rows.AddRange(ReadNeighbors2(AfInet6, AddressFamily.InterNetworkV6, names));
        return rows;
    }

    private static IEnumerable<NetworkNeighbor> ReadNeighbors2(
        ushort af,
        AddressFamily family,
        IReadOnlyDictionary<int, string> names)
    {
        if (GetIpNetTable2(af, out var table) != 0 || table == 0)
            yield break;

        try
        {
            var count = Marshal.ReadInt32(table);
            var row = table + 8;
            for (var i = 0; i < count; i++)
            {
                var address = ReadSockAddress(row);
                var index = Marshal.ReadInt32(row + 28);
                var physLen = Marshal.ReadInt32(row + 72);
                var mac = ReadMac(row + 40, physLen);
                var state = Marshal.ReadInt32(row + 76);
                var flags = Marshal.ReadByte(row + 80);
                var lastReachable = unchecked((uint)Marshal.ReadInt32(row + 84));
                yield return new NetworkNeighbor(
                    family,
                    address,
                    mac,
                    NameOf(names, index),
                    NeighborState(state),
                    index,
                    null,
                    (flags & 1) != 0,
                    (flags & 2) != 0,
                    lastReachable);
                row += NetRow2Size;
            }
        }
        finally
        {
            FreeMibTable(table);
        }
    }

    private static IEnumerable<NetworkRoute> ReadRoutes2(
        ushort af,
        AddressFamily family,
        RouteInterfaceCatalog catalog,
        Func<ushort, int, int?> interfaceMetricLookup,
        HashSet<string> persistentKeys)
    {
        if (GetIpForwardTable2(af, out var table) != 0 || table == 0)
            yield break;

        try
        {
            var count = Marshal.ReadInt32(table);
            var row = table + 8;
            for (var i = 0; i < count; i++)
            {
                var ifIndex = Marshal.ReadInt32(row + 8);
                var prefixLength = Marshal.ReadByte(row + 40);
                var dest = ReadSockAddress(row + 12);
                var gateway = ReadSockAddress(row + 44);
                var metric = Marshal.ReadInt32(row + 84);
                var proto = Marshal.ReadInt32(row + 88);
                var mask = family == AddressFamily.InterNetwork
                    ? Ipv4Prefix.MaskFromPrefix(prefixLength)
                    : Ipv4Prefix.MaskFromPrefixV6(prefixLength);
                var key = PersistentRouteKey(dest, prefixLength, gateway, ifIndex);
                var raw = new NetworkRoute(
                    family,
                    dest,
                    prefixLength,
                    mask,
                    gateway,
                    catalog.FindName(ifIndex),
                    ifIndex,
                    metric,
                    persistentKeys.Contains(key),
                    ProtocolName(proto));
                yield return EnrichWindowsRoute(raw, catalog, interfaceMetricLookup(af, ifIndex));
                row += ForwardRow2Size;
            }
        }
        finally
        {
            FreeMibTable(table);
        }
    }

    internal static NetworkRoute EnrichWindowsRoute(
        NetworkRoute route,
        RouteInterfaceCatalog catalog,
        int? interfaceMetric)
    {
        int? effective = interfaceMetric is { } im ? route.Metric + im : null;
        return RouteInterfaceCatalog.Enrich(route, catalog, interfaceMetric, effective);
    }

    /// <summary>
    /// Reads MIB_IPINTERFACE_ROW.Metric via GetIpInterfaceEntry.
    /// Windows SDK netioapi.h layout (64-bit, 168 bytes):
    /// Family at 0 (ushort), InterfaceLuid at 8 (ulong), InterfaceIndex at 16 (uint), Metric at 148 (uint).
    /// </summary>
    internal static int? ReadWindowsInterfaceMetric(ushort af, int interfaceIndex)
    {
        var row = new byte[168];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(0, 2), af);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(16, 4), unchecked((uint)interfaceIndex));
        if (GetIpInterfaceEntry(row) != 0)
            return null;
        return unchecked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(148, 4)));
    }

    internal static string PersistentRouteKey(string destination, int prefixLength, string gateway, int interfaceIndex)
        => $"{destination}/{prefixLength}|{gateway}|{interfaceIndex}";

    internal static IReadOnlyList<NetworkRoute> ApplyPersistentStore(
        IReadOnlyList<NetworkRoute> routes,
        IReadOnlySet<string> persistentKeys)
    {
        var result = new NetworkRoute[routes.Count];
        for (var i = 0; i < routes.Count; i++)
        {
            var r = routes[i];
            var key = PersistentRouteKey(r.Destination, r.PrefixLength, r.Gateway, r.InterfaceIndex ?? 0);
            result[i] = r with { IsPersistent = persistentKeys.Contains(key) };
        }
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static HashSet<string> ReadPersistentRouteKeys()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scope = new ManagementScope(@"\\.\root\StandardCimv2");
            scope.Connect();
            // Store = 0 is PersistentStore in MSFT_NetRoute (Store = 1 is ActiveStore).
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT DestinationPrefix, NextHop, InterfaceIndex FROM MSFT_NetRoute WHERE Store = 0"));
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                var dp = obj["DestinationPrefix"]?.ToString();
                var nh = obj["NextHop"]?.ToString();
                var ifIdx = obj["InterfaceIndex"] is not null ? Convert.ToInt32(obj["InterfaceIndex"]) : 0;
                if (string.IsNullOrWhiteSpace(dp) || string.IsNullOrWhiteSpace(nh))
                    continue;
                var slash = dp.IndexOf('/');
                if (slash > 0 && int.TryParse(dp[(slash + 1)..], out var prefix))
                    set.Add(PersistentRouteKey(dp[..slash], prefix, nh, ifIdx));
            }
        }
        catch (Exception)
        {
        }
        return set;
    }

    private static string ReadSockAddress(nint ptr)
    {
        var family = Marshal.ReadInt16(ptr);
        if (family == AfInet)
            return ReadIpv4(ptr + 4);
        if (family != AfInet6)
            return string.Empty;

        return ReadIpv6(ptr + 8);
    }

    private static string ReadIpv6(nint ptr)
    {
        var bytes = new byte[16];
        Marshal.Copy(ptr, bytes, 0, 16);
        return new IPAddress(bytes).ToString();
    }

    internal static string ProtocolName(int proto) => proto switch
    {
        2 => "local",
        3 => "static", // MIB_IPPROTO_NETMGMT -> unified "static" (R-46)
        4 => "icmp",
        8 => "rip",
        13 => "ospf",
        14 => "bgp",
        19 => "dhcp",
        10002 => "ra",
        _ => proto.ToString()
    };

    private static string ReadIpv4(nint ptr)
    {
        var raw = Marshal.ReadInt32(ptr);
        var bytes = BitConverter.GetBytes(unchecked((uint)raw));
        return new IPAddress(bytes).ToString();
    }

    private static string? ReadMac(nint ptr, int length)
    {
        if (length <= 0)
            return null;
        var bytes = new byte[Math.Min(length, 8)];
        Marshal.Copy(ptr, bytes, 0, bytes.Length);
        return bytes.All(b => b == 0) ? null : string.Join(":", bytes.Take(6).Select(b => b.ToString("X2")));
    }

    private static int PortFromNetwork(int networkOrder)
    {
        var bytes = BitConverter.GetBytes(networkOrder);
        return (bytes[0] << 8) | bytes[1];
    }

    private static IReadOnlyDictionary<int, string> InterfaceNames()
    {
        var map = new Dictionary<int, string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (EgressBind.TryGetInterfaceIndex(nic, out var idx))
                    map.TryAdd(idx, nic.Name);
            }
        }
        catch (NetworkInformationException)
        {
        }

        return map;
    }

    private static string? NameOf(IReadOnlyDictionary<int, string> names, int index)
        => names.TryGetValue(index, out var name) ? name : null;

    internal static string NeighborType(int type) => type switch
    {
        3 => "Dynamic",
        4 => "Static",
        2 => "Invalid",
        _ => "Other"
    };

    /// <summary>
    /// Maps Windows NL_NEIGHBOR_STATE enum values (R-54):
    /// 0=Unreachable, 1=Incomplete, 2=Probe, 3=Delay, 4=Stale, 5=Reachable, 6=Permanent.
    /// </summary>
    internal static string NeighborState(int state) => state switch
    {
        0 => "Unreachable",
        1 => "Incomplete",
        2 => "Probe",
        3 => "Delay",
        4 => "Stale",
        5 => "Reachable",
        6 => "Permanent",
        _ => "Other"
    };

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(nint table, ref int size, bool order, int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(nint table, ref int size, bool order, int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetIpForwardTable2(ushort family, out nint table);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetIpInterfaceEntry(byte[] row);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetIpNetTable2(ushort family, out nint table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(nint table);
}
