using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Vestigium.Helpers.Network;
using Xunit.Abstractions;

namespace Vestigium.Helpers.Network.Tests;

[Collection("Windows.AsyncIcmp")]
public sealed class PR19WindowsEchoSeriesTests(ITestOutputHelper output)
{
    [Fact]
    public async Task PR19_U35_Windows_1000_echoes_over_1s_to_silent_target_finishes_in_about_2s()
    {
        // Do not raise ThreadPool.SetMinThreads; proves event-based Windows path does not block pool threads.
        var sequences = new ConcurrentBag<int>();
        var timedOutBuffers = new ConcurrentDictionary<IntPtr, bool>();
        var timers = new ConcurrentBag<Timer>();

        using var _hooks = WindowsIcmpTransport.UseAsyncHooksForTests(
            (req, ev, replyBuf, replySize, out winErr) =>
            {
                winErr = 997; // ERROR_IO_PENDING
                sequences.Add(req.Sequence);
                timedOutBuffers[replyBuf] = true;
                var t = new Timer(_ => ev.Set(), null, req.TimeoutMs, Timeout.Infinite);
                timers.Add(t);
                return 0;
            },
            (family, replyBuf, replySize, out winErr) =>
            {
                timedOutBuffers.TryRemove(replyBuf, out _);
                winErr = 11010; // IP_REQ_TIMED_OUT
                return 0;
            });

        var sw = Stopwatch.StartNew();
        var result = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 1000,
            Interval = TimeSpan.FromMilliseconds(1),
            Timeout = TimeSpan.FromSeconds(1)
        }).RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        foreach (var t in timers)
            t.Dispose();

        output.WriteLine($"PR19_U35 Windows 1000 echoes over 1s (1s timeout): elapsed={sw.Elapsed.TotalSeconds:0.00}s, SendSpan={result.SendSpan?.TotalSeconds:0.000}s");

        Assert.Equal(NetworkJobStatus.TimedOut, result.Status);
        Assert.Equal(1000, result.Sent);
        Assert.Equal(0, result.Received);
        Assert.Equal(1000, result.Lost);
        Assert.Equal(1000, result.Echos.Count);
        Assert.Equal(Enumerable.Range(1, 1000), result.Echos.Select(e => e.Sequence));
        Assert.All(result.Echos, e => Assert.Equal(IcmpEchoStatus.TimedOut, e.Status));
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(1950) && sw.Elapsed < TimeSpan.FromMilliseconds(3500),
            $"Expected ~2s (1.95s..3.5s), got {sw.Elapsed}");

        // Wait briefly for cleanup to settle
        var deadline = Stopwatch.StartNew();
        while (WindowsIcmpTransport.ActiveAsyncOperations > 0 && deadline.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(10);
        Assert.Equal(0, WindowsIcmpTransport.ActiveAsyncOperations);
    }

    [Fact]
    public async Task PR19_U36_Windows_loopback_ipv4_ipv6_and_cancellation()
    {
        foreach (var target in new[] { "127.0.0.1", "::1" })
        {
            var res = await NetworkHelper.IcmpEchoSeries(target, new IcmpEchoSeriesOptions
            {
                Count = 3,
                Interval = TimeSpan.FromMilliseconds(10),
                Timeout = TimeSpan.FromSeconds(1),
                BufferSize = 48,
                Ttl = 64
            }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(NetworkJobStatus.Success, res.Status);
            Assert.Equal(3, res.Received);
            Assert.Equal([1, 2, 3], res.Echos.Select(e => e.Sequence));
        }

        // Cancel while echoes are waiting on Windows async path
        var pendingEvents = new ConcurrentBag<ManualResetEvent>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (WindowsIcmpTransport.UseAsyncHooksForTests(
            (req, ev, replyBuf, replySize, out winErr) =>
            {
                winErr = 997;
                pendingEvents.Add(ev);
                started.TrySetResult();
                return 0;
            },
            (family, replyBuf, replySize, out winErr) =>
            {
                winErr = 11010;
                return 0;
            }))
        {
            using var cts = new CancellationTokenSource();
            var run = NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
            {
                Count = 5,
                Interval = TimeSpan.FromMilliseconds(5),
                Timeout = TimeSpan.FromSeconds(5)
            }).RunAsync(cts.Token);

            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            var cancelled = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(NetworkJobStatus.Cancelled, cancelled.Status);

            foreach (var ev in pendingEvents)
                ev.Set();

            var deadline = Stopwatch.StartNew();
            while (WindowsIcmpTransport.ActiveAsyncOperations > 0 && deadline.Elapsed < TimeSpan.FromSeconds(2))
                await Task.Delay(10);
            Assert.Equal(0, WindowsIcmpTransport.ActiveAsyncOperations);
        }
    }
}
