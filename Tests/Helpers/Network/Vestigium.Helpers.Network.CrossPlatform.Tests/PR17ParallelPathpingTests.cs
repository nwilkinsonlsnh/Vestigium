using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR17ParallelPathpingTests : IDisposable
{
    private readonly SharedNetworkStateSnapshot _sharedState = new();

    public void Dispose() => _sharedState.RestoreAndVerify();

    [Fact]
    public void PR17_U01_ParallelHops_defaults_and_range()
    {
        Assert.Equal(10, new PathpingOptions().ParallelHops);
        Assert.Equal(1, new IcmpTraceOptions().ParallelHops);

        foreach (var value in new[] { 1, 10, 30 })
        {
            var job = NetworkHelper.Pathping("192.0.2.1", new PathpingOptions { ParallelHops = value });
            Assert.NotNull(job);
        }

        foreach (var value in new[] { 0, -1, 31 })
        {
            var fake = new RouteTransport(4);
            using var _t = IcmpTransportFactory.UseForTests(fake);
            var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
                NetworkHelper.Pathping("192.0.2.1", new PathpingOptions { ParallelHops = value }));
            Assert.Equal("ParallelHops", ex.ParamName);
            Assert.Equal(0, fake.Total);
        }
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(3, 3)]
    [InlineData(1, 1)]
    public async Task PR17_U02_Discovery_uses_ParallelHops(int? parallel, int expectedWidth)
    {
        var fake = new RouteTransport(12) { HoldDiscovery = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var walk = new List<int>();
        var options = new PathpingOptions
        {
            MaxHops = 12,
            ProbesPerHop = 1,
            SamplesPerHop = 1,
            SampleInterval = TimeSpan.Zero,
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false,
            OnWalkHop = hop => walk.Add(hop.Ttl)
        };
        if (parallel is { } value)
            options.ParallelHops = value;

        var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync();
        await fake.WaitForDiscoveryAsync(expectedWidth);
        await Task.Delay(30);
        Assert.Equal(expectedWidth, fake.MaxDiscovery);
        fake.ReleaseDiscovery();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(fake.MaxDiscovery <= expectedWidth);
        Assert.Equal(Enumerable.Range(1, 12), walk);
        Assert.Equal(12, result.Hops.Count);
    }

    [Fact]
    public async Task PR17_U03_Default_sampling_runs_ten_hops_at_once()
    {
        var fake = new RouteTransport(12) { HoldSamples = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var run = NetworkHelper.Pathping("198.51.100.20", Options(samples: 2)).RunAsync();
        await fake.WaitForSamplesAsync(10);
        await Task.Delay(30);
        Assert.Equal(10, fake.MaxSampleHops);

        fake.ReleaseOneSampleHop(1);
        await fake.WaitForSampleHopAsync(11);
        Assert.Equal(10, fake.MaxSampleHops);
        fake.ReleaseSamples();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(12, result.Hops.Count);
        Assert.All(result.Hops, hop => Assert.Equal(2, hop.Samples));
    }

    [Fact]
    public async Task PR17_U04_ParallelHops_one_samples_one_hop_at_a_time()
    {
        var fake = new RouteTransport(4) { HoldSamples = true, HoldDiscovery = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var options = Options(samples: 1);
        options.ParallelHops = 1;
        options.MaxHops = 4;
        var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync();
        await fake.WaitForDiscoveryAsync(1);
        await Task.Delay(20);
        Assert.Equal(1, fake.MaxDiscovery);
        fake.ReleaseDiscovery();
        await fake.WaitForSamplesAsync(1);
        await Task.Delay(20);
        Assert.Equal(1, fake.MaxSampleHops);
        fake.ReleaseSamples();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([1, 2, 3, 4], result.Hops.Select(h => h.Ttl));
        Assert.Equal(1, fake.MaxSampleHops);
    }

    [Fact]
    public async Task PR17_U05_Default_interval_keeps_about_200_ms_per_hop()
    {
        var fake = new RouteTransport(10);
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var reported = new List<long>();
        var options = Options(samples: 10);
        options.SampleInterval = TimeSpan.FromMilliseconds(200);
        options.OnHop = _ => reported.Add(Stopwatch.GetTimestamp());
        var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(10, result.Hops.Count);
        var first = fake.FirstSampleAt;
        var last = reported[^1];
        var elapsed = Stopwatch.GetElapsedTime(first, last);
        Assert.True(elapsed >= TimeSpan.FromSeconds(1.8), $"Sampling phase was {elapsed.TotalSeconds:0.00}s.");
        Assert.True(elapsed < TimeSpan.FromSeconds(6), $"Sampling phase was {elapsed.TotalSeconds:0.00}s.");

        foreach (var times in fake.SampleStarts.Values)
        {
            Assert.Equal(10, times.Count);
            // Fixed-rate scheduling targets hopStart + i * 200ms (9 intervals = 1800ms total span).
            // A single late timer wake on a busy CI VM can shorten one adjacent gap, so verify the
            // full 9-interval span (~1.8s) and that samples do not fire in a tight burst.
            var span = Stopwatch.GetElapsedTime(times[0], times[^1]);
            Assert.True(span >= TimeSpan.FromMilliseconds(1750), $"Hop sample span was {span.TotalMilliseconds:0} ms.");
            for (var i = 1; i < times.Count; i++)
            {
                var gap = Stopwatch.GetElapsedTime(times[i - 1], times[i]);
                Assert.True(gap >= TimeSpan.FromMilliseconds(50), $"Interval was {gap.TotalMilliseconds:0} ms.");
            }
        }
    }

    [Fact]
    public async Task PR17_U06_Zero_and_custom_sample_intervals()
    {
        var zero = new RouteTransport(3);
        using (IcmpTransportFactory.UseForTests(zero))
        {
            var options = Options(samples: 3);
            options.SampleInterval = TimeSpan.Zero;
            await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            foreach (var times in zero.SampleStarts.Values)
            {
                for (var i = 1; i < times.Count; i++)
                    Assert.True(Stopwatch.GetElapsedTime(times[i - 1], times[i]) < TimeSpan.FromMilliseconds(40));
            }
        }

        var custom = new RouteTransport(3);
        using (IcmpTransportFactory.UseForTests(custom))
        {
            var options = Options(samples: 3);
            options.SampleInterval = TimeSpan.FromMilliseconds(50);
            await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            foreach (var times in custom.SampleStarts.Values)
            {
                Assert.Equal(3, times.Count);
                for (var i = 1; i < times.Count; i++)
                    Assert.True(Stopwatch.GetElapsedTime(times[i - 1], times[i]) >= TimeSpan.FromMilliseconds(35));
            }
        }
    }

    [Fact]
    public async Task PR17_U07_Silent_hop_is_not_sampled_and_reports_stay_ordered()
    {
        var fake = new RouteTransport(5) { SilentHop = 2, ReverseSamples = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var reported = new List<int>();
        var overlaps = 0;
        var inside = 0;
        var progress = new List<int>();
        var options = Options(samples: 1);
        options.OnHop = hop =>
        {
            if (Interlocked.Increment(ref inside) != 1)
                overlaps++;
            reported.Add(hop.Ttl);
            Interlocked.Decrement(ref inside);
        };
        var job = NetworkHelper.Pathping("198.51.100.20", options);
        job.ProgressChanged += (_, p) =>
        {
            if (p.Phase == "Sample" && p.Sequence is { } ttl)
                progress.Add(ttl);
        };
        var result = await job.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.DoesNotContain(2, fake.SampledHops);
        Assert.Equal([1, 2, 3, 4, 5], reported);
        Assert.Equal(reported, result.Hops.Select(h => h.Ttl));
        Assert.Equal([1, 3, 4, 5], progress.OrderBy(t => t));
        Assert.Equal(0, overlaps);
        Assert.Equal(0, result.Hops[1].Samples);
    }

    [Fact]
    public async Task PR17_U08_Link_loss_uses_route_order_and_OnHop_sees_zero()
    {
        var fake = new RouteTransport(3) { ReverseSamples = true, LostSamples = { [1] = 0, [2] = 5, [3] = 2 } };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var callbackLoss = new List<double>();
        var options = Options(samples: 10);
        options.OnHop = hop => callbackLoss.Add(hop.LinkLossPercent);
        var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(callbackLoss, loss => Assert.Equal(0, loss));
        Assert.Equal(50, result.Hops[0].LinkLossPercent);
        Assert.Equal(0, result.Hops[1].LinkLossPercent);
        Assert.Equal(0, result.Hops[2].LinkLossPercent);
    }

    [Fact]
    public async Task PR17_U09_Icmp_sample_sequences_are_unique_and_udp_tcp_still_sample()
    {
        var fake = new RouteTransport(4);
        using (IcmpTransportFactory.UseForTests(fake))
        {
            await NetworkHelper.Pathping("198.51.100.20", Options(samples: 3)).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var sequences = fake.SampleSequences.OrderBy(s => s).ToArray();
            Assert.Equal(sequences.Distinct().Count(), sequences.Length);
            foreach (var hop in new[] { 1, 2, 3, 4 })
                Assert.Equal([hop * 1000 + 1, hop * 1000 + 2, hop * 1000 + 3], fake.SampleSequences.Where(s => s / 1000 == hop).OrderBy(s => s));
        }

        foreach (var protocol in new[] { ProbeProtocol.Udp, ProbeProtocol.Tcp })
        {
            var result = await NetworkHelper.Pathping("127.0.0.1", new PathpingOptions
            {
                Protocol = protocol,
                MaxHops = 2,
                ProbesPerHop = 1,
                SamplesPerHop = 2,
                SampleInterval = TimeSpan.Zero,
                Timeout = TimeSpan.FromMilliseconds(200),
                ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(result.Hops, hop => Assert.True(hop.Samples <= 2));
        }
    }

    [Fact]
    public async Task PR17_U10_Cancel_during_sampling_returns_started_hops_in_order()
    {
        var fake = new RouteTransport(20) { HoldSamples = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        using var cts = new CancellationTokenSource();
        var options = Options(samples: 4);
        options.MaxHops = 20;
        var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync(cts.Token);
        await fake.WaitForSamplesAsync(10);
        cts.Cancel();
        fake.ReleaseSamples();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(NetworkJobStatus.Cancelled, result.Status);
        Assert.Equal(result.Hops.Select(h => h.Ttl).OrderBy(t => t), result.Hops.Select(h => h.Ttl));
        Assert.Equal(result.Hops.Count, result.Hops.Select(h => h.Ttl).Distinct().Count());
        Assert.True(result.Hops.Count >= 10);
        Assert.True(result.Hops.Count < 20);
        Assert.All(result.Hops, hop => Assert.True(hop.Samples <= 4));
    }

    [Fact]
    public async Task PR17_U11_Cancel_during_interval_or_discovery()
    {
        var fake = new RouteTransport(3) { HoldInterval = false };
        using (IcmpTransportFactory.UseForTests(fake))
        {
            using var cts = new CancellationTokenSource();
            var options = Options(samples: 5);
            options.SampleInterval = TimeSpan.FromSeconds(5);
            var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync(cts.Token);
            await fake.WaitForSampleHopAsync(1);
            await Task.Delay(20);
            var sw = Stopwatch.StartNew();
            cts.Cancel();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(NetworkJobStatus.Cancelled, result.Status);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
        }

        var discovery = new RouteTransport(6) { HoldDiscovery = true };
        using (IcmpTransportFactory.UseForTests(discovery))
        {
            using var cts = new CancellationTokenSource();
            var run = NetworkHelper.Pathping("198.51.100.20", Options(samples: 1)).RunAsync(cts.Token);
            await discovery.WaitForDiscoveryAsync(1);
            cts.Cancel();
            discovery.ReleaseDiscovery();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(NetworkJobStatus.Cancelled, result.Status);
        }
    }

    [Fact]
    public async Task PR17_U12_MaxDuration_stops_sampling_and_discovery()
    {
        var fake = new RouteTransport(4) { HoldSamples = true };
        using (IcmpTransportFactory.UseForTests(fake))
        {
            var options = Options(samples: 3);
            options.MaxDuration = TimeSpan.FromMilliseconds(250);
            var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync();
            await fake.WaitForSamplesAsync(1);
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEmpty(result.Hops);
            Assert.Equal(result.Hops.Select(h => h.Ttl).OrderBy(t => t), result.Hops.Select(h => h.Ttl));
        }

        var discovery = new RouteTransport(6) { HoldDiscovery = true };
        using (IcmpTransportFactory.UseForTests(discovery))
        {
            var options = Options(samples: 1);
            options.MaxDuration = TimeSpan.FromMilliseconds(200);
            var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(result.Hops);
        }
    }

    [LinuxFact]
    public async Task PR17_U13_Linux_refusal_without_forwarding_uses_udp()
    {
        var fake = new RouteTransport(2) { ForbidInitial = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        async Task Check(INetworkElevationProvider? provider)
        {
            fake.ResetCounts();
            var options = Options(samples: 1);
            options.Protocol = null;
            options.Timeout = TimeSpan.FromMilliseconds(50);
            options.MaxHops = 2;
            var result = await NetworkHelper.Pathping("127.0.0.1", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(ProbeProtocol.Udp, result.ProbeProtocol);
            Assert.True(result.Walk.ElevationSuggested);
            if (provider is PathpingProvider recorded)
            {
                Assert.Empty(recorded.Pathping);
                Assert.Empty(recorded.Trace);
            }
        }

        await Check(null);

        var disabled = new PathpingProvider(enabled: false, supportsPathping: true);
        using (NetworkElevation.Attach(disabled))
            await Check(disabled);

        var unsupported = new PathpingProvider(enabled: true, supportsPathping: false);
        using (NetworkElevation.Attach(unsupported))
            await Check(unsupported);
    }

    [Fact]
    public async Task PR17_U14_Explicit_protocol_and_forbidden_probes_keep_needs_elevation()
    {
        var fake = new RouteTransport(2) { ForbidDiscovery = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var result = await NetworkHelper.Pathping("198.51.100.20", new PathpingOptions
        {
            Protocol = ProbeProtocol.Icmp,
            MaxHops = 2,
            ProbesPerHop = 1,
            SamplesPerHop = 1,
            SampleInterval = TimeSpan.Zero,
            ResolveNames = false
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ProbeProtocol.Icmp, result.ProbeProtocol);
        Assert.Equal(result.Walk.NeedsElevation, result.NeedsElevation);
    }

    [LinuxFact]
    public async Task PR17_U15_Linux_refusal_forwards_one_pathping_request()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var fake = new RouteTransport(2) { ForbidInitial = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var expected = HelperResult();
        var provider = new PathpingProvider(true, true, _ => Task.FromResult(expected));
        using var _reg = NetworkElevation.Attach(provider);

        var options = Options(samples: 3);
        options.Protocol = null;
        options.ParallelHops = 4;
        options.MaxHops = 6;
        options.ProbesPerHop = 2;
        var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(provider.Pathping);
        Assert.Empty(provider.Trace);
        var sent = provider.Pathping[0];
        Assert.Equal(ProbeProtocol.Icmp, sent.Protocol);
        Assert.Equal(4, sent.ParallelHops);
        Assert.Equal(6, sent.MaxHops);
        Assert.Equal(2, sent.ProbesPerHop);
        Assert.Equal(3, sent.SamplesPerHop);
        Assert.Same(expected, result);
    }

    [Fact]
    public async Task PR17_U16_Elevated_process_or_allowed_icmp_stays_in_process()
    {
        var fake = new RouteTransport(2) { ForbidInitial = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var provider = new PathpingProvider(true, true);
        using var _reg = NetworkElevation.Attach(provider);

        using (NetworkElevation.UseElevationForTests(true))
        {
            var options = Options(samples: 1);
            options.Protocol = null;
            options.Timeout = TimeSpan.FromMilliseconds(50);
            if (OperatingSystem.IsLinux())
                await NetworkHelper.Pathping("127.0.0.1", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(8));
            else
                await NetworkHelper.Pathping("198.51.100.20", Options(samples: 1)).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(provider.Pathping);
        }

        var allowed = new RouteTransport(2);
        using (IcmpTransportFactory.UseForTests(allowed))
        using (NetworkElevation.UseElevationForTests(false))
        {
            await NetworkHelper.Pathping("198.51.100.20", Options(samples: 1)).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(provider.Pathping);
        }
    }

    [LinuxFact]
    public async Task PR17_U17_Forwarded_max_duration_is_remaining_time()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var fake = new RouteTransport(1) { ForbidInitial = true, InitialDelay = TimeSpan.FromMilliseconds(40) };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var provider = new PathpingProvider(true, true, _ => Task.FromResult(HelperResult()));
        using var _reg = NetworkElevation.Attach(provider);
        var options = Options(samples: 1);
        options.Protocol = null;
        options.MaxDuration = TimeSpan.FromSeconds(2);
        await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(provider.Pathping);
        var forwarded = provider.Pathping[0].MaxDurationMs;
        Assert.NotNull(forwarded);
        Assert.InRange(forwarded.Value, 100, 1999);

        provider.Pathping.Clear();
        var shortOptions = Options(samples: 1);
        shortOptions.Protocol = null;
        shortOptions.MaxDuration = TimeSpan.FromMilliseconds(30);
        fake.InitialDelay = TimeSpan.FromMilliseconds(40);
        var timed = await NetworkHelper.Pathping("198.51.100.20", shortOptions).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(provider.Pathping);
        Assert.Equal(NetworkJobStatus.TimedOut, timed.Status);
        Assert.Empty(timed.Hops);
    }

    [LinuxFact]
    public async Task PR17_U18_Forwarded_progress_is_returned_when_cancelled()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var fake = new RouteTransport(2) { ForbidInitial = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        async Task<PathpingResult> Run(bool byDuration)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var provider = new PathpingProvider(true, true, async (_, progress, token) =>
            {
                progress?.Invoke(new IcmpTraceHop(1, "192.0.2.1", []));
                progress?.Invoke(new PathpingHop(1, "192.0.2.1", 1, 1, 0, 0, 0, 1, 1, 1));
                progress?.Invoke(new PathpingHop(2, "192.0.2.2", 1, 0, 1, 100, 0, null, null, null));
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return HelperResult();
            });
            using var _reg = NetworkElevation.Attach(provider);
            using var cts = new CancellationTokenSource();
            var walk = new List<int>();
            var hops = new List<int>();
            var options = Options(samples: 1);
            options.Protocol = null;
            options.OnWalkHop = hop => walk.Add(hop.Ttl);
            options.OnHop = hop => hops.Add(hop.Ttl);
            if (byDuration)
                options.MaxDuration = TimeSpan.FromMilliseconds(300);
            var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync(cts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!byDuration)
                cts.Cancel();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal([1], walk);
            Assert.Equal([1, 2], hops);
            Assert.Equal([1, 2], result.Hops.Select(h => h.Ttl));
            Assert.True(provider.Cancelled);
            return result;
        }

        var cancelled = await Run(false);
        Assert.Equal(NetworkJobStatus.Cancelled, cancelled.Status);
        var timed = await Run(true);
        Assert.Equal(NetworkJobStatus.TimedOut, timed.Status);
    }

    [Fact]
    public void PR17_U23_Elevation_override_follows_and_restores()
    {
        var provider = new PathpingProvider(true, true);
        using var _reg = NetworkElevation.Attach(provider);
        var real = NetworkElevation.Route(NetworkOperation.Pathping);

        using (NetworkElevation.UseElevationForTests(false))
        {
            Assert.Equal(ElevationRoute.UseProvider, NetworkElevation.Route(NetworkOperation.Pathping));
            using (NetworkElevation.UseElevationForTests(true))
                Assert.Equal(ElevationRoute.RunInProcess, NetworkElevation.Route(NetworkOperation.Pathping));
            Assert.Equal(ElevationRoute.UseProvider, NetworkElevation.Route(NetworkOperation.Pathping));
        }

        Assert.Equal(real, NetworkElevation.Route(NetworkOperation.Pathping));
        Assert.Equal(NetworkElevation.IsProcessElevated(), NetworkHelper.IsElevated);
    }

    [Fact]
    public async Task PR17_U25_Elevated_override_keeps_path_mtu_in_process()
    {
        using var _e = NetworkElevation.UseElevationForTests(true);
        var forbidden = new RouteTransport(1) { ForbidAll = true };
        using var _t = IcmpTransportFactory.UseForTests(forbidden);
        var provider = new PathpingProvider(true, true);
        using var _reg = NetworkElevation.Attach(provider);
        await NetworkHelper.PathMtu("192.0.2.1", new PathMtuOptions { MaxProbes = 2, Timeout = TimeSpan.FromMilliseconds(50) }).RunAsync();
        Assert.Empty(provider.PathMtu);
    }

    [Fact]
    public async Task PR17_U26_OnHop_error_stops_remaining_samples()
    {
        var fake = new RouteTransport(6) { HoldSamples = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var options = Options(samples: 2);
        options.ParallelHops = 3;
        options.OnHop = _ => throw new InvalidOperationException("callback");
        var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync();
        await fake.WaitForSamplesAsync(3);
        fake.ReleaseOneSampleHop(1);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("callback", ex.Message);
        Assert.True(fake.ActiveSamples == 0);
    }

    [Fact]
    public async Task PR17_U29_Loopback_path_ping_reaches_the_target()
    {
        foreach (var target in new[] { "127.0.0.1", "::1" })
        {
            var result = await NetworkHelper.Pathping(target, new PathpingOptions
            {
                SamplesPerHop = 2,
                SampleInterval = TimeSpan.Zero,
                ResolveNames = false,
                Timeout = TimeSpan.FromMilliseconds(500)
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (result.Walk.ElevationSuggested && result.Hops.All(h => h.Received == 0))
                continue;
            Assert.True(result.Reached);
            Assert.Single(result.Hops);
            Assert.Equal(2, result.Hops[0].Samples);
        }
    }

    private static PathpingOptions Options(int samples) => new()
    {
        MaxHops = 12,
        ProbesPerHop = 1,
        SamplesPerHop = samples,
        SampleInterval = TimeSpan.Zero,
        Protocol = ProbeProtocol.Icmp,
        ResolveNames = false
    };

    private static PathpingResult HelperResult()
    {
        var walk = new IcmpTraceResult("helper", "198.51.100.20", "198.51.100.20", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, 1, []);
        return new PathpingResult("helper", "198.51.100.20", "198.51.100.20", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, walk, []);
    }

    private sealed class RouteTransport : IIcmpTransport
    {
        private readonly int _length;
        private readonly object _gate = new();
        private readonly TaskCompletionSource _discoveryRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _sampleRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<int, TaskCompletionSource> _hopRelease = new();
        private int _discoveryActive;
        private int _sampleActive;
        private readonly Dictionary<int, int> _hopSamplesActive = new();

        public RouteTransport(int length) => _length = length;

        public bool HoldDiscovery { get; set; }
        public bool HoldSamples { get; set; }
        public bool HoldInterval { get; set; }
        public bool ReverseSamples { get; set; }
        public bool ForbidInitial { get; set; }
        public bool ForbidDiscovery { get; set; }
        public bool ForbidAll { get; set; }
        public int? SilentHop { get; set; }
        public TimeSpan InitialDelay { get; set; }
        public Dictionary<int, int> LostSamples { get; } = new();
        public int MaxDiscovery { get; private set; }
        public int MaxSampleHops { get; private set; }
        public int MaxSamplesPerHopAtOnce { get; private set; }
        public int Total { get; private set; }
        public int ActiveSamples => _sampleActive;
        public long FirstSampleAt { get; private set; }
        public ConcurrentDictionary<int, int> SampleCounts { get; } = new();
        public ConcurrentDictionary<int, List<long>> SampleStarts { get; } = new();
        public ConcurrentBag<int> SampleSequences { get; } = new();
        public ConcurrentBag<int> SampledHops { get; } = new();

        public void ResetCounts()
        {
            Total = 0;
        }

        public void ReleaseDiscovery() => _discoveryRelease.TrySetResult();
        public void ReleaseSamples() => _sampleRelease.TrySetResult();

        public void ReleaseOneSampleHop(int hop)
        {
            lock (_gate)
                HopGate(hop).TrySetResult();
        }

        public async Task WaitForDiscoveryAsync(int count)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (_discoveryActive >= count)
                    return;
                await Task.Delay(5);
            }
            throw new TimeoutException($"Discovery concurrency stayed at {_discoveryActive}, expected {count}.");
        }

        public async Task WaitForSamplesAsync(int hops)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (ActiveSampleHops() >= hops)
                    return;
                await Task.Delay(5);
            }
            throw new TimeoutException($"Sampling hops stayed at {ActiveSampleHops()}, expected {hops}.");
        }

        public async Task WaitForSampleHopAsync(int hop)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (SampleCounts.ContainsKey(hop))
                    return;
                await Task.Delay(5);
            }
            throw new TimeoutException($"Hop {hop} did not start sampling.");
        }

        public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _totalHolder.Value);
            Total = _totalHolder.Value;
            if (ForbidAll)
                return Reply(IcmpEchoStatus.ProtocolForbidden, request, true);

            var sample = request.Ttl == 128 && request.Sequence >= 1000;
            var initial = !sample && request.Sequence == 1 && request.Ttl == 1;
            if (initial && InitialDelay > TimeSpan.Zero)
                await Task.Delay(InitialDelay, token);
            if (initial && ForbidInitial)
                return Reply(IcmpEchoStatus.ProtocolForbidden, request, true);

            if (sample)
                return await SampleAsync(request, token);

            return await DiscoverAsync(request, token);
        }

        private readonly StrongBox _totalHolder = new();

        private async Task<IcmpProbeReply> DiscoverAsync(IcmpProbeRequest request, CancellationToken token)
        {
            if (ForbidDiscovery)
                return Reply(IcmpEchoStatus.ProtocolForbidden, request, true);

            var active = Interlocked.Increment(ref _discoveryActive);
            lock (_gate)
                MaxDiscovery = Math.Max(MaxDiscovery, active);
            try
            {
                if (HoldDiscovery)
                    await _discoveryRelease.Task.WaitAsync(token);
                if (SilentHop == request.Ttl)
                    return Reply(IcmpEchoStatus.TimedOut, request, false, null);
                if (request.Ttl >= _length)
                    return Reply(IcmpEchoStatus.Success, request, false, request.Destination.ToString());
                return Reply(IcmpEchoStatus.TtlExpired, request, false, $"192.0.2.{request.Ttl}");
            }
            finally
            {
                Interlocked.Decrement(ref _discoveryActive);
            }
        }

        private async Task<IcmpProbeReply> SampleAsync(IcmpProbeRequest request, CancellationToken token)
        {
            var hop = request.Sequence / 1000;
            var index = request.Sequence % 1000;
            SampleSequences.Add(request.Sequence);
            SampledHops.Add(hop);
            SampleCounts.AddOrUpdate(hop, 1, (_, n) => n + 1);
            var starts = SampleStarts.GetOrAdd(hop, _ => []);
            lock (starts)
                starts.Add(Stopwatch.GetTimestamp());
            if (FirstSampleAt == 0)
                FirstSampleAt = Stopwatch.GetTimestamp();

            Interlocked.Increment(ref _sampleActive);
            int hopActive;
            lock (_gate)
            {
                hopActive = _hopSamplesActive.GetValueOrDefault(hop) + 1;
                _hopSamplesActive[hop] = hopActive;
                MaxSamplesPerHopAtOnce = Math.Max(MaxSamplesPerHopAtOnce, hopActive);
                MaxSampleHops = Math.Max(MaxSampleHops, ActiveSampleHops());
            }

            try
            {
                if (ReverseSamples)
                    await Task.Delay(Math.Max(0, 30 - hop * 4), token);
                if (HoldSamples)
                {
                    var hopGate = HopGate(hop);
                    await Task.WhenAny(_sampleRelease.Task, hopGate.Task).WaitAsync(token);
                }

                if (LostSamples.TryGetValue(hop, out var lost) && index <= lost)
                    return Reply(IcmpEchoStatus.TimedOut, request, false, null);
                return Reply(IcmpEchoStatus.Success, request, false, request.Destination.ToString());
            }
            finally
            {
                Interlocked.Decrement(ref _sampleActive);
                lock (_gate)
                    _hopSamplesActive[hop] = Math.Max(0, _hopSamplesActive.GetValueOrDefault(hop) - 1);
            }
        }

        private TaskCompletionSource HopGate(int hop)
        {
            lock (_gate)
            {
                if (!_hopRelease.TryGetValue(hop, out var gate))
                {
                    gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _hopRelease[hop] = gate;
                }
                return gate;
            }
        }

        private int ActiveSampleHops()
        {
            lock (_gate)
                return _hopSamplesActive.Count(pair => pair.Value > 0);
        }

        private static IcmpProbeReply Reply(IcmpEchoStatus status, IcmpProbeRequest request, bool elevation, string? address = "")
            => new(status, address == "" ? request.Destination.ToString() : address, 1, 1.0, 64, false, false, elevation, null);

        private sealed class StrongBox
        {
            public int Value;
        }
    }

    private sealed class PathpingProvider : INetworkElevationProvider
    {
        private readonly Func<PathpingElevationRequest, Action<object>?, CancellationToken, Task<PathpingResult>>? _handler;

        public PathpingProvider(bool enabled, bool supportsPathping, Func<PathpingElevationRequest, Task<PathpingResult>>? handler = null)
        {
            IsEnabled = enabled;
            if (handler is not null)
                _handler = (req, _, _) => handler(req);
            var ops = new HashSet<NetworkOperation> { NetworkOperation.Trace, NetworkOperation.PathMtu };
            if (supportsPathping)
                ops.Add(NetworkOperation.Pathping);
            SupportedOperations = ops;
        }

        public PathpingProvider(bool enabled, bool supportsPathping, Func<PathpingElevationRequest, Action<object>?, CancellationToken, Task<PathpingResult>> handler)
            : this(enabled, supportsPathping)
        {
            _handler = handler;
        }

        public bool IsEnabled { get; }
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; }
        public List<PathpingElevationRequest> Pathping { get; } = [];
        public List<TraceElevationRequest> Trace { get; } = [];
        public List<PathMtuElevationRequest> PathMtu { get; } = [];
        public bool Cancelled { get; private set; }

        public async Task<TResult> ExecuteAsync<TRequest, TResult>(
            NetworkOperation operation,
            TRequest request,
            Action<object>? onProgress,
            CancellationToken cancellationToken)
        {
            if (request is PathpingElevationRequest pathping)
            {
                Pathping.Add(pathping);
                try
                {
                    var result = _handler is null ? HelperResult() : await _handler(pathping, onProgress, cancellationToken);
                    return (TResult)(object)result;
                }
                catch (OperationCanceledException)
                {
                    Cancelled = true;
                    throw;
                }
            }

            if (request is TraceElevationRequest trace)
            {
                Trace.Add(trace);
                throw new NotSupportedException("Trace");
            }

            if (request is PathMtuElevationRequest mtu)
            {
                PathMtu.Add(mtu);
                return (TResult)(object)new PathMtuResult("e", "192.0.2.1", "192.0.2.1", NetworkJobStatus.Success, 1472, true, []);
            }

            throw new NotSupportedException(operation.ToString());
        }
    }
}
