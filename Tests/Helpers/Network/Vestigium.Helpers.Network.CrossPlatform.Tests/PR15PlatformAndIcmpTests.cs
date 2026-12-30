using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15PlatformAndIcmpTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Vestigium.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    [Fact]
    public void PR15_U01_Platform_dispatch_and_no_process_start()
    {
        Assert.Equal("win", NetworkPlatform.Dispatch(NetworkPlatformKind.Windows, () => "win", () => "lin", () => "mac", () => "unk"));
        Assert.Equal("lin", NetworkPlatform.Dispatch(NetworkPlatformKind.Linux, () => "win", () => "lin", () => "mac", () => "unk"));
        Assert.Equal("mac", NetworkPlatform.Dispatch(NetworkPlatformKind.MacOS, () => "win", () => "lin", () => "mac", () => "unk"));
        Assert.Equal("unk", NetworkPlatform.Dispatch(NetworkPlatformKind.Unknown, () => "win", () => "lin", () => "mac", () => "unk"));

        var srcRoot = Path.Combine(FindRepoRoot(), "Helpers", "Network", "Vestigium.Helpers.Network");
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("Process.Start", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PR15_U02_EgressBind_pins_loopback_v4_and_v6()
    {
        var loopback = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Loopback);
        Assert.NotNull(loopback);
        Assert.True(EgressBind.TryGetInterfaceIndex(loopback!, out var idx) && idx > 0);

        using var v4 = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        EgressBind.Apply(v4, idx, "127.0.0.1");
        Assert.True(BoundIcmpEcho.PinHolds(v4, idx, "127.0.0.1"));

        if (Socket.OSSupportsIPv6 && EgressBind.AddressLivesOn(loopback!, IPAddress.IPv6Loopback))
        {
            using var v6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
            EgressBind.Apply(v6, idx, "::1");
            Assert.True(BoundIcmpEcho.PinHolds(v6, idx, "::1"));
        }
    }

    [WindowsFact]
    public async Task PR15_U03_Windows_bound_and_unbound_echo_succeeds_without_elevation()
    {
        var r4 = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1, Timeout = TimeSpan.FromSeconds(2) }).RunAsync();
        Assert.Equal(IcmpEchoStatus.Success, r4.Replies[0].Status);

        var r4Bound = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1, SourceAddress = "127.0.0.1", Timeout = TimeSpan.FromSeconds(2) }).RunAsync();
        Assert.Equal(IcmpEchoStatus.Success, r4Bound.Replies[0].Status);

        if (Socket.OSSupportsIPv6)
        {
            var r6 = await NetworkHelper.IcmpEcho("::1", new IcmpEchoOptions { Count = 1, Timeout = TimeSpan.FromSeconds(2) }).RunAsync();
            Assert.Equal(IcmpEchoStatus.Success, r6.Replies[0].Status);
        }
    }

    [Fact]
    public void PR15_U04_Linux_error_queue_fixture_parses_time_exceeded()
    {
        // Build a synthetic cmsg control buffer with SOL_IP (0), IP_RECVERR (11), SO_EE_ORIGIN_ICMP (2), type 11 (TimeExceeded), offender 10.0.0.1.
        var align = IntPtr.Size;
        var hdr = align + 8;
        var dataLen = 32; // 16 bytes sock_extended_err + 16 bytes sockaddr_in
        var cmsgLen = hdr + dataLen;
        var buf = new byte[cmsgLen];
        if (align == 8)
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(0, 8), (ulong)cmsgLen);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)cmsgLen);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(align, 4), 0);   // SOL_IP
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(align + 4, 4), 11); // IP_RECVERR

        var data = buf.AsSpan(hdr);
        data[4] = 2;  // SO_EE_ORIGIN_ICMP
        data[5] = 11; // Time Exceeded
        data[6] = 0;
        // sockaddr_in at offset 16: family(2), port(2), addr(4) at offset 20
        data[16] = 2;
        data[20] = 10; data[21] = 0; data[22] = 0; data[23] = 1;

        var reply = LinuxIcmpTransport.ParseLinuxErrorQueue(buf, AddressFamily.InterNetwork, TimeSpan.FromMilliseconds(12));
        Assert.NotNull(reply);
        Assert.Equal(IcmpEchoStatus.TtlExpired, reply!.Status);
        Assert.Equal("10.0.0.1", reply.Address);
    }

    [LinuxFact]
    public async Task PR15_U04_Linux_loopback_echo()
    {
        var r = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1, Timeout = TimeSpan.FromSeconds(2) }).RunAsync();
        Assert.Single(r.Replies);
        // Succeeds when ping_group_range allows it, or reports ProtocolForbidden with NeedsElevation when refused.
        Assert.True(r.Replies[0].Status == IcmpEchoStatus.Success || (r.Replies[0].Status == IcmpEchoStatus.ProtocolForbidden && r.NeedsElevation));
    }

    [Fact]
    public void PR15_U05_MacOS_time_exceeded_fixture_parses_hop()
    {
        // Build IPv4 header (20 bytes) + ICMP Time Exceeded (8 bytes) + embedded IPv4 (20) + embedded ICMP Echo (8)
        var raw = new byte[56];
        raw[0] = 0x45; // IPv4, IHL=5
        raw[8] = 64;   // TTL
        raw[20] = 11;  // Time Exceeded
        raw[21] = 0;
        raw[28] = 0x45; // Inner IPv4
        raw[48] = 8;    // Inner Echo Request
        BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(52, 2), 0x1234);
        BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(54, 2), 7);

        var reply = MacIcmpTransport.ParseMacReply(raw, AddressFamily.InterNetwork, 0x1234, 7, TimeSpan.FromMilliseconds(5), IPAddress.Parse("192.0.2.1"));
        Assert.NotNull(reply);
        Assert.Equal(IcmpEchoStatus.TtlExpired, reply!.Status);
        Assert.Equal("192.0.2.1", reply.Address);
    }

    [MacOsFact]
    public async Task PR15_U05_MacOS_loopback_echo()
    {
        var r = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1, Timeout = TimeSpan.FromSeconds(2) }).RunAsync();
        Assert.Equal(IcmpEchoStatus.Success, r.Replies[0].Status);
    }

    [Fact]
    public async Task PR15_U06_Forbidden_transport_reports_ProtocolForbidden_with_detail()
    {
        var fake = new FakeIcmpTransport(_ => new IcmpProbeReply(
            IcmpEchoStatus.ProtocolForbidden, "127.0.0.1", 0, 0, 0, false, false, true,
            "ICMP socket refused. Enable net.ipv4.ping_group_range or grant CAP_NET_RAW."));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var res = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1 }).RunAsync();
        Assert.Equal(IcmpEchoStatus.ProtocolForbidden, res.Replies[0].Status);
        Assert.True(res.NeedsElevation);
        Assert.Contains("CAP_NET_RAW", res.Replies[0].Detail);
    }

    [Fact]
    public async Task PR15_U07_Echo_Family_selects_v4_or_v6_on_localhost()
    {
        var fake = new FakeIcmpTransport(req => new IcmpProbeReply(
            IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var r4 = await NetworkHelper.IcmpEcho("localhost", new IcmpEchoOptions { Count = 1, Family = RouteFamily.Pv4 }).RunAsync();
        Assert.Equal("127.0.0.1", r4.ResolvedAddress);

        if (Socket.OSSupportsIPv6)
        {
            var r6 = await NetworkHelper.IcmpEcho("localhost", new IcmpEchoOptions { Count = 1, Family = RouteFamily.Pv6 }).RunAsync();
            if (r6.ResolvedAddress is not null)
                Assert.Equal(AddressFamily.InterNetworkV6, IPAddress.Parse(r6.ResolvedAddress).AddressFamily);
        }
    }

    internal sealed class FakeIcmpTransport(Func<IcmpProbeRequest, IcmpProbeReply> handler) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }
}
