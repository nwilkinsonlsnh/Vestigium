using System.Net;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR20PathpingStartElevationTests
{
    private static PathpingElevationRequest Request(int samples = 3) =>
        new("198.51.100.3", 3, 2, samples, 500, 5, 32, false, ProbeProtocol.Icmp, true, 80, 0, null, RouteFamily.Pv4, null)
        {
            ParallelHops = 3
        };

    [Fact]
    public async Task PR20_U20_elevated_round_trip_carries_hop_timings_names_and_completion_times()
    {
        var previous = IcmpTraceEngine.ReverseLookup;
        IcmpTraceEngine.ReverseLookup = (address, _) => Task.FromResult(new IPHostEntry { HostName = $"hop{address[^1]}.example" });
        try
        {
            using var _t = IcmpTransportFactory.UseForTests(new ElevationRouteTransport(3, silentHop: 2));
            var dispatcher = new OperationDispatcher();
            var progressHops = new List<PathpingHop>();
            var reqElem = await RoundTripFrameAsync(Request());
            var resElem = await dispatcher.DispatchAsync(
                NetworkOperation.Pathping,
                reqElem,
                async (type, payload) =>
                {
                    if (type == "PathpingHop")
                    {
                        var rt = await RoundTripFrameAsync(payload);
                        progressHops.Add(rt.Deserialize<PathpingHop>(ElevationProtocol.JsonOptions)!);
                    }
                },
                CancellationToken.None);

            var rtRes = await RoundTripFrameAsync(resElem);
            var result = ElevationFrame.DeserializePayload<PathpingResult>(rtRes);
            Assert.Equal(3, result.Hops.Count);

            foreach (var hop in result.Hops.Where(h => h.Address is not null))
            {
                Assert.NotNull(hop.DiscoveryElapsed);
                Assert.NotNull(hop.LookupElapsed);
                Assert.NotNull(hop.SamplingStarted);
                Assert.NotNull(hop.SamplingElapsed);
                Assert.NotNull(hop.Name);
                Assert.EndsWith(".example", hop.Name);
                Assert.NotEmpty(hop.SampleDetails);
                Assert.All(hop.SampleDetails, s =>
                {
                    Assert.NotNull(s.CompletedOffsetMs);
                    Assert.True(s.CompletedOffsetMs >= s.SentOffsetMs);
                });
                Assert.Equal(Math.Round(hop.SamplingStarted!.Value.TotalMilliseconds, 3), hop.SampleDetails[0].SentOffsetMs, 3);
            }

            Assert.Equal("hop1.example", result.Hops[0].Name);
            Assert.Equal("hop1.example", result.Walk.Hops.Single(h => h.Ttl == 1).Name);
            Assert.Equal("hop3.example", result.Hops[2].Name);

            var silent = result.Hops[1];
            Assert.Null(silent.Address);
            Assert.NotNull(silent.DiscoveryElapsed);
            Assert.Null(silent.SamplingStarted);

            Assert.NotEmpty(progressHops);
            var answeredProgress = progressHops.Where(h => h.Address is not null).ToList();
            Assert.NotEmpty(answeredProgress);
            Assert.All(answeredProgress, h => Assert.NotNull(h.SamplingStarted));
            Assert.All(answeredProgress.SelectMany(h => h.SampleDetails), s => Assert.NotNull(s.CompletedOffsetMs));
        }
        finally
        {
            IcmpTraceEngine.ReverseLookup = previous;
        }
    }

    [Fact]
    public void PR20_U21_older_elevated_result_without_new_fields_reads_them_as_null()
    {
        var oldHopJson = """
            {"ttl":1,"address":"198.51.100.1","samples":2,"received":2,"lost":0,"hopLossPercent":0,"linkLossPercent":0,"minMs":1,"maxMs":2,"averageMs":1.5,"name":"hop1.example",
             "sampleDetails":[{"sequence":1001,"sentOffsetMs":10.5,"roundtripMs":1.5,"status":"Success"}]}
            """;
        var hop = JsonSerializer.Deserialize<PathpingHop>(oldHopJson, ElevationProtocol.JsonOptions)!;
        Assert.Null(hop.DiscoveryElapsed);
        Assert.Null(hop.LookupElapsed);
        Assert.Null(hop.SamplingStarted);
        Assert.Null(hop.SamplingElapsed);
        Assert.Equal("hop1.example", hop.Name);
        var sample = Assert.Single(hop.SampleDetails);
        Assert.Null(sample.CompletedOffsetMs);
        Assert.Equal(10.5, sample.SentOffsetMs);
    }

    [Fact]
    public async Task PR20_U22_maximum_result_with_completion_times_fits_16MiB_frame()
    {
        var hops = new List<PathpingHop>(30);
        for (var ttl = 1; ttl <= 30; ttl++)
        {
            var samples = new List<PathpingSample>(1000);
            for (var i = 1; i <= 1000; i++)
            {
                var ok = (i % 2) == 0;
                samples.Add(new PathpingSample(ttl * 1000 + i, Math.Round(i * 33.333, 3), ok ? 12.34 : null, ok ? PathpingSampleStatus.Success : PathpingSampleStatus.TimedOut)
                {
                    CompletedOffsetMs = Math.Round(i * 33.333 + 12.345, 3)
                });
            }
            hops.Add(new PathpingHop(ttl, $"198.51.100.{ttl}", 1000, 500, 500, 50.0, ttl < 30 ? 0.0 : null, 12, 12, 12.0, $"hop-{ttl}.example.net")
            {
                SampleDetails = samples,
                Status = PathpingHopStatus.Responding,
                RateLimitSuspected = false,
                DiscoveryElapsed = TimeSpan.FromMilliseconds(1234.567),
                LookupElapsed = TimeSpan.FromMilliseconds(1500),
                SamplingStarted = TimeSpan.FromMilliseconds(2345.678),
                SamplingElapsed = TimeSpan.FromMilliseconds(33333.333)
            });
        }

        var walkHops = hops.Select(h => new IcmpTraceHop(h.Ttl, h.Address, [], h.Name)).ToList();
        var walk = new IcmpTraceResult("j", "198.51.100.30", "198.51.100.30", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, 30, walkHops);
        var result = new PathpingResult("j", "198.51.100.30", "198.51.100.30", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, walk, hops)
        {
            DiscoveryElapsed = TimeSpan.FromSeconds(1),
            SamplingElapsed = TimeSpan.FromSeconds(2),
            TotalElapsed = TimeSpan.FromSeconds(2.5)
        };

        using var ms = new MemoryStream();
        await ElevationFrame.WriteAsync(ms, new ElevationMessage
        {
            Kind = ElevationMessageKind.Response,
            Id = "max-pr20",
            Payload = ElevationFrame.SerializePayload(result)
        }, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);

        Assert.Equal(16 * 1024 * 1024, ElevationProtocol.MaxResponseFrameBytes);
        Assert.True(ms.Length <= ElevationProtocol.MaxResponseFrameBytes, $"30x1000 frame was {ms.Length} bytes");
        ms.Position = 0;
        var readMsg = await ElevationFrame.ReadAsync(ms, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        var back = ElevationFrame.DeserializePayload<PathpingResult>(readMsg!.Payload);
        Assert.Equal(30, back.Hops.Count);
        Assert.Equal(1000, back.Hops[29].SampleDetails.Count);
        Assert.NotNull(back.Hops[29].SampleDetails[999].CompletedOffsetMs);
        Assert.NotNull(back.Hops[0].SamplingStarted);
    }

    [Fact]
    public void PR20_U23_package_versions_are_2_7_0_and_1_5_0_and_MIT()
    {
        var root = TestRepoPaths.FindRepoRoot();
        var net = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj"));
        var elev = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj"));
        var host = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "Vestigium.Helpers.Network.Elevated.Host.csproj"));
        Assert.Contains("<Version>2.12.0</Version>", net);
        Assert.Contains("<Version>1.7.0</Version>", elev);
        Assert.Contains("<Version>1.7.0</Version>", host);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", net);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", elev);
    }

    private static async Task<JsonElement> RoundTripFrameAsync<T>(T payload)
    {
        using var ms = new MemoryStream();
        await ElevationFrame.WriteAsync(ms, new ElevationMessage
        {
            Kind = ElevationMessageKind.Request,
            Id = "rt",
            Payload = ElevationFrame.SerializePayload(payload)
        }, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        ms.Position = 0;
        var msg = await ElevationFrame.ReadAsync(ms, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        return msg!.Payload!.Value;
    }

    private sealed class ElevationRouteTransport(int target, int silentHop) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            if (!isSample)
            {
                if (request.Ttl == silentHop)
                    return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.TimedOut, null, 1, 1.0, 0, false, false, false, "TimedOut"));
                if (request.Ttl >= target)
                    return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
                return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired"));
            }
            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 2, 2.25, 64, false, false, false, null));
        }
    }
}
