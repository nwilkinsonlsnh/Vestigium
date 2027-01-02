using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR19PathpingSamplesLinkLossTests : IDisposable
{
    public void Dispose() { }

    [Fact]
    public async Task PR19_U01_Ordered_per_sample_details_match_replies_and_are_read_only()
    {
        var fake = new ScriptedPathpingTransport(2, (hop, i, req, ct) =>
        {
            // Return out of order (higher i finishes faster)
            var delayMs = (11 - i) * 5;
            if (hop == 1 && i is 3 or 7)
                return Delayed(delayMs, new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut"), ct);
            if (hop == 2 && i == 5)
                return Delayed(delayMs, new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, req.Destination.ToString(), 0, 0, 0, false, false, false, "Unreachable"), ct);
            var rtt = hop * 10.0 + i * 0.25;
            return Delayed(delayMs, new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), (long)rtt, rtt, 64, false, false, false, null), ct);
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var opts = new PathpingOptions
        {
            MaxHops = 2,
            ProbesPerHop = 1,
            SamplesPerHop = 10,
            SampleInterval = TimeSpan.FromMilliseconds(5),
            Timeout = TimeSpan.FromSeconds(1),
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false
        };

        var result = await NetworkHelper.Pathping("198.51.100.2", opts).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, result.Hops.Count);

        foreach (var hop in result.Hops)
        {
            Assert.Equal(10, hop.Samples);
            Assert.Equal(10, hop.SampleDetails.Count);
            Assert.Equal(Enumerable.Range(1, 10).Select(i => hop.Ttl * 1000 + i), hop.SampleDetails.Select(s => s.Sequence));
            for (var k = 1; k < hop.SampleDetails.Count; k++)
                Assert.True(hop.SampleDetails[k].SentOffsetMs >= hop.SampleDetails[k - 1].SentOffsetMs);
            Assert.All(hop.SampleDetails, s => Assert.True(s.SentOffsetMs >= 0));

            Assert.Equal(hop.Received, hop.SampleDetails.Count(s => !s.Lost));
            Assert.Equal(hop.Lost, hop.SampleDetails.Count(s => s.Lost));
            Assert.All(hop.SampleDetails.Where(s => !s.Lost), s => Assert.NotNull(s.RoundtripMs));
            Assert.All(hop.SampleDetails.Where(s => s.Lost), s => Assert.Null(s.RoundtripMs));

            // Read-only collection check
            Assert.Throws<NotSupportedException>(() => ((IList<PathpingSample>)hop.SampleDetails).Add(hop.SampleDetails[0]));
        }

        Assert.Equal(PathpingSampleStatus.TimedOut, result.Hops[0].SampleDetails[2].Status);
        Assert.Equal(PathpingSampleStatus.TimedOut, result.Hops[0].SampleDetails[6].Status);
        Assert.Equal(PathpingSampleStatus.DestinationUnreachable, result.Hops[1].SampleDetails[4].Status);

        // Mutating source list after construction does not mutate hop.SampleDetails
        var src = new List<PathpingSample> { new(1001, 1.0, 2.5, PathpingSampleStatus.Success) };
        var hCopy = new PathpingHop(1, "198.51.100.1", 1, 1, 0, 0, null, 2, 2, 2) { SampleDetails = src };
        src.Clear();
        Assert.Single(hCopy.SampleDetails);
    }

    [Fact]
    public void PR19_U02_Udp_and_tcp_sample_status_mapping()
    {
        Assert.Equal(PathpingSampleStatus.Success, PathpingEngine.MapSampleStatus(IcmpEchoStatus.Success, acceptTtlExpired: true));
        Assert.Equal(PathpingSampleStatus.Success, PathpingEngine.MapSampleStatus(IcmpEchoStatus.TtlExpired, acceptTtlExpired: true));
        Assert.Equal(PathpingSampleStatus.Failed, PathpingEngine.MapSampleStatus(IcmpEchoStatus.TtlExpired, acceptTtlExpired: false));
        Assert.Equal(PathpingSampleStatus.TimedOut, PathpingEngine.MapSampleStatus(IcmpEchoStatus.TimedOut, acceptTtlExpired: true));
        Assert.Equal(PathpingSampleStatus.ProtocolForbidden, PathpingEngine.MapSampleStatus(IcmpEchoStatus.ProtocolForbidden, acceptTtlExpired: true));
        Assert.Equal(PathpingSampleStatus.DestinationUnreachable, PathpingEngine.MapSampleStatus(IcmpEchoStatus.DestinationUnreachable, acceptTtlExpired: true));
        Assert.Equal(PathpingSampleStatus.Failed, PathpingEngine.MapSampleStatus(IcmpEchoStatus.Failed, acceptTtlExpired: true));
    }

    [Fact]
    public async Task PR19_U03_Silent_discovery_hop_has_empty_samples_and_cancel_counts_only_sent()
    {
        var fake = new ScriptedPathpingTransport(2, (hop, i, req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null)))
        {
            SilentDiscoveryHops = { 1 }
        };
        using (IcmpTransportFactory.UseForTests(fake))
        {
            var res = await NetworkHelper.Pathping("198.51.100.2", new PathpingOptions
            {
                MaxHops = 2,
                ProbesPerHop = 1,
                SamplesPerHop = 3,
                SampleInterval = TimeSpan.FromMilliseconds(1),
                Protocol = ProbeProtocol.Icmp,
                ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(res.Hops[0].SampleDetails);
            Assert.Equal(3, res.Hops[1].SampleDetails.Count);
        }

        // Cancel while samples are outstanding
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelFake = new ScriptedPathpingTransport(1, async (hop, i, req, ct) =>
        {
            if (i <= 2)
                return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null);
            gate.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
        });
        using (IcmpTransportFactory.UseForTests(cancelFake))
        {
            using var cts = new CancellationTokenSource();
            var task = NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
            {
                MaxHops = 1,
                ProbesPerHop = 1,
                SamplesPerHop = 10,
                SampleInterval = TimeSpan.FromMilliseconds(5),
                Timeout = TimeSpan.FromSeconds(5),
                Protocol = ProbeProtocol.Icmp,
                ResolveNames = false
            }).RunAsync(cts.Token);

            await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            var res = await task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(NetworkJobStatus.Cancelled, res.Status);
            var h = Assert.Single(res.Hops);
            Assert.Equal(h.Samples, h.SampleDetails.Count);
            Assert.Equal(h.Received, h.SampleDetails.Count(s => !s.Lost));
            Assert.Equal(h.Lost, h.SampleDetails.Count(s => s.Lost));
        }
    }

    [Fact]
    public async Task PR19_U04_Sample_limit_is_1000_and_sequences_stay_unique()
    {
        foreach (var valid in new[] { 1, 100, 101, 1000 })
        {
            var job = NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
            {
                SamplesPerHop = valid,
                SampleInterval = valid > 1 ? TimeSpan.FromMilliseconds(1) : TimeSpan.Zero
            });
            Assert.Equal("pathping", job.Kind);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkHelper.Pathping("198.51.100.1", new PathpingOptions { SamplesPerHop = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkHelper.Pathping("198.51.100.1", new PathpingOptions { SamplesPerHop = 1001 }));

        var fake = new ScriptedPathpingTransport(2, (hop, i, req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null)));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var res = await NetworkHelper.Pathping("198.51.100.2", new PathpingOptions
        {
            MaxHops = 2,
            ProbesPerHop = 1,
            SamplesPerHop = 1000,
            SampleInterval = TimeSpan.FromMilliseconds(1),
            Timeout = TimeSpan.FromSeconds(2),
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(2, res.Hops.Count);
        Assert.Equal(1000, res.Hops[0].SampleDetails.Count);
        Assert.Equal(1000, res.Hops[1].SampleDetails.Count);
        var allSeq = res.Hops.SelectMany(h => h.SampleDetails.Select(s => s.Sequence)).ToList();
        Assert.Equal(2000, allSeq.Distinct().Count());
    }

    [Fact]
    public async Task PR19_U06_Fractional_interval_30_over_1s_answered_and_lost()
    {
        var interval = TimeSpan.FromSeconds(1) / 30;
        var timeout = TimeSpan.FromMilliseconds(300);

        // Answered
        var ansFake = new ScriptedPathpingTransport(1, (hop, i, req, ct) =>
            Delayed(10, new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 10, 10.0, 64, false, false, false, null), ct));
        using (IcmpTransportFactory.UseForTests(ansFake))
        {
            var res = await NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
            {
                MaxHops = 1, ProbesPerHop = 1, SamplesPerHop = 30, SampleInterval = interval, Timeout = timeout,
                Protocol = ProbeProtocol.Icmp, ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var h = Assert.Single(res.Hops);
            Assert.Equal(30, h.SampleDetails.Count);
            Assert.NotNull(h.SampleSpan);
            Assert.True(h.SampleSpan!.Value >= TimeSpan.FromMilliseconds(950), $"SampleSpan too short: {h.SampleSpan}");
            Assert.NotNull(res.SamplingElapsed);
            Assert.True(res.SamplingElapsed!.Value >= TimeSpan.FromMilliseconds(950) && res.SamplingElapsed.Value < TimeSpan.FromMilliseconds(2200),
                $"Answered SamplingElapsed out of range: {res.SamplingElapsed}");
        }

        // Lost
        var lostFake = new ScriptedPathpingTransport(1, (hop, i, req, ct) =>
            Delayed((int)timeout.TotalMilliseconds, new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut"), ct));
        using (IcmpTransportFactory.UseForTests(lostFake))
        {
            var res = await NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
            {
                MaxHops = 1, ProbesPerHop = 1, SamplesPerHop = 30, SampleInterval = interval, Timeout = timeout,
                Protocol = ProbeProtocol.Icmp, ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var h = Assert.Single(res.Hops);
            Assert.Equal(30, h.SampleDetails.Count);
            Assert.Equal(30, h.Lost);
            Assert.NotNull(res.SamplingElapsed);
            Assert.True(res.SamplingElapsed!.Value >= TimeSpan.FromMilliseconds(1230) && res.SamplingElapsed.Value < TimeSpan.FromMilliseconds(2600),
                $"Lost SamplingElapsed out of range: {res.SamplingElapsed}");
        }
    }

    [Fact]
    public void PR19_U07_Interval_acceptance_and_negative_rejection()
    {
        foreach (var ts in new[] { TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1.5), TimeSpan.FromSeconds(1) / 30 })
        {
            var job = NetworkHelper.Pathping("198.51.100.1", new PathpingOptions { SamplesPerHop = 2, SampleInterval = ts });
            Assert.Equal("pathping", job.Kind);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NetworkHelper.Pathping("198.51.100.1", new PathpingOptions { SamplesPerHop = 2, SampleInterval = TimeSpan.FromTicks(-1) }));
    }

    [Fact]
    public async Task PR19_U08_Reported_example_link_loss_and_statuses()
    {
        var silentSamples = new HashSet<int> { 2, 7 };
        var fake = new ScriptedPathpingTransport(10, (hop, i, req, ct) =>
        {
            if (silentSamples.Contains(hop))
                return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut"));
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 3, 3.0, 64, false, false, false, null));
        })
        {
            SilentDiscoveryHops = { 3, 4, 5 }
        };
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var cbHops = new List<PathpingHop>();
        var res = await NetworkHelper.Pathping("198.51.100.10", new PathpingOptions
        {
            MaxHops = 10, ProbesPerHop = 1, SamplesPerHop = 10, SampleInterval = TimeSpan.FromMilliseconds(1),
            Timeout = TimeSpan.FromMilliseconds(200), Protocol = ProbeProtocol.Icmp, ResolveNames = false,
            OnHop = h => cbHops.Add(h)
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(10, res.Hops.Count);
        Assert.All(cbHops, h =>
        {
            Assert.Null(h.LinkLossPercent);
            Assert.Equal(PathpingHopStatus.Unknown, h.Status);
            Assert.Null(h.RateLimitSuspected);
        });

        Assert.Equal(PathpingHopStatus.Responding, res.Hops[0].Status);
        Assert.Equal(0.0, res.Hops[0].LinkLossPercent);
        Assert.False(res.Hops[0].RateLimitSuspected);

        foreach (var idx in new[] { 1, 2, 3, 4, 6 })
        {
            Assert.Equal(PathpingHopStatus.NoDirectReply, res.Hops[idx].Status);
            Assert.Null(res.Hops[idx].LinkLossPercent);
            Assert.False(res.Hops[idx].RateLimitSuspected);
            Assert.Equal(100.0, res.Hops[idx].HopLossPercent);
        }

        foreach (var idx in new[] { 5, 7, 8 })
        {
            Assert.Equal(PathpingHopStatus.Responding, res.Hops[idx].Status);
            Assert.Equal(0.0, res.Hops[idx].LinkLossPercent);
            Assert.False(res.Hops[idx].RateLimitSuspected);
        }

        Assert.Equal(PathpingHopStatus.Responding, res.Hops[9].Status);
        Assert.Null(res.Hops[9].LinkLossPercent);
        Assert.False(res.Hops[9].RateLimitSuspected);
    }

    [Fact]
    public void PR19_U09_ApplyLinkLoss_skip_silent_rate_limit_and_idempotence()
    {
        var hops = new[]
        {
            new PathpingHop(1, "10.0.0.1", 10, 10, 0, 0, null, 1, 2, 1.5),
            new PathpingHop(2, "10.0.0.2", 10, 7, 3, 30, null, 1, 2, 1.5),
            new PathpingHop(3, "10.0.0.3", 10, 0, 10, 100, null, null, null, null),
            new PathpingHop(4, "10.0.0.4", 10, 4, 6, 60, null, 1, 2, 1.5),
            new PathpingHop(5, "10.0.0.5", 10, 9, 1, 10, null, 1, 2, 1.5),
            new PathpingHop(6, "10.0.0.6", 10, 0, 10, 100, null, null, null, null)
        };

        var once = PathpingEngine.ApplyLinkLoss(hops);
        var twice = PathpingEngine.ApplyLinkLoss(once);

        Assert.Equal(new double?[] { 30, 30, null, 0, null, null }, once.Select(h => h.LinkLossPercent));
        Assert.Equal(new bool?[] { false, false, false, true, false, false }, once.Select(h => h.RateLimitSuspected));
        Assert.Equal(PathpingHopStatus.NoDirectReply, once[2].Status);
        Assert.Equal(PathpingHopStatus.NoReply, once[5].Status);
        Assert.Equal(once.Select(h => h.LinkLossPercent), twice.Select(h => h.LinkLossPercent));
        Assert.Equal(once.Select(h => h.Status), twice.Select(h => h.Status));

        var single = PathpingEngine.ApplyLinkLoss([hops[0]]);
        Assert.Null(single[0].LinkLossPercent);
        Assert.Equal(PathpingHopStatus.Responding, single[0].Status);

        var none = PathpingEngine.ApplyLinkLoss([hops[2], hops[5]]);
        Assert.All(none, h => { Assert.Null(h.LinkLossPercent); Assert.Equal(PathpingHopStatus.NoReply, h.Status); });
    }

    [Fact]
    public async Task PR19_U10_Partial_results_after_cancel_and_MaxDuration_keep_samples_and_link_loss()
    {
        var fake = new ScriptedPathpingTransport(4, (hop, i, req, ct) =>
            Delayed(hop <= 2 ? 2 : 500, new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null), ct));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        using var cts = new CancellationTokenSource(120);
        var cancelled = await NetworkHelper.Pathping("198.51.100.4", new PathpingOptions
        {
            MaxHops = 4, ProbesPerHop = 1, SamplesPerHop = 5, SampleInterval = TimeSpan.FromMilliseconds(5),
            Timeout = TimeSpan.FromSeconds(2), Protocol = ProbeProtocol.Icmp, ResolveNames = false
        }).RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(NetworkJobStatus.Cancelled, cancelled.Status);
        Assert.True(cancelled.Hops.Count > 0);
        Assert.Null(cancelled.Hops[^1].LinkLossPercent);

        var timedOut = await NetworkHelper.Pathping("198.51.100.4", new PathpingOptions
        {
            MaxHops = 4, ProbesPerHop = 1, SamplesPerHop = 5, SampleInterval = TimeSpan.FromMilliseconds(5),
            Timeout = TimeSpan.FromSeconds(2), MaxDuration = TimeSpan.FromMilliseconds(120),
            Protocol = ProbeProtocol.Icmp, ResolveNames = false
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(timedOut.Hops.Count > 0);
        Assert.Null(timedOut.Hops[^1].LinkLossPercent);
    }

    [Fact]
    public async Task PR19_U17_U18_Phase_timings_and_overlap()
    {
        var interval = TimeSpan.FromSeconds(1) / 30;
        var timeout = TimeSpan.FromMilliseconds(300);

        // U-17 answered
        var ansFake = new ScriptedPathpingTransport(1, (hop, i, req, ct) =>
            Delayed(20, new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 20, 20.0, 64, false, false, false, null), ct));
        using (IcmpTransportFactory.UseForTests(ansFake))
        {
            var res = await NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
            {
                MaxHops = 1, ProbesPerHop = 1, SamplesPerHop = 30, SampleInterval = interval, Timeout = timeout,
                Protocol = ProbeProtocol.Icmp, ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var h = Assert.Single(res.Hops);
            Assert.NotNull(h.SampleSpan);
            Assert.True(h.SampleSpan!.Value >= TimeSpan.FromMilliseconds(950) && h.SampleSpan.Value <= TimeSpan.FromMilliseconds(1400));
            Assert.NotNull(res.DiscoveryElapsed);
            Assert.NotNull(res.SamplingElapsed);
            Assert.NotNull(res.TotalElapsed);
            Assert.True(res.SamplingElapsed!.Value >= h.SampleSpan.Value);
            Assert.True(res.TotalElapsed!.Value >= res.DiscoveryElapsed!.Value);
            Assert.True(res.TotalElapsed.Value >= res.SamplingElapsed.Value);
        }

        // U-18: discovery of hop 2 held while hop 1 finishes sampling
        var releaseHop2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hop1Sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlapFake = new ScriptedPathpingTransport(2, (hop, i, req, ct) =>
        {
            if (hop == 1) hop1Sampled.TrySetResult();
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null));
        })
        {
            DiscoveryDelay = async (ttl, ct) =>
            {
                if (ttl == 2) await releaseHop2.Task.WaitAsync(ct);
            }
        };
        using (IcmpTransportFactory.UseForTests(overlapFake))
        {
            var runTask = NetworkHelper.Pathping("198.51.100.2", new PathpingOptions
            {
                MaxHops = 2, ProbesPerHop = 1, SamplesPerHop = 2, SampleInterval = TimeSpan.FromMilliseconds(5),
                Timeout = TimeSpan.FromSeconds(1), Protocol = ProbeProtocol.Icmp, ResolveNames = false
            }).RunAsync();

            await hop1Sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(120);
            releaseHop2.TrySetResult();
            var res = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.NotNull(res.DiscoveryElapsed);
            Assert.NotNull(res.SamplingElapsed);
            Assert.NotNull(res.TotalElapsed);
            Assert.True(res.TotalElapsed!.Value >= res.DiscoveryElapsed!.Value);
            Assert.True(res.TotalElapsed.Value >= res.SamplingElapsed!.Value);
        }

        // No samples sent -> SamplingElapsed == Zero
        var allSilent = new ScriptedPathpingTransport(2, (hop, i, req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut")))
        {
            SilentDiscoveryHops = { 1, 2 }
        };
        using (IcmpTransportFactory.UseForTests(allSilent))
        {
            var res = await NetworkHelper.Pathping("198.51.100.2", new PathpingOptions
            {
                MaxHops = 2, ProbesPerHop = 1, SamplesPerHop = 2, SampleInterval = TimeSpan.FromMilliseconds(1),
                Timeout = TimeSpan.FromMilliseconds(50), Protocol = ProbeProtocol.Icmp, ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(TimeSpan.Zero, res.SamplingElapsed);
        }
    }

    [Fact]
    public void PR19_U20_SampleSpan_with_zero_one_and_three_samples()
    {
        var h0 = new PathpingHop(1, "10.0.0.1", 0, 0, 0, 100, null, null, null, null);
        Assert.Null(h0.SampleSpan);

        var h1 = new PathpingHop(1, "10.0.0.1", 1, 1, 0, 0, null, 2, 2, 2)
        {
            SampleDetails = [new PathpingSample(1001, 12.5, 2.0, PathpingSampleStatus.Success)]
        };
        Assert.Equal(TimeSpan.Zero, h1.SampleSpan);

        var h3 = new PathpingHop(1, "10.0.0.1", 3, 3, 0, 0, null, 2, 2, 2)
        {
            SampleDetails =
            [
                new PathpingSample(1001, 10.0, 2.0, PathpingSampleStatus.Success),
                new PathpingSample(1002, 20.0, 2.0, PathpingSampleStatus.Success),
                new PathpingSample(1003, 35.5, 2.0, PathpingSampleStatus.Success)
            ]
        };
        Assert.Equal(TimeSpan.FromMilliseconds(25.5), h3.SampleSpan);
    }

    [Fact]
    public async Task PR19_U21_Flood_protection_minimum_1ms_interval()
    {
        var sent = 0;
        var fake = new ScriptedPathpingTransport(1, (hop, i, req, ct) =>
        {
            Interlocked.Increment(ref sent);
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        foreach (var count in new[] { 2, 100 })
        {
            foreach (var bad in new[] { TimeSpan.Zero, TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(0.5), TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond - 1) })
            {
                var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
                    NetworkHelper.Pathping("198.51.100.1", new PathpingOptions { SamplesPerHop = count, SampleInterval = bad }));
                Assert.Equal("SampleInterval", ex.ParamName);
                Assert.Contains("1 ms", ex.Message);
                Assert.Contains("1,000 samples per second", ex.Message);
            }
        }
        Assert.Equal(0, sent);

        var ok2 = await NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
        {
            MaxHops = 1, ProbesPerHop = 1, SamplesPerHop = 2, SampleInterval = TimeSpan.FromMilliseconds(1),
            Protocol = ProbeProtocol.Icmp, ResolveNames = false
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, ok2.Hops[0].Samples);

        var ok1 = await NetworkHelper.Pathping("198.51.100.1", new PathpingOptions
        {
            MaxHops = 1, ProbesPerHop = 1, SamplesPerHop = 1, SampleInterval = TimeSpan.Zero,
            Protocol = ProbeProtocol.Icmp, ResolveNames = false
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, ok1.Hops[0].Samples);
    }

    [Fact]
    public void PR19_U23_PathpingOptions_defaults_match_100_over_1s()
    {
        var opts = new PathpingOptions();
        Assert.Equal(100, opts.SamplesPerHop);
        Assert.Equal(TimeSpan.FromMilliseconds(10), opts.SampleInterval);
        Assert.Equal(TimeSpan.FromSeconds(4), opts.Timeout);
        Assert.Equal(10, opts.ParallelHops);
    }

    private static async Task<IcmpProbeReply> Delayed(int ms, IcmpProbeReply reply, CancellationToken ct)
    {
        if (ms > 0)
            await Task.Delay(ms, ct);
        return reply;
    }

    private sealed class ScriptedPathpingTransport(
        int hopCount,
        Func<int, int, IcmpProbeRequest, CancellationToken, Task<IcmpProbeReply>> onSample) : IIcmpTransport
    {
        public HashSet<int> SilentDiscoveryHops { get; } = [];
        public Func<int, CancellationToken, Task>? DiscoveryDelay { get; set; }

        public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            if (!isSample)
            {
                if (DiscoveryDelay is not null)
                    await DiscoveryDelay(request.Ttl, token);
                if (SilentDiscoveryHops.Contains(request.Ttl))
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
                if (request.Ttl >= hopCount)
                    return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired");
            }

            var sampleIndex = ((request.Sequence - 1) % 1000) + 1;
            var hop = (request.Sequence - sampleIndex) / 1000;
            return await onSample(hop, sampleIndex, request, token);
        }
    }
}
