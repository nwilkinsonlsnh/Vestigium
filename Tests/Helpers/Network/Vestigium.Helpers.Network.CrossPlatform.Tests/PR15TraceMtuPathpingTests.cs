using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Xunit;
using static Vestigium.Helpers.Network.CrossPlatform.Tests.PR15PlatformAndIcmpTests;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15TraceMtuPathpingTests
{
    [Fact]
    public async Task PR15_U19_Trace_OnHop_and_TraceStream_deliver_hops_in_order()
    {
        var fake = new FakeIcmpTransport(req => req.Ttl switch
        {
            1 => new IcmpProbeReply(IcmpEchoStatus.TtlExpired, "10.0.0.1", 2, 2.0, 64, false, false, false, "TtlExpired"),
            _ => new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 3, 3.0, 64, false, false, false, null)
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var seen = new List<int>();
        var job = NetworkHelper.IcmpTrace("127.0.0.1", new IcmpTraceOptions
        {
            MaxHops = 3,
            ProbesPerHop = 1,
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false,
            OnHop = h => seen.Add(h.Ttl)
        });
        var res = await job.RunAsync();
        Assert.True(res.Reached);
        Assert.Equal([1, 2], seen);

        var streamed = new List<int>();
        await foreach (var hop in NetworkHelper.TraceStream("127.0.0.1", new IcmpTraceOptions
        {
            MaxHops = 3,
            ProbesPerHop = 1,
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false
        }))
        {
            streamed.Add(hop.Ttl);
        }
        Assert.Equal([1, 2], streamed);
    }

    [Fact]
    public async Task PR15_U20_Trace_ResolveNames_false_skips_name_lookup()
    {
        var fake = new FakeIcmpTransport(req => new IcmpProbeReply(
            IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var res = await NetworkHelper.IcmpTrace("127.0.0.1", new IcmpTraceOptions
        {
            MaxHops = 2,
            ProbesPerHop = 1,
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false
        }).RunAsync();
        Assert.Single(res.Hops);
        Assert.Null(res.Hops[0].Name);
    }

    [Fact]
    public async Task PR15_U21_Trace_preserves_caller_options_sets_ResolvedAddress_and_passes_pin()
    {
        string? seenSource = null;
        var fake = new FakeIcmpTransport(req =>
        {
            seenSource = req.SourceAddress;
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var opts = new IcmpTraceOptions
        {
            MaxHops = 2,
            ProbesPerHop = 1,
            SourceAddress = "127.0.0.1",
            Family = RouteFamily.Pv4,
            ResolveNames = false
        };
        var res = await NetworkHelper.IcmpTrace("localhost", opts).RunAsync();
        Assert.Equal("127.0.0.1", res.ResolvedAddress);
        Assert.Equal("127.0.0.1", seenSource);
        Assert.Null(opts.Protocol); // Caller's Protocol must not be overwritten (R-25)
    }

    [Fact]
    public void PR15_U22_Udp_and_Tcp_error_fixtures_parse_hop_address()
    {
        // Linux ICMPv6 Time Exceeded from 2001:db8::1 via error queue
        var align = IntPtr.Size;
        var hdr = align + 8;
        var dataLen = 40; // 16 sock_extended_err + 24 sockaddr_in6
        var buf = new byte[hdr + dataLen];
        if (align == 8) BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(0, 8), (ulong)buf.Length);
        else BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)buf.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(align, 4), 41); // SOL_IPV6
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(align + 4, 4), 25); // IPV6_RECVERR
        var data = buf.AsSpan(hdr);
        data[4] = 3; // SO_EE_ORIGIN_ICMP6
        data[5] = 3; // Time Exceeded
        IPAddress.Parse("2001:db8::1").GetAddressBytes().CopyTo(data.Slice(24, 16));

        var lin = LinuxIcmpTransport.ParseLinuxErrorQueue(buf, AddressFamily.InterNetworkV6, TimeSpan.FromMilliseconds(8));
        Assert.NotNull(lin);
        Assert.Equal(IcmpEchoStatus.TtlExpired, lin!.Status);
        Assert.Equal("2001:db8::1", lin.Address);

        // macOS UDP ICMP Time Exceeded fixture
        var macPkt = new byte[28];
        macPkt[0] = 0x45;
        macPkt[20] = 11;
        var mac = IcmpTraceEngine.ParseUdpIcmpError(macPkt, AddressFamily.InterNetwork, TimeSpan.FromMilliseconds(4), IPAddress.Parse("192.0.2.5"), IPAddress.Parse("192.0.2.99"));
        Assert.NotNull(mac);
        Assert.Equal(IcmpEchoStatus.TtlExpired, mac!.Status);
        Assert.Equal("192.0.2.5", mac.Address);
    }

    [WindowsFact]
    public async Task PR15_U23_Windows_UDP_trace_without_elevation_reports_ProtocolForbidden()
    {
        if (NetworkHelper.IsElevated)
            return;

        var probe = await IcmpTraceEngine.UdpProbeCoreAsync(IPAddress.Parse("192.0.2.1"), 200, ttl: 1, probe: 1, 0, null, CancellationToken.None);
        Assert.Equal(IcmpEchoStatus.ProtocolForbidden, probe.Status);
    }

    [Fact]
    public async Task PR15_U24_PathMtu_computes_Mtu_as_payload_plus_28_or_48()
    {
        var fake = new FakeIcmpTransport(req => new IcmpProbeReply(
            req.Payload.Length <= 1400 ? IcmpEchoStatus.Success : IcmpEchoStatus.DestinationUnreachable,
            req.Destination.ToString(), 1, 1.0, 64, false, req.Payload.Length > 1400, false,
            req.Payload.Length > 1400 ? "PacketTooBig" : null));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var r4 = await NetworkHelper.PathMtu("127.0.0.1", new PathMtuOptions { MinPayload = 1380, MaxPayload = 1420 }).RunAsync();
        Assert.Equal(1400, r4.LargestPayload);
        Assert.Equal(1428, r4.Mtu);
        Assert.All(r4.Tries, t => Assert.Equal(t.Payload + 28, t.Size));

        var r6 = await NetworkHelper.PathMtu("::1", new PathMtuOptions { MinPayload = 1380, MaxPayload = 1420 }).RunAsync();
        Assert.Equal(1400, r6.LargestPayload);
        Assert.Equal(1448, r6.Mtu);
        Assert.All(r6.Tries, t => Assert.Equal(t.Payload + 48, t.Size));
    }

    [Fact]
    public async Task PR15_U25_PathMtu_honors_MaxProbes_and_cancellation()
    {
        var silent = new FakeIcmpTransport(req => new IcmpProbeReply(
            IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using (IcmpTransportFactory.UseForTests(silent))
        {
            var limited = await NetworkHelper.PathMtu("127.0.0.1", new PathMtuOptions
            {
                MinPayload = 64,
                MaxPayload = 1472,
                MaxProbes = 2
            }).RunAsync();
            Assert.Equal("MaxProbes", limited.LimitReached);
            Assert.Equal(2, limited.Tries.Count);
        }

        using var cts = new CancellationTokenSource();
        var calls = 0;
        var cancelTransport = new FakeIcmpTransport(req =>
        {
            if (++calls >= 2)
                cts.Cancel();
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        });
        using (IcmpTransportFactory.UseForTests(cancelTransport))
        {
            var cancelled = await NetworkHelper.PathMtu("127.0.0.1", new PathMtuOptions
            {
                MinPayload = 64,
                MaxPayload = 1472
            }).RunAsync(cts.Token);
            Assert.Equal(NetworkJobStatus.Cancelled, cancelled.Status);
            Assert.NotEmpty(cancelled.Tries);
        }
    }

    [Fact]
    public void PR15_U26_PathMtu_Classify_and_IPv6_DontFragment_option()
    {
        Assert.Equal(PathMtuOutcome.Unknown, PathMtuEngine.Classify(IcmpEchoStatus.DestinationUnreachable, "HostUnreachable", isTooBig: false, payloadRestricted: false));
        Assert.Equal(PathMtuOutcome.TooBig, PathMtuEngine.Classify(IcmpEchoStatus.DestinationUnreachable, "PacketTooBig", isTooBig: true, payloadRestricted: false));
        Assert.Equal(PathMtuOutcome.Unknown, PathMtuEngine.Classify(IcmpEchoStatus.Success, null, isTooBig: false, payloadRestricted: true));

        if (Socket.OSSupportsIPv6)
        {
            using var s6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
            EgressBind.ApplyDontFragment(s6, AddressFamily.InterNetworkV6, true);
        }
    }

    [Fact]
    public async Task PR15_U27_Pathping_callbacks_options_30_probes_and_MaxDuration()
    {
        var fake = new FakeIcmpTransport(req => new IcmpProbeReply(
            IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var walkHops = new List<int>();
        var sampledHops = new List<int>();
        var res = await NetworkHelper.Pathping("127.0.0.1", new PathpingOptions
        {
            MaxHops = 2,
            ProbesPerHop = 30,
            SamplesPerHop = 3,
            SampleInterval = TimeSpan.FromMilliseconds(1),
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false,
            MaxDuration = TimeSpan.FromSeconds(10),
            OnWalkHop = h => walkHops.Add(h.Ttl),
            OnHop = h => sampledHops.Add(h.Ttl)
        }).RunAsync();

        Assert.Equal(NetworkJobStatus.Success, res.Status);
        Assert.Equal([1], walkHops);
        Assert.Equal([1], sampledHops);
        Assert.Single(res.Hops);
        Assert.Equal(3, res.Hops[0].Samples);
        Assert.Equal(3, res.Hops[0].Received);
    }
}
