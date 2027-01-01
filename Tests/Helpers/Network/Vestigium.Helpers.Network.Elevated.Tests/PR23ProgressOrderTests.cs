using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;
using Xunit;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR23ProgressOrderTests
{
    [Fact]
    public async Task PR23_U20_Progress_queue_preserves_enqueue_order_when_the_first_write_is_slow()
    {
        var delivered = new List<int>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new PathpingProgressQueue(async (_, payload) =>
        {
            var sequence = payload.GetProperty("sequence").GetInt32();
            if (sequence == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
            lock (delivered)
                delivered.Add(sequence);
        });

        queue.Enqueue("PathpingHop", JsonSerializer.SerializeToElement(new { sequence = 1 }));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Enqueue("PathpingHop", JsonSerializer.SerializeToElement(new { sequence = 2 }));
        queue.Enqueue("PathpingHop", JsonSerializer.SerializeToElement(new { sequence = 3 }));
        releaseFirst.SetResult();
        await queue.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([1, 2, 3], delivered);
    }

    [Fact]
    public async Task PR23_U22_Helper_keeps_PathpingHop_completion_order_when_the_first_frame_write_is_slow()
    {
        var fake = new DelayedFirstHopTransport();
        using var transport = IcmpTransportFactory.UseForTests(fake);

        var delivered = new List<int>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new OperationDispatcher();
        var req = new PathpingElevationRequest(
            "198.51.100.3", 3, 1, 1, 500, 0, 32, false, ProbeProtocol.Icmp, false, 80, 0, null, RouteFamily.Pv4, null)
        {
            ParallelHops = 3
        };

        var dispatch = dispatcher.DispatchAsync(
            NetworkOperation.Pathping,
            ElevationFrame.SerializePayload(req),
            async (type, payload) =>
            {
                if (type != "PathpingHop")
                    return;
                var hop = payload.Deserialize<PathpingHop>(ElevationProtocol.JsonOptions)!;
                if (delivered.Count == 0 && !firstStarted.Task.IsCompleted)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.ConfigureAwait(false);
                }
                delivered.Add(hop.Ttl);
            },
            CancellationToken.None);

        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseFirst.SetResult();
        var response = await dispatch.WaitAsync(TimeSpan.FromSeconds(10));
        var result = ElevationFrame.DeserializePayload<PathpingResult>(response);
        Assert.Equal([1, 2, 3], result.Hops.Select(h => h.Ttl));
        Assert.Equal(3, delivered.Count);
        Assert.Equal(1, delivered[^1]);
        Assert.Equal(delivered.Distinct().Count(), delivered.Count);
    }

    private sealed class DelayedFirstHopTransport : IIcmpTransport
    {
        public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            if (!isSample)
            {
                if (request.Ttl >= 3)
                    return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired");
            }

            var hop = request.Sequence / 1000;
            await Task.Delay(hop == 1 ? 220 : 10, token);
            return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 2, 2.0, 64, false, false, false, null);
        }
    }
}
