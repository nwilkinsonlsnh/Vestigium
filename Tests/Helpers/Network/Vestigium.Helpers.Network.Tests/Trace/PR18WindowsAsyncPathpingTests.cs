using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Vestigium.Helpers.Network;
using Xunit.Abstractions;

namespace Vestigium.Helpers.Network.Tests;

[Collection("Windows.AsyncIcmp")]
public sealed class PR18WindowsAsyncPathpingTests(ITestOutputHelper output)
{
    [Fact]
    public async Task PR18_U17_Windows_async_loopback_ipv4_ipv6_and_cancellation()
    {
        var transport = WindowsIcmpTransport.Instance;
        var payload = new byte[32];
        Array.Fill(payload, (byte)'p');

        var v4 = await transport.SendSampleAsync(
            new IcmpProbeRequest(IPAddress.Loopback, payload, 2000, 128, false, 0, null, 1001),
            CancellationToken.None);
        Assert.Equal(IcmpEchoStatus.Success, v4.Status);

        var v6 = await transport.SendSampleAsync(
            new IcmpProbeRequest(IPAddress.IPv6Loopback, payload, 2000, 128, false, 0, null, 1002),
            CancellationToken.None);
        Assert.Equal(IcmpEchoStatus.Success, v6.Status);

        // Cancel a pending async sample promptly and verify its buffers are released only after completion signals.
        var signalRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ManualResetEvent? capturedEvent = null;
        using (WindowsIcmpTransport.UseAsyncHooksForTests(
            (req, ev, replyBuf, replySize, out winErr) =>
            {
                capturedEvent = ev;
                winErr = 997; // ERROR_IO_PENDING
                _ = Task.Run(async () =>
                {
                    await signalRelease.Task;
                    ev.Set();
                });
                return 0;
            },
            (family, replyBuf, replySize, out winErr) =>
            {
                winErr = 11010; // IP_REQ_TIMED_OUT
                return 0;
            }))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                transport.SendSampleAsync(
                    new IcmpProbeRequest(IPAddress.Loopback, payload, 4000, 128, false, 0, null, 1003),
                    cts.Token));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Cancellation took {sw.Elapsed.TotalMilliseconds:0} ms.");
            Assert.NotNull(capturedEvent);
            Assert.True(WindowsIcmpTransport.ActiveAsyncOperations >= 1);

            signalRelease.TrySetResult();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (WindowsIcmpTransport.ActiveAsyncOperations > 0 && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            Assert.Equal(0, WindowsIcmpTransport.ActiveAsyncOperations);
        }
    }

    [Fact]
    public async Task PR18_U18_Windows_ten_hops_ten_samples_with_silent_hops_finishes_within_six_seconds()
    {
        // Do not raise ThreadPool.SetMinThreads; this proves the event-based Windows path does not block pool threads.
        var silentHops = new HashSet<int> { 1, 4, 7 };
        var sampleSequences = new ConcurrentBag<int>();
        var timedOutBuffers = new ConcurrentDictionary<IntPtr, bool>();
        var timers = new ConcurrentBag<Timer>();
        long lastDiscoveryAt = 0;

        using var _hooks = WindowsIcmpTransport.UseAsyncHooksForTests(
            (req, ev, replyBuf, replySize, out winErr) =>
            {
                winErr = 997; // ERROR_IO_PENDING
                var isSample = req.Ttl == 128 && req.Sequence >= 1000;
                if (!isSample)
                {
                    var t = new Timer(_ =>
                    {
                        var addr = req.Ttl >= 10 ? req.Destination : IPAddress.Parse($"198.51.100.{req.Ttl}");
                        var status = req.Ttl >= 10 ? 0u : 11013u; // IP_SUCCESS or IP_TTL_EXPIRED_TRANSIT
                        WindowsIcmpTransport.WriteIpv4ReplyForTests(replyBuf, addr, status, 2, 64);
                        Interlocked.Exchange(ref lastDiscoveryAt, Stopwatch.GetTimestamp());
                        ev.Set();
                    }, null, 2, Timeout.Infinite);
                    timers.Add(t);
                    return 0;
                }

                var hop = req.Sequence / 1000;
                sampleSequences.Add(req.Sequence);
                if (silentHops.Contains(hop))
                {
                    timedOutBuffers[replyBuf] = true;
                    var t = new Timer(_ => ev.Set(), null, req.TimeoutMs, Timeout.Infinite);
                    timers.Add(t);
                }
                else
                {
                    var t = new Timer(_ =>
                    {
                        WindowsIcmpTransport.WriteIpv4ReplyForTests(replyBuf, req.Destination, 0u, 5, 64);
                        ev.Set();
                    }, null, 5, Timeout.Infinite);
                    timers.Add(t);
                }

                return 0;
            },
            (family, replyBuf, replySize, out winErr) =>
            {
                if (timedOutBuffers.TryRemove(replyBuf, out _))
                {
                    winErr = 11010; // IP_REQ_TIMED_OUT
                    return 0;
                }

                winErr = 0;
                return 1;
            });

        var onHopOrder = new List<int>();
        var progressOrder = new List<int>();
        var options = new PathpingOptions
        {
            MaxHops = 10,
            ProbesPerHop = 1,
            SamplesPerHop = 10,
            SampleInterval = TimeSpan.FromMilliseconds(200),
            Timeout = TimeSpan.FromSeconds(4),
            ParallelHops = 10,
            Protocol = ProbeProtocol.Icmp,
            ResolveNames = false,
            OnHop = h => onHopOrder.Add(h.Ttl)
        };

        var progress = new SyncProgress(p =>
        {
            if (p.Phase == "Sample")
                progressOrder.Add(p.Sequence);
        });

        var result = await PathpingEngine.RunAsync("u18", "198.51.100.10", options, CancellationToken.None, progress).WaitAsync(TimeSpan.FromSeconds(15));
        var doneAt = Stopwatch.GetTimestamp();

        foreach (var t in timers)
            t.Dispose();

        var samplingAfterDiscovery = Stopwatch.GetElapsedTime(Volatile.Read(ref lastDiscoveryAt), doneAt);
        output.WriteLine($"PR18_U18 Windows 10x10 sampling time after last discovery: {samplingAfterDiscovery.TotalSeconds:0.00} s");

        Assert.Equal(NetworkJobStatus.Success, result.Status);
        Assert.Equal(10, result.Hops.Count);
        Assert.Equal(Enumerable.Range(1, 10), onHopOrder);
        Assert.Equal(Enumerable.Range(1, 10), result.Hops.Select(h => h.Ttl));

        var seqs = sampleSequences.ToArray();
        Assert.Equal(100, seqs.Length);
        Assert.Equal(100, seqs.Distinct().Count());

        foreach (var h in result.Hops)
        {
            Assert.Equal(10, h.Samples);
            if (silentHops.Contains(h.Ttl))
            {
                Assert.Equal(0, h.Received);
                Assert.Equal(100.0, h.HopLossPercent);
            }
            else
            {
                Assert.Equal(10, h.Received);
                Assert.Equal(0.0, h.HopLossPercent);
            }
        }

        // Fast hops must finish in NetworkProgress before the 3 silent hops.
        Assert.Equal(10, progressOrder.Count);
        Assert.All(progressOrder.TakeLast(3), ttl => Assert.Contains(ttl, silentHops));

        // 9 * 200 ms + 4000 ms = 5.8 s target; allow scheduling margin up to 7.0 s.
        Assert.True(samplingAfterDiscovery >= TimeSpan.FromSeconds(5.75), $"Too fast: {samplingAfterDiscovery.TotalSeconds:0.00} s");
        Assert.True(samplingAfterDiscovery < TimeSpan.FromSeconds(7.0), $"Too slow: {samplingAfterDiscovery.TotalSeconds:0.00} s");

        var settleDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (WindowsIcmpTransport.ActiveAsyncOperations > 0 && DateTime.UtcNow < settleDeadline)
            await Task.Delay(10);
        Assert.Equal(0, WindowsIcmpTransport.ActiveAsyncOperations);
    }

    private sealed class SyncProgress(Action<NetworkProgress> onReport) : IProgress<NetworkProgress>
    {
        public void Report(NetworkProgress value) => onReport(value);
    }
}
