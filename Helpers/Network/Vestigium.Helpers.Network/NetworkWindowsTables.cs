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

    public static IReadOnlyDictionary<(TransportProtocol, int, int), int> GetOwnerPids()
    {
        var map = new Dictionary<(TransportProtocol, int, int), int>();
        foreach (var kv in GetConnectionOwners())
        {
            if (kv.Value.ProcessId is { } pid and > 0)
                map[(kv.Key.Protocol, kv.Key.LocalPort, kv.Key.RemotePort)] = pid;
        }
        return map;
    }

    /// <summary>
    /// Reads IPv4 and IPv6 TCP/UDP owner tables matched by protocol, family, addresses and ports (R-36).
    /// </summary>
    public static IReadOnlyDictionary<ConnectionOwnerKey, ConnectionOwnerInfo> GetConnectionOwners()
    {
        var map = new Dictionary<ConnectionOwnerKey, ConnectionOwnerInfo>();
        if (!OperatingSystem.IsWindows())
            return map;

        foreach (var (key, pid) in ReadTcpV4Owners())
            map[key] = new ConnectionOwnerInfo(pid > 0 ? pid : null, false);
        foreach (var (key, pid) in ReadTcpV6Owners())
            map[key] = new ConnectionOwnerInfo(pid > 0 ? pid : null, false);
        foreach (var (key, pid) in ReadUdpV4Owners())
            map[key] = new ConnectionOwnerInfo(pid > 0 ? pid : null, false);
        foreach (var (key, pid) in ReadUdpV6Owners())
            map[key] = new ConnectionOwnerInfo(pid > 0 ? pid : null, false);

        return map;
    }

    public static IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var names = InterfaceNames();
        var persistentKeys = ReadPersistentRouteKeys();
        var rows = new List<NetworkRoute>();
        if (family is RouteFamily.All or RouteFamily.Pv4)
            rows.AddRange(ReadRoutes2(AfInet, AddressFamily.InterNetwork, names, persistentKeys));
        if (family is RouteFamily.All or RouteFamily.Pv6)
            rows.AddRange(ReadRoutes2(AfInet6, AddressFamily.InterNetworkV6, names, persistentKeys));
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

    private static IEnumerable<(ConnectionOwnerKey Key, int Pid)> ReadTcpV4Owners()
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, AfInet, TcpTableOwnerPidAll, 0);
        if (size <= 0)
            yield break;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, true, AfInet, TcpTableOwnerPidAll, 0) != 0)
                yield break;
            var count = Marshal.ReadInt32(buffer);
            var offset = buffer + 4;
            for (var i = 0; i < count; i++)
            {
                var localAddr = ReadIpv4(offset + 4);
                var localPort = PortFromNetwork(Marshal.ReadInt32(offset + 8));
                var remoteAddr = ReadIpv4(offset + 12);
                var remotePort = PortFromNetwork(Marshal.ReadInt32(offset + 16));
                var pid = Marshal.ReadInt32(offset + 20);
                yield return (new ConnectionOwnerKey(TransportProtocol.Tcp, AddressFamily.InterNetwork, localAddr, localPort, remoteAddr, remotePort), pid);
                offset += 24;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IEnumerable<(ConnectionOwnerKey Key, int Pid)> ReadTcpV6Owners()
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, AfInet6, TcpTableOwnerPidAll, 0);
        if (size <= 0)
            yield break;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, true, AfInet6, TcpTableOwnerPidAll, 0) != 0)
                yield break;
            var count = Marshal.ReadInt32(buffer);
            var offset = buffer + 4;
            // MIB_TCP6ROW_OWNER_PID: localAddr[16](0), localScope(16), localPort(20), remoteAddr[16](24), remoteScope(40), remotePort(44), state(48), pid(52) = 56 bytes
            for (var i = 0; i < count; i++)
            {
                var localAddr = ReadIpv6(offset);
                var localPort = PortFromNetwork(Marshal.ReadInt32(offset + 20));
                var remoteAddr = ReadIpv6(offset + 24);
                var remotePort = PortFromNetwork(Marshal.ReadInt32(offset + 44));
                var pid = Marshal.ReadInt32(offset + 52);
                yield return (new ConnectionOwnerKey(TransportProtocol.Tcp, AddressFamily.InterNetworkV6, localAddr, localPort, remoteAddr, remotePort), pid);
                offset += 56;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IEnumerable<(ConnectionOwnerKey Key, int Pid)> ReadUdpV4Owners()
    {
        var size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, true, AfInet, UdpTableOwnerPid, 0);
        if (size <= 0)
            yield break;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buffer, ref size, true, AfInet, UdpTableOwnerPid, 0) != 0)
                yield break;
            var count = Marshal.ReadInt32(buffer);
            var offset = buffer + 4;
            // MIB_UDPROW_OWNER_PID: dwLocalAddr(0), dwLocalPort(4), dwOwningPid(8) = 12 bytes
            for (var i = 0; i < count; i++)
            {
                var localAddr = ReadIpv4(offset);
                var localPort = PortFromNetwork(Marshal.ReadInt32(offset + 4));
                var pid = Marshal.ReadInt32(offset + 8);
                yield return (new ConnectionOwnerKey(TransportProtocol.Udp, AddressFamily.InterNetwork, localAddr, localPort, "0.0.0.0", 0), pid);
                offset += 12;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IEnumerable<(ConnectionOwnerKey Key, int Pid)> ReadUdpV6Owners()
    {
        var size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, true, AfInet6, UdpTableOwnerPid, 0);
        if (size <= 0)
            yield break;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buffer, ref size, true, AfInet6, UdpTableOwnerPid, 0) != 0)
                yield break;
            var count = Marshal.ReadInt32(buffer);
            var offset = buffer + 4;
            // MIB_UDP6ROW_OWNER_PID: localAddr[16](0), localScope(16), localPort(20), pid(24) = 28 bytes
            for (var i = 0; i < count; i++)
            {
                var localAddr = ReadIpv6(offset);
                var localPort = PortFromNetwork(Marshal.ReadInt32(offset + 20));
                var pid = Marshal.ReadInt32(offset + 24);
                yield return (new ConnectionOwnerKey(TransportProtocol.Udp, AddressFamily.InterNetworkV6, localAddr, localPort, "::", 0), pid);
                offset += 28;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IEnumerable<NetworkRoute> ReadRoutes2(
        ushort af,
        AddressFamily family,
        IReadOnlyDictionary<int, string> names,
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
                yield return new NetworkRoute(
                    family,
                    dest,
                    prefixLength,
                    mask,
                    gateway,
                    NameOf(names, ifIndex),
                    ifIndex,
                    metric,
                    persistentKeys.Contains(key),
                    ProtocolName(proto));
                row += ForwardRow2Size;
            }
        }
        finally
        {
            FreeMibTable(table);
        }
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
            var scope = new ManagementScope(@"\.ootStandardCimv2");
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
    private static extern int GetIpNetTable2(ushort family, out nint table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(nint table);
}
