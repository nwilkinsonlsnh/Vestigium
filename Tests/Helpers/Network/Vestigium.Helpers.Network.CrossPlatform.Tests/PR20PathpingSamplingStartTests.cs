using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR20PathpingSamplingStartTests : IDisposable
{
    private readonly Func<string, CancellationToken, Task<IPHostEntry>> _previous = IcmpTraceEngine.ReverseLookup;

    public void Dispose() => IcmpTraceEngine.ReverseLookup = _previous;

    [Fact]
    public async Task PR20_U11_sampling_starts_before_later_discovery_probes_finish()
    {
        var secondProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new HopTransport(2)
        {
            OnDiscovery = async (ttl, probe, token) =>
            {
                if (ttl == 1 && probe >= 2)
                    await secondProbe.Task.WaitAsync(token);
            },
            OnSample = (hop, _) =>
            {
                if (hop == 1)
                    sampled.TrySetResult();
            }
        };
        using var _ = IcmpTransportFactory.UseForTests(transport);
        var run = NetworkHelper.Pathping("198.51.100.2", Options(probes: 3, samples: 2)).RunAsync();
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(secondProbe.Task.IsCompleted);
        secondProbe.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, result.Hops.Count);
        Assert.True(result.Hops[0].SampleDetails.Count > 0);
        Assert.All(result.Hops[0].SampleDetails, s => Assert.NotNull(s.CompletedOffsetMs));
        Assert.NotNull(result.Hops[0].SamplingStarted);
        Assert.NotNull(result.Hops[0].DiscoveryElapsed);
    }

    [Fact]
    public async Task PR20_U13_blocked_lookup_does_not_hold_sampling()
    {
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IcmpTraceEngine.ReverseLookup = async (_, _) =>
        {
            lookupStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan);
            return new IPHostEntry();
        };
        var transport = new HopTransport(1);
        using var _ = IcmpTransportFactory.UseForTests(transport);
        var clock = Stopwatch.StartNew();
        var result = await NetworkHelper.Pathping("198.51.100.1", Options(probes: 1, samples: 2, resolve: true)).RunAsync().WaitAsync(TimeSpan.FromSeconds(8));
        clock.Stop();
        Assert.True(lookupStarted.Task.IsCompleted);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(6), clock.Elapsed.ToString());
        Assert.Null(result.Hops[0].Name);
        Assert.NotNull(result.Hops[0].LookupElapsed);
        Assert.True(result.Hops[0].LookupElapsed >= TimeSpan.FromMilliseconds(1400));
        Assert.True(result.Hops[0].SampleDetails.Count > 0);
    }

    [Fact]
    public async Task PR20_U14_finished_lookup_is_attached_to_the_final_result()
    {
        IcmpTraceEngine.ReverseLookup = (address, _) => Task.FromResult(new IPHostEntry { HostName = "hop.example" });
        using var _ = IcmpTransportFactory.UseForTests(new HopTransport(1));
        var result = await NetworkHelper.Pathping("198.51.100.1", Options(probes: 1, samples: 1, resolve: true)).RunAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("hop.example", result.Hops[0].Name);
        Assert.Equal("hop.example", result.Walk.Hops[0].Name);
    }

    [Fact]
    public async Task PR20_U16_no_lookup_when_names_are_disabled()
    {
        var calls = 0;
        IcmpTraceEngine.ReverseLookup = (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new IPHostEntry { HostName = "hop.example" });
        };
        using var _ = IcmpTransportFactory.UseForTests(new HopTransport(1));
        var result = await NetworkHelper.Pathping("198.51.100.1", Options(probes: 1, samples: 1, resolve: false)).RunAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(0, calls);
        Assert.Null(result.Hops[0].Name);
        Assert.Null(result.Hops[0].LookupElapsed);
    }

    private static PathpingOptions Options(int probes, int samples, bool resolve = false) => new()
    {
        MaxHops = 3,
        ProbesPerHop = probes,
        SamplesPerHop = samples,
        SampleInterval = TimeSpan.FromMilliseconds(5),
        Timeout = TimeSpan.FromSeconds(1),
        Protocol = ProbeProtocol.Icmp,
        ResolveNames = resolve,
        ParallelHops = 2
    };

    private sealed class HopTransport(int hopCount) : IIcmpTransport
    {
        private readonly ConcurrentDictionary<int, int> _discovery = new();
        public Func<int, int, CancellationToken, Task>? OnDiscovery { get; set; }
        public Action<int, int>? OnSample { get; set; }

        public async Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            if (!isSample)
            {
                var probe = _discovery.AddOrUpdate(request.Ttl, 1, (_, n) => n + 1);
                if (OnDiscovery is not null)
                    await OnDiscovery(request.Ttl, probe, token);
                if (request.Ttl >= hopCount)
                    return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
                return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired");
            }

            var sampleIndex = ((request.Sequence - 1) % 1000) + 1;
            var hop = (request.Sequence - sampleIndex) / 1000;
            OnSample?.Invoke(hop, sampleIndex);
            return new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null);
        }
    }
}
