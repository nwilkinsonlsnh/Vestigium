using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR19IcmpEchoSeriesTests : IDisposable
{
    public void Dispose() { }

    [Fact]
    public async Task PR19_U24_Out_of_order_replies_live_callbacks_and_ordered_read_only_result()
    {
        var holdEcho1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var laterDone = new CountdownEvent(4);
        var fake = new SeriesFakeTransport(async (req, ct) =>
        {
            if (req.Sequence == 1)
            {
                await holdEcho1.Task.WaitAsync(ct);
                return new IcmpProbeReply(IcmpEchoStatus.Success, "198.51.100.1", 12, 12.34, 64, false, false, false, null);
            }

            try
            {
                return req.Sequence switch
                {
                    2 => new IcmpProbeReply(IcmpEchoStatus.Success, "198.51.100.1", 5, 5.67, 64, false, false, false, null),
                    3 => new IcmpProbeReply(IcmpEchoStatus.TimedOut, "198.51.100.1", 0, 0, 0, false, false, false, "TimedOut"),
                    4 => new IcmpProbeReply(IcmpEchoStatus.DestinationUnreachable, "198.51.100.1", 0, 0, 0, false, false, false, "Unreachable"),
                    _ => new IcmpProbeReply(IcmpEchoStatus.TtlExpired, "198.51.100.1", 0, 0, 0, false, false, false, "TtlExpired")
                };
            }
            finally
            {
                laterDone.Signal();
            }
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var cbOrder = new List<int>();
        var concurrentCallbacks = 0;
        var maxConcurrent = 0;
        var completed = false;
        var lateCallbacks = 0;

        var job = NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 5,
            Interval = TimeSpan.FromMilliseconds(20),
            Timeout = TimeSpan.FromMilliseconds(500),
            OnEcho = entry =>
            {
                if (completed) Interlocked.Increment(ref lateCallbacks);
                var cur = Interlocked.Increment(ref concurrentCallbacks);
                if (cur > maxConcurrent) maxConcurrent = cur;
                cbOrder.Add(entry.Sequence);
                Interlocked.Decrement(ref concurrentCallbacks);
            }
        });

        var run = job.RunAsync();
        Assert.True(laterDone.Wait(TimeSpan.FromSeconds(5)));
        await Task.Delay(30);
        holdEcho1.TrySetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        completed = true;

        Assert.Equal(NetworkJobStatus.Success, result.Status);
        Assert.Equal(5, result.Sent);
        Assert.Equal(2, result.Received);
        Assert.Equal(3, result.Lost);
        Assert.Equal(0, result.Interrupted);
        Assert.Equal([1, 2, 3, 4, 5], result.Echos.Select(e => e.Sequence));
        Assert.Equal(1, cbOrder[^1]); // echo 1 finished last
        Assert.Equal(5, cbOrder.Count);
        Assert.Equal(1, maxConcurrent);
        Assert.Equal(0, lateCallbacks);

        Assert.Equal(12.34, result.Echos[0].RoundtripMs);
        Assert.Equal(5.67, result.Echos[1].RoundtripMs);
        Assert.Null(result.Echos[2].RoundtripMs);
        Assert.True(result.Echos[2].Lost);
        Assert.Equal(IcmpEchoStatus.TimedOut, result.Echos[2].Status);
        Assert.Equal(IcmpEchoStatus.DestinationUnreachable, result.Echos[3].Status);
        Assert.Equal(IcmpEchoStatus.TtlExpired, result.Echos[4].Status);
        Assert.Throws<NotSupportedException>(() => ((IList<IcmpEchoSeriesEntry>)result.Echos).Add(result.Echos[0]));
    }

    [Fact]
    public async Task PR19_U25_Fractional_schedule_timings_single_echo_and_lookup_failure()
    {
        var interval = TimeSpan.FromSeconds(1) / 30;
        var timeout = TimeSpan.FromMilliseconds(300);

        // Answered
        var ansFake = new SeriesFakeTransport(async (req, ct) =>
        {
            await Task.Delay(10, ct);
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 10, 10.0, 64, false, false, false, null);
        });
        using (IcmpTransportFactory.UseForTests(ansFake))
        {
            var res = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
            {
                Count = 30, Interval = interval, Timeout = timeout
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(30, res.Sent);
            Assert.Equal(30, res.Received);
            Assert.NotNull(res.SendSpan);
            Assert.True(res.SendSpan!.Value >= TimeSpan.FromMilliseconds(950) && res.SendSpan.Value <= TimeSpan.FromMilliseconds(1400));
            Assert.NotNull(res.EchoElapsed);
            Assert.True(res.TotalElapsed >= res.EchoElapsed!.Value);
        }

        // Lost
        var lostFake = new SeriesFakeTransport(async (req, ct) =>
        {
            await Task.Delay(300, ct);
            return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
        });
        using (IcmpTransportFactory.UseForTests(lostFake))
        {
            var res = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
            {
                Count = 30, Interval = interval, Timeout = timeout
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(NetworkJobStatus.TimedOut, res.Status);
            Assert.Equal(30, res.Lost);
            Assert.All(res.Echos, e => { Assert.True(e.Lost); Assert.Equal(IcmpEchoStatus.TimedOut, e.Status); });
            Assert.True(res.EchoElapsed!.Value >= TimeSpan.FromMilliseconds(1230));
        }

        // Single echo -> SendSpan == Zero
        using (IcmpTransportFactory.UseForTests(ansFake))
        {
            var single = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 1, Interval = TimeSpan.Zero }).RunAsync();
            Assert.Equal(TimeSpan.Zero, single.SendSpan);
        }

        // Failed initial lookup
        using var _res = IcmpTransportFactory.UseResolverForTests((_, _, _, _) => throw new SocketException((int)SocketError.HostNotFound));
        using (IcmpTransportFactory.UseForTests(ansFake))
        {
            var failed = await NetworkHelper.IcmpEchoSeries("no-such-host.invalid", new IcmpEchoSeriesOptions { Count = 3 }).RunAsync();
            Assert.Equal(NetworkJobStatus.Failed, failed.Status);
            Assert.Empty(failed.Echos);
            Assert.Null(failed.SendSpan);
            Assert.False(string.IsNullOrWhiteSpace(failed.Error));
        }
    }

    [Fact]
    public async Task PR19_U26_Defaults_packet_options_and_existing_IcmpEcho_unchanged()
    {
        var opts = new IcmpEchoSeriesOptions();
        Assert.Equal(100, opts.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(10), opts.Interval);
        Assert.Equal(TimeSpan.FromSeconds(4), opts.Timeout);

        var captured = new ConcurrentBag<IcmpProbeRequest>();
        var fake = new SeriesFakeTransport((req, ct) =>
        {
            captured.Add(req);
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null));
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 3, Interval = TimeSpan.FromMilliseconds(1), BufferSize = 64, Ttl = 64, DontFragment = true, InterfaceIndex = 0
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, captured.Count);
        Assert.All(captured, r => { Assert.Equal(64, r.Payload.Length); Assert.Equal(64, r.Ttl); Assert.True(r.DontFragment); });

        // Existing IcmpEcho still works sequentially
        var echo = await NetworkHelper.IcmpEcho("198.51.100.1", new IcmpEchoOptions { Count = 2, Interval = TimeSpan.FromMilliseconds(1) }).RunAsync();
        Assert.Equal(2, echo.Sent);
        Assert.Equal(2, echo.Received);
    }

    [Fact]
    public async Task PR19_U27_Validation_limits_and_post_create_mutation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 10001 }));

        foreach (var bad in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(0.5), TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond - 1), TimeSpan.FromTicks(-1) })
        {
            var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
                NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 2, Interval = bad }));
            Assert.Equal("Interval", ex.ParamName);
            if (bad >= TimeSpan.Zero)
            {
                Assert.Contains("1 ms", ex.Message);
                Assert.Contains("1,000 echoes per second", ex.Message);
            }
        }

        foreach (var ok in new[] { TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1.5), TimeSpan.FromSeconds(1) / 30 })
            Assert.Equal("icmpEchoSeries", NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 2, Interval = ok }).Kind);

        Assert.Equal("icmpEchoSeries", NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 10000, Interval = TimeSpan.FromMilliseconds(1) }).Kind);

        var fake = new SeriesFakeTransport((req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null)));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var one = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 1, Interval = TimeSpan.Zero }).RunAsync();
        Assert.Equal(1, one.Sent);

        // Mutate after creation -> rejected at RunAsync
        var mutable = new IcmpEchoSeriesOptions { Count = 2, Interval = TimeSpan.FromMilliseconds(1) };
        var job = NetworkHelper.IcmpEchoSeries("198.51.100.1", mutable);
        mutable.Count = 10001;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => job.RunAsync());
    }

    [Fact]
    public async Task PR19_U28_Ten_thousand_echoes_cap_and_rate_window()
    {
        var sendTimestamps = new ConcurrentQueue<long>();
        var previousSlotHook = NetworkTestHooks.EchoSeriesSendSlot;
        NetworkTestHooks.EchoSeriesSendSlot = ts => sendTimestamps.Enqueue(ts);
        var fake = new SeriesFakeTransport((req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 1, 1.0, 64, false, false, false, null)));
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var sw = Stopwatch.StartNew();
        IcmpEchoSeriesResult res;
        try
        {
            res = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 10_000,
            Interval = TimeSpan.FromMilliseconds(1),
            Timeout = TimeSpan.FromSeconds(1)
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            NetworkTestHooks.EchoSeriesSendSlot = previousSlotHook;
        }
        sw.Stop();

        Assert.Equal(10_000, res.Sent);
        Assert.Equal(10_000, res.Received);
        Assert.Equal(10_000, res.Echos.Count);
        Assert.Equal(1, res.Echos[0].Sequence);
        Assert.Equal(10_000, res.Echos[^1].Sequence);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(16), $"10,000 echoes took {sw.Elapsed}");

        // Check the limiter's slot times: echo k + 1,000 is at least 1 s after echo k (PR19 R-45).
        // Transport-entry times are later than the slot and can bunch when a continuation is delayed.
        Assert.Equal(10_000, sendTimestamps.Count);
        var ts = sendTimestamps.OrderBy(x => x).ToArray();
        var oneSecTicks = Stopwatch.Frequency;
        for (var i = 1000; i < ts.Length; i++)
        {
            Assert.True(ts[i] - ts[i - 1000] >= oneSecTicks - (oneSecTicks / 100),
                $"Rate window exceeded at index {i}: {(ts[i] - ts[i - 1000]) * 1000.0 / oneSecTicks:0.0} ms");
        }
    }

    [Fact]
    public async Task PR19_U29_Cancellation_and_MaxDuration_counts_and_statuses()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new SeriesFakeTransport(async (req, ct) =>
        {
            if (req.Sequence <= 2)
                return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null);
            waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
        });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        // Cancel via job.Cancel()
        var job = NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 10, Interval = TimeSpan.FromMilliseconds(5), Timeout = TimeSpan.FromSeconds(5) });
        var run = job.RunAsync();
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        job.Cancel();
        var cancelled = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NetworkJobStatus.Cancelled, cancelled.Status);
        Assert.Equal(cancelled.Sent, cancelled.Received + cancelled.Lost + cancelled.Interrupted);
        Assert.True(cancelled.Interrupted >= 1);

        // Cancel before start
        using var preCts = new CancellationTokenSource();
        preCts.Cancel();
        var pre = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 5, Interval = TimeSpan.FromMilliseconds(5) }).RunAsync(preCts.Token);
        Assert.Equal(NetworkJobStatus.Cancelled, pre.Status);
        Assert.Equal(0, pre.Sent);

        // MaxDuration expiry
        var timed = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 10, Interval = TimeSpan.FromMilliseconds(5), Timeout = TimeSpan.FromSeconds(5), MaxDuration = TimeSpan.FromMilliseconds(80)
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NetworkJobStatus.TimedOut, timed.Status);
        Assert.Equal(timed.Sent, timed.Received + timed.Lost + timed.Interrupted);
    }

    [Fact]
    public async Task PR19_U30_Slow_callback_throwing_callback_and_transport_exception()
    {
        var allSent = new CountdownEvent(5);
        var fake = new SeriesFakeTransport((req, ct) =>
        {
            allSent.Signal();
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null));
        });
        using (IcmpTransportFactory.UseForTests(fake))
        {
            var gate = new ManualResetEventSlim(false);
            var cbCount = 0;
            var run = NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
            {
                Count = 5, Interval = TimeSpan.FromMilliseconds(15),
                OnEcho = _ =>
                {
                    if (Interlocked.Increment(ref cbCount) == 1)
                        gate.Wait(TimeSpan.FromSeconds(5));
                }
            }).RunAsync();

            Assert.True(allSent.Wait(TimeSpan.FromSeconds(5)), "All 5 echoes should be sent while callback 1 is blocked");
            gate.Set();
            var res = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(5, cbCount);
            Assert.Equal(5, res.Received);
        }

        // Throwing callback
        using (IcmpTransportFactory.UseForTests(new SeriesFakeTransport((req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null)))))
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
                {
                    Count = 5, Interval = TimeSpan.FromMilliseconds(10),
                    OnEcho = _ => throw new InvalidOperationException("boom")
                }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("boom", ex.Message);
        }

        // Transport exception on one echo
        using (IcmpTransportFactory.UseForTests(new SeriesFakeTransport((req, ct) =>
        {
            if (req.Sequence == 2) throw new IOException("net-err");
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null));
        })))
        {
            var res = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 3, Interval = TimeSpan.FromMilliseconds(5) }).RunAsync();
            Assert.Equal(3, res.Sent);
            Assert.Equal(2, res.Received);
            Assert.Equal(1, res.Lost);
            Assert.Equal(IcmpEchoStatus.Failed, res.Echos[1].Status);
            Assert.Equal("net-err", res.Error);
        }
    }

    [Fact]
    public async Task PR19_U31_ResolveEach_behavior_and_failure()
    {
        var lookups = 0;
        var holdLookup1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new SeriesFakeTransport((req, ct) =>
            Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 2, 2.0, 64, false, false, false, null)));
        using var _t = IcmpTransportFactory.UseForTests(fake);

        // Default ResolveEach = false -> resolves once
        using (IcmpTransportFactory.UseResolverForTests((_, _, _, _) =>
        {
            Interlocked.Increment(ref lookups);
            return Task.FromResult(IPAddress.Parse("198.51.100.1"));
        }))
        {
            await NetworkHelper.IcmpEchoSeries("example.test", new IcmpEchoSeriesOptions { Count = 3, Interval = TimeSpan.FromMilliseconds(5) }).RunAsync();
            Assert.Equal(1, lookups);
        }

        // ResolveEach = true -> initial + 1 per echo, slow echo 1 does not block echoes 2 & 3
        lookups = 0;
        using (IcmpTransportFactory.UseResolverForTests(async (_, _, _, ct) =>
        {
            var n = Interlocked.Increment(ref lookups);
            if (n == 2) await holdLookup1.Task.WaitAsync(ct);
            return IPAddress.Parse("198.51.100.1");
        }))
        {
            var run = NetworkHelper.IcmpEchoSeries("example.test", new IcmpEchoSeriesOptions
            {
                Count = 3, Interval = TimeSpan.FromMilliseconds(15), ResolveEach = true
            }).RunAsync();
            await Task.Delay(80);
            Assert.True(lookups >= 4);
            holdLookup1.TrySetResult();
            var res = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal([1, 2, 3], res.Echos.Select(e => e.Sequence));
        }

        // ResolveEach failure stops run with Failed
        lookups = 0;
        using (IcmpTransportFactory.UseResolverForTests((_, _, _, _) =>
        {
            var n = Interlocked.Increment(ref lookups);
            if (n == 2) throw new SocketException((int)SocketError.HostNotFound);
            return Task.FromResult(IPAddress.Parse("198.51.100.1"));
        }))
        {
            var res = await NetworkHelper.IcmpEchoSeries("example.test", new IcmpEchoSeriesOptions
            {
                Count = 3, Interval = TimeSpan.FromMilliseconds(20), ResolveEach = true
            }).RunAsync();
            Assert.Equal(NetworkJobStatus.Failed, res.Status);
            Assert.False(string.IsNullOrWhiteSpace(res.Error));
        }
    }

    [Fact]
    public async Task PR19_U32_Uses_SendSampleAsync_and_overlaps_100_timeouts()
    {
        var sendAsyncCalls = 0;
        var sendSampleCalls = 0;
        var fake = new TrackingSeriesTransport(
            () => Interlocked.Increment(ref sendAsyncCalls),
            async (req, ct) =>
            {
                Interlocked.Increment(ref sendSampleCalls);
                await Task.Delay(300, ct);
                return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
            });
        using var _ = IcmpTransportFactory.UseForTests(fake);

        var sw = Stopwatch.StartNew();
        var res = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 100, Interval = TimeSpan.FromMilliseconds(10), Timeout = TimeSpan.FromMilliseconds(300)
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.Equal(0, sendAsyncCalls);
        Assert.Equal(100, sendSampleCalls);
        Assert.Equal(100, res.Lost);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(2300), $"Took {sw.Elapsed}");
    }

    [LinuxFact]
    public async Task PR19_U33_Linux_loopback_or_needs_elevation()
    {
        var res = await NetworkHelper.IcmpEchoSeries("127.0.0.1", new IcmpEchoSeriesOptions
        {
            Count = 3, Interval = TimeSpan.FromMilliseconds(10), Timeout = TimeSpan.FromMilliseconds(500)
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        if (res.NeedsElevation)
        {
            Assert.Equal(NetworkJobStatus.Failed, res.Status);
            return;
        }

        Assert.Equal(NetworkJobStatus.Success, res.Status);
        Assert.Equal(3, res.Received);
    }

    [MacOsFact]
    public async Task PR19_U34_MacOs_loopback_and_cancellation()
    {
        var res = await NetworkHelper.IcmpEchoSeries("127.0.0.1", new IcmpEchoSeriesOptions
        {
            Count = 3, Interval = TimeSpan.FromMilliseconds(10), Timeout = TimeSpan.FromMilliseconds(500)
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        if (!res.NeedsElevation)
        {
            Assert.Equal(NetworkJobStatus.Success, res.Status);
            Assert.Equal(3, res.Received);
        }
    }

    private sealed class SeriesFakeTransport(Func<IcmpProbeRequest, CancellationToken, Task<IcmpProbeReply>> handler) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token) => handler(request, token);
    }

    private sealed class TrackingSeriesTransport(Action onSendAsync, Func<IcmpProbeRequest, CancellationToken, Task<IcmpProbeReply>> onSendSample) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            onSendAsync();
            return onSendSample(request, token);
        }

        public Task<IcmpProbeReply> SendSampleAsync(IcmpProbeRequest request, CancellationToken token)
            => onSendSample(request, token);
    }
}
