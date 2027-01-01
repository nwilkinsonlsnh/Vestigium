using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR19PathpingSamplesElevationTests
{
    private static PathpingElevationRequest BaseRequest(int samples = 10, int intervalMs = 10, long? intervalTicks = null) =>
        new("198.51.100.3", 3, 1, samples, 500, intervalMs, 32, false, ProbeProtocol.Icmp, false, 80, 0, null, RouteFamily.Pv4, null)
        {
            ParallelHops = 3,
            SampleIntervalTicks = intervalTicks
        };

    [Fact]
    public async Task PR19_U05_Helper_validates_and_dispatches_1000_samples()
    {
        foreach (var valid in new[] { 1, 100, 101, 1000 })
            Assert.Null(RequestValidator.ValidatePathping(BaseRequest(samples: valid, intervalMs: 1)));
        foreach (var invalid in new[] { 0, -1, 1001 })
            Assert.NotNull(RequestValidator.ValidatePathping(BaseRequest(samples: invalid, intervalMs: 1)));

        using var _t = IcmpTransportFactory.UseForTests(new SimpleHopTransport(1));
        var dispatcher = new OperationDispatcher();
        var resJson = await dispatcher.DispatchAsync(
            NetworkOperation.Pathping,
            ElevationFrame.SerializePayload(BaseRequest(samples: 1000, intervalMs: 1, intervalTicks: TimeSpan.FromMilliseconds(1).Ticks) with { Target = "198.51.100.1", MaxHops = 1 }),
            (_, _) => Task.CompletedTask,
            CancellationToken.None);

        var result = ElevationFrame.DeserializePayload<PathpingResult>(resJson);
        var hop = Assert.Single(result.Hops);
        Assert.Equal(1000, hop.SampleDetails.Count);
    }

    [Fact]
    public async Task PR19_U11_U19_Elevated_round_trip_samples_exact_ticks_and_timings()
    {
        var fake = new SimpleHopTransport(3, silentSampleHop: 2, partialLossHop: 1);
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var dispatcher = new OperationDispatcher();
        var exactTicks = (TimeSpan.FromSeconds(1) / 30).Ticks; // 333,333 ticks
        var progressHops = new List<PathpingHop>();

        var req = BaseRequest(samples: 3, intervalMs: 33, intervalTicks: exactTicks);
        var reqElem = await RoundTripFrameAsync(req);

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

        var rtResElem = await RoundTripFrameAsync(resElem);
        Assert.True(rtResElem.TryGetProperty("discoveryElapsed", out _));
        Assert.True(rtResElem.TryGetProperty("samplingElapsed", out _));
        Assert.True(rtResElem.TryGetProperty("totalElapsed", out _));

        var result = ElevationFrame.DeserializePayload<PathpingResult>(rtResElem);
        Assert.Equal(3, result.Hops.Count);
        Assert.NotNull(result.DiscoveryElapsed);
        Assert.NotNull(result.SamplingElapsed);
        Assert.NotNull(result.TotalElapsed);
        Assert.True(result.TotalElapsed!.Value > TimeSpan.Zero);

        Assert.Equal(PathpingHopStatus.Responding, result.Hops[0].Status);
        Assert.True(result.Hops[0].RateLimitSuspected);
        Assert.Equal(PathpingHopStatus.NoDirectReply, result.Hops[1].Status);
        Assert.Null(result.Hops[1].LinkLossPercent);
        Assert.Equal(PathpingHopStatus.Responding, result.Hops[2].Status);
        Assert.Null(result.Hops[2].LinkLossPercent);

        Assert.All(progressHops.Where(h => h.Address is not null), h => Assert.Equal(3, h.SampleDetails.Count));
        Assert.NotNull(result.Hops[0].SampleSpan);
        Assert.True(result.Hops[0].SampleSpan!.Value >= TimeSpan.FromMilliseconds(55));
    }

    [Fact]
    public void PR19_U12_Helper_validation_SampleIntervalTicks_and_legacy_request()
    {
        foreach (var validTicks in new long[] { 10_000, 15_000, 333_333, 600_000_000 })
            Assert.Null(RequestValidator.ValidatePathping(BaseRequest(samples: 3, intervalMs: 1, intervalTicks: validTicks)));

        Assert.NotNull(RequestValidator.ValidatePathping(BaseRequest(samples: 3, intervalMs: 1, intervalTicks: -1)));
        Assert.NotNull(RequestValidator.ValidatePathping(BaseRequest(samples: 3, intervalMs: 1, intervalTicks: 600_000_001)));

        // Legacy request without SampleIntervalTicks uses SampleIntervalMs
        Assert.Null(RequestValidator.ValidatePathping(BaseRequest(samples: 3, intervalMs: 10, intervalTicks: null)));
    }

    [Fact]
    public async Task PR19_U13_Max_size_30x1000_JSON_fits_within_4MiB_and_omits_derived_lost()
    {
        var hops = new List<PathpingHop>(30);
        for (var ttl = 1; ttl <= 30; ttl++)
        {
            var samples = new List<PathpingSample>(1000);
            for (var i = 1; i <= 1000; i++)
            {
                var ok = (i % 2) == 0;
                samples.Add(new PathpingSample(ttl * 1000 + i, Math.Round(i * 1.0, 3), ok ? 12.34 : null, ok ? PathpingSampleStatus.Success : PathpingSampleStatus.TimedOut));
            }
            hops.Add(new PathpingHop(ttl, $"198.51.100.{ttl}", 1000, 500, 500, 50.0, ttl < 30 ? 0.0 : null, 12, 12, 12.0)
            {
                SampleDetails = samples,
                Status = PathpingHopStatus.Responding,
                RateLimitSuspected = false
            });
        }

        var walk = new IcmpTraceResult("j", "198.51.100.30", "198.51.100.30", NetworkJobStatus.Success, true, ProbeProtocol.Icmp, 30, []);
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
            Id = "max-1",
            Payload = ElevationFrame.SerializePayload(result)
        }, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);

        Assert.True(ms.Length <= 4 * 1024 * 1024, $"30x1000 frame was {ms.Length} bytes");
        var jsonText = System.Text.Encoding.UTF8.GetString(ms.ToArray(), 4, (int)ms.Length - 4);
        Assert.DoesNotContain("\"lost\":true", jsonText);
        Assert.DoesNotContain("\"lost\":false", jsonText);

        ms.Position = 0;
        var readMsg = await ElevationFrame.ReadAsync(ms, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        var roundTripped = ElevationFrame.DeserializePayload<PathpingResult>(readMsg!.Payload);
        Assert.Equal(30, roundTripped.Hops.Count);
        Assert.Equal(1000, roundTripped.Hops[0].SampleDetails.Count);

        // Progress frame for one hop <= 150 KiB
        using var pms = new MemoryStream();
        await ElevationFrame.WriteAsync(pms, new ElevationMessage
        {
            Kind = ElevationMessageKind.Progress,
            Id = "max-1",
            PayloadType = "PathpingHop",
            Payload = ElevationFrame.SerializePayload(hops[0])
        }, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        Assert.True(pms.Length <= 150 * 1024, $"Progress frame was {pms.Length} bytes");
    }

    [Fact]
    public void PR19_U14_Older_helper_JSON_deserializes_with_defaults()
    {
        var oldHopJson = """
            {"ttl":1,"address":"198.51.100.1","samples":10,"received":10,"lost":0,"hopLossPercent":0,"linkLossPercent":0,"minMs":1,"maxMs":2,"averageMs":1.5}
            """;
        var hop = JsonSerializer.Deserialize<PathpingHop>(oldHopJson, ElevationProtocol.JsonOptions)!;
        Assert.Empty(hop.SampleDetails);
        Assert.Equal(PathpingHopStatus.Unknown, hop.Status);
        Assert.Null(hop.RateLimitSuspected);
        Assert.Null(hop.SampleSpan);

        var oldResJson = """
            {"jobId":"j","target":"198.51.100.1","resolvedAddress":"198.51.100.1","status":"Success","reached":true,"probeProtocol":"Icmp","walk":{"jobId":"w","target":"198.51.100.1","resolvedAddress":"198.51.100.1","status":"Success","reached":true,"probeProtocol":"Icmp","hopCount":0,"hops":[]},"hops":[]}
            """;
        var res = JsonSerializer.Deserialize<PathpingResult>(oldResJson, ElevationProtocol.JsonOptions)!;
        Assert.Null(res.DiscoveryElapsed);
        Assert.Null(res.SamplingElapsed);
        Assert.Null(res.TotalElapsed);
    }

    [Fact]
    public void PR19_U15_Project_files_have_2_6_0_1_4_0_MIT_and_release_notes()
    {
        var root = TestRepoPaths.FindRepoRoot();
        var net = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj"));
        var elev = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj"));
        var host = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "Vestigium.Helpers.Network.Elevated.Host.csproj"));
        var manifest = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "app.manifest"));

        Assert.Contains("<Version>2.7.0</Version>", net);
        Assert.Contains("<Version>1.5.0</Version>", elev);
        Assert.Contains("<Version>1.5.0</Version>", host);
        Assert.Contains("version=\"1.5.0.0\"", manifest);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", net);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", elev);
        Assert.Contains("NullableCounters", net);
        Assert.Contains("sample completion times", net);
        Assert.Contains("sample completion times", elev);
    }

    [Fact]
    public async Task PR19_U22_Helper_enforces_1ms_minimum_interval_for_multiple_samples()
    {
        var badTicks = new long[] { 0, 1, 5_000, 9_999 };
        foreach (var t in badTicks)
        {
            var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
                RequestValidator.ValidatePathping(BaseRequest(samples: 2, intervalMs: 1, intervalTicks: t)));
            Assert.Equal("SampleInterval", ex.ParamName);
            Assert.Contains("1 ms", ex.Message);
        }

        // Legacy SampleIntervalMs = 0 with SamplesPerHop > 1
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RequestValidator.ValidatePathping(BaseRequest(samples: 2, intervalMs: 0, intervalTicks: null)));

        // Dispatcher returns InvalidInput with clean message
        var dispatcher = new OperationDispatcher();
        var elevEx = await Assert.ThrowsAsync<ElevationException>(() =>
            dispatcher.DispatchAsync(
                NetworkOperation.Pathping,
                ElevationFrame.SerializePayload(BaseRequest(samples: 2, intervalMs: 0, intervalTicks: 0)),
                (_, _) => Task.CompletedTask,
                CancellationToken.None));
        Assert.Equal("InvalidInput", elevEx.Code);
        Assert.Equal(PathpingEngine.MinSampleIntervalMessage, elevEx.Message);

        // Single sample with interval 0 succeeds
        using var _t = IcmpTransportFactory.UseForTests(new SimpleHopTransport(1));
        var ok = await dispatcher.DispatchAsync(
            NetworkOperation.Pathping,
            ElevationFrame.SerializePayload(BaseRequest(samples: 1, intervalMs: 0, intervalTicks: 0) with { Target = "198.51.100.1", MaxHops = 1 }),
            (_, _) => Task.CompletedTask,
            CancellationToken.None);
        var res = ElevationFrame.DeserializePayload<PathpingResult>(ok);
        Assert.Single(res.Hops);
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

    private sealed class SimpleHopTransport(int hopCount, int? silentSampleHop = null, int? partialLossHop = null) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var isSample = request.Ttl == 128 && request.Sequence >= 1000;
            if (!isSample)
            {
                if (request.Ttl >= hopCount)
                    return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false, null));
                return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.TtlExpired, $"198.51.100.{request.Ttl}", 1, 1.0, 64, false, false, false, "TtlExpired"));
            }

            var sampleIndex = ((request.Sequence - 1) % 1000) + 1;
            var hop = (request.Sequence - sampleIndex) / 1000;
            if (silentSampleHop == hop || (partialLossHop == hop && sampleIndex == 1))
                return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.TimedOut, request.Destination.ToString(), 0, 0, 0, false, false, false, "TimedOut"));

            return Task.FromResult(new IcmpProbeReply(IcmpEchoStatus.Success, request.Destination.ToString(), 2, 2.25, 64, false, false, false, null));
        }
    }
}
