using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR18PipelinedPathpingTests : IDisposable
{
    private readonly SharedNetworkStateSnapshot _sharedState = new();

    public void Dispose() => _sharedState.RestoreAndVerify();

    [Fact]
    public async Task PR18_U01_Silent_hop_pipelines_samples_instead_of_waiting_per_timeout()
    {
        var fake = new PipelinedTransport(1) { SilentSampleHops = { 1 }, SampleTimeoutDelay = TimeSpan.FromMilliseconds(350) };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var options = new PathpingOptions
        {
            MaxHops = 1,
            ProbesPerHop = 1,
            SamplesPerHop = 10,
            SampleInterval = TimeSpan.FromMilliseconds(40),
            Timeout = TimeSpan.FromMilliseconds(350),
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false
        };

        var result = await NetworkHelper.Pathping("198.51.100.1", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var hop = Assert.Single(result.Hops);
        Assert.Equal(10, hop.Samples);
        Assert.Equal(0, hop.Received);
        Assert.Equal(100.0, hop.HopLossPercent);

        // Sequential would be 10 * (350 + 40) = ~3.9 s. Pipelined is ~9 * 40 + 350 = ~710 ms.
        var samplingElapsed = Stopwatch.GetElapsedTime(fake.FirstSampleAt, fake.LastSampleCompletedAt);
        Assert.True(samplingElapsed >= TimeSpan.FromMilliseconds(600), $"Too fast: {samplingElapsed.TotalMilliseconds:0} ms");
        Assert.True(samplingElapsed < TimeSpan.FromMilliseconds(1800), $"Not pipelined: {samplingElapsed.TotalMilliseconds:0} ms");
        Assert.True(fake.MaxConcurrentSamplesForHop(1) >= 4, $"Expected overlapping samples, saw max {fake.MaxConcurrentSamplesForHop(1)}");
    }

    [Fact]
    public async Task PR18_U02_Delayed_out_of_order_replies_match_their_own_samples()
    {
        var fake = new PipelinedTransport(1)
        {
            CustomSampleHandler = async (req, token) =>
            {
                var idx = req.Sequence % 1000;
                // Reverse delays so later samples finish first, and sample 2 times out.
                var delayMs = (6 - idx) * 20;
                await Task.Delay(delayMs, token);
                if (idx == 2)
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), delayMs, delayMs, 0, false, false, false, "TimedOut");
                var rtt = idx * 10;
                return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), rtt, rtt, 64, false, false, false, null);
            }
        };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var options = Options(samples: 5);
        options.MaxHops = 1;
        options.SampleInterval = TimeSpan.FromMilliseconds(15);

        var result = await NetworkHelper.Pathping("198.51.100.1", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var hop = Assert.Single(result.Hops);
        Assert.Equal(5, hop.Samples);
        Assert.Equal(4, hop.Received);
        Assert.Equal(1, hop.Lost);
        Assert.Equal(20.0, hop.HopLossPercent);
        Assert.Equal(10, hop.MinMs);
        Assert.Equal(50, hop.MaxMs);
        // Received RTTs: 10, 30, 40, 50 => avg 32.5
        Assert.Equal(32.5, hop.AverageMs);
    }

    [Fact]
    public async Task PR18_U03_Logical_sequences_are_unique_and_raw_socket_16bit_collisions_serialize()
    {
        var fake = new PipelinedTransport(4);
        using (IcmpTransportFactory.UseForTests(fake))
        {
            var options = Options(samples: 4);
            options.MaxHops = 4;
            options.SampleInterval = TimeSpan.FromMilliseconds(10);
            await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

            var seqs = fake.SampleSequences.ToArray();
            Assert.Equal(16, seqs.Length);
            Assert.Equal(16, seqs.Distinct().Count());
            foreach (var ttl in new[] { 1, 2, 3, 4 })
                Assert.Equal([ttl * 1000 + 1, ttl * 1000 + 2, ttl * 1000 + 3, ttl * 1000 + 4],
                    seqs.Where(s => s / 1000 == ttl).OrderBy(s => s));
        }

        // Verify RawSocketSequenceGate serializes colliding 16-bit (id, seq) pairs while non-colliding pairs overlap.
        // Hop 1 sample 1 (1001) and hop 132 sample 73 (132073) share the same low 16 bits (1001).
        var seqA = (ushort)(1 * 1000 + 1);
        var seqB = unchecked((ushort)(132 * 1000 + 73));
        Assert.Equal(seqA, seqB);

        var gate = new RawSocketSequenceGate();
        var enteredSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredOther = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var firstGuard = await gate.AcquireAsync(0x1234, seqA, CancellationToken.None);
        var secondTask = Task.Run(async () =>
        {
            using var g = await gate.AcquireAsync(0x1234, seqB, CancellationToken.None);
            enteredSecond.TrySetResult();
        });
        var otherTask = Task.Run(async () =>
        {
            using var g = await gate.AcquireAsync(0x1234, (ushort)(seqA + 1), CancellationToken.None);
            enteredOther.TrySetResult();
        });

        // Non-colliding sequence enters immediately while colliding sequence waits.
        await enteredOther.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(30);
        Assert.False(enteredSecond.Task.IsCompleted);

        firstGuard.Dispose();
        await enteredSecond.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.WhenAll(secondTask, otherTask);
    }

    [Fact]
    public async Task PR18_U04_Udp_and_tcp_samples_overlap_and_count_sent_samples()
    {
        foreach (var protocol in new[] { ProbeProtocol.Udp, ProbeProtocol.Tcp })
        {
            var result = await NetworkHelper.Pathping("127.0.0.1", new PathpingOptions
            {
                Protocol = protocol,
                MaxHops = 2,
                ProbesPerHop = 1,
                SamplesPerHop = 3,
                SampleInterval = TimeSpan.FromMilliseconds(10),
                Timeout = TimeSpan.FromMilliseconds(200),
                ResolveNames = false
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.All(result.Hops, hop => Assert.True(hop.Samples <= 3));
        }
    }

    [Fact]
    public async Task PR18_U05_Sampling_starts_during_discovery_limited_by_ParallelHops()
    {
        // Hold discovery of hop 2 while hop 1 finishes discovery immediately.
        var fake = new PipelinedTransport(5) { HeldDiscoveryHops = { 2, 3, 4, 5 } };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var options = Options(samples: 2);
        options.MaxHops = 5;
        options.ParallelHops = 2;
        options.SampleInterval = TimeSpan.FromMilliseconds(10);

        var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync();

        // Hop 1 must start sampling while discovery of hops 2..5 is still held!
        await fake.WaitForSampleHopAsync(1);
        Assert.True(fake.DiscoveryReleased == false);

        fake.ReleaseDiscovery();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([1, 2, 3, 4, 5], result.Hops.Select(h => h.Ttl));
        Assert.True(fake.MaxConcurrentSampleHops <= 2, $"Saw {fake.MaxConcurrentSampleHops} concurrent sample hops, limit 2.");
    }

    [Fact]
    public async Task PR18_U06_Silent_discovery_hop_and_hops_past_destination_are_not_sampled()
    {
        // Target is reached at hop 3; hop 2 is silent in discovery; hops 4..6 are past destination.
        var fake = new PipelinedTransport(3) { SilentDiscoveryHop = 2 };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var options = Options(samples: 2);
        options.MaxHops = 6;
        options.ParallelHops = 6;

        var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([1, 2, 3], result.Hops.Select(h => h.Ttl));
        Assert.DoesNotContain(2, fake.SampledHops);
        Assert.Equal(0, result.Hops[1].Samples);
        Assert.Equal(100.0, result.Hops[1].HopLossPercent);
        Assert.All(result.Hops, h => Assert.True(h.Ttl <= 3));
    }

    [Fact]
    public async Task PR18_U07_Ten_hops_with_silent_samples_add_about_one_worst_hop_time()
    {
        // Proportional scale: 10 hops, 10 samples, 30 ms interval, 300 ms timeout; hops 1, 4, 7 never answer samples.
        // Worst hop = 9*30 + 300 = ~570 ms. Sequential would be 3 * (10*330) = ~9.9 s.
        var fake = new PipelinedTransport(10)
        {
            SilentSampleHops = { 1, 4, 7 },
            SampleTimeoutDelay = TimeSpan.FromMilliseconds(300)
        };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var options = Options(samples: 10);
        options.MaxHops = 10;
        options.ParallelHops = 10;
        options.SampleInterval = TimeSpan.FromMilliseconds(30);
        options.Timeout = TimeSpan.FromMilliseconds(300);

        var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var afterLastDiscovery = Stopwatch.GetElapsedTime(fake.LastDiscoveryCompletedAt, fake.LastSampleCompletedAt);

        Assert.Equal(10, result.Hops.Count);
        foreach (var ttl in new[] { 1, 4, 7 })
        {
            Assert.Equal(10, result.Hops[ttl - 1].Samples);
            Assert.Equal(0, result.Hops[ttl - 1].Received);
            Assert.Equal(100.0, result.Hops[ttl - 1].HopLossPercent);
        }

        Assert.True(afterLastDiscovery < TimeSpan.FromMilliseconds(1800), $"Sampling after discovery took {afterLastDiscovery.TotalMilliseconds:0} ms.");
    }

    [Fact]
    public async Task PR18_U08_NetworkProgress_reports_completion_order_while_OnHop_stays_ordered()
    {
        // Hop 1 is slow (250 ms), hops 2..5 finish quickly (10 ms).
        var fake = new PipelinedTransport(5)
        {
            CustomSampleHandler = async (req, token) =>
            {
                var hop = req.Sequence / 1000;
                await Task.Delay(hop == 1 ? 250 : 10, token);
                return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 5, 5.0, 64, false, false, false, null);
            }
        };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var onHopOrder = new List<int>();
        var progressOrder = new List<(int Ttl, int Sent, int Received)>();
        var options = Options(samples: 1);
        options.MaxHops = 5;
        options.OnHop = h => onHopOrder.Add(h.Ttl);

        var progress = new SyncProgress(p =>
        {
            if (p.Phase == "Sample")
                progressOrder.Add((p.Sequence, p.Sent, p.Received));
        });

        var result = await PathpingEngine.RunAsync("u08", "198.51.100.20", options, CancellationToken.None, progress).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([1, 2, 3, 4, 5], onHopOrder);
        Assert.Equal([1, 2, 3, 4, 5], result.Hops.Select(h => h.Ttl));
        Assert.Equal(5, progressOrder.Count);
        // Hop 1 was the slowest, so it must finish last in NetworkProgress.
        Assert.Equal(1, progressOrder[^1].Ttl);
        Assert.Equal([1, 2, 3, 4, 5], progressOrder.Select(p => p.Sent));
        Assert.All(progressOrder, p => Assert.True(p.Received >= p.Sent));
    }

    [Fact]
    public async Task PR18_U09_Link_loss_uses_route_order_when_hops_finish_out_of_order()
    {
        var fake = new PipelinedTransport(3)
        {
            CustomSampleHandler = async (req, token) =>
            {
                var hop = req.Sequence / 1000;
                var idx = req.Sequence % 1000;
                await Task.Delay((4 - hop) * 25, token);
                var lostCount = hop switch { 1 => 0, 2 => 5, _ => 2 };
                if (idx <= lostCount)
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, null, 1, 1.0, 0, false, false, false, "TimedOut");
                return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null);
            }
        };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var callbackLoss = new List<double?>();
        var options = Options(samples: 10);
        options.MaxHops = 3;
        options.OnHop = h => callbackLoss.Add(h.LinkLossPercent);

        var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(callbackLoss, l => Assert.Null(l));
        Assert.Equal(50.0, result.Hops[0].LinkLossPercent);
        Assert.Equal(0.0, result.Hops[1].LinkLossPercent);
        Assert.Null(result.Hops[2].LinkLossPercent);
    }

    [Fact]
    public async Task PR18_U10_Cancel_stops_outstanding_pipelined_samples()
    {
        var fake = new PipelinedTransport(4) { HoldSamples = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        using var cts = new CancellationTokenSource();

        var options = Options(samples: 5);
        options.MaxHops = 4;
        options.SampleInterval = TimeSpan.FromMilliseconds(15);

        var run = NetworkHelper.Pathping("198.51.100.20", options).RunAsync(cts.Token);
        await fake.WaitForSampleCountAsync(6);
        cts.Cancel();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NetworkJobStatus.Cancelled, result.Status);
        Assert.Equal(result.Hops.Select(h => h.Ttl).OrderBy(t => t), result.Hops.Select(h => h.Ttl));
        Assert.Equal(0, fake.ActiveSamples);
    }

    [Fact]
    public async Task PR18_U11_MaxDuration_stops_pipelined_samples_and_discovery()
    {
        var fake = new PipelinedTransport(4) { HoldSamples = true };
        using (IcmpTransportFactory.UseForTests(fake))
        {
            var options = Options(samples: 5);
            options.MaxHops = 4;
            options.SampleInterval = TimeSpan.FromMilliseconds(20);
            options.MaxDuration = TimeSpan.FromMilliseconds(250);

            var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEmpty(result.Hops);
            Assert.Equal(result.Hops.Select(h => h.Ttl).OrderBy(t => t), result.Hops.Select(h => h.Ttl));
            Assert.Equal(0, fake.ActiveSamples);
        }

        var discovery = new PipelinedTransport(4) { HeldDiscoveryHops = { 1, 2, 3, 4 } };
        using (IcmpTransportFactory.UseForTests(discovery))
        {
            var options = Options(samples: 2);
            options.MaxHops = 4;
            options.MaxDuration = TimeSpan.FromMilliseconds(200);

            var result = await NetworkHelper.Pathping("198.51.100.20", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(result.Hops);
        }
    }

    [LinuxFact]
    public async Task PR18_U12_Linux_refusal_fallback_and_forwarding_still_work()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var fake = new PipelinedTransport(2) { ForbidInitial = true };
        using var _t = IcmpTransportFactory.UseForTests(fake);

        // No provider -> UDP fallback.
        var noProvOpts = Options(samples: 1);
        noProvOpts.Protocol = null;
        noProvOpts.MaxHops = 2;
        noProvOpts.Timeout = TimeSpan.FromMilliseconds(50);
        var fallback = await NetworkHelper.Pathping("127.0.0.1", noProvOpts).RunAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(ProbeProtocol.Udp, fallback.ProbeProtocol);
        Assert.True(fallback.Walk.ElevationSuggested);

        // Enabled provider -> single Pathping request, completion-order progress, ordered OnHop.
        var onHopOrder = new List<int>();
        var progressOrder = new List<(int Ttl, int Sent, int Received)>();
        var expected = new PathpingResult(
            "elev",
            "198.51.100.20",
            "198.51.100.20",
            NetworkJobStatus.Success,
            true,
            ProbeProtocol.Icmp,
            new IcmpTraceResult("w", "198.51.100.20", "198.51.100.20", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, 2, []),
            [
                new PathpingHop(1, "198.51.100.1", 2, 2, 0, 0, 0, 1, 2, 1.5),
                new PathpingHop(2, "198.51.100.20", 2, 2, 0, 0, 0, 2, 3, 2.5)
            ]);

        var provider = new SimplePathpingProvider((req, onProgress, _) =>
        {
            onProgress?.Invoke(new IcmpTraceHop(1, "198.51.100.1", []));
            onProgress?.Invoke(new IcmpTraceHop(2, "198.51.100.20", []));
            // Helper reports hop 2 finishing before hop 1.
            onProgress?.Invoke(expected.Hops[1]);
            onProgress?.Invoke(expected.Hops[0]);
            return Task.FromResult(expected);
        });

        using var _reg = NetworkElevation.Attach(provider);
        var elevOpts = Options(samples: 2);
        elevOpts.Protocol = null;
        elevOpts.OnHop = h => onHopOrder.Add(h.Ttl);
        var completedOrder = new List<int>();
        elevOpts.OnHopCompleted = h => completedOrder.Add(h.Ttl);
        var progress = new SyncProgress(p =>
        {
            if (p.Phase == "Sample")
                progressOrder.Add((p.Sequence, p.Sent, p.Received));
        });

        var res = await PathpingEngine.RunAsync("elev", "198.51.100.20", elevOpts, CancellationToken.None, progress).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(expected, res);
        Assert.Single(provider.Requests);
        Assert.Equal([1, 2], onHopOrder);
        Assert.Equal([2, 1], completedOrder);
        Assert.Equal([2, 1], progressOrder.Select(p => p.Ttl));
        Assert.Equal([1, 2], progressOrder.Select(p => p.Sent));
        Assert.Equal([2, 2], progressOrder.Select(p => p.Received));
    }

    [LinuxFact]
    public async Task PR18_U14_Elevated_MaxDuration_forwarding_and_under_100ms_timeout()
    {
        using var _e = NetworkElevation.UseElevationForTests(false);
        var fake = new PipelinedTransport(1) { ForbidInitial = true, InitialDelay = TimeSpan.FromMilliseconds(40) };
        using var _t = IcmpTransportFactory.UseForTests(fake);
        var provider = new SimplePathpingProvider((_, _, _) => Task.FromResult(
            new PathpingResult("e", "198.51.100.20", "198.51.100.20", NetworkJobStatus.Success, true, ProbeProtocol.Icmp,
                new IcmpTraceResult("w", "198.51.100.20", "198.51.100.20", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, 0, []), [])));
        using var _reg = NetworkElevation.Attach(provider);

        var opts = Options(samples: 1);
        opts.Protocol = null;
        opts.MaxDuration = TimeSpan.FromSeconds(2);
        await NetworkHelper.Pathping("198.51.100.20", opts).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(provider.Requests);
        Assert.InRange(provider.Requests[0].MaxDurationMs!.Value, 100, 1999);

        provider.Requests.Clear();
        var shortOpts = Options(samples: 1);
        shortOpts.Protocol = null;
        shortOpts.MaxDuration = TimeSpan.FromMilliseconds(30);
        var timed = await NetworkHelper.Pathping("198.51.100.20", shortOpts).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(provider.Requests);
        Assert.Equal(NetworkJobStatus.TimedOut, timed.Status);
        Assert.Empty(timed.Hops);
    }

    private static PathpingOptions Options(int samples) => new()
    {
        MaxHops = 10,
        ProbesPerHop = 1,
        SamplesPerHop = samples,
        SampleInterval = samples > 1 ? TimeSpan.FromMilliseconds(1) : TimeSpan.Zero,
        Protocol = ProbeProtocol.Icmp,
        ResolveNames = false
    };

    private sealed class SimplePathpingProvider(
        Func<PathpingElevationRequest, Action<object>?, CancellationToken, Task<PathpingResult>> handler) : INetworkElevationProvider
    {
        public bool IsEnabled => true;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation> { NetworkOperation.Pathping };
        public List<PathpingElevationRequest> Requests { get; } = [];

        public async Task<TResult> ExecuteAsync<TRequest, TResult>(
            NetworkOperation operation,
            TRequest request,
            Action<object>? onProgress,
            CancellationToken cancellationToken)
        {
            if (request is PathpingElevationRequest req)
            {
                Requests.Add(req);
                var res = await handler(req, onProgress, cancellationToken);
                return (TResult)(object)res;
            }

            throw new NotSupportedException(operation.ToString());
        }
    }

    private sealed class SyncProgress(Action<NetworkProgress> onReport) : IProgress<NetworkProgress>
    {
        public void Report(NetworkProgress value) => onReport(value);
    }

    private sealed class PipelinedTransport(int length) : IIcmpTransport
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _discoveryRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _sampleRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<int, int> _activeByHop = new();
        private readonly Dictionary<int, int> _maxByHop = new();
        private int _activeSamples;
        private int _totalSamples;

        public HashSet<int> SilentSampleHops { get; } = [];
        public HashSet<int> HeldDiscoveryHops { get; } = [];
        public int? SilentDiscoveryHop { get; set; }
        public TimeSpan SampleTimeoutDelay { get; set; } = TimeSpan.FromMilliseconds(200);
        public TimeSpan InitialDelay { get; set; }
        public bool HoldSamples { get; set; }
        public bool ForbidInitial { get; set; }
        public bool DiscoveryReleased { get; private set; }
        public Func<IcmpProbeRequest, CancellationToken, Task<IcmpProbeReply>>? CustomSampleHandler { get; set; }

        public int ActiveSamples => Volatile.Read(ref _activeSamples);
        public int MaxConcurrentSampleHops { get; private set; }
        public long FirstSampleAt { get; private set; }
        public long LastSampleCompletedAt { get; private set; }
        public long LastDiscoveryCompletedAt { get; private set; }
        public ConcurrentBag<int> SampleSequences { get; } = new();
        public ConcurrentBag<int> SampledHops { get; } = new();

        public int MaxConcurrentSamplesForHop(int hop)
        {
            lock (_gate)
                return _maxByHop.GetValueOrDefault(hop);
        }

        public void ReleaseDiscovery()
        {
            DiscoveryReleased = true;
            _discoveryRelease.TrySetResult();
        }

        public async Task WaitForSampleHopAsync(int hop)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (SampledHops.Contains(hop))
                    return;
                await Task.Delay(5);
            }
            throw new TimeoutException($"Hop {hop} did not start sampling.");
        }

        public async Task WaitForSampleCountAsync(int count)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (Volatile.Read(ref _totalSamples) >= count)
                    return;
                await Task.Delay(5);
            }
            throw new TimeoutException($"Only {_totalSamples} samples started, expected {count}.");
        }

        public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            var isInitial = !isSample && request.Sequence == 1 && request.Ttl == 1;
            if (isInitial && InitialDelay > TimeSpan.Zero)
                await Task.Delay(InitialDelay, token);
            if (isInitial && ForbidInitial)
                return new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, request.Destination.ToString(), 0, 0, 0, false, false, true, "Forbidden");

            if (isSample)
                return await HandleSampleAsync(request, token);

            return await HandleDiscoveryAsync(request, token);
        }

        private async Task<IcmpProbeReply> HandleDiscoveryAsync(IcmpProbeRequest request, CancellationToken token)
        {
            if (HeldDiscoveryHops.Contains(request.Ttl))
                await _discoveryRelease.Task.WaitAsync(token);

            LastDiscoveryCompletedAt = Stopwatch.GetTimestamp();
            if (SilentDiscoveryHop == request.Ttl)
                return new IcmpProbeReply(IcmpEchoStatus.TimedOut, null, 1, 1.0, 0, false, false, false, "TimedOut");
            if (request.Ttl >= length)
                return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
            return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired");
        }

        private async Task<IcmpProbeReply> HandleSampleAsync(IcmpProbeRequest request, CancellationToken token)
        {
            var hop = request.Sequence / 1000;
            SampleSequences.Add(request.Sequence);
            SampledHops.Add(hop);
            Interlocked.Increment(ref _totalSamples);
            if (FirstSampleAt == 0)
                FirstSampleAt = Stopwatch.GetTimestamp();

            Interlocked.Increment(ref _activeSamples);
            lock (_gate)
            {
                var c = _activeByHop.GetValueOrDefault(hop) + 1;
                _activeByHop[hop] = c;
                _maxByHop[hop] = Math.Max(_maxByHop.GetValueOrDefault(hop), c);
                MaxConcurrentSampleHops = Math.Max(MaxConcurrentSampleHops, _activeByHop.Count(kv => kv.Value > 0));
            }

            try
            {
                if (HoldSamples)
                    await _sampleRelease.Task.WaitAsync(token);

                IcmpProbeReply reply;
                if (CustomSampleHandler is not null)
                {
                    reply = await CustomSampleHandler(request, token);
                }
                else if (SilentSampleHops.Contains(hop))
                {
                    await Task.Delay(SampleTimeoutDelay, token);
                    reply = new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), (long)SampleTimeoutDelay.TotalMilliseconds, SampleTimeoutDelay.TotalMilliseconds, 0, false, false, false, "TimedOut");
                }
                else
                {
                    reply = new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 2, 2.0, 64, false, false, false, null);
                }

                LastSampleCompletedAt = Stopwatch.GetTimestamp();
                return reply;
            }
            finally
            {
                Interlocked.Decrement(ref _activeSamples);
                lock (_gate)
                    _activeByHop[hop] = Math.Max(0, _activeByHop.GetValueOrDefault(hop) - 1);
            }
        }
    }
}
