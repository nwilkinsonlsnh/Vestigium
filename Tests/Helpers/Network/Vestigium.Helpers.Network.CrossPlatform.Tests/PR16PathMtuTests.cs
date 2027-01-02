using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR16PathMtuTests : IDisposable
{
    private readonly SharedNetworkStateSnapshot _sharedState = new();

    public void Dispose() => _sharedState.RestoreAndVerify();

    private static EgressAdapterSnapshot MakeAdapter(
        string id,
        string name,
        int? v4Idx,
        int? v6Idx,
        int? v4Mtu,
        int? v6Mtu,
        params string[] addresses)
        => new(
            id,
            name,
            name == "lo" ? NetworkInterfaceType.Loopback : NetworkInterfaceType.Ethernet,
            OperationalStatus.Up,
            v4Idx,
            v6Idx,
            v4Idx ?? v6Idx,
            v4Mtu,
            v6Mtu,
            addresses.Select(IPAddress.Parse).ToArray());

    private sealed class FakeIcmpTransport(Func<IcmpProbeRequest, IcmpProbeReply> handler) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }

    private sealed class FakeEgressSource(
        IReadOnlyList<EgressAdapterSnapshot> adapters,
        IReadOnlyList<NetworkRoute>? routes = null,
        Func<IPAddress, IPAddress?>? osSelector = null,
        bool throwOnGetAdapters = false) : IEgressSource
    {
        public IReadOnlyList<EgressAdapterSnapshot> GetAdapters()
        {
            if (throwOnGetAdapters)
                throw new NetworkInformationException(5);
            return adapters;
        }

        public IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
            => routes ?? [];

        public IPAddress? TryGetOsSelectedLocalAddress(IPAddress destination)
            => osSelector?.Invoke(destination);
    }

    private sealed class FakeElevationProvider(
        bool enabled,
        Func<PathMtuElevationRequest, Task<PathMtuResult>> handler) : INetworkElevationProvider
    {
        public bool IsEnabled => enabled;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation> { NetworkOperation.PathMtu };
        public List<PathMtuElevationRequest> Received { get; } = [];

        public async Task<TResult> ExecuteAsync<TRequest, TResult>(
            NetworkOperation operation,
            TRequest request,
            Action<object>? onProgress,
            CancellationToken cancellationToken)
        {
            if (request is PathMtuElevationRequest pmtu)
            {
                Received.Add(pmtu);
                var res = await handler(pmtu);
                return (TResult)(object)res;
            }

            throw new NotSupportedException($"Unexpected request {typeof(TRequest).Name}");
        }
    }

    [Fact]
    public async Task PR16_U01_Default_options_preserve_2_2_0_order_and_report_AdapterMtu()
    {
        var opts = new PathMtuOptions();
        Assert.False(opts.LimitToAdapterMtu);
        Assert.False(opts.StartWithMaxPayload);

        var seen = new List<int>();
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1500, "192.0.2.10");
        var egress = new FakeEgressSource([adapter], osSelector: _ => IPAddress.Parse("192.0.2.10"));
        var transport = new FakeIcmpTransport(req =>
        {
            seen.Add(req.Payload.Length);
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        });

        using var _e = EgressLookup.UseForTests(egress);
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var result = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MinPayload = 64, MaxPayload = 128 }).RunAsync();
        Assert.Equal(NetworkJobStatus.Success, result.Status);
        Assert.Equal(64, seen[0]); // MinPayload first (2.2.0 order)
        Assert.Equal(1500, result.AdapterMtu);
        Assert.Equal(128, result.RequestedMaxPayload);
        Assert.Equal(128, result.EffectiveMaxPayload);
    }

    [Fact]
    public async Task PR16_U02_IPv4_adapter_MTU_1500_caps_MaxPayload_8972_to_1472()
    {
        var seen = new List<int>();
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1500, "192.0.2.10");
        var egress = new FakeEgressSource([adapter], osSelector: _ => IPAddress.Parse("192.0.2.10"));
        var transport = new FakeIcmpTransport(req =>
        {
            seen.Add(req.Payload.Length);
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        });

        using var _e = EgressLookup.UseForTests(egress);
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var result = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
        {
            MaxPayload = 8972,
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        }).RunAsync();

        Assert.Equal(1500, result.AdapterMtu);
        Assert.Equal(8972, result.RequestedMaxPayload);
        Assert.Equal(1472, result.EffectiveMaxPayload);
        Assert.Equal(1472, result.LargestPayload);
        Assert.Equal(1500, result.Mtu);
        Assert.True(result.HitCeiling);
        Assert.All(seen, p => Assert.True(p <= 1472));
    }

    [Fact]
    public async Task PR16_U03_Family_specific_IPv4_and_IPv6_MTUs_on_one_adapter()
    {
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1400, "192.0.2.10", "2001:db8::10");
        var egress = new FakeEgressSource([adapter], osSelector: d =>
            d.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.Parse("2001:db8::10") : IPAddress.Parse("192.0.2.10"));
        var transport = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));

        using var _e = EgressLookup.UseForTests(egress);
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var r4 = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
        {
            Family = RouteFamily.Pv4,
            MaxPayload = 8972,
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        }).RunAsync();
        Assert.Equal(1500, r4.AdapterMtu);
        Assert.Equal(1472, r4.EffectiveMaxPayload);
        Assert.Equal(1500, r4.Mtu);

        var r6 = await NetworkHelper.PathMtu("2001:db8::1", new PathMtuOptions
        {
            Family = RouteFamily.Pv6,
            MaxPayload = 8952,
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        }).RunAsync();
        Assert.Equal(1400, r6.AdapterMtu);
        Assert.Equal(1352, r6.EffectiveMaxPayload);
        Assert.Equal(1400, r6.Mtu);
    }

    [Fact]
    public async Task PR16_U04_Cap_only_lowers_max_never_raises_default_and_respects_smaller_explicit()
    {
        var transport = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var jumbo = MakeAdapter("eth0", "eth0", 2, 2, 9000, 9000, "192.0.2.10");
        using (EgressLookup.UseForTests(new FakeEgressSource([jumbo], osSelector: _ => IPAddress.Parse("192.0.2.10"))))
        {
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                LimitToAdapterMtu = true,
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal(9000, res.AdapterMtu);
            Assert.Equal(1472, res.EffectiveMaxPayload);
        }

        var std = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1500, "192.0.2.10");
        using (EgressLookup.UseForTests(new FakeEgressSource([std], osSelector: _ => IPAddress.Parse("192.0.2.10"))))
        {
            var smaller = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MaxPayload = 1000,
                LimitToAdapterMtu = true,
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal(1500, smaller.AdapterMtu);
            Assert.Equal(1000, smaller.EffectiveMaxPayload);

            var uncapped = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MaxPayload = 8972,
                LimitToAdapterMtu = false,
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal(1500, uncapped.AdapterMtu);
            Assert.Equal(8972, uncapped.EffectiveMaxPayload);
        }
    }

    [Fact]
    public async Task PR16_U05_Unknown_missing_or_throwing_adapter_MTU_keeps_requested_limits()
    {
        var transport = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var sources = new IEgressSource[]
        {
            new FakeEgressSource([]),
            new FakeEgressSource([MakeAdapter("a", "a", 2, 2, null, null, "192.0.2.10")], osSelector: _ => IPAddress.Parse("192.0.2.10")),
            new FakeEgressSource([MakeAdapter("a", "a", 2, 2, 0, 0, "192.0.2.10")], osSelector: _ => IPAddress.Parse("192.0.2.10")),
            new FakeEgressSource([MakeAdapter("a", "a", 2, 2, 28, 48, "192.0.2.10")], osSelector: _ => IPAddress.Parse("192.0.2.10")),
            new FakeEgressSource([], throwOnGetAdapters: true),
        };

        foreach (var src in sources)
        {
            using var _e = EgressLookup.UseForTests(src);
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MaxPayload = 2000,
                LimitToAdapterMtu = true,
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal(NetworkJobStatus.Success, res.Status);
            Assert.Null(res.AdapterMtu);
            Assert.Equal(2000, res.RequestedMaxPayload);
            Assert.Equal(2000, res.EffectiveMaxPayload);
        }
    }

    [Fact]
    public async Task PR16_U06_Adapter_MTU_below_MinPayload_fails_without_sending_probes()
    {
        var sent = 0;
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1280, 1280, "192.0.2.10");
        var egress = new FakeEgressSource([adapter], osSelector: _ => IPAddress.Parse("192.0.2.10"));
        var transport = new FakeIcmpTransport(req =>
        {
            sent++;
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        });

        using var _e = EgressLookup.UseForTests(egress);
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
        {
            MinPayload = 1400,
            MaxPayload = 1472,
            LimitToAdapterMtu = true
        }).RunAsync();

        Assert.Equal(NetworkJobStatus.Failed, res.Status);
        Assert.Equal(0, sent);
        Assert.Empty(res.Tries);
        Assert.Equal(1280, res.AdapterMtu);
        Assert.Equal(1472, res.RequestedMaxPayload);
        Assert.Equal(1252, res.EffectiveMaxPayload);
    }

    [Fact]
    public async Task PR16_U07_GetEgressAsync_honors_InterfaceIndex_SourceAddress_and_validates_pins()
    {
        var a1 = MakeAdapter("id1", "eth0", 1, 1, 1500, 1500, "192.0.2.10");
        var a2 = MakeAdapter("id2", "eth1", 2, 2, 9000, 9000, "198.51.100.20");
        using var _e = EgressLookup.UseForTests(new FakeEgressSource([a1, a2]));

        var byIdx = await NetworkHelper.GetEgressAsync("1.1.1.1", new NetworkEgressQuery(InterfaceIndex: 2));
        Assert.NotNull(byIdx);
        Assert.Equal("eth1", byIdx.AdapterName);
        Assert.Equal(9000, byIdx.Mtu);
        Assert.Equal(8972, byIdx.MaxPayload);

        var bySrc = await NetworkHelper.GetEgressAsync("1.1.1.1", new NetworkEgressQuery(SourceAddress: "198.51.100.20"));
        Assert.NotNull(bySrc);
        Assert.Equal("eth1", bySrc.AdapterName);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            NetworkHelper.GetEgressAsync("1.1.1.1", new NetworkEgressQuery(InterfaceIndex: 1, SourceAddress: "198.51.100.20")));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            NetworkHelper.GetEgressAsync("1.1.1.1", new NetworkEgressQuery(InterfaceIndex: -1)));
    }

    [Fact]
    public async Task PR16_U08_GetEgressAsync_unpinned_uses_OS_local_address_then_longest_prefix_metric_and_name()
    {
        var a1 = MakeAdapter("id1", "eth0", 1, 1, 1500, 1500, "10.0.0.10");
        var a2 = MakeAdapter("id2", "vpn0", 2, 2, 1400, 1400, "10.1.0.10");

        // 1. OS local address matches a2.
        using (EgressLookup.UseForTests(new FakeEgressSource([a1, a2], osSelector: _ => IPAddress.Parse("10.1.0.10"))))
        {
            var e = await NetworkHelper.GetEgressAsync("10.1.2.3");
            Assert.Equal("vpn0", e?.AdapterName);
            Assert.Equal(1400, e?.Mtu);
        }

        // 2. Overlapping routes -> longest prefix wins.
        var routes1 = new[]
        {
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "10.0.0.1", "eth0", 1, 10, false, "static"),
            new NetworkRoute(AddressFamily.InterNetwork, "10.1.0.0", 16, "255.255.0.0", "10.1.0.1", "vpn0", 2, 50, false, "static")
        };
        using (EgressLookup.UseForTests(new FakeEgressSource([a1, a2], routes: routes1)))
        {
            var e = await NetworkHelper.GetEgressAsync("10.1.2.3");
            Assert.Equal("vpn0", e?.AdapterName);
        }

        // 3. Same prefix, different metrics -> lowest metric wins.
        var routes2 = new[]
        {
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "10.0.0.1", "eth0", 1, 50, false, "static"),
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "10.1.0.1", "vpn0", 2, 10, false, "static")
        };
        using (EgressLookup.UseForTests(new FakeEgressSource([a1, a2], routes: routes2)))
        {
            var e = await NetworkHelper.GetEgressAsync("8.8.8.8");
            Assert.Equal("vpn0", e?.AdapterName);
        }

        // 4. Route with only interface name (null InterfaceIndex).
        var routes3 = new[]
        {
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "10.1.0.1", "vpn0", null, 10, false, "kernel")
        };
        using (EgressLookup.UseForTests(new FakeEgressSource([a1, a2], routes: routes3)))
        {
            var e = await NetworkHelper.GetEgressAsync("8.8.8.8");
            Assert.Equal("vpn0", e?.AdapterName);
        }
    }

    [Fact]
    public async Task PR16_U09_GetEgressAsync_loopback_scoped_v6_family_mismatch_and_cancellation()
    {
        var lo = MakeAdapter("lo", "lo", 1, 1, 65536, 65536, "127.0.0.1", "::1");
        var eth = MakeAdapter("eth0", "eth0", 7, 7, 1500, 1480, "192.0.2.10", "fe80::1");
        using var _e = EgressLookup.UseForTests(new FakeEgressSource([lo, eth]));

        var lo4 = await NetworkHelper.GetEgressAsync("127.0.0.1");
        Assert.Equal("lo", lo4?.AdapterName);

        var lo6 = await NetworkHelper.GetEgressAsync("::1");
        Assert.Equal("lo", lo6?.AdapterName);

        var scoped = await NetworkHelper.GetEgressAsync("fe80::2%7");
        Assert.Equal("eth0", scoped?.AdapterName);
        Assert.Equal(1480, scoped?.Mtu);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            NetworkHelper.GetEgressAsync("::1", new NetworkEgressQuery(Family: RouteFamily.Pv4)));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NetworkHelper.GetEgressAsync("localhost", cancellation: cts.Token));
    }

    [Fact]
    public async Task PR16_U10_GetEgressAsync_loopback_on_real_system()
    {
        var e4 = await NetworkHelper.GetEgressAsync("127.0.0.1");
        Assert.NotNull(e4);
        Assert.Equal(AddressFamily.InterNetwork, e4.Family);
        AssertLoopbackMtu(e4, 28);

        if (Socket.OSSupportsIPv6)
        {
            var e6 = await NetworkHelper.GetEgressAsync("::1");
            Assert.NotNull(e6);
            Assert.Equal(AddressFamily.InterNetworkV6, e6.Family);
            AssertLoopbackMtu(e6, 48);
        }

        // An unknown MTU must leave the caller's requested search limit unchanged.
        var transport = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using (IcmpTransportFactory.UseForTests(transport))
        {
            var res = await NetworkHelper.PathMtu("127.0.0.1", new PathMtuOptions
            {
                MaxPayload = 2000,
                LimitToAdapterMtu = true,
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal(e4.Mtu, res.AdapterMtu);
            Assert.Equal(2000, res.RequestedMaxPayload);
            Assert.Equal(e4.MaxPayload is { } max ? Math.Min(2000, max) : 2000, res.EffectiveMaxPayload);
        }
    }

    private static void AssertLoopbackMtu(NetworkEgress egress, int overhead)
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.Id == egress.AdapterId);
        Assert.Equal(NetworkInterfaceType.Loopback, nic.NetworkInterfaceType);

        if (OperatingSystem.IsWindows())
        {
            // Windows reports 0xFFFFFFFF for the Loopback Pseudo-Interface; .NET exposes that as -1.
            // Return null for that sentinel. Preserve a usable value if a Windows system reports one.
            var props = nic.GetIPProperties();
            var raw = egress.Family == AddressFamily.InterNetworkV6
                ? props.GetIPv6Properties().Mtu
                : props.GetIPv4Properties().Mtu;
            int? expected = raw > overhead ? raw : null;
            Assert.Equal(expected, egress.Mtu);
            Assert.Equal(expected - overhead, egress.MaxPayload);
            return;
        }

        // Linux and macOS report a usable loopback MTU.
        Assert.True(egress.Mtu > overhead, $"Expected positive loopback MTU ({egress.Family}), got {egress.Mtu}.");
        Assert.Equal(egress.Mtu - overhead, egress.MaxPayload);
    }

    [Theory]
    [InlineData(-1, false, null)]
    [InlineData(0, false, null)]
    [InlineData(28, false, null)]
    [InlineData(29, false, 29)]
    [InlineData(1500, false, 1500)]
    [InlineData(65536, false, 65536)]
    [InlineData(-1, true, null)]
    [InlineData(0, true, null)]
    [InlineData(48, true, null)]
    [InlineData(49, true, 49)]
    [InlineData(1500, true, 1500)]
    public void PR16_U10_System_MTU_sentinel_is_unknown_and_usable_values_are_kept(int raw, bool ipv6, int? expected)
    {
        var family = ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
        Assert.Equal(expected, EgressLookup.NormalizeMtu(raw, family));
    }

    [Fact]
    public void PR16_U11_Linux_fallback_files_under_ProcRoot()
    {
        var temp = Path.Combine(Path.GetTempPath(), "vestigium-pr16-u11-" + Guid.NewGuid().ToString("N"));
        var previousProcRoot = NetworkTestHooks.ProcRoot;
        try
        {
            var v4Dir = Path.Combine(temp, "sys", "class", "net", "eth9");
            var v6Dir = Path.Combine(temp, "proc", "sys", "net", "ipv6", "conf", "eth9");
            Directory.CreateDirectory(v4Dir);
            Directory.CreateDirectory(v6Dir);
            File.WriteAllText(Path.Combine(v4Dir, "mtu"), "1500\n");
            File.WriteAllText(Path.Combine(v6Dir, "mtu"), "1420\n");

            NetworkTestHooks.ProcRoot = temp;
            Assert.Equal(1500, EgressLookup.ReadLinuxFallbackMtu("eth9", AddressFamily.InterNetwork));
            Assert.Equal(1420, EgressLookup.ReadLinuxFallbackMtu("eth9", AddressFamily.InterNetworkV6));
        }
        finally
        {
            NetworkTestHooks.ProcRoot = previousProcRoot;
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PR16_U12_Caller_PathMtuOptions_are_not_mutated()
    {
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1500, "192.0.2.10");
        var transport = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));

        using var _e = EgressLookup.UseForTests(new FakeEgressSource([adapter], osSelector: _ => IPAddress.Parse("192.0.2.10")));
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var opts = new PathMtuOptions
        {
            MaxPayload = 8972,
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        };

        var r1 = await NetworkHelper.PathMtu("192.0.2.1", opts).RunAsync();
        var r2 = await NetworkHelper.PathMtu("192.0.2.1", opts).RunAsync();

        Assert.Equal(8972, opts.MaxPayload);
        Assert.True(opts.LimitToAdapterMtu);
        Assert.True(opts.StartWithMaxPayload);
        Assert.Equal(1472, r1.EffectiveMaxPayload);
        Assert.Equal(1472, r2.EffectiveMaxPayload);
    }

    [Fact]
    public async Task PR16_U13_StartWithMaxPayload_stops_after_one_probe_when_max_passes()
    {
        var seen = new List<int>();
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1500, "192.0.2.10");
        var transport = new FakeIcmpTransport(req =>
        {
            seen.Add(req.Payload.Length);
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null);
        });

        using var _e = EgressLookup.UseForTests(new FakeEgressSource([adapter], osSelector: _ => IPAddress.Parse("192.0.2.10")));
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
        {
            MaxPayload = 8972,
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        }).RunAsync();

        Assert.Single(seen);
        Assert.Equal(1472, seen[0]);
        Assert.Single(res.Tries);
        Assert.True(res.HitCeiling);
        Assert.Equal(1472, res.LargestPayload);
        Assert.Equal(1500, res.Mtu);
    }

    [Fact]
    public async Task PR16_U14_StartWithMaxPayload_bisects_below_max_when_path_is_smaller()
    {
        var seen = new List<int>();
        var adapter = MakeAdapter("eth0", "eth0", 2, 2, 1500, 1500, "192.0.2.10");
        var transport = new FakeIcmpTransport(req =>
        {
            seen.Add(req.Payload.Length);
            var ok = req.Payload.Length <= 1372;
            return new IcmpProbeReply(
                ok ? IcmpEchoStatus.Success : IcmpEchoStatus.DestinationUnreachable,
                ok ? req.Destination.ToString() : "192.0.2.254",
                3, 3.0, 64, false, !ok, false, ok ? null : "FragmentationNeeded")
            {
                TooBigOrigin = ok ? null : PathMtuTooBigOrigin.Path,
                ReplyAddress = ok ? req.Destination.ToString() : "192.0.2.254"
            };
        });

        using var _e = EgressLookup.UseForTests(new FakeEgressSource([adapter], osSelector: _ => IPAddress.Parse("192.0.2.10")));
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
        {
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        }).RunAsync();

        Assert.Equal(1472, seen[0]);
        Assert.Equal(1, seen[1]);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Equal(1372, res.LargestPayload);
        Assert.Equal(1400, res.Mtu);
        Assert.False(res.HitCeiling);
        Assert.Equal(PathMtuTooBigOrigin.Path, res.Tries[0].TooBigOrigin);
        Assert.Equal("192.0.2.254", res.Tries[0].ReplyAddress);
    }

    [Fact]
    public async Task PR16_U15_StartWithMaxPayload_stops_after_two_probes_when_max_too_big_and_min_fails()
    {
        var transport = new FakeIcmpTransport(req =>
            req.Payload.Length > 1
                ? new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, req.Destination.ToString(), 1, 1.0, 64, false, true, false, "PacketTooBig")
                : new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 100, 100.0, 0, false, false, false, "TimedOut"));

        using var _t = IcmpTransportFactory.UseForTests(transport);

        foreach (var target in new[] { "192.0.2.1", "2001:db8::1" })
        {
            var res = await NetworkHelper.PathMtu(target, new PathMtuOptions { StartWithMaxPayload = true }).RunAsync();
            Assert.Equal(NetworkJobStatus.Failed, res.Status);
            Assert.Equal(2, res.Tries.Count);
            Assert.Null(res.LargestPayload);
        }
    }

    [Fact]
    public async Task PR16_U16_StartWithMaxPayload_max_timeout_falls_back_to_min_and_bisects_below_max()
    {
        var seen = new List<int>();
        var t1 = new FakeIcmpTransport(req =>
        {
            seen.Add(req.Payload.Length);
            if (req.Payload.Length == 100)
                return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 50, 50.0, 0, false, false, false, "TimedOut");
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        });

        using (IcmpTransportFactory.UseForTests(t1))
        {
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 10,
                MaxPayload = 100,
                StartWithMaxPayload = true
            }).RunAsync();

            Assert.Equal(100, seen[0]);
            Assert.Equal(10, seen[1]);
            Assert.Equal(1, seen.Count(p => p == 100)); // max not probed again
            Assert.Equal(99, res.LargestPayload);
            Assert.False(res.HitCeiling);
        }

        var t2 = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 50, 50.0, 0, false, false, false, "TimedOut"));
        using (IcmpTransportFactory.UseForTests(t2))
        {
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 10,
                MaxPayload = 100,
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal(2, res.Tries.Count);
            Assert.Equal(NetworkJobStatus.Failed, res.Status);
        }
    }

    [Fact]
    public async Task PR16_U17_StartWithMaxPayload_payload_restricted_or_unreachable_falls_back_to_min()
    {
        foreach (var firstReply in new[]
        {
            new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 1, 1.0, 64, PayloadRestricted: true, IsTooBig: false, NeedsElevation: false, "PayloadRestricted"),
            new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.1", 1, 1.0, 64, PayloadRestricted: false, IsTooBig: false, NeedsElevation: false, "HostUnreachable")
        })
        {
            var calls = 0;
            var transport = new FakeIcmpTransport(req =>
            {
                calls++;
                return calls == 1
                    ? firstReply
                    : new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 1, 1.0, 64, false, false, false, null);
            });
            using var _t = IcmpTransportFactory.UseForTests(transport);

            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 10,
                MaxPayload = 12,
                StartWithMaxPayload = true
            }).RunAsync();

            Assert.Equal(PathMtuOutcome.Unknown, res.Tries[0].Outcome);
            Assert.Equal(10, res.Tries[1].Payload);
            Assert.Equal(11, res.LargestPayload);
            Assert.False(res.HitCeiling);
        }
    }

    [Fact]
    public async Task PR16_U18_StartWithMaxPayload_when_Min_equals_EffectiveMax_sends_one_probe()
    {
        foreach (var pass in new[] { true, false })
        {
            var transport = new FakeIcmpTransport(req => new IcmpProbeReply(
                pass ? IcmpEchoStatus.Success : IcmpEchoStatus.DestinationUnreachable,
                "192.0.2.1", 1, 1.0, 64, false, !pass, false, pass ? null : "PacketTooBig"));
            using var _t = IcmpTransportFactory.UseForTests(transport);

            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 100,
                MaxPayload = 100,
                StartWithMaxPayload = true
            }).RunAsync();

            Assert.Single(res.Tries);
            Assert.Equal(pass ? NetworkJobStatus.Success : NetworkJobStatus.Failed, res.Status);
        }
    }

    [Fact]
    public async Task PR16_U19_StartWithMaxPayload_honors_MaxProbes()
    {
        var transport = new FakeIcmpTransport(req =>
            req.Payload.Length == 1
                ? new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 1, 1.0, 64, false, false, false, null)
                : new IcmpProbeReply(IcmpEchoStatus.TimedOut, "192.0.2.1", 1, 1.0, 0, false, false, false, "TimedOut"));
        using var _t = IcmpTransportFactory.UseForTests(transport);

        foreach (var cap in new[] { 1, 2, 64 })
        {
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 1,
                MaxPayload = 1472,
                MaxProbes = cap,
                StartWithMaxPayload = true
            }).RunAsync();

            Assert.Equal(cap, res.Tries.Count);
            Assert.Equal("MaxProbes", res.LimitReached);
        }
    }

    [Fact]
    public async Task PR16_U20_StartWithMaxPayload_honors_MaxDuration_and_cancellation()
    {
        var slow = new FakeIcmpTransport(req =>
        {
            Thread.Sleep(60);
            return req.Payload.Length == 1
                ? new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 60, 60.0, 64, false, false, false, null)
                : new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.1", 60, 60.0, 0, false, true, false, "PacketTooBig");
        });
        using (IcmpTransportFactory.UseForTests(slow))
        {
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 1,
                MaxPayload = 1472,
                MaxDuration = TimeSpan.FromMilliseconds(50),
                StartWithMaxPayload = true
            }).RunAsync();
            Assert.Equal("MaxDuration", res.LimitReached);
        }

        using var cts = new CancellationTokenSource();
        var calls = 0;
        var cancel = new FakeIcmpTransport(req =>
        {
            if (++calls >= 2)
                cts.Cancel();
            return req.Payload.Length == 1
                ? new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 1, 1.0, 64, false, false, false, null)
                : new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.1", 1, 1.0, 0, false, true, false, "PacketTooBig");
        });
        using (IcmpTransportFactory.UseForTests(cancel))
        {
            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MinPayload = 1,
                MaxPayload = 1472,
                StartWithMaxPayload = true
            }).RunAsync(cts.Token);
            Assert.Equal(NetworkJobStatus.Cancelled, res.Status);
            Assert.Equal(2, res.Tries.Count);
        }
    }

    [Fact]
    public async Task PR16_U21_TooBigOrigin_only_on_TooBig_missing_origin_is_Unknown_and_detail_copied()
    {
        var queue = new Queue<IcmpProbeReply>(new[]
        {
            new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 1, 1.0, 64, false, false, false, null) { ReplyAddress = "192.0.2.1" },
            new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.1", 1, 1.0, 0, false, true, false, "PacketTooBig"),
            new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.1", 0, 0.2, 0, false, true, false, "MessageTooLong") { TooBigOrigin = PathMtuTooBigOrigin.Local },
            new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.5", 4, 4.0, 0, false, true, false, "FragmentationNeeded") { TooBigOrigin = PathMtuTooBigOrigin.Path, ReplyAddress = "192.0.2.5" },
            new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.5", 4, 4.0, 0, false, false, false, "HostUnreachable") { ReplyAddress = "192.0.2.5" }
        });

        var transport = new FakeIcmpTransport(_ => queue.Count > 0
            ? queue.Dequeue()
            : new IcmpProbeReply(IcmpEchoStatus.Success, "192.0.2.1", 1, 1.0, 64, false, false, false, null));

        using var _t = IcmpTransportFactory.UseForTests(transport);

        var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MinPayload = 10, MaxPayload = 200, MaxProbes = 5 }).RunAsync();
        Assert.Equal(5, res.Tries.Count);

        Assert.Equal(PathMtuOutcome.Passed, res.Tries[0].Outcome);
        Assert.Null(res.Tries[0].TooBigOrigin);
        Assert.Equal("192.0.2.1", res.Tries[0].ReplyAddress);

        Assert.Equal(PathMtuOutcome.TooBig, res.Tries[1].Outcome);
        Assert.Equal(PathMtuTooBigOrigin.Unknown, res.Tries[1].TooBigOrigin);
        Assert.Equal("PacketTooBig", res.Tries[1].Detail);

        Assert.Equal(PathMtuOutcome.TooBig, res.Tries[2].Outcome);
        Assert.Equal(PathMtuTooBigOrigin.Local, res.Tries[2].TooBigOrigin);
        Assert.Null(res.Tries[2].ReplyAddress);
        Assert.Equal("MessageTooLong", res.Tries[2].Detail);

        Assert.Equal(PathMtuOutcome.TooBig, res.Tries[3].Outcome);
        Assert.Equal(PathMtuTooBigOrigin.Path, res.Tries[3].TooBigOrigin);
        Assert.Equal("192.0.2.5", res.Tries[3].ReplyAddress);
        Assert.Equal("FragmentationNeeded", res.Tries[3].Detail);

        Assert.Equal(PathMtuOutcome.Unknown, res.Tries[4].Outcome);
        Assert.Null(res.Tries[4].TooBigOrigin);
        Assert.Equal("192.0.2.5", res.Tries[4].ReplyAddress);
        Assert.Equal("HostUnreachable", res.Tries[4].Detail);
    }

    [Fact]
    public void PR16_U22_Linux_error_queue_fixtures_distinguish_Local_Path_and_other_unreachable()
    {
        // Local EMSGSIZE (ee_errno = 90, ee_origin = 1)
        var local = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(0, 4), 90);
        local[4] = 1; // SO_EE_ORIGIN_LOCAL
        BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(8, 4), 1500);
        var rLocal = LinuxIcmpTransport.ParseSockExtendedErr(local, AddressFamily.InterNetwork, TimeSpan.FromMilliseconds(0.2));
        Assert.NotNull(rLocal);
        Assert.True(rLocal.IsTooBig);
        Assert.Equal(PathMtuTooBigOrigin.Local, rLocal.TooBigOrigin);
        Assert.Null(rLocal.ReplyAddress);

        // ICMPv4 type 3 code 4 from 192.0.2.1
        var v4 = new byte[32];
        v4[4] = 2; // SO_EE_ORIGIN_ICMP
        v4[5] = 3;
        v4[6] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(v4.AsSpan(8, 4), 1400);
        IPAddress.Parse("192.0.2.1").GetAddressBytes().CopyTo(v4, 20);
        var rV4 = LinuxIcmpTransport.ParseSockExtendedErr(v4, AddressFamily.InterNetwork, TimeSpan.FromMilliseconds(4));
        Assert.NotNull(rV4);
        Assert.True(rV4.IsTooBig);
        Assert.Equal(PathMtuTooBigOrigin.Path, rV4.TooBigOrigin);
        Assert.Equal("192.0.2.1", rV4.ReplyAddress);

        // ICMPv6 type 2 from 2001:db8::1
        var v6 = new byte[44];
        v6[4] = 3; // SO_EE_ORIGIN_ICMP6
        v6[5] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(v6.AsSpan(8, 4), 1280);
        IPAddress.Parse("2001:db8::1").GetAddressBytes().CopyTo(v6, 24);
        var rV6 = LinuxIcmpTransport.ParseSockExtendedErr(v6, AddressFamily.InterNetworkV6, TimeSpan.FromMilliseconds(5));
        Assert.NotNull(rV6);
        Assert.True(rV6.IsTooBig);
        Assert.Equal(PathMtuTooBigOrigin.Path, rV6.TooBigOrigin);
        Assert.Equal("2001:db8::1", rV6.ReplyAddress);

        // Other ICMPv4 unreachable (type 3 code 1)
        var unreach = new byte[32];
        unreach[4] = 2;
        unreach[5] = 3;
        unreach[6] = 1;
        IPAddress.Parse("192.0.2.2").GetAddressBytes().CopyTo(unreach, 20);
        var rUnreach = LinuxIcmpTransport.ParseSockExtendedErr(unreach, AddressFamily.InterNetwork, TimeSpan.FromMilliseconds(5));
        Assert.NotNull(rUnreach);
        Assert.False(rUnreach.IsTooBig);
        Assert.Null(rUnreach.TooBigOrigin);
    }

    [Fact]
    public void PR16_U23_Linux_and_macOS_packet_parsers_map_too_big_to_Path_with_sender()
    {
        var v4Icmp = new byte[8];
        v4Icmp[0] = 3;
        v4Icmp[1] = 4;
        var v6Icmp = new byte[8];
        v6Icmp[0] = 2;

        var router4 = IPAddress.Parse("192.0.2.1");
        var router6 = IPAddress.Parse("2001:db8::1");

        var l4 = LinuxIcmpTransport.ParseLinuxPacket(v4Icmp, AddressFamily.InterNetwork, isDgram: true, 1, 1, TimeSpan.FromMilliseconds(3), router4);
        Assert.Equal(PathMtuTooBigOrigin.Path, l4?.TooBigOrigin);
        Assert.Equal("192.0.2.1", l4?.ReplyAddress);

        var l6 = LinuxIcmpTransport.ParseLinuxPacket(v6Icmp, AddressFamily.InterNetworkV6, isDgram: true, 1, 1, TimeSpan.FromMilliseconds(3), router6);
        Assert.Equal(PathMtuTooBigOrigin.Path, l6?.TooBigOrigin);
        Assert.Equal("2001:db8::1", l6?.ReplyAddress);

        var m4 = MacIcmpTransport.ParseMacReply(v4Icmp, AddressFamily.InterNetwork, 1, 1, TimeSpan.FromMilliseconds(3), router4);
        Assert.Equal(PathMtuTooBigOrigin.Path, m4?.TooBigOrigin);
        Assert.Equal("192.0.2.1", m4?.ReplyAddress);

        var m6 = MacIcmpTransport.ParseMacReply(v6Icmp, AddressFamily.InterNetworkV6, 1, 1, TimeSpan.FromMilliseconds(3), router6);
        Assert.Equal(PathMtuTooBigOrigin.Path, m6?.TooBigOrigin);
        Assert.Equal("2001:db8::1", m6?.ReplyAddress);
    }

    [Fact]
    public void PR16_U24_Send_time_MessageSize_without_error_queue_is_Local()
    {
        var reply = LinuxIcmpTransport.MapMessageSizeError(isSend: true, null, "192.0.2.1", TimeSpan.FromMilliseconds(0.2));
        Assert.True(reply.IsTooBig);
        Assert.Equal(PathMtuTooBigOrigin.Local, reply.TooBigOrigin);
        Assert.Equal("MessageTooLong", reply.Detail);
        Assert.Null(reply.ReplyAddress);
    }

    [Fact]
    public void PR16_U25_Windows_MapWindowsError_and_MapWindowsStatus_preserve_origin_and_responder()
    {
        var locals = new HashSet<IPAddress> { IPAddress.Parse("192.0.2.10"), IPAddress.Parse("2001:db8::10") };
        var dst4 = IPAddress.Parse("1.1.1.1");
        var dst6 = IPAddress.Parse("2606:4700:4700::1111");

        var err10040 = WindowsIcmpTransport.MapWindowsError(10040, "1.1.1.1", 0.3);
        var m10040 = PathMtuEngine.ResolveTryMetadata(err10040, PathMtuOutcome.TooBig, 9000, 1500, dst4, locals);
        Assert.Equal(PathMtuTooBigOrigin.Local, m10040.Origin);
        Assert.Null(m10040.ReplyAddress);

        var err11009 = WindowsIcmpTransport.MapWindowsError(11009, "1.1.1.1", 5.0);
        var m11009 = PathMtuEngine.ResolveTryMetadata(err11009, PathMtuOutcome.TooBig, 1400, 1500, dst4, locals);
        Assert.Equal(PathMtuTooBigOrigin.Local, m11009.Origin);
        Assert.Null(m11009.ReplyAddress);

        var st4 = WindowsIcmpTransport.MapWindowsStatus(11009, "192.0.2.1", "192.0.2.1", 4, 4.0, 4.2, 64);
        var mSt4 = PathMtuEngine.ResolveTryMetadata(st4, PathMtuOutcome.TooBig, 1400, 1500, dst4, locals);
        Assert.Equal(PathMtuTooBigOrigin.Path, mSt4.Origin);
        Assert.Equal("192.0.2.1", mSt4.ReplyAddress);

        var st6 = WindowsIcmpTransport.MapWindowsStatus(11009, "2001:db8::1", "2001:db8::1", 4, 4.0, 4.2, 0);
        var mSt6 = PathMtuEngine.ResolveTryMetadata(st6, PathMtuOutcome.TooBig, 1400, 1500, dst6, locals);
        Assert.Equal(PathMtuTooBigOrigin.Path, mSt6.Origin);
        Assert.Equal("2001:db8::1", mSt6.ReplyAddress);
    }

    [Fact]
    public void PR16_U26_Windows_11009_heuristic_rules_and_order()
    {
        var locals = new HashSet<IPAddress> { IPAddress.Parse("192.0.2.10") };
        var dst = IPAddress.Parse("1.1.1.1");

        // 1. Size exceeds known adapter MTU even at 5 ms -> Local.
        var r1 = WindowsIcmpTransport.MapWindowsStatus(11009, "1.1.1.1", null, 5, 5.0, 5.0, 0);
        var m1 = PathMtuEngine.ResolveTryMetadata(r1, PathMtuOutcome.TooBig, 9000, 1500, dst, locals);
        Assert.Equal(PathMtuTooBigOrigin.Local, m1.Origin);
        Assert.Contains("exceeds adapter MTU 1500", m1.Detail);

        // 2. No distinct reply and elapsed 0.4 ms -> Local.
        var r2 = WindowsIcmpTransport.MapWindowsStatus(11009, "1.1.1.1", null, 0, 0.4, 0.4, 0);
        var m2 = PathMtuEngine.ResolveTryMetadata(r2, PathMtuOutcome.TooBig, 1400, 1500, dst, locals);
        Assert.Equal(PathMtuTooBigOrigin.Local, m2.Origin);
        Assert.Contains("< 1 ms", m2.Detail);

        // 3. No distinct reply at 12 ms within adapter MTU -> Unknown for reply status, Local for no-reply error.
        var r3a = WindowsIcmpTransport.MapWindowsStatus(11009, "1.1.1.1", null, 12, 12.0, 12.0, 0);
        var m3a = PathMtuEngine.ResolveTryMetadata(r3a, PathMtuOutcome.TooBig, 1400, 1500, dst, locals);
        Assert.Equal(PathMtuTooBigOrigin.Unknown, m3a.Origin);
        Assert.Contains("ambiguous Windows 11009", m3a.Detail);

        var r3b = WindowsIcmpTransport.MapWindowsError(11009, "1.1.1.1", 12.0);
        var m3b = PathMtuEngine.ResolveTryMetadata(r3b, PathMtuOutcome.TooBig, 1400, 1500, dst, locals);
        Assert.Equal(PathMtuTooBigOrigin.Local, m3b.Origin);
        Assert.Contains("no-reply error 11009", m3b.Detail);

        // 4. Returned address equal to destination is not distinct.
        var r4 = WindowsIcmpTransport.MapWindowsStatus(11009, "1.1.1.1", "1.1.1.1", 12, 12.0, 12.0, 0);
        var m4 = PathMtuEngine.ResolveTryMetadata(r4, PathMtuOutcome.TooBig, 1400, 1500, dst, locals);
        Assert.Equal(PathMtuTooBigOrigin.Unknown, m4.Origin);
        Assert.Null(m4.ReplyAddress);

        // 5. Distinct router even at 0.4 ms -> Path.
        var r5 = WindowsIcmpTransport.MapWindowsStatus(11009, "10.0.0.1", "10.0.0.1", 0, 0.4, 0.4, 64);
        var m5 = PathMtuEngine.ResolveTryMetadata(r5, PathMtuOutcome.TooBig, 1400, 1500, dst, locals);
        Assert.Equal(PathMtuTooBigOrigin.Path, m5.Origin);
        Assert.Equal("10.0.0.1", m5.ReplyAddress);
        Assert.Contains("distinct responder 10.0.0.1", m5.Detail);
    }

    [WindowsFact]
    public async Task PR16_U27_Windows_echo_and_trace_to_loopback_preserve_addresses()
    {
        var echo = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1 }).RunAsync();
        Assert.Equal(NetworkJobStatus.Success, echo.Status);
        Assert.Equal("127.0.0.1", echo.Replies[0].Address);

        var trace = await NetworkHelper.Trace("127.0.0.1", new IcmpTraceOptions { MaxHops = 2, ProbesPerHop = 1, ResolveNames = false }).RunAsync();
        Assert.Equal(NetworkJobStatus.Success, trace.Status);
        Assert.Contains(trace.Hops, h => h.Address == "127.0.0.1");
    }

    [Fact]
    public void PR16_U28_Linux_MessageSize_uses_error_queue_when_present_else_send_Local_receive_Unknown()
    {
        var eqPath = new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "192.0.2.1", 3, 3.0, 0, false, true, false, "FragmentationNeeded(mtu=1400)")
        {
            TooBigOrigin = PathMtuTooBigOrigin.Path,
            ReplyAddress = "192.0.2.1"
        };

        var withEq = LinuxIcmpTransport.MapMessageSizeError(isSend: true, eqPath, "1.1.1.1", TimeSpan.FromMilliseconds(3));
        Assert.Equal(PathMtuTooBigOrigin.Path, withEq.TooBigOrigin);
        Assert.Equal("192.0.2.1", withEq.ReplyAddress);

        var sendOnly = LinuxIcmpTransport.MapMessageSizeError(isSend: true, null, "1.1.1.1", TimeSpan.FromMilliseconds(0.2));
        Assert.Equal(PathMtuTooBigOrigin.Local, sendOnly.TooBigOrigin);

        var recvOnly = LinuxIcmpTransport.MapMessageSizeError(isSend: false, null, "1.1.1.1", TimeSpan.FromMilliseconds(2));
        Assert.Equal(PathMtuTooBigOrigin.Unknown, recvOnly.TooBigOrigin);
    }

    [Fact]
    public async Task PR16_U29_Forbidden_first_probe_forwards_all_four_option_combinations()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var forbidden = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, req.Destination.ToString(), 0, 0, 0, false, false, true, "Forbidden"));
        using var _t = IcmpTransportFactory.UseForTests(forbidden);

        foreach (var cap in new[] { false, true })
        foreach (var maxFirst in new[] { false, true })
        {
            var expected = new PathMtuResult("elev-1", "192.0.2.1", "192.0.2.1", NetworkJobStatus.Success, 1472, true, [])
            {
                Mtu = 1500,
                AdapterMtu = 1500,
                RequestedMaxPayload = 8972,
                EffectiveMaxPayload = 1472
            };
            var provider = new FakeElevationProvider(enabled: true, _ => Task.FromResult(expected));
            using var _reg = NetworkElevation.Attach(provider);

            var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
            {
                MaxPayload = 8972,
                LimitToAdapterMtu = cap,
                StartWithMaxPayload = maxFirst
            }).RunAsync();

            Assert.Single(provider.Received);
            Assert.Equal(cap, provider.Received[0].LimitToAdapterMtu);
            Assert.Equal(maxFirst, provider.Received[0].StartWithMaxPayload);
            Assert.Equal(1500, res.AdapterMtu);
            Assert.Equal(8972, res.RequestedMaxPayload);
            Assert.Equal(1472, res.EffectiveMaxPayload);
        }
    }

    [Fact]
    public async Task PR16_U32_Elevated_forwarding_subtracts_used_probes_and_elapsed_time()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var forbidden = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, req.Destination.ToString(), 0, 0, 0, false, false, true, "Forbidden"));
        using var _t = IcmpTransportFactory.UseForTests(forbidden);

        var okResult = new PathMtuResult("e", "192.0.2.1", "192.0.2.1", NetworkJobStatus.Success, 1472, true, []);

        // MaxProbes 64 -> forwarded 63.
        var p64 = new FakeElevationProvider(true, _ => Task.FromResult(okResult));
        using (NetworkElevation.Attach(p64))
        {
            await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MaxProbes = 64 }).RunAsync();
            Assert.Single(p64.Received);
            Assert.Equal(63, p64.Received[0].MaxProbes);
            Assert.True(p64.Received[0].MaxDurationMs <= 60_000);
        }

        // MaxProbes 2 -> forwarded 1.
        var p2 = new FakeElevationProvider(true, _ => Task.FromResult(okResult));
        using (NetworkElevation.Attach(p2))
        {
            await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MaxProbes = 2 }).RunAsync();
            Assert.Single(p2.Received);
            Assert.Equal(1, p2.Received[0].MaxProbes);
        }

        // MaxProbes 1 -> provider not called, LimitReached = MaxProbes.
        var p1 = new FakeElevationProvider(true, _ => Task.FromResult(okResult));
        using (NetworkElevation.Attach(p1))
        {
            var r = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MaxProbes = 1 }).RunAsync();
            Assert.Empty(p1.Received);
            Assert.Equal("MaxProbes", r.LimitReached);
        }

        // Remaining duration < 100 ms -> provider not called, LimitReached = MaxDuration.
        var pShort = new FakeElevationProvider(true, _ => Task.FromResult(okResult));
        using (NetworkElevation.Attach(pShort))
        {
            var r = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MaxDuration = TimeSpan.FromMilliseconds(50) }).RunAsync();
            Assert.Empty(pShort.Received);
            Assert.Equal("MaxDuration", r.LimitReached);
        }
    }

    [Fact]
    public async Task PR16_U33_Caller_and_elevated_search_share_one_MaxProbes_budget()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var totalProbes = 0;
        var elevated = false;
        var transport = new FakeIcmpTransport(req =>
        {
            totalProbes++;
            if (!elevated)
                return new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, req.Destination.ToString(), 0, 0, 0, false, false, true, "Forbidden");
            return req.Payload.Length <= 500
                ? new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null)
                : new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, req.Destination.ToString(), 1, 1.0, 0, false, true, false, "PacketTooBig");
        });
        using var _t = IcmpTransportFactory.UseForTests(transport);

        var provider = new FakeElevationProvider(true, async req =>
        {
            elevated = true;
            var opts = new PathMtuOptions
            {
                MinPayload = req.MinPayload,
                MaxPayload = req.MaxPayload,
                MaxProbes = req.MaxProbes,
                MaxDuration = TimeSpan.FromMilliseconds(req.MaxDurationMs),
                LimitToAdapterMtu = req.LimitToAdapterMtu ?? false,
                StartWithMaxPayload = req.StartWithMaxPayload ?? false
            };
            return await NetworkHelper.PathMtu(req.Target, opts).RunAsync();
        });
        using var _reg = NetworkElevation.Attach(provider);

        var res = await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions
        {
            MinPayload = 1,
            MaxPayload = 1472,
            MaxProbes = 4,
            StartWithMaxPayload = true
        }).RunAsync();

        Assert.True(totalProbes <= 4, $"Expected at most 4 combined probes, saw {totalProbes}.");
        Assert.Equal("MaxProbes", res.LimitReached);
    }

    [Fact]
    public async Task PR16_U34_Other_engines_unchanged_no_Process_Start_and_no_Elevated_reference()
    {
        var fake = new FakeIcmpTransport(req =>
            new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var echo = await NetworkHelper.IcmpEcho("127.0.0.1", new IcmpEchoOptions { Count = 1 }).RunAsync();
        Assert.Equal(NetworkJobStatus.Success, echo.Status);

        var trace = await NetworkHelper.Trace("127.0.0.1", new IcmpTraceOptions { MaxHops = 2, ProbesPerHop = 1, ResolveNames = false }).RunAsync();
        Assert.Equal(NetworkJobStatus.Success, trace.Status);

        var pathping = await NetworkHelper.Pathping("127.0.0.1", new PathpingOptions { MaxHops = 2, ProbesPerHop = 1, SamplesPerHop = 1, SampleInterval = TimeSpan.Zero, ResolveNames = false }).RunAsync();
        Assert.Equal(NetworkJobStatus.Success, pathping.Status);

        var repoRoot = FindRepoRoot();
        var netDir = Path.Combine(repoRoot, "Helpers", "Network", "Vestigium.Helpers.Network");
        foreach (var file in new[] { "EgressTypes.cs", "EgressLookup.cs", "PathMtuTypes.cs", "PathMtuEngine.cs" })
        {
            var src = File.ReadAllText(Path.Combine(netDir, file));
            Assert.DoesNotContain("Process.Start", src);
        }

        var csproj = File.ReadAllText(Path.Combine(netDir, "Vestigium.Helpers.Network.csproj"));
        Assert.DoesNotContain("Vestigium.Helpers.Network.Elevated.csproj", csproj);
    }

    [Fact]
    public void PR16_U35_Project_files_have_2_5_0_1_3_0_MIT_and_release_notes()
    {
        var repoRoot = FindRepoRoot();
        var netProj = File.ReadAllText(Path.Combine(repoRoot, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj"));
        var elevProj = File.ReadAllText(Path.Combine(repoRoot, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj"));
        var hostProj = File.ReadAllText(Path.Combine(repoRoot, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "Vestigium.Helpers.Network.Elevated.Host.csproj"));

        Assert.Contains("<Version>2.11.0</Version>", netProj);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", netProj);
        Assert.Contains("<PackageReleaseNotes>", netProj);

        Assert.Contains("<Version>1.7.0</Version>", elevProj);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", elevProj);
        Assert.Contains("<PackageReleaseNotes>", elevProj);

        Assert.Contains("<Version>1.7.0</Version>", hostProj);
    }

    [Fact]
    public void PR16_U36_2_2_0_constructors_and_deconstructions_remain_compatible()
    {
        var t = new PathMtuTry(1472, true, PathMtuOutcome.Passed, IcmpEchoStatus.Success, 1);
        var (payload, passed, outcome, status, rtt) = t;
        Assert.Equal(1472, payload);
        Assert.True(passed);
        Assert.Equal(PathMtuOutcome.Passed, outcome);
        Assert.Equal(IcmpEchoStatus.Success, status);
        Assert.Equal(1, rtt);

        var r = new PathMtuResult("j", "1.1.1.1", "1.1.1.1", NetworkJobStatus.Success, 1472, true, [t]);
        var (jobId, target, resolved, jobStatus, largest, hitCeiling, tries) = r;
        Assert.Equal("j", jobId);
        Assert.Equal("1.1.1.1", target);
        Assert.Equal("1.1.1.1", resolved);
        Assert.Equal(NetworkJobStatus.Success, jobStatus);
        Assert.Equal(1472, largest);
        Assert.True(hitCeiling);
        Assert.Single(tries);

        var req = new PathMtuElevationRequest("1.1.1.1", 2000, 1, 1472, false, 0, null, RouteFamily.All, 60000, 64);
        var (rt, rto, rmin, rmax, rexp, rif, rsrc, rfam, rdur, rpr) = req;
        Assert.Equal("1.1.1.1", rt);
        Assert.Equal(64, rpr);
        Assert.Null(req.LimitToAdapterMtu);
        Assert.Null(req.StartWithMaxPayload);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Vestigium.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Vestigium.slnx.");
    }
}
