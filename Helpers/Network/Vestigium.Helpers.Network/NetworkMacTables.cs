using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network;

internal readonly record struct MacLibprocSocket(
    ulong SocketHandle,
    TransportProtocol Protocol,
    AddressFamily Family,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    TcpState? TcpState,
    int ProcessId);

internal readonly record struct MacEndpointKey(
    TransportProtocol Protocol,
    AddressFamily Family,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort);

internal static class NetworkMacTables
{
    private const uint XsoSocket = 0x001;
    private const uint XsoInpcb = 0x010;
    private const uint XsoTcpcb = 0x020;
    private const byte InpIpv4 = 0x01;
    private const byte InpIpv6 = 0x02;

    private const int ProcPidListFds = 1;
    private const int ProcPidFdSocketInfo = 3;
    private const int ProxfdTypeSocket = 2;
    private const int AfInet = 2;
    private const int AfInet6 = 30; // macOS AF_INET6 = 30

    private const int CtlNet = 4;
    private const int PfRoute = 17;
    private const int NetRtDump = 1;
    private const int NetRtFlags = 2;
    private const int RtfGateway = 0x2;
    private const int RtfStatic = 0x800;
    private const int RtfLlinfo = 0x400;
    private const int RtaDst = 0x1;
    private const int RtaGateway = 0x2;
    private const int RtaNetmask = 0x4;
    private const int AfLink = 18;

    public static List<NetworkConnection> GetConnections(TransportProtocol? protocol, RouteFamily family)
    {
        if (!OperatingSystem.IsMacOS())
            return [];

        return GetConnectionsCore(protocol, family, ReadSysctlByName, ReadLibprocSockets);
    }

    internal static List<NetworkConnection> GetConnectionsCore(
        TransportProtocol? protocol,
        RouteFamily family,
        Func<string, byte[]?> readSysctl,
        Func<List<MacLibprocSocket>?> readLibproc)
    {
        var wantTcp = protocol is null or TransportProtocol.Tcp;
        var wantUdp = protocol is null or TransportProtocol.Udp;
        var wantV4 = family is RouteFamily.All or RouteFamily.Pv4;
        var wantV6 = family is RouteFamily.All or RouteFamily.Pv6;

        List<MacLibprocSocket>? libprocCache = null;
        var libprocTried = false;
        List<MacLibprocSocket>? TryGetLibproc()
        {
            if (libprocTried)
                return libprocCache;
            libprocTried = true;
            try
            {
                libprocCache = readLibproc();
            }
            catch (Exception)
            {
                libprocCache = null;
            }
            return libprocCache;
        }

        var rows = new List<NetworkConnection>();

        if (wantTcp)
            ReadMacProtocol(TransportProtocol.Tcp, "net.inet.tcp.pcblist_n", wantV4, wantV6, readSysctl, TryGetLibproc, rows);
        if (wantUdp)
            ReadMacProtocol(TransportProtocol.Udp, "net.inet.udp.pcblist_n", wantV4, wantV6, readSysctl, TryGetLibproc, rows);

        return rows;
    }

    private static void ReadMacProtocol(
        TransportProtocol protocol,
        string sysctlName,
        bool wantV4,
        bool wantV6,
        Func<string, byte[]?> readSysctl,
        Func<List<MacLibprocSocket>?> tryGetLibproc,
        List<NetworkConnection> output)
    {
        List<NetworkConnection>? parsed = null;
        try
        {
            var buf = readSysctl(sysctlName);
            if (buf is not null && buf.Length > 0)
                parsed = ParsePcbListNConnections(buf, protocol);
        }
        catch (Exception)
        {
            parsed = null;
        }

        if (parsed is not null)
        {
            var filtered = FilterByFamily(parsed, wantV4, wantV6);
            if (filtered.Any(r => r.OwnerStatus == ConnectionOwnerStatus.Hidden && r.ProcessId is null))
            {
                var libproc = tryGetLibproc();
                if (libproc is { Count: > 0 })
                    EnrichUnambiguousOwners(filtered, protocol, libproc);
            }
            output.AddRange(filtered);
            return;
        }

        var fallbackSockets = tryGetLibproc();
        if (fallbackSockets is null)
            throw new NetworkInformationException();

        var byHandle = new Dictionary<ulong, MacLibprocSocket>();
        var noHandle = new List<MacLibprocSocket>();
        foreach (var s in fallbackSockets)
        {
            if (s.Protocol != protocol)
                continue;
            if (!MatchesFamily(s.Family, wantV4, wantV6))
                continue;

            if (s.SocketHandle != 0)
            {
                if (!byHandle.TryGetValue(s.SocketHandle, out var existing) || s.ProcessId < existing.ProcessId)
                    byHandle[s.SocketHandle] = s;
            }
            else
            {
                noHandle.Add(s);
            }
        }

        foreach (var s in byHandle.Values.Concat(noHandle))
        {
            if (protocol == TransportProtocol.Tcp)
            {
                var tcpState = s.TcpState ?? TcpState.Unknown;
                var isListen = tcpState == TcpState.Listen;
                output.Add(new NetworkConnection(
                    TransportProtocol.Tcp,
                    s.Family,
                    s.LocalAddress,
                    s.LocalPort,
                    isListen ? null : s.RemoteAddress,
                    isListen ? null : s.RemotePort,
                    tcpState.ToString(),
                    s.ProcessId > 0 ? s.ProcessId : null,
                    null)
                {
                    OwnerStatus = s.ProcessId > 0 ? ConnectionOwnerStatus.Identified : ConnectionOwnerStatus.Unknown,
                    OwnerHidden = false
                });
            }
            else
            {
                var hasRemote = s.RemotePort > 0 && s.RemoteAddress != "0.0.0.0" && s.RemoteAddress != "::";
                output.Add(new NetworkConnection(
                    TransportProtocol.Udp,
                    s.Family,
                    s.LocalAddress,
                    s.LocalPort,
                    hasRemote ? s.RemoteAddress : null,
                    hasRemote ? s.RemotePort : null,
                    null,
                    s.ProcessId > 0 ? s.ProcessId : null,
                    null)
                {
                    OwnerStatus = s.ProcessId > 0 ? ConnectionOwnerStatus.Identified : ConnectionOwnerStatus.Unknown,
                    OwnerHidden = false
                });
            }
        }
    }

    private static List<NetworkConnection> FilterByFamily(List<NetworkConnection> rows, bool wantV4, bool wantV6)
    {
        if (wantV4 && wantV6)
            return rows;
        return rows.Where(r => MatchesFamily(r.Family, wantV4, wantV6)).ToList();
    }

    private static bool MatchesFamily(AddressFamily family, bool wantV4, bool wantV6)
        => (family == AddressFamily.InterNetwork && wantV4) || (family == AddressFamily.InterNetworkV6 && wantV6);

    private static void EnrichUnambiguousOwners(
        List<NetworkConnection> rows,
        TransportProtocol protocol,
        List<MacLibprocSocket> libproc)
    {
        var sysctlCounts = new Dictionary<MacEndpointKey, int>();
        foreach (var row in rows)
        {
            var key = KeyForRow(row);
            sysctlCounts[key] = sysctlCounts.GetValueOrDefault(key) + 1;
        }

        var libprocPids = new Dictionary<MacEndpointKey, HashSet<int>>();
        foreach (var s in libproc)
        {
            if (s.Protocol != protocol || s.ProcessId <= 0)
                continue;
            var key = KeyForLibproc(s);
            if (!libprocPids.TryGetValue(key, out var set))
            {
                set = [];
                libprocPids[key] = set;
            }
            set.Add(s.ProcessId);
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.OwnerStatus != ConnectionOwnerStatus.Hidden || row.ProcessId is not null)
                continue;
            var key = KeyForRow(row);
            if (sysctlCounts.GetValueOrDefault(key) == 1 && libprocPids.TryGetValue(key, out var pids) && pids.Count == 1)
            {
                var pid = pids.First();
                rows[i] = row with
                {
                    ProcessId = pid,
                    OwnerStatus = ConnectionOwnerStatus.Identified,
                    OwnerHidden = false
                };
            }
        }
    }

    private static MacEndpointKey KeyForRow(NetworkConnection row)
    {
        var any = row.Family == AddressFamily.InterNetworkV6 ? "::" : "0.0.0.0";
        return new MacEndpointKey(
            row.Protocol,
            row.Family,
            row.LocalAddress,
            row.LocalPort,
            row.RemoteAddress ?? any,
            row.RemotePort ?? 0);
    }

    private static MacEndpointKey KeyForLibproc(MacLibprocSocket s)
    {
        var any = s.Family == AddressFamily.InterNetworkV6 ? "::" : "0.0.0.0";
        var isListen = s.Protocol == TransportProtocol.Tcp && s.TcpState == TcpState.Listen;
        var hasUdpRemote = s.Protocol == TransportProtocol.Udp && s.RemotePort > 0 && s.RemoteAddress != "0.0.0.0" && s.RemoteAddress != "::";
        var remAddr = s.Protocol == TransportProtocol.Tcp
            ? (isListen ? any : s.RemoteAddress)
            : (hasUdpRemote ? s.RemoteAddress : any);
        var remPort = s.Protocol == TransportProtocol.Tcp
            ? (isListen ? 0 : s.RemotePort)
            : (hasUdpRemote ? s.RemotePort : 0);
        return new MacEndpointKey(s.Protocol, s.Family, s.LocalAddress, s.LocalPort, remAddr, remPort);
    }

    internal static TcpState MapMacTcpState(int state) => state switch
    {
        0 => TcpState.Closed,
        1 => TcpState.Listen,
        2 => TcpState.SynSent,
        3 => TcpState.SynReceived,
        4 => TcpState.Established,
        5 => TcpState.CloseWait,
        6 => TcpState.FinWait1,
        7 => TcpState.Closing,
        8 => TcpState.LastAck,
        9 => TcpState.FinWait2,
        10 => TcpState.TimeWait,
        _ => TcpState.Unknown
    };

    internal static List<NetworkConnection>? ParsePcbListNConnections(
        ReadOnlySpan<byte> data,
        TransportProtocol protocol)
    {
        // Header is struct xinpgen (24 bytes on 64-bit Darwin).
        if (data.Length < 24)
            return null;

        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4));
        if (offset < 16 || offset > data.Length)
            return null;

        var rows = new List<NetworkConnection>();

        AddressFamily? curFamily = null;
        string? curLocal = null;
        int curLocalPort = 0;
        string? curRemote = null;
        int curRemotePort = 0;
        int? curPid = null;
        TcpState? curTcpState = null;

        void Flush()
        {
            if (curFamily is { } fam && curLocal is not null)
            {
                if (protocol == TransportProtocol.Tcp)
                {
                    var tcpState = curTcpState ?? TcpState.Unknown;
                    var isListen = tcpState == TcpState.Listen;
                    int? pid = curPid is > 0 ? curPid : null;
                    ConnectionOwnerStatus status;
                    bool hidden;
                    if (pid is not null)
                    {
                        status = ConnectionOwnerStatus.Identified;
                        hidden = false;
                    }
                    else if (tcpState is TcpState.TimeWait or TcpState.Closed)
                    {
                        status = ConnectionOwnerStatus.NoOwner;
                        hidden = false;
                    }
                    else
                    {
                        status = ConnectionOwnerStatus.Hidden;
                        hidden = true;
                    }

                    rows.Add(new NetworkConnection(
                        TransportProtocol.Tcp,
                        fam,
                        curLocal,
                        curLocalPort,
                        isListen ? null : curRemote,
                        isListen ? null : curRemotePort,
                        tcpState.ToString(),
                        pid,
                        null)
                    {
                        OwnerStatus = status,
                        OwnerHidden = hidden
                    });
                }
                else
                {
                    var hasRemote = curRemotePort > 0 && curRemote is not null && curRemote != "0.0.0.0" && curRemote != "::";
                    int? pid = curPid is > 0 ? curPid : null;
                    rows.Add(new NetworkConnection(
                        TransportProtocol.Udp,
                        fam,
                        curLocal,
                        curLocalPort,
                        hasRemote ? curRemote : null,
                        hasRemote ? curRemotePort : null,
                        null,
                        pid,
                        null)
                    {
                        OwnerStatus = pid is not null ? ConnectionOwnerStatus.Identified : ConnectionOwnerStatus.Hidden,
                        OwnerHidden = pid is null
                    });
                }
            }

            curFamily = null;
            curLocal = null;
            curLocalPort = 0;
            curRemote = null;
            curRemotePort = 0;
            curPid = null;
            curTcpState = null;
        }

        while (offset + 8 <= data.Length)
        {
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            if (len < 8 || offset + len > data.Length)
                break;

            // Trailing xinpgen has len == 24 and ends the buffer.
            if (len == 24 && offset + len == data.Length)
                break;

            var item = data.Slice(offset, len);
            if (kind == XsoInpcb && item.Length >= 80)
            {
                Flush();
                curRemotePort = BinaryPrimitives.ReadUInt16BigEndian(item.Slice(16, 2));
                curLocalPort = BinaryPrimitives.ReadUInt16BigEndian(item.Slice(18, 2));
                // struct xinpcb_n is #pragma pack(4): inp_vflag=44, faddr=48 (v4 at 60), laddr=64 (v4 at 76).
                var vflag = item[44];
                if ((vflag & InpIpv6) != 0)
                {
                    curFamily = AddressFamily.InterNetworkV6;
                    curRemote = FormatMacIpv6(item.Slice(48, 16));
                    curLocal = FormatMacIpv6(item.Slice(64, 16));
                }
                else if ((vflag & InpIpv4) != 0)
                {
                    curFamily = AddressFamily.InterNetwork;
                    curRemote = new IPAddress(item.Slice(60, 4)).ToString();
                    curLocal = new IPAddress(item.Slice(76, 4)).ToString();
                }
            }
            else if (kind == XsoSocket && item.Length >= 72)
            {
                // struct xsocket_n is #pragma pack(4): so_last_pid=68, so_e_pid=72.
                var pid = BinaryPrimitives.ReadInt32LittleEndian(item.Slice(68, 4));
                if (pid <= 0 && item.Length >= 76)
                    pid = BinaryPrimitives.ReadInt32LittleEndian(item.Slice(72, 4));
                if (pid > 0)
                    curPid = pid;
            }
            else if (kind == XsoTcpcb && item.Length >= 40)
            {
                var rawState = BinaryPrimitives.ReadInt32LittleEndian(item.Slice(36, 4));
                curTcpState = MapMacTcpState(rawState);
            }

            // Items are 8-byte aligned.
            var step = (len + 7) & ~7;
            offset += step;
        }

        Flush();
        return rows;
    }

    internal static string FormatMacIpv6(ReadOnlySpan<byte> raw)
    {
        var bytes = raw.ToArray();
        if ((bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) || (bytes[0] == 0xFF && (bytes[1] & 0x0F) == 0x02))
        {
            var scope = BinaryPrimitives.ReadUInt16BigEndian(raw.Slice(2, 2));
            bytes[2] = 0;
            bytes[3] = 0;
            return scope > 0 ? new IPAddress(bytes, scope).ToString() : new IPAddress(bytes).ToString();
        }
        return new IPAddress(bytes).ToString();
    }

    private static List<MacLibprocSocket>? ReadLibprocSockets()
    {
        var pidCount = ProcListAllPids(IntPtr.Zero, 0);
        if (pidCount <= 0)
            return null;

        var pids = new int[pidCount + 64];
        var bytes = ProcListAllPids(pids, pids.Length * sizeof(int));
        if (bytes <= 0)
            return null;

        var result = new List<MacLibprocSocket>();
        var actualPids = Math.Min(pids.Length, bytes / sizeof(int));
        var fdBufSize = 4096 * 8;
        var fdBuf = Marshal.AllocHGlobal(fdBufSize);
        var sockBufSize = 1024;
        var sockBuf = Marshal.AllocHGlobal(sockBufSize);
        try
        {
            for (var p = 0; p < actualPids; p++)
            {
                var pid = pids[p];
                if (pid <= 0)
                    continue;

                var gotFds = ProcPidInfo(pid, ProcPidListFds, 0, fdBuf, fdBufSize);
                if (gotFds <= 0)
                    continue;

                var fdCount = gotFds / 8;
                for (var f = 0; f < fdCount; f++)
                {
                    var fd = Marshal.ReadInt32(fdBuf, f * 8);
                    var fdType = Marshal.ReadInt32(fdBuf, f * 8 + 4);
                    if (fdType != ProxfdTypeSocket)
                        continue;

                    var gotSock = ProcPidFdInfo(pid, fd, ProcPidFdSocketInfo, sockBuf, sockBufSize);
                    if (gotSock < 328)
                        continue;

                    var kind = Marshal.ReadInt32(sockBuf, 256);
                    var proto = Marshal.ReadInt32(sockBuf, 180);
                    var fam = Marshal.ReadInt32(sockBuf, 184);
                    if (kind is not (1 or 2))
                        continue;
                    if (fam != AfInet && fam != AfInet6)
                        continue;

                    var soiSo = unchecked((ulong)Marshal.ReadInt64(sockBuf, 160));
                    var tp = (kind == 2 || proto == 6) ? TransportProtocol.Tcp : TransportProtocol.Udp;
                    var af = fam == AfInet6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;

                    var fportRaw = (ushort)Marshal.ReadInt32(sockBuf, 264);
                    var lportRaw = (ushort)Marshal.ReadInt32(sockBuf, 268);
                    var fport = BinaryPrimitives.ReverseEndianness(fportRaw);
                    var lport = BinaryPrimitives.ReverseEndianness(lportRaw);

                    string faddr, laddr;
                    if (af == AddressFamily.InterNetworkV6)
                    {
                        var fb = new byte[16];
                        var lb = new byte[16];
                        Marshal.Copy(sockBuf + 296, fb, 0, 16);
                        Marshal.Copy(sockBuf + 312, lb, 0, 16);
                        faddr = FormatMacIpv6(fb);
                        laddr = FormatMacIpv6(lb);
                    }
                    else
                    {
                        var fb = new byte[4];
                        var lb = new byte[4];
                        Marshal.Copy(sockBuf + 308, fb, 0, 4);
                        Marshal.Copy(sockBuf + 324, lb, 0, 4);
                        faddr = new IPAddress(fb).ToString();
                        laddr = new IPAddress(lb).ToString();
                    }

                    TcpState? tcpState = null;
                    if (tp == TransportProtocol.Tcp && kind == 2 && gotSock >= 348)
                    {
                        var rawState = Marshal.ReadInt32(sockBuf, 344);
                        tcpState = MapMacTcpState(rawState);
                    }

                    result.Add(new MacLibprocSocket(soiSo, tp, af, laddr, lport, faddr, fport, tcpState, pid));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(sockBuf);
            Marshal.FreeHGlobal(fdBuf);
        }

        return result;
    }

    public static (IpStatisticsSnapshot? IpV4, IpStatisticsSnapshot? IpV6, IcmpStatisticsSnapshot? IcmpV4, IcmpStatisticsSnapshot? IcmpV6) GetIpAndIcmpStatistics()
    {
        if (!OperatingSystem.IsMacOS())
            return (null, null, null, null);

        IpStatisticsSnapshot? ip4 = null;
        IpStatisticsSnapshot? ip6 = null;
        IcmpStatisticsSnapshot? icmp4 = null;
        IcmpStatisticsSnapshot? icmp6 = null;

        try
        {
            var b = ReadSysctlByName("net.inet.ip.stats");
            ip4 = ParseMacIpStats(b);
        }
        catch (Exception) { }

        try
        {
            var b = ReadSysctlByName("net.inet6.ip6.stats");
            ip6 = ParseMacIp6Stats(b);
        }
        catch (Exception) { }

        try
        {
            var b = ReadSysctlByName("net.inet.icmp.stats");
            icmp4 = ParseMacIcmpStats(b);
        }
        catch (Exception) { }

        try
        {
            var b = ReadSysctlByName("net.inet6.icmp6.stats");
            icmp6 = ParseMacIcmp6Stats(b);
        }
        catch (Exception) { }

        return (ip4, ip6, icmp4, icmp6);
    }

    internal static IpStatisticsSnapshot? ParseMacIpStats(ReadOnlySpan<byte> buf)
    {
        // struct ipstat: array of uint32_t counters
        // 0: ips_total, 1: ips_badsum, 2: ips_tooshort, 3: ips_toosmall, 4: ips_badhlen, 5: ips_badlen,
        // 6: ips_fragments, 7: ips_fragdropped, 8: ips_fragtimeout, 9: ips_forward, 10: ips_cantforward,
        // 11: ips_redirectsent, 12: ips_noproto, 13: ips_delivered, 14: ips_localout, 15: ips_odropped
        if (buf.Length < 64)
            return null;
        long total = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4));
        long errs = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(16, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(20, 4));
        long forwarded = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(36, 4));
        long sent = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(56, 4));
        long discarded = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(60, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(28, 4));
        return new IpStatisticsSnapshot(total, sent, forwarded, discarded, errs);
    }

    internal static IpStatisticsSnapshot? ParseMacIp6Stats(ReadOnlySpan<byte> buf)
    {
        // struct ip6stat: uint64_t counters: 0: ip6s_total, 1: ip6s_tooshort, 2: ip6s_toosmall, 3: ip6s_fragments,
        // 4: ip6s_fragdropped, 5: ip6s_fragtimeout, 6: ip6s_fragoverflow, 7: ip6s_forward, 8: ip6s_cantforward,
        // 9: ip6s_redirectsent, 10: ip6s_localout, 11: ip6s_odropped
        if (buf.Length < 96)
            return null;
        var total = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(0, 8));
        var errs = (long)(BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(8, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(16, 8)));
        var discarded = (long)(BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(32, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(88, 8)));
        var forwarded = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(56, 8));
        var sent = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(80, 8));
        return new IpStatisticsSnapshot(total, sent, forwarded, discarded, errs);
    }

    internal static IcmpStatisticsSnapshot? ParseMacIcmpStats(ReadOnlySpan<byte> buf)
    {
        // struct icmpstat: uint32_t: 0: icps_error, 1: icps_oldshort, 2: icps_oldicmp,
        // 3..43: icps_outhist[41], 44: icps_badcode, 45: icps_tooshort, 46: icps_checksum, 47: icps_badlen,
        // 48: icps_reflect, 49..89: icps_inhist[41]
        if (buf.Length < 90 * 4)
            return null;
        long outSum = 0;
        for (var i = 0; i < 41; i++)
            outSum += BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((3 + i) * 4, 4));
        long inSum = 0;
        for (var i = 0; i < 41; i++)
            inSum += BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((49 + i) * 4, 4));
        long errs = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(44 * 4, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(45 * 4, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(46 * 4, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(47 * 4, 4));
        long echoReq = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((49 + 8) * 4, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((3 + 8) * 4, 4));
        long echoRep = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((49 + 0) * 4, 4))
            + BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((3 + 0) * 4, 4));
        long unreach = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((49 + 3) * 4, 4));
        long timeEx = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice((49 + 11) * 4, 4));
        return new IcmpStatisticsSnapshot(inSum, outSum, errs, echoReq, echoRep, unreach, timeEx);
    }

    internal static IcmpStatisticsSnapshot? ParseMacIcmp6Stats(ReadOnlySpan<byte> buf)
    {
        // struct icmp6stat: uint64_t: 0: icp6s_error, 1: icp6s_canterror, 2: icp6s_toofreq,
        // 3..258: icp6s_outhist[256], 259: badcode, 260: tooshort, 261: checksum, 262: badlen, 263: reflect,
        // 264..519: icp6s_inhist[256]
        if (buf.Length < 520 * 8)
            return null;
        long outSum = 0;
        for (var i = 0; i < 256; i++)
            outSum += (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((3 + i) * 8, 8));
        long inSum = 0;
        for (var i = 0; i < 256; i++)
            inSum += (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((264 + i) * 8, 8));
        long errs = (long)(BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(0, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(259 * 8, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(260 * 8, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(261 * 8, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(262 * 8, 8)));
        long echoReq = (long)(BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((264 + 128) * 8, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((3 + 128) * 8, 8)));
        long echoRep = (long)(BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((264 + 129) * 8, 8))
            + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((3 + 129) * 8, 8)));
        long unreach = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((264 + 1) * 8, 8));
        long timeEx = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice((264 + 3) * 8, 8));
        return new IcmpStatisticsSnapshot(inSum, outSum, errs, echoReq, echoRep, unreach, timeEx);
    }

    public static IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
    {
        if (!OperatingSystem.IsMacOS())
            return [];

        var catalog = RouteInterfaceCatalog.CollectFromSystem(RouteInterfaceCatalog.ReadUnixInterfaceFlags());
        var rows = new List<NetworkRoute>();
        if (family is RouteFamily.All or RouteFamily.Pv4)
        {
            var buf = ReadSysctlMib([CtlNet, PfRoute, 0, AfInet, NetRtDump, 0]);
            if (buf.Length > 0)
                rows.AddRange(ParseRoutingTable(buf, catalog, neighborsOnly: false));
        }
        if (family is RouteFamily.All or RouteFamily.Pv6)
        {
            var buf = ReadSysctlMib([CtlNet, PfRoute, 0, AfInet6, NetRtDump, 0]);
            if (buf.Length > 0)
                rows.AddRange(ParseRoutingTable(buf, catalog, neighborsOnly: false));
        }
        return rows;
    }

    public static IReadOnlyList<NetworkNeighbor> GetNeighbors(RouteFamily family)
    {
        if (!OperatingSystem.IsMacOS())
            return [];

        var names = BuildInterfaceNames();
        var rows = new List<NetworkNeighbor>();
        if (family is RouteFamily.All or RouteFamily.Pv4)
        {
            var buf = ReadSysctlMib([CtlNet, PfRoute, 0, AfInet, NetRtFlags, RtfLlinfo]);
            if (buf.Length > 0)
                rows.AddRange(ParseNeighborTable(buf, names));
        }
        if (family is RouteFamily.All or RouteFamily.Pv6)
        {
            var buf = ReadSysctlMib([CtlNet, PfRoute, 0, AfInet6, NetRtFlags, RtfLlinfo]);
            if (buf.Length > 0)
                rows.AddRange(ParseNeighborTable(buf, names));
        }
        return rows;
    }

    /// <summary>
    /// Parses a macOS sysctl NET_RT_DUMP buffer of rt_msghdr messages (R-45).
    /// Testable with recorded fixtures on every platform (U-36).
    /// </summary>
    internal static IReadOnlyList<NetworkRoute> ParseRoutingTable(
        ReadOnlySpan<byte> buf,
        IReadOnlyDictionary<int, string> names,
        bool neighborsOnly)
    {
        var infos = names.Select(kv => new RouteInterfaceInfo(kv.Key, kv.Value, RouteInterfaceStatus.Unknown, [], []));
        return ParseRoutingTable(buf, new RouteInterfaceCatalog(infos), neighborsOnly);
    }

    internal static IReadOnlyList<NetworkRoute> ParseRoutingTable(
        ReadOnlySpan<byte> buf,
        RouteInterfaceCatalog catalog,
        bool neighborsOnly)
    {
        var routes = new List<NetworkRoute>();
        var offset = 0;
        // struct rt_msghdr on macOS is 92 bytes:
        // 0: rtm_msglen (ushort), 2: rtm_version (byte), 3: rtm_type (byte),
        // 4: rtm_index (ushort), 6: pad (2), 8: rtm_flags (int), 12: rtm_addrs (int), ...
        const int rtmHdrLen = 92;

        while (offset + rtmHdrLen <= buf.Length)
        {
            var msgLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(offset, 2));
            if (msgLen < rtmHdrLen || offset + msgLen > buf.Length)
                break;

            var ifIndex = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(offset + 4, 2));
            var flags = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(offset + 8, 4));
            var addrs = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(offset + 12, 4));
            var hopcount = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(offset + 36, 4));

            if (!neighborsOnly && (flags & RtfLlinfo) == 0)
            {
                var saSpan = buf.Slice(offset + rtmHdrLen, msgLen - rtmHdrLen);
                var (dst, gw, mask, fam, prefix) = ParseSockAddrs(saSpan, addrs);
                if (dst is not null && fam is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                {
                    var maskText = fam == AddressFamily.InterNetwork
                        ? Ipv4Prefix.MaskFromPrefix(prefix)
                        : Ipv4Prefix.MaskFromPrefixV6(prefix);
                    var gwText = gw ?? (fam == AddressFamily.InterNetworkV6 ? "::" : "0.0.0.0");
                    var isStatic = (flags & RtfStatic) != 0;
                    var isOnLink = (flags & RtfGateway) == 0;
                    var proto = isStatic ? "static" : (isOnLink ? "local" : "kernel");
                    int? ifIdx = ifIndex > 0 ? ifIndex : null;
                    var raw = new NetworkRoute(
                        fam,
                        dst,
                        prefix,
                        maskText,
                        gwText,
                        catalog.FindName(ifIdx),
                        ifIdx,
                        (int)hopcount,
                        isStatic,
                        proto);
                    routes.Add(RouteInterfaceCatalog.Enrich(
                        raw,
                        catalog,
                        interfaceMetric: null,
                        effectiveMetric: (int)hopcount,
                        isOnLinkOverride: isOnLink));
                }
            }

            offset += msgLen;
        }

        return routes;
    }

    /// <summary>
    /// Parses a macOS sysctl NET_RT_FLAGS (RTF_LLINFO) buffer of rt_msghdr messages (R-56).
    /// Testable with recorded fixtures on every platform (U-42).
    /// </summary>
    internal static IReadOnlyList<NetworkNeighbor> ParseNeighborTable(
        ReadOnlySpan<byte> buf,
        IReadOnlyDictionary<int, string> names)
    {
        var neighbors = new List<NetworkNeighbor>();
        var offset = 0;
        const int rtmHdrLen = 92;

        while (offset + rtmHdrLen <= buf.Length)
        {
            var msgLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(offset, 2));
            if (msgLen < rtmHdrLen || offset + msgLen > buf.Length)
                break;

            var ifIndex = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(offset + 4, 2));
            var flags = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(offset + 8, 4));
            var addrs = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(offset + 12, 4));

            var saSpan = buf.Slice(offset + rtmHdrLen, msgLen - rtmHdrLen);
            var (dst, mac, fam) = ParseNeighborSockAddrs(saSpan, addrs);
            if (dst is not null && fam is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            {
                names.TryGetValue(ifIndex, out var ifName);
                var state = mac is null
                    ? "Incomplete"
                    : (flags & RtfStatic) != 0 ? "Permanent" : "Reachable";
                neighbors.Add(new NetworkNeighbor(
                    fam,
                    dst,
                    mac,
                    ifName,
                    state,
                    ifIndex > 0 ? ifIndex : null));
            }

            offset += msgLen;
        }

        return neighbors;
    }

    private static (string? Dst, string? Gw, string? Mask, AddressFamily Fam, int Prefix) ParseSockAddrs(ReadOnlySpan<byte> span, int rtaMask)
    {
        string? dst = null;
        string? gw = null;
        string? mask = null;
        var fam = AddressFamily.Unspecified;
        var prefix = 0;
        var pos = 0;

        for (var bit = 1; bit <= RtaNetmask; bit <<= 1)
        {
            if ((rtaMask & bit) == 0)
                continue;
            if (pos + 2 > span.Length)
                break;

            var saLen = span[pos];
            var saFam = span[pos + 1];
            var step = saLen == 0 ? 4 : ((saLen + 3) & ~3);
            var sliceLen = Math.Min(saLen > 0 ? saLen : 4, span.Length - pos);
            var sa = span.Slice(pos, sliceLen);

            if (bit == RtaDst)
            {
                if (saFam == AfInet && sa.Length >= 8)
                {
                    fam = AddressFamily.InterNetwork;
                    dst = new IPAddress(sa.Slice(4, 4)).ToString();
                    prefix = 32;
                }
                else if (saFam == AfInet6 && sa.Length >= 24)
                {
                    fam = AddressFamily.InterNetworkV6;
                    dst = StripMacIpv6Scope(sa.Slice(8, 16)).ToString();
                    prefix = 128;
                }
            }
            else if (bit == RtaGateway)
            {
                if (saFam == AfInet && sa.Length >= 8)
                    gw = new IPAddress(sa.Slice(4, 4)).ToString();
                else if (saFam == AfInet6 && sa.Length >= 24)
                    gw = StripMacIpv6Scope(sa.Slice(8, 16)).ToString();
            }
            else if (bit == RtaNetmask)
            {
                if (fam == AddressFamily.InterNetwork)
                {
                    if (saLen == 0)
                    {
                        prefix = 0;
                    }
                    else
                    {
                        var mb = new byte[4];
                        var copy = Math.Min(4, Math.Max(0, sa.Length - 4));
                        if (copy > 0)
                            sa.Slice(4, copy).CopyTo(mb);
                        prefix = Ipv4Prefix.PrefixFromMask(new IPAddress(mb));
                    }
                    mask = Ipv4Prefix.MaskFromPrefix(prefix);
                }
                else if (fam == AddressFamily.InterNetworkV6)
                {
                    if (saLen == 0)
                    {
                        prefix = 0;
                    }
                    else
                    {
                        var mb = new byte[16];
                        var copy = Math.Min(16, Math.Max(0, sa.Length - 8));
                        if (copy > 0)
                            sa.Slice(8, copy).CopyTo(mb);
                        prefix = CountLeadingOnes(mb);
                    }
                    mask = Ipv4Prefix.MaskFromPrefixV6(prefix);
                }
            }

            pos += step;
        }

        return (dst, gw, mask, fam, prefix);
    }

    private static (string? Dst, string? Mac, AddressFamily Fam) ParseNeighborSockAddrs(ReadOnlySpan<byte> span, int rtaMask)
    {
        string? dst = null;
        string? mac = null;
        var fam = AddressFamily.Unspecified;
        var pos = 0;

        for (var bit = 1; bit <= RtaGateway; bit <<= 1)
        {
            if ((rtaMask & bit) == 0)
                continue;
            if (pos + 2 > span.Length)
                break;

            var saLen = span[pos];
            var saFam = span[pos + 1];
            var step = saLen == 0 ? 4 : ((saLen + 3) & ~3);
            var sliceLen = Math.Min(saLen > 0 ? saLen : 4, span.Length - pos);
            var sa = span.Slice(pos, sliceLen);

            if (bit == RtaDst)
            {
                if (saFam == AfInet && sa.Length >= 8)
                {
                    fam = AddressFamily.InterNetwork;
                    dst = new IPAddress(sa.Slice(4, 4)).ToString();
                }
                else if (saFam == AfInet6 && sa.Length >= 24)
                {
                    fam = AddressFamily.InterNetworkV6;
                    dst = StripMacIpv6Scope(sa.Slice(8, 16)).ToString();
                }
            }
            else if (bit == RtaGateway && saFam == AfLink && sa.Length >= 8)
            {
                // struct sockaddr_dl: len(0), fam(1), index(2..3), type(4), nlen(5), alen(6), slen(7), data(8..)
                var nlen = sa[5];
                var alen = sa[6];
                if (alen == 6 && 8 + nlen + alen <= sa.Length)
                {
                    var macBytes = sa.Slice(8 + nlen, 6);
                    var allZero = true;
                    foreach (var b in macBytes)
                        if (b != 0) { allZero = false; break; }
                    if (!allZero)
                        mac = $"{macBytes[0]:X2}:{macBytes[1]:X2}:{macBytes[2]:X2}:{macBytes[3]:X2}:{macBytes[4]:X2}:{macBytes[5]:X2}";
                }
            }

            pos += step;
        }

        return (dst, mac, fam);
    }

    private static IPAddress StripMacIpv6Scope(ReadOnlySpan<byte> raw)
    {
        var bytes = raw.ToArray();
        // macOS embeds the interface index in bytes 2..3 of link-local (fe80::) and interface-local multicast addresses.
        if ((bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) || (bytes[0] == 0xFF && (bytes[1] & 0x0F) == 0x02))
        {
            bytes[2] = 0;
            bytes[3] = 0;
        }
        return new IPAddress(bytes);
    }

    private static int CountLeadingOnes(ReadOnlySpan<byte> bytes)
    {
        var count = 0;
        foreach (var b in bytes)
        {
            for (var i = 7; i >= 0; i--)
            {
                if ((b & (1 << i)) != 0)
                    count++;
                else
                    return count;
            }
        }
        return count;
    }

    private static IReadOnlyDictionary<int, string> BuildInterfaceNames()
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

    private static byte[] ReadSysctlByName(string name)
    {
        nuint len = 0;
        if (SysctlByName(name, IntPtr.Zero, ref len, IntPtr.Zero, 0) != 0 || len == 0)
            return [];

        // Allow slight growth between size query and read.
        len += 4096;
        var buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (SysctlByName(name, buf, ref len, IntPtr.Zero, 0) != 0 || len == 0)
                return [];
            var result = new byte[(int)len];
            Marshal.Copy(buf, result, 0, result.Length);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static byte[] ReadSysctlMib(int[] mib)
    {
        nuint len = 0;
        if (Sysctl(mib, (uint)mib.Length, IntPtr.Zero, ref len, IntPtr.Zero, 0) != 0 || len == 0)
            return [];

        len += 4096;
        var buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (Sysctl(mib, (uint)mib.Length, buf, ref len, IntPtr.Zero, 0) != 0 || len == 0)
                return [];
            var result = new byte[(int)len];
            Marshal.Copy(buf, result, 0, result.Length);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "sysctlbyname", SetLastError = true)]
    private static extern int SysctlByName(string name, IntPtr oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

    [DllImport("libSystem.B.dylib", EntryPoint = "sysctl", SetLastError = true)]
    private static extern int Sysctl(int[] name, uint namelen, IntPtr oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

    [DllImport("libproc.dylib", EntryPoint = "proc_listallpids", SetLastError = true)]
    private static extern int ProcListAllPids(IntPtr buffer, int buffersize);

    [DllImport("libproc.dylib", EntryPoint = "proc_listallpids", SetLastError = true)]
    private static extern int ProcListAllPids(int[] buffer, int buffersize);

    [DllImport("libproc.dylib", EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static extern int ProcPidInfo(int pid, int flavor, ulong arg, IntPtr buffer, int buffersize);

    [DllImport("libproc.dylib", EntryPoint = "proc_pidfdinfo", SetLastError = true)]
    private static extern int ProcPidFdInfo(int pid, int fd, int flavor, IntPtr buffer, int buffersize);
}
