using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Vestigium.Helpers.Network;

internal static class NetworkLinuxTables
{
    public static List<NetworkConnection> GetConnections(TransportProtocol? protocol, RouteFamily family)
    {
        var rows = new List<NetworkConnection>();
        var wantTcp = protocol is null or TransportProtocol.Tcp;
        var wantUdp = protocol is null or TransportProtocol.Udp;
        var wantV4 = family is RouteFamily.All or RouteFamily.Pv4;
        var wantV6 = family is RouteFamily.All or RouteFamily.Pv6;

        var inodeToPid = NetworkTestHooks.LinuxInodeToPid ?? ScanProcInodes();

        if (wantTcp)
        {
            if (wantV4)
                ReadProcNetConnections("/proc/net/tcp", TransportProtocol.Tcp, AddressFamily.InterNetwork, optionalIfMissing: false, inodeToPid, rows);
            if (wantV6)
                ReadProcNetConnections("/proc/net/tcp6", TransportProtocol.Tcp, AddressFamily.InterNetworkV6, optionalIfMissing: true, inodeToPid, rows);
        }

        if (wantUdp)
        {
            if (wantV4)
                ReadProcNetConnections("/proc/net/udp", TransportProtocol.Udp, AddressFamily.InterNetwork, optionalIfMissing: false, inodeToPid, rows);
            if (wantV6)
                ReadProcNetConnections("/proc/net/udp6", TransportProtocol.Udp, AddressFamily.InterNetworkV6, optionalIfMissing: true, inodeToPid, rows);
        }

        return rows;
    }

    internal static TcpState MapLinuxTcpState(int state) => state switch
    {
        0x01 => TcpState.Established,
        0x02 => TcpState.SynSent,
        0x03 => TcpState.SynReceived,
        0x04 => TcpState.FinWait1,
        0x05 => TcpState.FinWait2,
        0x06 => TcpState.TimeWait,
        0x07 => TcpState.Closed,
        0x08 => TcpState.CloseWait,
        0x09 => TcpState.LastAck,
        0x0A => TcpState.Listen,
        0x0B => TcpState.Closing,
        0x0C => TcpState.SynReceived,
        _ => TcpState.Unknown
    };

    private static Dictionary<long, int> ScanProcInodes()
    {
        var map = new Dictionary<long, int>();
        var procRoot = NetworkTestHooks.ProcPath("/proc");
        if (!Directory.Exists(procRoot))
            return map;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(procRoot))
            {
                var name = Path.GetFileName(dir);
                if (!int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                    continue;

                var fdDir = Path.Combine(dir, "fd");
                try
                {
                    foreach (var fd in Directory.EnumerateFileSystemEntries(fdDir))
                    {
                        try
                        {
                            var info = new FileInfo(fd);
                            var target = info.LinkTarget;
                            if (target is null)
                                continue;
                            // Format: socket:[12345]
                            if (target.StartsWith("socket:[", StringComparison.Ordinal) && target.EndsWith(']'))
                            {
                                var numSpan = target.AsSpan(8, target.Length - 9);
                                if (long.TryParse(numSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var inode) && inode > 0)
                                {
                                    if (!map.TryGetValue(inode, out var existing) || pid < existing)
                                        map[inode] = pid;
                                }
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }

        return map;
    }

    private static void ReadProcNetConnections(
        string procPath,
        TransportProtocol protocol,
        AddressFamily family,
        bool optionalIfMissing,
        IReadOnlyDictionary<long, int> inodeToPid,
        List<NetworkConnection> rows)
    {
        var path = NetworkTestHooks.ProcPath(procPath);
        if (!File.Exists(path))
        {
            if (optionalIfMissing)
                return;
            throw new FileNotFoundException($"Required Linux network table '{path}' was not found.", path);
        }

        foreach (var line in File.ReadLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (!TryParseProcNetLine(line, family, out var localAddr, out var localPort, out var remoteAddr, out var remotePort, out var stateCode, out var inode))
                throw new FormatException($"Malformed line in Linux network table '{path}': {line}");

            int? pid = null;
            ConnectionOwnerStatus ownerStatus;
            bool ownerHidden;
            if (inode == 0)
            {
                ownerStatus = ConnectionOwnerStatus.NoOwner;
                ownerHidden = false;
            }
            else if (inodeToPid.TryGetValue(inode, out var foundPid) && foundPid > 0)
            {
                pid = foundPid;
                ownerStatus = ConnectionOwnerStatus.Identified;
                ownerHidden = false;
            }
            else
            {
                ownerStatus = ConnectionOwnerStatus.Hidden;
                ownerHidden = true;
            }

            if (protocol == TransportProtocol.Tcp)
            {
                var tcpState = MapLinuxTcpState(stateCode);
                var isListen = tcpState == TcpState.Listen;
                rows.Add(new NetworkConnection(
                    TransportProtocol.Tcp,
                    family,
                    localAddr,
                    localPort,
                    isListen ? null : remoteAddr,
                    isListen ? null : remotePort,
                    tcpState.ToString(),
                    pid,
                    null)
                {
                    OwnerStatus = ownerStatus,
                    OwnerHidden = ownerHidden
                });
            }
            else
            {
                var hasRemote = remotePort > 0 && remoteAddr != "0.0.0.0" && remoteAddr != "::";
                rows.Add(new NetworkConnection(
                    TransportProtocol.Udp,
                    family,
                    localAddr,
                    localPort,
                    hasRemote ? remoteAddr : null,
                    hasRemote ? remotePort : null,
                    null,
                    pid,
                    null)
                {
                    OwnerStatus = ownerStatus,
                    OwnerHidden = ownerHidden
                });
            }
        }
    }

    internal static bool TryParseProcNetLine(
        string line,
        AddressFamily family,
        out string localAddress,
        out int localPort,
        out string remoteAddress,
        out int remotePort,
        out long inode)
        => TryParseProcNetLine(line, family, out localAddress, out localPort, out remoteAddress, out remotePort, out _, out inode);

    internal static bool TryParseProcNetLine(
        string line,
        AddressFamily family,
        out string localAddress,
        out int localPort,
        out string remoteAddress,
        out int remotePort,
        out int stateCode,
        out long inode)
    {
        localAddress = "";
        localPort = 0;
        remoteAddress = "";
        remotePort = 0;
        stateCode = 0;
        inode = 0;

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 10)
            return false;

        if (!TryParseHexEndpoint(parts[1], family, out localAddress, out localPort))
            return false;
        if (!TryParseHexEndpoint(parts[2], family, out remoteAddress, out remotePort))
            return false;
        if (!int.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out stateCode))
            return false;
        if (!long.TryParse(parts[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out inode) || inode < 0)
            return false;

        return true;
    }

    private static bool TryParseHexEndpoint(string text, AddressFamily family, out string address, out int port)
    {
        address = "";
        port = 0;
        var colon = text.IndexOf(':');
        if (colon <= 0 || colon >= text.Length - 1)
            return false;
        if (!int.TryParse(text.AsSpan(colon + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out port))
            return false;

        var hex = text[..colon];
        if (family == AddressFamily.InterNetwork)
        {
            address = HexIpv4(hex);
            return true;
        }

        // /proc/net/tcp6 and udp6 store IPv6 as four 32-bit host-endian words!
        if (hex.Length != 32)
            return false;
        var bytes = new byte[16];
        for (var w = 0; w < 4; w++)
        {
            if (!uint.TryParse(hex.AsSpan(w * 8, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var word))
                return false;
            var wb = BitConverter.GetBytes(word);
            if (!BitConverter.IsLittleEndian)
                Array.Reverse(wb);
            Buffer.BlockCopy(wb, 0, bytes, w * 4, 4);
        }
        address = new IPAddress(bytes).ToString();
        return true;
    }

    public static (IpStatisticsSnapshot? IpV4, IpStatisticsSnapshot? IpV6, IcmpStatisticsSnapshot? IcmpV4, IcmpStatisticsSnapshot? IcmpV6) GetIpAndIcmpStatistics()
    {
        IpStatisticsSnapshot? ip4 = null;
        IcmpStatisticsSnapshot? icmp4 = null;
        IpStatisticsSnapshot? ip6 = null;
        IcmpStatisticsSnapshot? icmp6 = null;

        var snmpPath = NetworkTestHooks.ProcPath("/proc/net/snmp");
        if (File.Exists(snmpPath))
        {
            try
            {
                (ip4, icmp4) = ParseLinuxSnmp(File.ReadAllText(snmpPath));
            }
            catch (IOException) { }
        }

        var snmp6Path = NetworkTestHooks.ProcPath("/proc/net/snmp6");
        if (File.Exists(snmp6Path))
        {
            try
            {
                (ip6, icmp6) = ParseLinuxSnmp6(File.ReadAllText(snmp6Path));
            }
            catch (IOException) { }
        }

        return (ip4, ip6, icmp4, icmp6);
    }

    internal static (IpStatisticsSnapshot? IpV4, IcmpStatisticsSnapshot? IcmpV4) ParseLinuxSnmp(string content)
    {
        var tables = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < lines.Length; i++)
        {
            var header = lines[i].Trim();
            var values = lines[i + 1].Trim();
            var hColon = header.IndexOf(':');
            var vColon = values.IndexOf(':');
            if (hColon <= 0 || vColon <= 0)
                continue;
            var hKey = header[..hColon];
            var vKey = values[..vColon];
            if (!string.Equals(hKey, vKey, StringComparison.OrdinalIgnoreCase))
                continue;

            var cols = header[(hColon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var vals = values[(vColon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var dict = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < Math.Min(cols.Length, vals.Length); c++)
            {
                if (long.TryParse(vals[c], NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
                    dict[cols[c]] = num;
            }
            tables[hKey] = dict;
            i++;
        }

        IpStatisticsSnapshot? ip = null;
        if (tables.TryGetValue("Ip", out var ipT))
        {
            long Get(string k) => ipT.TryGetValue(k, out var v) ? v : 0;
            ip = new IpStatisticsSnapshot(
                Get("InReceives"),
                Get("OutRequests"),
                Get("ForwDatagrams"),
                Get("InDiscards") + Get("OutDiscards"),
                Get("InHdrErrors") + Get("InAddrErrors") + Get("InUnknownProtos"));
        }

        IcmpStatisticsSnapshot? icmp = null;
        if (tables.TryGetValue("Icmp", out var icmpT))
        {
            long Get(string k) => icmpT.TryGetValue(k, out var v) ? v : 0;
            icmp = new IcmpStatisticsSnapshot(
                Get("InMsgs"),
                Get("OutMsgs"),
                Get("InErrors") + Get("OutErrors"),
                Get("InEchos") + Get("OutEchos"),
                Get("InEchoReps") + Get("OutEchoReps"),
                Get("InDestUnreachs") + Get("OutDestUnreachs"),
                Get("InTimeExcds") + Get("OutTimeExcds"));
        }

        return (ip, icmp);
    }

    internal static (IpStatisticsSnapshot? IpV6, IcmpStatisticsSnapshot? IcmpV6) ParseLinuxSnmp6(string content)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
                map[parts[0]] = val;
        }

        if (map.Count == 0)
            return (null, null);

        long Get(string k) => map.TryGetValue(k, out var v) ? v : 0;

        var ip6 = new IpStatisticsSnapshot(
            Get("Ip6InReceives"),
            Get("Ip6OutRequests"),
            Get("Ip6OutForwDatagrams"),
            Get("Ip6InDiscards") + Get("Ip6OutDiscards"),
            Get("Ip6InHdrErrors") + Get("Ip6InAddrErrors") + Get("Ip6InUnknownProtos"));

        var icmp6 = new IcmpStatisticsSnapshot(
            Get("Icmp6InMsgs"),
            Get("Icmp6OutMsgs"),
            Get("Icmp6InErrors") + Get("Icmp6OutErrors"),
            Get("Icmp6InEchos") + Get("Icmp6OutEchos"),
            Get("Icmp6InEchoReplies") + Get("Icmp6OutEchoReplies"),
            Get("Icmp6InDestUnreachs") + Get("Icmp6OutDestUnreachs"),
            Get("Icmp6InTimeExcds") + Get("Icmp6OutTimeExcds"));

        return (ip6, icmp6);
    }

    public static IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
    {
        var catalog = RouteInterfaceCatalog.CollectFromSystem(RouteInterfaceCatalog.ReadUnixInterfaceFlags());

        // R-44: Prefer rtnetlink RTM_GETROUTE dump of main table; fall back to /proc.
        if (NetworkTestHooks.ProcPath("/proc/net/route") == "/proc/net/route")
        {
            var netlink = NetworkLinuxNetlink.TryGetRoutes(family, catalog);
            if (netlink is { Count: > 0 })
                return netlink;
        }

        var rows = new List<NetworkRoute>();
        if (family is RouteFamily.All or RouteFamily.Pv4)
            ReadIpv4Routes(rows, catalog);
        if (family is RouteFamily.All or RouteFamily.Pv6)
            ReadIpv6Routes(rows, catalog);
        return rows;
    }

    public static IReadOnlyList<NetworkNeighbor> GetNeighbors(RouteFamily family = RouteFamily.All)
    {
        // R-55: Prefer rtnetlink RTM_GETNEIGH dump; fall back to /proc/net/arp for IPv4.
        if (NetworkTestHooks.ProcPath("/proc/net/arp") == "/proc/net/arp")
        {
            var netlink = NetworkLinuxNetlink.TryGetNeighbors(family);
            if (netlink is not null)
                return netlink;
        }

        var rows = new List<NetworkNeighbor>();
        if (family == RouteFamily.Pv6)
            return rows;
        var path = NetworkTestHooks.ProcPath("/proc/net/arp");
        if (!File.Exists(path))
            return rows;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            if (TryParseNeighbor(line, out var row))
                rows.Add(row);
        }

        return rows;
    }

    private static void ReadIpv4Routes(List<NetworkRoute> rows, RouteInterfaceCatalog catalog)
    {
        var path = NetworkTestHooks.ProcPath("/proc/net/route");
        if (!File.Exists(path))
            return;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            if (TryParseIpv4Route(line, out var row))
                rows.Add(RouteInterfaceCatalog.Enrich(row, catalog, interfaceMetric: null, effectiveMetric: row.Metric));
        }
    }

    private static void ReadIpv6Routes(List<NetworkRoute> rows, RouteInterfaceCatalog catalog)
    {
        var path = NetworkTestHooks.ProcPath("/proc/net/ipv6_route");
        if (!File.Exists(path))
            return;
        foreach (var line in File.ReadLines(path))
        {
            if (TryParseIpv6Route(line, out var row))
                rows.Add(RouteInterfaceCatalog.Enrich(row, catalog, interfaceMetric: null, effectiveMetric: row.Metric));
        }
    }

    internal static string NeighborState(int flags) => flags switch
    {
        0x02 => "Reachable",
        0x04 => "Permanent",
        0x08 => "Unreachable",
        _ => "Incomplete"
    };

    internal static bool TryParseNeighbor(string line, out NetworkNeighbor neighbor)
    {
        neighbor = null!;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 6)
            return false;
        var mac = parts[3] == "00:00:00:00:00:00" ? null : parts[3].ToUpperInvariant();
        neighbor = new NetworkNeighbor(
            AddressFamily.InterNetwork,
            parts[0],
            mac,
            parts[5],
            NeighborState(ParseHex(parts[2])));
        return true;
    }

    internal static bool TryParseIpv4Route(string line, out NetworkRoute route)
    {
        route = null!;
        var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 8)
            parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 8)
            return false;
        var dest = HexIpv4(parts[1]);
        var gateway = HexIpv4(parts[2]);
        var mask = HexIpv4(parts[7]);
        var metric = int.TryParse(parts[6], out var m) ? m : 0;
        var prefix = Ipv4Prefix.PrefixFromMask(IPAddress.Parse(mask));
        route = new NetworkRoute(
            AddressFamily.InterNetwork, dest, prefix, mask, gateway, parts[0], null, metric, false, "kernel")
        {
            RouteMetric = metric,
            InterfaceMetric = null,
            EffectiveMetric = metric,
            InterfaceStatus = RouteInterfaceStatus.Unknown,
            IsOnLink = RouteInterfaceCatalog.IsOnLinkGateway(AddressFamily.InterNetwork, gateway)
        };
        return true;
    }

    internal static bool TryParseIpv6Route(string line, out NetworkRoute route)
    {
        route = null!;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 10)
            return false;
        var prefix = int.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var p) ? p : 0;
        var metric = int.TryParse(parts[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var m) ? m : 0;
        var gw6 = FormatIpv6Hex(parts[4]);
        route = new NetworkRoute(
            AddressFamily.InterNetworkV6,
            FormatIpv6Hex(parts[0]),
            prefix,
            Ipv4Prefix.MaskFromPrefixV6(prefix),
            gw6,
            parts[^1],
            null,
            metric,
            false,
            "kernel")
        {
            RouteMetric = metric,
            InterfaceMetric = null,
            EffectiveMetric = metric,
            InterfaceStatus = RouteInterfaceStatus.Unknown,
            IsOnLink = RouteInterfaceCatalog.IsOnLinkGateway(AddressFamily.InterNetworkV6, gw6)
        };
        return true;
    }

    internal static string HexIpv4(string hex)
    {
        return !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? "0.0.0.0" : new IPAddress(Ipv4Bytes(value, BitConverter.IsLittleEndian)).ToString();
    }

    internal static byte[] Ipv4Bytes(uint value, bool littleEndian)
    {
        var bytes = BitConverter.GetBytes(value);
        if (!littleEndian)
            Array.Reverse(bytes);
        return bytes;
    }

    internal static string FormatIpv6Hex(string hex)
    {
        if (hex.Length != 32)
            return hex;
        try
        {
            var bytes = new byte[16];
            for (var i = 0; i < 16; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return new IPAddress(bytes).ToString();
        }
        catch (FormatException)
        {
            return hex;
        }
    }

    internal static int ParseHex(string value)
        => int.TryParse(value.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)
            ? n : 0;
}
