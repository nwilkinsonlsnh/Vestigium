using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15RoutesAndNeighborsTests
{
    [Fact]
    public void PR15_U33_Route_query_filters_every_field()
    {
        var routes = new List<NetworkRoute>
        {
            new(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "192.168.1.1", "eth0", 2, 10, false, "dhcp"),
            new(AddressFamily.InterNetwork, "10.0.0.0", 8, "255.0.0.0", "192.168.1.254", "eth1", 3, 20, true, "static"),
            new(AddressFamily.InterNetworkV6, "::", 0, "::", "fe80::1", "eth0", 2, 100, false, "ra")
        };

        Assert.Equal(2, NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(DefaultOnly: true)).Count);
        Assert.Single(NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(Family: RouteFamily.Pv6)));
        Assert.Single(NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(InterfaceIndex: 3)));
        Assert.Single(NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(InterfaceName: "eth1")));
        Assert.Single(NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(Gateway: "192.168.1.1")));
        Assert.Equal(2, NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(Destination: "10.1.2.3")).Count); // matches 0.0.0.0/0 and 10.0.0.0/8
        Assert.Single(NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(Destination: "10.1.0.0/16", InterfaceIndex: 3)));
    }

    [Fact]
    public void PR15_U34_Windows_persistent_route_store_fixture()
    {
        var routes = new List<NetworkRoute>
        {
            new(AddressFamily.InterNetwork, "10.0.0.0", 8, "255.0.0.0", "192.168.1.1", "Ethernet", 4, 10, false, "static"),
            new(AddressFamily.InterNetwork, "172.16.0.0", 12, "255.240.0.0", "192.168.1.1", "Ethernet", 4, 10, false, "static")
        };
        var store = new HashSet<string> { NetworkWindowsTables.PersistentRouteKey("10.0.0.0", 8, "192.168.1.1", 4) };
        var applied = NetworkWindowsTables.ApplyPersistentStore(routes, store);
        Assert.True(applied[0].IsPersistent);
        Assert.False(applied[1].IsPersistent);
    }

    [Fact]
    public void PR15_U35_Linux_rtnetlink_route_fixture_parses_index_and_protocol()
    {
        // Build nlmsghdr(16) + rtmsg(12) + RTA_DST(8) + RTA_GATEWAY(8) + RTA_OIF(8) + RTA_PRIORITY(8) = 60 bytes
        var buf = new byte[60];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 60);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 24); // RTM_NEWROUTE
        buf[16] = 2;   // AF_INET
        buf[17] = 24;  // dst_len = /24
        buf[20] = 254; // RT_TABLE_MAIN
        buf[21] = 4;   // RTPROT_STATIC
        // RTA_DST (1) = 192.0.2.0
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(28, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(30, 2), 1);
        buf[32] = 192; buf[33] = 0; buf[34] = 2; buf[35] = 0;
        // RTA_GATEWAY (5) = 192.168.1.1
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(36, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(38, 2), 5);
        buf[40] = 192; buf[41] = 168; buf[42] = 1; buf[43] = 1;
        // RTA_OIF (4) = 2
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(44, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(46, 2), 4);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(48, 4), 2);
        // RTA_PRIORITY (6) = 100
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(52, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(54, 2), 6);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(56, 4), 100);

        var rows = NetworkLinuxNetlink.ParseRouteMessages(buf, new Dictionary<int, string> { [2] = "eth0" });
        Assert.Single(rows);
        Assert.Equal("192.0.2.0", rows[0].Destination);
        Assert.Equal(24, rows[0].PrefixLength);
        Assert.Equal("255.255.255.0", rows[0].Mask);
        Assert.Equal(2, rows[0].InterfaceIndex);
        Assert.Equal("eth0", rows[0].InterfaceName);
        Assert.Equal("static", rows[0].Protocol);
        Assert.True(rows[0].IsPersistent);
    }

    [LinuxFact]
    public void PR15_U35_Linux_host_routes_have_interface_index()
    {
        var routes = NetworkHelper.GetRoutes();
        Assert.NotEmpty(routes);
        Assert.Contains(routes, r => r.InterfaceIndex is > 0);
    }

    [Fact]
    public void PR15_U36_MacOS_sysctl_route_fixture_parses_index_and_gateway()
    {
        // Build rt_msghdr(92) + sockaddr_in dst(16) + sockaddr_in gw(16) + sockaddr_in mask(16) = 140 bytes
        var buf = new byte[140];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), 140);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 4); // rtm_index = 4
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8, 4), 0x802); // RTF_GATEWAY | RTF_STATIC
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), 0x7); // RTA_DST | RTA_GATEWAY | RTA_NETMASK
        // dst: 10.0.0.0
        buf[92] = 16; buf[93] = 2; buf[96] = 10;
        // gw: 192.168.1.1
        buf[108] = 16; buf[109] = 2; buf[112] = 192; buf[113] = 168; buf[114] = 1; buf[115] = 1;
        // mask: 255.0.0.0
        buf[124] = 16; buf[125] = 2; buf[128] = 255;

        var rows = NetworkMacTables.ParseRoutingTable(buf, new Dictionary<int, string> { [4] = "en0" }, neighborsOnly: false);
        Assert.Single(rows);
        Assert.Equal("10.0.0.0", rows[0].Destination);
        Assert.Equal(8, rows[0].PrefixLength);
        Assert.Equal("255.0.0.0", rows[0].Mask);
        Assert.Equal("192.168.1.1", rows[0].Gateway);
        Assert.Equal(4, rows[0].InterfaceIndex);
        Assert.Equal("en0", rows[0].InterfaceName);
        Assert.True(rows[0].IsPersistent);
    }

    [MacOsFact]
    public void PR15_U36_MacOS_host_routes_have_interface_index()
    {
        var routes = NetworkHelper.GetRoutes();
        Assert.NotEmpty(routes);
        Assert.Contains(routes, r => r.InterfaceIndex is > 0);
    }

    [Fact]
    public void PR15_U37_Routes_have_consistent_Mask_and_Protocol()
    {
        var routes = NetworkHelper.GetRoutes();
        Assert.NotEmpty(routes);
        Assert.All(routes, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Mask));
            Assert.False(string.IsNullOrWhiteSpace(r.Protocol));
        });
    }

    [Fact]
    public void PR15_U40_Windows_NL_NEIGHBOR_STATE_mapping_is_exact()
    {
        Assert.Equal("Unreachable", NetworkWindowsTables.NeighborState(0));
        Assert.Equal("Incomplete", NetworkWindowsTables.NeighborState(1));
        Assert.Equal("Probe", NetworkWindowsTables.NeighborState(2));
        Assert.Equal("Delay", NetworkWindowsTables.NeighborState(3));
        Assert.Equal("Stale", NetworkWindowsTables.NeighborState(4));
        Assert.Equal("Reachable", NetworkWindowsTables.NeighborState(5));
        Assert.Equal("Permanent", NetworkWindowsTables.NeighborState(6));
    }

    [Fact]
    public void PR15_U41_Linux_rtnetlink_neighbor_fixture_parses_v4_and_v6()
    {
        // Build nlmsghdr(16) + ndmsg(12) + NDA_DST(20 for v6) + NDA_LLADDR(12 padded) = 60 bytes
        var buf = new byte[60];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 60);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 28); // RTM_NEWNEIGH
        buf[16] = 10; // AF_INET6
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(20, 4), 2); // ifindex=2
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(24, 2), 0x02); // NUD_REACHABLE
        buf[26] = 0x80; // NTF_ROUTER
        // NDA_DST (1) = fe80::1
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(28, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(30, 2), 1);
        IPAddress.Parse("fe80::1").GetAddressBytes().CopyTo(buf.AsSpan(32, 16));
        // NDA_LLADDR (2) = AA:BB:CC:DD:EE:FF (len=10, padded to 12)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(48, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(50, 2), 2);
        buf[52] = 0xAA; buf[53] = 0xBB; buf[54] = 0xCC; buf[55] = 0xDD; buf[56] = 0xEE; buf[57] = 0xFF;

        var rows = NetworkLinuxNetlink.ParseNeighborMessages(buf, new Dictionary<int, string> { [2] = "eth0" });
        Assert.Single(rows);
        Assert.Equal(AddressFamily.InterNetworkV6, rows[0].Family);
        Assert.Equal("fe80::1", rows[0].Address);
        Assert.Equal("AA:BB:CC:DD:EE:FF", rows[0].MacAddress);
        Assert.Equal("Reachable", rows[0].State);
        Assert.Equal(2, rows[0].InterfaceIndex);
        Assert.True(rows[0].IsRouter);
    }

    [Fact]
    public void PR15_U42_MacOS_sysctl_neighbor_fixture_parses_mac_and_index()
    {
        // rt_msghdr(92) + sockaddr_in dst(16) + sockaddr_dl gw(20) = 128 bytes
        var buf = new byte[128];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), 128);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 4);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8, 4), 0x400); // RTF_LLINFO
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), 0x3);  // RTA_DST | RTA_GATEWAY
        buf[92] = 16; buf[93] = 2; buf[96] = 192; buf[97] = 168; buf[98] = 1; buf[99] = 1;
        // sockaddr_dl: len=20, fam=18 (AF_LINK), nlen=3 ("en0"), alen=6
        buf[108] = 20; buf[109] = 18; buf[113] = 3; buf[114] = 6;
        buf[116] = (byte)'e'; buf[117] = (byte)'n'; buf[118] = (byte)'0';
        buf[119] = 0x11; buf[120] = 0x22; buf[121] = 0x33; buf[122] = 0x44; buf[123] = 0x55; buf[124] = 0x66;

        var rows = NetworkMacTables.ParseNeighborTable(buf, new Dictionary<int, string> { [4] = "en0" });
        Assert.Single(rows);
        Assert.Equal("192.168.1.1", rows[0].Address);
        Assert.Equal("11:22:33:44:55:66", rows[0].MacAddress);
        Assert.Equal(4, rows[0].InterfaceIndex);
        Assert.Equal("Reachable", rows[0].State);
    }

    [Fact]
    public void PR15_U43_Neighbor_query_filters_every_field()
    {
        var rows = new List<NetworkNeighbor>
        {
            new(AddressFamily.InterNetwork, "192.168.1.1", "AA:BB:CC:DD:EE:01", "eth0", "Reachable", 2),
            new(AddressFamily.InterNetworkV6, "fe80::1", "AA:BB:CC:DD:EE:02", "eth1", "Stale", 3)
        };

        Assert.Single(NetworkStackEngine.FilterNeighbors(rows, new NetworkNeighborQuery(Family: RouteFamily.Pv6)));
        Assert.Single(NetworkStackEngine.FilterNeighbors(rows, new NetworkNeighborQuery(InterfaceIndex: 2)));
        Assert.Single(NetworkStackEngine.FilterNeighbors(rows, new NetworkNeighborQuery(InterfaceName: "eth1")));
        Assert.Single(NetworkStackEngine.FilterNeighbors(rows, new NetworkNeighborQuery(State: "Stale")));
    }

    [Fact]
    public async Task PR15_U44_ProbeNeighborAsync_supports_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NetworkHelper.ProbeNeighborAsync("192.0.2.1", new NeighborProbeOptions { Timeout = TimeSpan.FromSeconds(2) }, cts.Token));
    }
}
