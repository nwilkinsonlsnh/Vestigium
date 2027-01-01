using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network;

/// <summary>
/// Reads Linux routing and neighbor tables through raw rtnetlink (AF_NETLINK / NETLINK_ROUTE)
/// without starting any process (R-02, R-44, R-55).
/// </summary>
internal static class NetworkLinuxNetlink
{
    private const int AfNetlink = 16;
    private const int SockRaw = 3;
    private const int NetlinkRoute = 0;

    private const ushort NlMsgNoop = 1;
    private const ushort NlMsgError = 2;
    private const ushort NlMsgDone = 3;
    private const ushort RtmNewRoute = 24;
    private const ushort RtmGetRoute = 26;
    private const ushort RtmNewNeigh = 28;
    private const ushort RtmGetNeigh = 30;

    private const ushort NlmFRequest = 0x01;
    private const ushort NlmFDump = 0x300; // NLM_F_ROOT | NLM_F_MATCH

    private const byte AfInet = 2;
    private const byte AfInet6 = 10;

    // rt_table
    private const byte RtTableMain = 254;

    // rta types for routes
    private const ushort RtaDst = 1;
    private const ushort RtaOif = 4;
    private const ushort RtaGateway = 5;
    private const ushort RtaPriority = 6;
    private const ushort RtaPrefSrc = 7;
    private const ushort RtaTable = 15;
    private const uint RtnhFLinkDown = 0x10;

    // nda types for neighbors
    private const ushort NdaDst = 1;
    private const ushort NdaLladdr = 2;
    private const ushort NdaCacheInfo = 3;

    // nud states
    private const ushort NudIncomplete = 0x01;
    private const ushort NudReachable = 0x02;
    private const ushort NudStale = 0x04;
    private const ushort NudDelay = 0x08;
    private const ushort NudProbe = 0x10;
    private const ushort NudFailed = 0x20;
    private const ushort NudNoarp = 0x40;
    private const ushort NudPermanent = 0x80;

    // ndm flags
    private const byte NtfRouter = 0x80;

    public static IReadOnlyList<NetworkRoute>? TryGetRoutes(RouteFamily family, RouteInterfaceCatalog? catalog = null)
    {
        if (!OperatingSystem.IsLinux())
            return null;

        try
        {
            catalog ??= RouteInterfaceCatalog.CollectFromSystem(RouteInterfaceCatalog.ReadUnixInterfaceFlags());
            var rows = new List<NetworkRoute>();
            if (family is RouteFamily.All or RouteFamily.Pv4)
            {
                var dump = SendDump(RtmGetRoute, AfInet);
                if (dump is null)
                    return null;
                rows.AddRange(ParseRouteMessages(dump, catalog));
            }
            if (family is RouteFamily.All or RouteFamily.Pv6)
            {
                var dump = SendDump(RtmGetRoute, AfInet6);
                if (dump is null)
                    return null;
                rows.AddRange(ParseRouteMessages(dump, catalog));
            }
            return rows;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static IReadOnlyList<NetworkNeighbor>? TryGetNeighbors(RouteFamily family)
    {
        if (!OperatingSystem.IsLinux())
            return null;

        try
        {
            var names = BuildInterfaceNames();
            var rows = new List<NetworkNeighbor>();
            if (family is RouteFamily.All or RouteFamily.Pv4)
            {
                var dump = SendDump(RtmGetNeigh, AfInet);
                if (dump is null)
                    return null;
                rows.AddRange(ParseNeighborMessages(dump, names));
            }
            if (family is RouteFamily.All or RouteFamily.Pv6)
            {
                var dump = SendDump(RtmGetNeigh, AfInet6);
                if (dump is null)
                    return null;
                rows.AddRange(ParseNeighborMessages(dump, names));
            }
            return rows;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses a sequence of nlmsghdr + rtmsg messages from an RTM_GETROUTE dump (R-44).
    /// Testable with recorded fixtures on every platform (U-35).
    /// </summary>
    internal static IReadOnlyList<NetworkRoute> ParseRouteMessages(
        ReadOnlySpan<byte> buffer,
        IReadOnlyDictionary<int, string> names)
    {
        var infos = names.Select(kv => new RouteInterfaceInfo(kv.Key, kv.Value, RouteInterfaceStatus.Unknown, [], []));
        return ParseRouteMessages(buffer, new RouteInterfaceCatalog(infos));
    }

    internal static IReadOnlyList<NetworkRoute> ParseRouteMessages(
        ReadOnlySpan<byte> buffer,
        RouteInterfaceCatalog catalog)
    {
        var routes = new List<NetworkRoute>();
        var offset = 0;

        while (offset + 16 <= buffer.Length)
        {
            var nlLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));
            var nlType = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(offset + 4, 2));
            if (nlLen < 16 || offset + nlLen > buffer.Length)
                break;

            if (nlType == NlMsgDone)
                break;

            if (nlType == RtmNewRoute && nlLen >= 28)
            {
                // struct rtmsg (12 bytes starting at offset + 16):
                // 0: rtm_family, 1: rtm_dst_len, 2: rtm_src_len, 3: rtm_tos,
                // 4: rtm_table, 5: rtm_protocol, 6: rtm_scope, 7: rtm_type, 8..11: rtm_flags
                var rt = buffer.Slice(offset + 16, nlLen - 16);
                var rtmFamily = rt[0];
                var dstLen = rt[1];
                uint table = rt[4];
                var rtmProtocol = rt[5];
                var rtmFlags = BinaryPrimitives.ReadUInt32LittleEndian(rt.Slice(8, 4));

                if (rtmFamily is AfInet or AfInet6)
                {
                    var fam = rtmFamily == AfInet6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
                    string? dst = null;
                    string? gw = null;
                    string? prefSrc = null;
                    int? oif = null;
                    int metric = 0;

                    var attrOff = 12;
                    while (attrOff + 4 <= rt.Length)
                    {
                        var rtaLen = BinaryPrimitives.ReadUInt16LittleEndian(rt.Slice(attrOff, 2));
                        var rtaType = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(rt.Slice(attrOff + 2, 2)) & 0x3FFF);
                        if (rtaLen < 4 || attrOff + rtaLen > rt.Length)
                            break;

                        var val = rt.Slice(attrOff + 4, rtaLen - 4);
                        switch (rtaType)
                        {
                            case RtaDst when (fam == AddressFamily.InterNetwork && val.Length == 4) || (fam == AddressFamily.InterNetworkV6 && val.Length == 16):
                                dst = new IPAddress(val).ToString();
                                break;
                            case RtaGateway when (fam == AddressFamily.InterNetwork && val.Length == 4) || (fam == AddressFamily.InterNetworkV6 && val.Length == 16):
                                gw = new IPAddress(val).ToString();
                                break;
                            case RtaPrefSrc when (fam == AddressFamily.InterNetwork && val.Length == 4) || (fam == AddressFamily.InterNetworkV6 && val.Length == 16):
                                prefSrc = new IPAddress(val).ToString();
                                break;
                            case RtaOif when val.Length >= 4:
                                oif = BinaryPrimitives.ReadInt32LittleEndian(val);
                                break;
                            case RtaPriority when val.Length >= 4:
                                metric = BinaryPrimitives.ReadInt32LittleEndian(val);
                                break;
                            case RtaTable when val.Length >= 4:
                                table = BinaryPrimitives.ReadUInt32LittleEndian(val);
                                break;
                        }

                        attrOff += (rtaLen + 3) & ~3;
                    }

                    if (table == RtTableMain)
                    {
                        dst ??= fam == AddressFamily.InterNetworkV6 ? "::" : "0.0.0.0";
                        gw ??= fam == AddressFamily.InterNetworkV6 ? "::" : "0.0.0.0";
                        var mask = fam == AddressFamily.InterNetwork
                            ? Ipv4Prefix.MaskFromPrefix(dstLen)
                            : Ipv4Prefix.MaskFromPrefixV6(dstLen);
                        var proto = MapLinuxRouteProtocol(rtmProtocol);
                        var isPersistent = string.Equals(proto, "static", StringComparison.Ordinal);
                        var oifVal = oif is > 0 ? oif : null;
                        var ifName = catalog.FindName(oifVal);
                        RouteInterfaceStatus? statusOverride = (rtmFlags & RtnhFLinkDown) != 0
                            ? RouteInterfaceStatus.Down
                            : null;

                        var raw = new NetworkRoute(
                            fam,
                            dst,
                            dstLen,
                            mask,
                            gw,
                            ifName,
                            oifVal,
                            metric,
                            isPersistent,
                            proto);
                        routes.Add(RouteInterfaceCatalog.Enrich(
                            raw,
                            catalog,
                            interfaceMetric: null,
                            effectiveMetric: metric,
                            preferredSource: prefSrc,
                            statusOverride: statusOverride));
                    }
                }
            }

            offset += (nlLen + 3) & ~3;
        }

        return routes;
    }

    /// <summary>
    /// Parses a sequence of nlmsghdr + ndmsg messages from an RTM_GETNEIGH dump (R-55).
    /// Testable with recorded fixtures on every platform (U-41).
    /// </summary>
    internal static IReadOnlyList<NetworkNeighbor> ParseNeighborMessages(
        ReadOnlySpan<byte> buffer,
        IReadOnlyDictionary<int, string> names)
    {
        var neighbors = new List<NetworkNeighbor>();
        var offset = 0;

        while (offset + 16 <= buffer.Length)
        {
            var nlLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));
            var nlType = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(offset + 4, 2));
            if (nlLen < 16 || offset + nlLen > buffer.Length)
                break;

            if (nlType == NlMsgDone)
                break;

            if (nlType == RtmNewNeigh && nlLen >= 28)
            {
                // struct ndmsg (12 bytes starting at offset + 16):
                // 0: ndm_family, 1..3: pad, 4..7: ndm_ifindex, 8..9: ndm_state (ushort), 10: ndm_flags, 11: ndm_type
                var nd = buffer.Slice(offset + 16, nlLen - 16);
                var ndmFamily = nd[0];
                var ifIndex = BinaryPrimitives.ReadInt32LittleEndian(nd.Slice(4, 4));
                var ndmState = BinaryPrimitives.ReadUInt16LittleEndian(nd.Slice(8, 2));
                var ndmFlags = nd[10];

                if (ndmFamily is AfInet or AfInet6)
                {
                    var fam = ndmFamily == AfInet6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
                    string? dst = null;
                    string? mac = null;
                    long? lastReachable = null;

                    var attrOff = 12;
                    while (attrOff + 4 <= nd.Length)
                    {
                        var rtaLen = BinaryPrimitives.ReadUInt16LittleEndian(nd.Slice(attrOff, 2));
                        var rtaType = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(nd.Slice(attrOff + 2, 2)) & 0x3FFF);
                        if (rtaLen < 4 || attrOff + rtaLen > nd.Length)
                            break;

                        var val = nd.Slice(attrOff + 4, rtaLen - 4);
                        switch (rtaType)
                        {
                            case NdaDst when (fam == AddressFamily.InterNetwork && val.Length == 4) || (fam == AddressFamily.InterNetworkV6 && val.Length == 16):
                                dst = new IPAddress(val).ToString();
                                break;
                            case NdaLladdr when val.Length == 6:
                                var allZero = true;
                                foreach (var b in val)
                                    if (b != 0) { allZero = false; break; }
                                if (!allZero)
                                    mac = $"{val[0]:X2}:{val[1]:X2}:{val[2]:X2}:{val[3]:X2}:{val[4]:X2}:{val[5]:X2}";
                                break;
                            case NdaCacheInfo when val.Length >= 8:
                                // nda_cacheinfo: ndm_confirmed(4), ndm_used(4), ndm_updated(4), ndm_refcnt(4)
                                lastReachable = BinaryPrimitives.ReadUInt32LittleEndian(val.Slice(0, 4));
                                break;
                        }

                        attrOff += (rtaLen + 3) & ~3;
                    }

                    if (dst is not null)
                    {
                        names.TryGetValue(ifIndex, out var ifName);
                        var isRouter = (ndmFlags & NtfRouter) != 0;
                        var isUnreachable = (ndmState & NudFailed) != 0;
                        neighbors.Add(new NetworkNeighbor(
                            fam,
                            dst,
                            mac,
                            ifName,
                            MapNudState(ndmState),
                            ifIndex > 0 ? ifIndex : null,
                            null,
                            isRouter,
                            isUnreachable,
                            lastReachable));
                    }
                }
            }

            offset += (nlLen + 3) & ~3;
        }

        return neighbors;
    }

    internal static string MapLinuxRouteProtocol(byte proto) => proto switch
    {
        1 => "icmp",      // RTPROT_REDIRECT
        2 => "kernel",    // RTPROT_KERNEL
        3 => "kernel",    // RTPROT_BOOT
        4 => "static",    // RTPROT_STATIC
        16 => "dhcp",     // RTPROT_DHCP
        186 => "bgp",     // RTPROT_BGP
        188 => "ospf",    // RTPROT_OSPF
        189 => "rip",     // RTPROT_RIP
        9 => "ra",        // RTPROT_RA
        _ => proto.ToString()
    };

    internal static string MapNudState(ushort state)
    {
        if ((state & NudPermanent) != 0) return "Permanent";
        if ((state & NudReachable) != 0) return "Reachable";
        if ((state & NudStale) != 0) return "Stale";
        if ((state & NudDelay) != 0) return "Delay";
        if ((state & NudProbe) != 0) return "Probe";
        if ((state & NudFailed) != 0) return "Unreachable";
        if ((state & NudIncomplete) != 0) return "Incomplete";
        if ((state & NudNoarp) != 0) return "Permanent";
        return "Incomplete";
    }

    private static byte[]? SendDump(ushort rtmType, byte family)
    {
        var fd = LinuxSocket(AfNetlink, SockRaw, NetlinkRoute);
        if (fd < 0)
            return null;

        try
        {
            var sa = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(sa.AsSpan(0, 2), AfNetlink);
            if (LinuxBind(fd, sa, sa.Length) < 0)
                return null;

            // 16-byte nlmsghdr + 12-byte rtmsg/ndmsg = 28 bytes
            var req = new byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(0, 4), 28);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(4, 2), rtmType);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(6, 2), (ushort)(NlmFRequest | NlmFDump));
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(8, 4), 1);
            req[16] = family;

            if (LinuxSend(fd, req, (nuint)req.Length, 0) < 0)
                return null;

            using var ms = new MemoryStream();
            var chunk = new byte[16384];
            while (true)
            {
                var n = (int)LinuxRecv(fd, chunk, (nuint)chunk.Length, 0);
                if (n <= 0)
                    break;
                ms.Write(chunk, 0, n);

                // Check if this chunk contains NLMSG_DONE or NLMSG_ERROR
                var off = 0;
                var done = false;
                while (off + 16 <= n)
                {
                    var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(off, 4));
                    var type = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(off + 4, 2));
                    if (len < 16 || off + len > n)
                        break;
                    if (type is NlMsgDone or NlMsgError)
                    {
                        done = true;
                        break;
                    }
                    off += (len + 3) & ~3;
                }
                if (done)
                    break;
            }

            return ms.ToArray();
        }
        finally
        {
            LinuxClose(fd);
        }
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

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static extern int LinuxSocket(int domain, int type, int protocol);

    [DllImport("libc", EntryPoint = "bind", SetLastError = true)]
    private static extern int LinuxBind(int sockfd, byte[] addr, int addrlen);

    [DllImport("libc", EntryPoint = "send", SetLastError = true)]
    private static extern nint LinuxSend(int sockfd, byte[] buf, nuint len, int flags);

    [DllImport("libc", EntryPoint = "recv", SetLastError = true)]
    private static extern nint LinuxRecv(int sockfd, byte[] buf, nuint len, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int LinuxClose(int fd);
}
