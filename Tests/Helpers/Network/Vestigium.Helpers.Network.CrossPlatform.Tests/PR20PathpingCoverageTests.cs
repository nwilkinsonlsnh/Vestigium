using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

/// <summary>PR20 TestSuite cases for the path ping sampling start that the first PR20 tests did not cover.</summary>
[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR20PathpingCoverageTests : IDisposable
{
    private readonly Func<string, CancellationToken, Task<IPHostEntry>> _previous = IcmpTraceEngine.ReverseLookup;

    public void Dispose() => IcmpTraceEngine.ReverseLookup = _previous;

    private static PathpingOptions Options(int probes, int samples, bool resolve = false, ProbeProtocol protocol = ProbeProtocol.Icmp) => new()
    {
        MaxHops = 6,
        ProbesPerHop = probes,
        SamplesPerHop = samples,
        SampleInterval = TimeSpan.FromMilliseconds(5),
        Timeout = TimeSpan.FromSeconds(1),
        Protocol = protocol,
        ResolveNames = resolve,
        ParallelHops = 4
    };

    [Theory]
    [InlineData(ProbeProtocol.Udp)]
    [InlineData(ProbeProtocol.Tcp)]
    public async Task PR20_U11_udp_and_tcp_sampling_starts_before_later_discovery_probes_finish(ProbeProtocol protocol)
    {
        var secondProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new RouteProbeFake(2)
        {
            OnDiscovery = async (ttl, probe, token) =>
            {
                if (ttl == 1 && probe >= 2)
                    await secondProbe.Task.WaitAsync(token);
            },
            OnSample = ttl =>
            {
                if (ttl == 1)
                    sampled.TrySetResult();
            }
        };
        using var hook = IcmpTraceEngine.UseTraceProbeHookForTests(fake.ProbeAsync);
        var run = NetworkHelper.Pathping("198.51.100.2", Options(probes: 3, samples: 2, protocol: protocol)).RunAsync();
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(secondProbe.Task.IsCompleted);
        secondProbe.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(protocol, result.ProbeProtocol);
        Assert.Equal(2, result.Hops.Count);
        Assert.Equal(3, result.Walk.Hops[0].Probes.Count);
        Assert.Equal(2, result.Hops[0].SampleDetails.Count);
        Assert.All(result.Hops[0].SampleDetails, s => Assert.NotNull(s.CompletedOffsetMs));
        Assert.NotNull(result.Hops[0].SamplingStarted);
        Assert.NotNull(result.Hops[0].DiscoveryElapsed);
    }

    [Fact]
    public async Task PR20_U12_second_probe_finds_the_address_and_silent_hop_is_not_sampled()
    {
        var thirdProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new DiscoveryScriptTransport(target: 3)
        {
            Script =
            {
                [1] = [null, "198.51.100.1", "198.51.100.1"],
                [2] = [null, null, null]
            },
            OnDiscovery = async (ttl, probe, token) =>
            {
                if (ttl == 1 && probe == 3)
                    await thirdProbe.Task.WaitAsync(token);
            },
            OnSample = ttl =>
            {
                if (ttl == 1)
                    sampled.TrySetResult();
            }
        };
        using var _ = IcmpTransportFactory.UseForTests(fake);
        var run = NetworkHelper.Pathping("198.51.100.3", Options(probes: 3, samples: 2)).RunAsync();
        // Hop 1 starts sampling once its second probe finds the address, while its third probe is still held.
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(thirdProbe.Task.IsCompleted);
        thirdProbe.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([1, 2, 3], result.Hops.Select(h => h.Ttl));
        Assert.Equal("198.51.100.1", result.Hops[0].Address);
        Assert.Equal(2, result.Hops[0].SampleDetails.Count);
        Assert.NotNull(result.Hops[0].SamplingStarted);

        Assert.Null(result.Hops[1].Address);
        Assert.Empty(result.Hops[1].SampleDetails);
        Assert.Equal(0, result.Hops[1].Samples);
        Assert.DoesNotContain(2, fake.SampledHops);
        Assert.Equal(1, result.Hops.Count(h => h.Ttl == 2));
        Assert.NotNull(result.Hops[1].DiscoveryElapsed);
        Assert.Null(result.Hops[1].SamplingStarted);
        Assert.Null(result.Hops[1].SamplingElapsed);

        Assert.Equal(3, result.Walk.Hops[0].Probes.Count);
        Assert.Equal(2, fake.SampledHops.Count(h => h == 1));
    }

    [Fact]
    public async Task PR20_U14_failed_lookup_gives_no_name_and_no_exception()
    {
        IcmpTraceEngine.ReverseLookup = (address, _) => address == "198.51.100.2"
            ? Task.FromException<IPHostEntry>(new System.Net.Sockets.SocketException(11001))
            : Task.FromResult(new IPHostEntry { HostName = "hop1.example" });
        using var _ = IcmpTransportFactory.UseForTests(new DiscoveryScriptTransport(target: 3));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = Task.Run(async () =>
        {
            await release.Task;
            return new IPHostEntry { HostName = "late.example" };
        });

        var result = await NetworkHelper.Pathping("198.51.100.3", Options(probes: 1, samples: 1, resolve: true)).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hop1.example", result.Hops[0].Name);
        Assert.Equal("hop1.example", result.Walk.Hops[0].Name);
        Assert.Null(result.Hops[1].Name);
        Assert.Null(result.Walk.Hops[1].Name);
        Assert.NotNull(result.Hops[1].LookupElapsed);
        release.TrySetResult();
        await late;
    }

    [Fact]
    public async Task PR20_U14_lookup_finishing_after_sampling_is_attached_to_the_final_result()
    {
        var lookupGate = new TaskCompletionSource<IPHostEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IcmpTraceEngine.ReverseLookup = (_, _) =>
        {
            lookupStarted.TrySetResult();
            return lookupGate.Task;
        };
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new DiscoveryScriptTransport(target: 1) { OnSample = _ => sampled.TrySetResult() };
        using var _ = IcmpTransportFactory.UseForTests(fake);
        var liveNames = new List<string?>();
        var options = Options(probes: 1, samples: 1, resolve: true);
        options.OnHop = h => liveNames.Add(h.Name);
        var run = NetworkHelper.Pathping("198.51.100.1", options).RunAsync();
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Sampling finished; the lookup is still open and returns well inside its 1.5 s limit.
        lookupGate.TrySetResult(new IPHostEntry { HostName = "after-sampling.example" });
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("after-sampling.example", result.Hops[0].Name);
        Assert.Equal("after-sampling.example", result.Walk.Hops[0].Name);
        Assert.All(liveNames, n => Assert.True(n is null || n == "after-sampling.example"));
    }

    [Fact]
    public async Task PR20_U15_cancel_during_blocked_lookup_ends_promptly()
    {
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupGate = new TaskCompletionSource<IPHostEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        IcmpTraceEngine.ReverseLookup = (_, _) =>
        {
            lookupStarted.TrySetResult();
            return lookupGate.Task; // Ignores its cancellation token.
        };
        using var _ = IcmpTransportFactory.UseForTests(new DiscoveryScriptTransport(target: 1));
        using var cts = new CancellationTokenSource();
        var run = NetworkHelper.Pathping("198.51.100.1", Options(probes: 1, samples: 2, resolve: true)).RunAsync(cts.Token);
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var clock = Stopwatch.StartNew();
        cts.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Stop();
        Assert.Equal(NetworkJobStatus.Cancelled, result.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(1200), $"Cancel took {clock.Elapsed.TotalMilliseconds:0} ms");

        // A late fault from the abandoned lookup is observed and does not surface.
        var unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) => { Interlocked.Increment(ref unobserved); e.SetObserved(); };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            lookupGate.TrySetException(new InvalidOperationException("late lookup fault"));
            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    [Fact]
    public async Task PR23_U27_cancel_after_sampling_while_lookup_is_blocked_is_cancelled()
    {
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupGate = new TaskCompletionSource<IPHostEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        IcmpTraceEngine.ReverseLookup = (_, _) =>
        {
            lookupStarted.TrySetResult();
            return lookupGate.Task;
        };
        var samples = 0;
        var bothSamples = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new DiscoveryScriptTransport(target: 1)
        {
            OnSample = _ =>
            {
                if (Interlocked.Increment(ref samples) >= 2)
                    bothSamples.TrySetResult();
            }
        };
        using var _ = IcmpTransportFactory.UseForTests(fake);
        using var cts = new CancellationTokenSource();
        var run = NetworkHelper.Pathping("198.51.100.1", Options(probes: 1, samples: 2, resolve: true)).RunAsync(cts.Token);
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await bothSamples.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Sampling is finished and the reverse lookup is still blocked, so the run is waiting for that lookup.
        await Task.Delay(250);
        Assert.False(run.IsCompleted);
        var clock = Stopwatch.StartNew();
        cts.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Stop();
        Assert.Equal(NetworkJobStatus.Cancelled, result.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(1200), $"Cancel took {clock.Elapsed.TotalMilliseconds:0} ms");
        lookupGate.TrySetResult(new IPHostEntry { HostName = "late.example" });
    }

    [Fact]
    public async Task PR20_U15_short_max_duration_during_blocked_lookup_ends_promptly()
    {
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IcmpTraceEngine.ReverseLookup = async (_, _) =>
        {
            lookupStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan);
            return new IPHostEntry();
        };
        using var _ = IcmpTransportFactory.UseForTests(new DiscoveryScriptTransport(target: 1));
        var options = Options(probes: 1, samples: 50, resolve: true);
        options.SampleInterval = TimeSpan.FromMilliseconds(100);
        options.MaxDuration = TimeSpan.FromMilliseconds(400);
        var clock = Stopwatch.StartNew();
        var run = NetworkHelper.Pathping("198.51.100.1", options).RunAsync();
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(1400), $"MaxDuration run took {clock.Elapsed.TotalMilliseconds:0} ms");
        Assert.NotEqual(NetworkJobStatus.Cancelled, result.Status);
    }

    [Fact]
    public async Task PR20_U16_names_disabled_still_samples_from_the_first_discovered_address()
    {
        var calls = 0;
        IcmpTraceEngine.ReverseLookup = (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new IPHostEntry { HostName = "hop.example" });
        };
        var secondProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new DiscoveryScriptTransport(target: 2)
        {
            OnDiscovery = async (ttl, probe, token) =>
            {
                if (ttl == 1 && probe >= 2)
                    await secondProbe.Task.WaitAsync(token);
            },
            OnSample = ttl =>
            {
                if (ttl == 1)
                    sampled.TrySetResult();
            }
        };
        using var _ = IcmpTransportFactory.UseForTests(fake);
        var run = NetworkHelper.Pathping("198.51.100.2", Options(probes: 3, samples: 1, resolve: false)).RunAsync();
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(secondProbe.Task.IsCompleted);
        secondProbe.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, calls);
        Assert.All(result.Hops, h => Assert.Null(h.Name));
        Assert.All(result.Hops, h => Assert.Null(h.LookupElapsed));
    }

    [Theory]
    [InlineData(ProbeProtocol.Icmp)]
    [InlineData(ProbeProtocol.Udp)]
    [InlineData(ProbeProtocol.Tcp)]
    public async Task PR20_U17_per_hop_timings_and_sample_completion_times(ProbeProtocol protocol)
    {
        IcmpTraceEngine.ReverseLookup = (address, _) => Task.FromResult(new IPHostEntry { HostName = $"h{address[^1]}.example" });
        var icmp = new DiscoveryScriptTransport(target: 3) { Script = { [2] = [null, null, null] }, LoseEveryOtherSample = true };
        var fallback = new RouteProbeFake(3) { SilentHop = 2, LoseEveryOtherSample = true };
        using var t = IcmpTransportFactory.UseForTests(icmp);
        using var hook = IcmpTraceEngine.UseTraceProbeHookForTests(fallback.ProbeAsync);
        var result = await NetworkHelper.Pathping("198.51.100.3", Options(probes: 3, samples: 4, resolve: true, protocol: protocol)).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([1, 2, 3], result.Hops.Select(h => h.Ttl));
        foreach (var hop in result.Hops.Where(h => h.Address is not null))
        {
            Assert.NotNull(hop.DiscoveryElapsed);
            Assert.NotNull(hop.LookupElapsed);
            Assert.NotNull(hop.SamplingStarted);
            Assert.NotNull(hop.SamplingElapsed);
            Assert.True(hop.DiscoveryElapsed >= TimeSpan.Zero);
            Assert.NotEmpty(hop.SampleDetails);
            Assert.Equal(Math.Round(hop.SamplingStarted!.Value.TotalMilliseconds, 3), hop.SampleDetails[0].SentOffsetMs, 3);
            Assert.All(hop.SampleDetails, s =>
            {
                Assert.NotNull(s.CompletedOffsetMs);
                Assert.True(s.CompletedOffsetMs >= s.SentOffsetMs, $"hop {hop.Ttl} sample {s.Sequence}: completed {s.CompletedOffsetMs} < sent {s.SentOffsetMs}");
            });
            Assert.Contains(hop.SampleDetails, s => s.Status == PathpingSampleStatus.Success);
            Assert.Contains(hop.SampleDetails, s => s.Status == PathpingSampleStatus.TimedOut);
        }

        var silent = result.Hops[1];
        Assert.Null(silent.Address);
        Assert.NotNull(silent.DiscoveryElapsed);
        Assert.Null(silent.SamplingStarted);
        Assert.Null(silent.SamplingElapsed);
        Assert.Null(silent.LookupElapsed);
    }

    [Fact]
    public async Task PR20_U18_target_found_early_drops_later_hops_and_parallel_limit_holds()
    {
        // Hop 2 is the target, but hops 3 and 4 answer discovery before hop 2 does.
        var targetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new DiscoveryScriptTransport(target: 2)
        {
            OnDiscovery = async (ttl, _, token) =>
            {
                if (ttl == 2)
                    await targetGate.Task.WaitAsync(token);
            },
            BeyondTargetAnswers = true
        };
        using (IcmpTransportFactory.UseForTests(fake))
        {
            var options = Options(probes: 1, samples: 3);
            options.ParallelHops = 4;
            var run = NetworkHelper.Pathping("198.51.100.2", options).RunAsync();
            await fake.WaitForDiscoveryAsync(3);
            targetGate.TrySetResult();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(result.Reached);
            Assert.All(result.Hops, h => Assert.True(h.Ttl <= 2, $"hop {h.Ttl} is beyond the target"));
            Assert.All(result.Hops.Where(h => h.Ttl > 2), h => Assert.Empty(h.SampleDetails));
        }

        var serial = new DiscoveryScriptTransport(target: 4) { SampleDelay = TimeSpan.FromMilliseconds(30) };
        using (IcmpTransportFactory.UseForTests(serial))
        {
            var order = new List<int>();
            var options = Options(probes: 2, samples: 2);
            options.ParallelHops = 1;
            options.OnHop = h => order.Add(h.Ttl);
            var result = await NetworkHelper.Pathping("198.51.100.4", options).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal([1, 2, 3, 4], result.Hops.Select(h => h.Ttl));
            Assert.Equal([1, 2, 3, 4], order);
            Assert.Equal(1, serial.MaxConcurrentSampleHops);
            foreach (var ttl in new[] { 1, 2, 3, 4 })
                Assert.Equal(2, serial.SampledHops.Count(h => h == ttl));
        }
    }

    [Fact]
    public async Task PR20_U19_standalone_trace_keeps_discovery_and_lookup_behavior()
    {
        var lookups = 0;
        IcmpTraceEngine.ReverseLookup = (_, _) =>
        {
            Interlocked.Increment(ref lookups);
            return Task.FromResult(new IPHostEntry { HostName = "hook.example" });
        };
        var secondProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new DiscoveryScriptTransport(target: 2)
        {
            OnDiscovery = async (ttl, probe, token) =>
            {
                if (ttl == 1 && probe >= 2)
                    await secondProbe.Task.WaitAsync(token);
            }
        };
        using var _ = IcmpTransportFactory.UseForTests(fake);
        var emitted = new List<int>();
        var run = NetworkHelper.IcmpTrace("198.51.100.2", new IcmpTraceOptions
        {
            MaxHops = 3,
            ProbesPerHop = 3,
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false,
            Timeout = TimeSpan.FromSeconds(1),
            OnHop = h => emitted.Add(h.Ttl)
        }).RunAsync();

        await fake.WaitForDiscoveryAsync(1);
        await Task.Delay(50);
        // Standalone trace reports a hop only after all of its discovery probes finish.
        Assert.Empty(emitted);
        Assert.False(run.IsCompleted);
        secondProbe.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([1, 2], result.Hops.Select(h => h.Ttl));
        Assert.Equal([1, 2], emitted);
        Assert.Equal(3, result.Hops[0].Probes.Count);
        Assert.Equal(0, lookups);
        Assert.Empty(fake.SampledHops);
    }

    /// <summary>ICMP transport with scripted discovery replies per probe.</summary>
    private sealed class DiscoveryScriptTransport(int target) : IIcmpTransport
    {
        private readonly ConcurrentDictionary<int, int> _discovery = new();
        private readonly object _gate = new();
        private readonly Dictionary<int, int> _activeSampleHops = new();
        private int _discoveryCalls;

        public Dictionary<int, string?[]> Script { get; } = new();
        public Func<int, int, CancellationToken, Task>? OnDiscovery { get; set; }
        public Action<int>? OnSample { get; set; }
        public bool BeyondTargetAnswers { get; set; }
        public bool LoseEveryOtherSample { get; set; }
        public TimeSpan SampleDelay { get; set; }
        public ConcurrentBag<int> SampledHops { get; } = new();
        public int MaxConcurrentSampleHops { get; private set; }

        public async Task WaitForDiscoveryAsync(int ttl)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < until)
            {
                if (_discovery.ContainsKey(ttl))
                    return;
                await Task.Delay(5);
            }
            throw new TimeoutException($"Hop {ttl} discovery did not start.");
        }

        public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            if (!isSample)
            {
                var probe = _discovery.AddOrUpdate(request.Ttl, 1, (_, n) => n + 1);
                Interlocked.Increment(ref _discoveryCalls);
                if (OnDiscovery is not null)
                    await OnDiscovery(request.Ttl, probe, token);
                if (Script.TryGetValue(request.Ttl, out var script))
                {
                    var address = script[Math.Min(probe, script.Length) - 1];
                    return address is null
                        ? new IcmpProbeReply(IcmpEchoStatus.TimedOut, null, 1, 1.0, 0, false, false, false, "TimedOut")
                        : new IcmpProbeReply(IcmpEchoStatus.TtlExpired, address, 1, 1.0, 64, false, false, false, "TtlExpired");
                }
                if (request.Ttl == target)
                    return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
                if (request.Ttl > target && !BeyondTargetAnswers)
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, null, 1, 1.0, 0, false, false, false, "TimedOut");
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired");
            }

            var sampleIndex = ((request.Sequence - 1) % 1000) + 1;
            var hop = (request.Sequence - sampleIndex) / 1000;
            SampledHops.Add(hop);
            lock (_gate)
            {
                _activeSampleHops[hop] = _activeSampleHops.GetValueOrDefault(hop) + 1;
                MaxConcurrentSampleHops = Math.Max(MaxConcurrentSampleHops, _activeSampleHops.Count(kv => kv.Value > 0));
            }
            try
            {
                OnSample?.Invoke(hop);
                if (SampleDelay > TimeSpan.Zero)
                    await Task.Delay(SampleDelay, token);
                if (LoseEveryOtherSample && sampleIndex % 2 == 0)
                    return new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
                return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
            }
            finally
            {
                lock (_gate)
                    _activeSampleHops[hop] = Math.Max(0, _activeSampleHops[hop] - 1);
            }
        }
    }

    /// <summary>UDP and TCP probe fake used through <see cref="IcmpTraceEngine.UseTraceProbeHookForTests"/>.</summary>
    private sealed class RouteProbeFake(int target)
    {
        public Func<int, int, CancellationToken, Task>? OnDiscovery { get; set; }
        public Action<int>? OnSample { get; set; }
        public int? SilentHop { get; set; }
        public bool LoseEveryOtherSample { get; set; }

        public async Task<IcmpTraceProbe> ProbeAsync(ProbeProtocol protocol, IPAddress destination, int port, int timeoutMs, int ttl, int probe, bool discovery, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (discovery)
            {
                if (OnDiscovery is not null)
                    await OnDiscovery(ttl, probe, token);
                if (SilentHop == ttl)
                    return new IcmpTraceProbe(ttl, probe, protocol, IcmpEchoStatus.TimedOut, null, 1, "TimedOut") { RoundtripMs = 1 };
                if (ttl >= target)
                    return new IcmpTraceProbe(ttl, probe, protocol, IcmpEchoStatus.Success, destination.ToString(), 1, null) { RoundtripMs = 1 };
                return new IcmpTraceProbe(ttl, probe, protocol, IcmpEchoStatus.TtlExpired, $"198.51.100.{ttl}", 1, null) { RoundtripMs = 1 };
            }

            OnSample?.Invoke(ttl);
            if (LoseEveryOtherSample && probe % 2 == 0)
                return new IcmpTraceProbe(ttl, probe, protocol, IcmpEchoStatus.TimedOut, null, 0, "TimedOut");
            var status = ttl >= target ? IcmpEchoStatus.Success : IcmpEchoStatus.TtlExpired;
            return new IcmpTraceProbe(ttl, probe, protocol, status, destination.ToString(), 1, null) { RoundtripMs = 1 };
        }
    }
}
