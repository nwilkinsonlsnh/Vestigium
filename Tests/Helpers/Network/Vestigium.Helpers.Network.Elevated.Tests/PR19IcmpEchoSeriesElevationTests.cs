using System.Net.Sockets;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

[Collection("Elevated.SharedState")]
public sealed class PR19IcmpEchoSeriesElevationTests
{
    private static IcmpEchoSeriesElevationRequest BaseReq(int count = 30, long? intervalTicks = null, long? maxDurationTicks = null) =>
        new("198.51.100.1", count, intervalTicks ?? (TimeSpan.FromSeconds(1) / 30).Ticks, TimeSpan.FromMilliseconds(500).Ticks, 32, 64, false, maxDurationTicks, 0, null, RouteFamily.Pv4, false);

    [Fact]
    public async Task PR19_U37_Elevated_round_trip_forwarding_live_progress_and_timings()
    {
        var liveReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var helperTransport = new ScriptedHelperSeriesTransport(async (req, ct) =>
        {
            if (req.Sequence == 30)
                await allowFinish.Task.WaitAsync(ct);
            if (req.Sequence % 5 == 0)
                return new IcmpProbeReply(IcmpEchoStatus.TimedOut, req.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut");
            return new IcmpProbeReply(IcmpEchoStatus.Success, req.Destination.ToString(), 3, 3.25, 64, false, false, false, null);
        });

        var localTransport = new RefusingLocalTransport();
        IcmpEchoSeriesElevationRequest? capturedReq = null;
        var dispatcher = new OperationDispatcher(capabilitiesOnly: true);

        var provider = new FakeFrameProvider(async (op, reqObj, onProgress, ct) =>
        {
            Assert.Equal(NetworkOperation.IcmpEchoSeries, op);
            capturedReq = (IcmpEchoSeriesElevationRequest)reqObj;
            using var _helper = IcmpTransportFactory.UseForTests(helperTransport);
            var reqElem = await RoundTripAsync(capturedReq);
            var resElem = await dispatcher.DispatchAsync(
                op,
                reqElem,
                async (type, payload) =>
                {
                    if (type == "IcmpEchoSeriesProgress")
                    {
                        var rt = await RoundTripAsync(payload);
                        var batch = rt.Deserialize<IcmpEchoSeriesProgress>(ElevationProtocol.JsonOptions)!;
                        onProgress?.Invoke(batch);
                    }
                },
                ct);
            var rtRes = await RoundTripAsync(resElem);
            return ElevationFrame.DeserializePayload<IcmpEchoSeriesResult>(rtRes);
        });

        using var _e = NetworkElevation.Attach(provider);
        using var _u = NetworkElevation.UseElevationForTests(false);
        using var _l = IcmpTransportFactory.UseForTests(localTransport);

        var liveSeqs = new List<int>();
        var interval = TimeSpan.FromSeconds(1) / 30;
        var job = NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
        {
            Count = 30,
            Interval = interval,
            Timeout = TimeSpan.FromMilliseconds(500),
            Ttl = 64,
            MaxDuration = TimeSpan.FromSeconds(10),
            OnEcho = entry =>
            {
                liveSeqs.Add(entry.Sequence);
                if (liveSeqs.Count >= 5)
                    liveReceived.TrySetResult();
            }
        });

        var runTask = job.RunAsync();
        await liveReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        allowFinish.TrySetResult();

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, localTransport.SendCalls);
        Assert.NotNull(capturedReq);
        Assert.Equal(interval.Ticks, capturedReq!.IntervalTicks);
        Assert.Equal(job.JobId, result.JobId);
        Assert.Equal(30, result.Sent);
        Assert.Equal(30, result.Echos.Count);
        Assert.Equal(Enumerable.Range(1, 30), result.Echos.Select(e => e.Sequence));
        Assert.Equal(30, liveSeqs.Count);
        Assert.Equal(30, liveSeqs.Distinct().Count());
        Assert.NotNull(result.SendSpan);
        Assert.NotNull(result.EchoElapsed);
        Assert.True(result.TotalElapsed > TimeSpan.Zero);
    }

    [Fact]
    public async Task PR19_U38_Helper_validation_and_dispatch_limits()
    {
        Assert.Null(RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 1, intervalTicks: 0)));
        Assert.Null(RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 10_000, intervalTicks: 10_000)));
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 0, intervalTicks: 10_000)));
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 10_001, intervalTicks: 10_000)));

        Assert.Null(RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 2, intervalTicks: 10_000)));
        foreach (var bad in new long[] { 9_999, 0 })
        {
            var err = RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 2, intervalTicks: bad));
            Assert.Equal(IcmpEchoSeriesEngine.MinIntervalMessage, err);
        }
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq(count: 2, intervalTicks: -1)));
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq() with { Target = "bad;target" }));
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq() with { TimeoutTicks = 1 }));
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq() with { BufferSize = 0 }));
        Assert.NotNull(RequestValidator.ValidateIcmpEchoSeries(BaseReq() with { Ttl = 0 }));

        var dispatcher = new OperationDispatcher();
        var ex = await Assert.ThrowsAsync<ElevationException>(() =>
            dispatcher.DispatchAsync(
                NetworkOperation.IcmpEchoSeries,
                ElevationFrame.SerializePayload(BaseReq(count: 2, intervalTicks: 9_999)),
                (_, _) => Task.CompletedTask,
                CancellationToken.None));
        Assert.Equal("InvalidInput", ex.Code);
        Assert.Equal(IcmpEchoSeriesEngine.MinIntervalMessage, ex.Message);
    }

    [Fact]
    public async Task PR19_U39_Refusal_routing_remaining_time_cancellation_and_older_helper()
    {
        using var _l = IcmpTransportFactory.UseForTests(new RefusingLocalTransport());
        using var _u = NetworkElevation.UseElevationForTests(false);

        // No provider -> Failed + NeedsElevation
        var noProv = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 2, Interval = TimeSpan.FromMilliseconds(1) }).RunAsync();
        Assert.Equal(NetworkJobStatus.Failed, noProv.Status);
        Assert.True(noProv.NeedsElevation);

        // Disabled provider -> Failed + NeedsElevation
        using (NetworkElevation.Attach(new FakeFrameProvider((_, _, _, _) => throw new InvalidOperationException("should not run"), enabled: false)))
        {
            var dis = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 2, Interval = TimeSpan.FromMilliseconds(1) }).RunAsync();
            Assert.Equal(NetworkJobStatus.Failed, dis.Status);
            Assert.True(dis.NeedsElevation);
        }

        // Remaining time < 100 ms -> TimedOut without sending request
        var called = 0;
        using (NetworkElevation.Attach(new FakeFrameProvider((_, _, _, _) => { called++; throw new InvalidOperationException(); })))
        {
            var shortRes = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
            {
                Count = 2, Interval = TimeSpan.FromMilliseconds(1), MaxDuration = TimeSpan.FromMilliseconds(50)
            }).RunAsync();
            Assert.Equal(NetworkJobStatus.TimedOut, shortRes.Status);
            Assert.Equal(0, called);
        }

        // Cancel during elevated run -> returns partial entries and ignores late progress
        var progSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<object>? capturedProgress = null;
        var cbSeqs = new List<int>();
        using (NetworkElevation.Attach(new FakeFrameProvider(async (_, _, onProgress, ct) =>
        {
            capturedProgress = onProgress;
            onProgress?.Invoke(new IcmpEchoSeriesProgress([new IcmpEchoSeriesEntry(1, 0, 2.0, IcmpEchoStatus.Success)]));
            progSent.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null!;
        })))
        {
            using var cts = new CancellationTokenSource();
            var run = NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions
            {
                Count = 5, Interval = TimeSpan.FromMilliseconds(10), OnEcho = e => cbSeqs.Add(e.Sequence)
            }).RunAsync(cts.Token);
            await progSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            var partial = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(NetworkJobStatus.Cancelled, partial.Status);
            Assert.Single(partial.Echos);
            Assert.Null(partial.EchoElapsed);

            // Late progress is ignored
            capturedProgress?.Invoke(new IcmpEchoSeriesProgress([new IcmpEchoSeriesEntry(2, 10, 2.0, IcmpEchoStatus.Success)]));
            Assert.Single(cbSeqs);
        }

        // Older helper returns UnknownOperation -> Failed + NeedsElevation + update message
        using (NetworkElevation.Attach(new FakeFrameProvider((_, _, _, _) =>
            Task.FromException<object>(new ElevationException("UnknownOperation", "Operation 'IcmpEchoSeries' is not on the allow-list.")))))
        {
            var oldRes = await NetworkHelper.IcmpEchoSeries("198.51.100.1", new IcmpEchoSeriesOptions { Count = 2, Interval = TimeSpan.FromMilliseconds(1) }).RunAsync();
            Assert.Equal(NetworkJobStatus.Failed, oldRes.Status);
            Assert.True(oldRes.NeedsElevation);
            Assert.Contains("1.4.0", oldRes.Error);
        }
    }

    [Fact]
    public async Task PR19_U40_Ten_thousand_entries_fit_within_4MiB_and_enum_values_preserved()
    {
        Assert.Equal(0, (int)NetworkOperation.IcmpEcho);
        Assert.Equal(3, (int)NetworkOperation.Pathping);
        Assert.Equal(10, (int)NetworkOperation.RegisterDns);
        Assert.Equal(11, (int)NetworkOperation.IcmpEchoSeries);

        var entries = new List<IcmpEchoSeriesEntry>(10_000);
        for (var i = 1; i <= 10_000; i++)
        {
            var ok = (i % 2) == 0;
            entries.Add(new IcmpEchoSeriesEntry(i, Math.Round(i * 1.0, 3), ok ? 12.34 : null, ok ? IcmpEchoStatus.Success : IcmpEchoStatus.TimedOut)
            {
                Address = "2001:db8::1",
                Ttl = ok ? 64 : null
            });
        }

        var result = new IcmpEchoSeriesResult("j", "2001:db8::1", "2001:db8::1", NetworkJobStatus.Success, 10_000, 5_000, 5_000, entries)
        {
            SendSpan = TimeSpan.FromSeconds(10),
            EchoElapsed = TimeSpan.FromSeconds(10.5),
            TotalElapsed = TimeSpan.FromSeconds(10.6)
        };

        using var ms = new MemoryStream();
        await ElevationFrame.WriteAsync(ms, new ElevationMessage
        {
            Kind = ElevationMessageKind.Response,
            Id = "s-max",
            Payload = ElevationFrame.SerializePayload(result)
        }, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);

        Assert.True(ms.Length <= 4 * 1024 * 1024, $"10,000 entries frame was {ms.Length} bytes");
        var jsonText = System.Text.Encoding.UTF8.GetString(ms.ToArray(), 4, (int)ms.Length - 4);
        Assert.DoesNotContain("\"lost\":true", jsonText);
        Assert.DoesNotContain("\"lost\":false", jsonText);

        ms.Position = 0;
        var msg = await ElevationFrame.ReadAsync(ms, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        var rt = ElevationFrame.DeserializePayload<IcmpEchoSeriesResult>(msg!.Payload);
        Assert.Equal(10_000, rt.Echos.Count);
    }

    private static async Task<JsonElement> RoundTripAsync<T>(T value)
    {
        using var ms = new MemoryStream();
        await ElevationFrame.WriteAsync(ms, new ElevationMessage
        {
            Kind = ElevationMessageKind.Request,
            Id = "rt",
            Payload = ElevationFrame.SerializePayload(value)
        }, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        ms.Position = 0;
        var msg = await ElevationFrame.ReadAsync(ms, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        return msg!.Payload!.Value;
    }

    private sealed class RefusingLocalTransport : IIcmpTransport
    {
        public int SendCalls { get; private set; }
        public string? CheckAccess(AddressFamily family) => "ICMP socket refused (AccessDenied).";
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            SendCalls++;
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.ProtocolForbidden, request.Destination.ToString(), 0, 0, 0, false, false, true, "Refused"));
        }
    }

    private sealed class ScriptedHelperSeriesTransport(Func<IcmpProbeRequest, CancellationToken, Task<IcmpProbeReply>> handler) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token) => handler(request, token);
    }

    private sealed class FakeFrameProvider(
        Func<NetworkOperation, object, Action<object>?, CancellationToken, Task<object>> exec,
        bool enabled = true) : INetworkElevationProvider
    {
        public bool IsEnabled => enabled;
        public IReadOnlySet<NetworkOperation> SupportedOperations => RequestValidator.AllowedOperations;
        public async Task<TResult> ExecuteAsync<TRequest, TResult>(NetworkOperation operation, TRequest request, Action<object>? onProgress, CancellationToken cancellationToken)
            => (TResult)await exec(operation, request!, onProgress, cancellationToken).ConfigureAwait(false);
    }
}
