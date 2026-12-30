using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15ConnectionsAndStatsTests
{
    private static void VerifyOwnListeners(AddressFamily family)
    {
        var ip = family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        using var listener = new TcpListener(ip, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var rows = NetworkHelper.GetConnections(new NetworkConnectionQuery(TransportProtocol.Tcp, ListeningOnly: true)
        {
            Port = port
        });
        Assert.Contains(rows, r => r.LocalPort == port && r.ProcessId == Environment.ProcessId);
    }

    [WindowsFact]
    public void PR15_U28_Windows_IPv4_and_IPv6_listeners_have_test_PID()
    {
        VerifyOwnListeners(AddressFamily.InterNetwork);
        if (Socket.OSSupportsIPv6)
            VerifyOwnListeners(AddressFamily.InterNetworkV6);
    }

    [LinuxFact]
    public void PR15_U29_Linux_IPv4_and_IPv6_listeners_have_test_PID()
    {
        VerifyOwnListeners(AddressFamily.InterNetwork);
        if (Socket.OSSupportsIPv6)
            VerifyOwnListeners(AddressFamily.InterNetworkV6);
    }

    [MacOsFact]
    public void PR15_U30_MacOS_IPv4_and_IPv6_listeners_have_test_PID()
    {
        VerifyOwnListeners(AddressFamily.InterNetwork);
        if (Socket.OSSupportsIPv6)
            VerifyOwnListeners(AddressFamily.InterNetworkV6);
    }

    [Fact]
    public void PR15_U31_Connection_query_filters_by_Family_Port_ProcessId_ProcessName()
    {
        var rows = new List<NetworkConnection>
        {
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 8080, null, null, "Listen", 100, "alpha"),
            new(TransportProtocol.Tcp, AddressFamily.InterNetworkV6, "::1", 9090, "::1", 443, "Established", 200, "beta"),
            new(TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 53, null, null, "Listen", 300, "dnsd")
        };

        Assert.Single(NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery { Family = RouteFamily.Pv6 }));
        Assert.Single(NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery { Port = 443 }));
        Assert.Single(NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery { ProcessId = 100 }));
        Assert.Single(NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery { ProcessName = "dns" }));
    }

    [Fact]
    public void PR15_U32_Statistics_include_IP_and_ICMP_snapshots()
    {
        var stats = NetworkHelper.GetStatistics();
        Assert.NotNull(stats.IpIPv4);
        Assert.NotNull(stats.IcmpIPv4);

        // Also test Linux SNMP fixture parser on every platform.
        var (ip4, icmp4) = NetworkLinuxTables.ParseLinuxSnmp(
            "Ip: Forwarding DefaultTTL InReceives InHdrErrors InAddrErrors ForwDatagrams InUnknownProtos InDiscards InDelivers OutRequests OutDiscards\n" +
            "Ip: 2 64 100 1 2 3 4 5 90 80 6\n" +
            "Icmp: InMsgs InErrors InDestUnreachs InTimeExcds InEchos InEchoReps OutMsgs OutErrors OutDestUnreachs OutTimeExcds OutEchos OutEchoReps\n" +
            "Icmp: 50 1 2 3 10 11 40 2 1 0 11 10\n");
        Assert.NotNull(ip4);
        Assert.Equal(100, ip4!.PacketsReceived);
        Assert.Equal(80, ip4.PacketsSent);
        Assert.Equal(11, ip4.PacketsDiscarded);
        Assert.NotNull(icmp4);
        Assert.Equal(50, icmp4!.MessagesReceived);
        Assert.Equal(21, icmp4.EchoRequests);
    }
}
