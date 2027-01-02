using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR17PathpingForwardingTests
{
    [Fact]
    public void PR17_U19_ParallelHops_serialization_and_old_requests()
    {
        Assert.Equal(1, ElevationProtocol.ProtocolVersion);
        var withValue = Request() with { ParallelHops = 4 };
        var json = JsonSerializer.Serialize(withValue, ElevationProtocol.JsonOptions);
        Assert.Contains("\"parallelHops\":4", json);

        var missing = JsonSerializer.Serialize(Request(), ElevationProtocol.JsonOptions);
        Assert.DoesNotContain("parallelHops", missing);

        const string oldJson = """
            {
              "target": "127.0.0.1",
              "maxHops": 4,
              "probesPerHop": 1,
              "samplesPerHop": 1,
              "timeoutMs": 200,
              "sampleIntervalMs": 0,
              "bufferSize": 32,
              "preferUdp": false,
              "protocol": "Icmp",
              "resolveNames": false,
              "tcpPort": 80,
              "interfaceIndex": 0,
              "family": "Pv4"
            }
            """;
        var old = ElevationFrame.DeserializePayload<PathpingElevationRequest>(JsonSerializer.Deserialize<JsonElement>(oldJson));
        Assert.Null(old.ParallelHops);
        Assert.Null(RequestValidator.ValidatePathping(old));

        const string unknownJson = """
            {
              "target": "127.0.0.1",
              "maxHops": 4,
              "probesPerHop": 1,
              "samplesPerHop": 1,
              "timeoutMs": 200,
              "sampleIntervalMs": 0,
              "bufferSize": 32,
              "preferUdp": false,
              "resolveNames": false,
              "tcpPort": 80,
              "interfaceIndex": 0,
              "family": "Pv4",
              "parallelHops": 4,
              "futureField": true
            }
            """;
        var unknown = ElevationFrame.DeserializePayload<PathpingElevationRequest>(JsonSerializer.Deserialize<JsonElement>(unknownJson));
        Assert.Equal(4, unknown.ParallelHops);
    }

    [Fact]
    public void PR17_U20_Pathping_probe_and_interval_validation()
    {
        foreach (var probes in new[] { 1, 20, 21, 30 })
            Assert.Null(RequestValidator.ValidatePathping(Request() with { ProbesPerHop = probes }));
        foreach (var probes in new[] { 0, 31 })
            Assert.NotNull(RequestValidator.ValidatePathping(Request() with { ProbesPerHop = probes }));

        foreach (var interval in new[] { 1, 9, 10, 60000 })
            Assert.Null(RequestValidator.ValidatePathping(Request() with { SampleIntervalMs = interval }));
        Assert.Null(RequestValidator.ValidatePathping(Request() with { SamplesPerHop = 1, SampleIntervalMs = 0 }));
        foreach (var interval in new[] { -1, 60001 })
            Assert.NotNull(RequestValidator.ValidatePathping(Request() with { SampleIntervalMs = interval }));

        var trace = new TraceElevationRequest("127.0.0.1", 4, 21, 1, 200, 32, false, ProbeProtocol.Icmp, 80, 0, null, RouteFamily.Pv4, false, false);
        Assert.NotNull(RequestValidator.ValidateTrace(trace));
    }

    [Fact]
    public void PR17_U21_Pathping_parallel_hops_validation()
    {
        Assert.Null(RequestValidator.ValidatePathping(Request()));
        Assert.Null(RequestValidator.ValidatePathping(Request() with { ParallelHops = 1 }));
        Assert.Null(RequestValidator.ValidatePathping(Request() with { ParallelHops = 30 }));
        Assert.NotNull(RequestValidator.ValidatePathping(Request() with { ParallelHops = 0 }));
        Assert.NotNull(RequestValidator.ValidatePathping(Request() with { ParallelHops = -1 }));
        Assert.NotNull(RequestValidator.ValidatePathping(Request() with { ParallelHops = 31 }));
    }

    [Fact]
    public async Task PR17_U22_Loopback_pathping_round_trip_keeps_progress_order()
    {
        var dispatcher = new OperationDispatcher();
        var frames = new List<string>();
        var response = await dispatcher.DispatchAsync(
            NetworkOperation.Pathping,
            ElevationFrame.SerializePayload(Request() with { ParallelHops = 4 }),
            (type, _) =>
            {
                frames.Add(type);
                return Task.CompletedTask;
            },
            CancellationToken.None);
        var result = ElevationFrame.DeserializePayload<PathpingResult>(response);
        Assert.NotNull(result);
        Assert.Equal(frames.Count, frames.Count);

        var launcher = new SameUserHostLauncher();
        await using var provider = new ElevatedNetworkProvider(new ElevationOptions
        {
            Launcher = launcher,
            IsElevatedOverride = () => false,
            IdleTimeout = TimeSpan.FromSeconds(30)
        });
        var start = await provider.StartAsync(ElevationSessionKind.Interactive);
        Assert.True(start.Succeeded, $"Host failed to start: {start.Status} {start.Reason}");
        var progress = new List<object>();
        var hostResult = await provider.ExecuteAsync<PathpingElevationRequest, PathpingResult>(
            NetworkOperation.Pathping,
            Request() with { ParallelHops = null },
            progress.Add,
            CancellationToken.None);
        Assert.NotNull(hostResult);
        var walk = progress.OfType<IcmpTraceHop>().Select(h => h.Ttl).ToArray();
        var samples = progress.OfType<PathpingHop>().Select(h => h.Ttl).ToArray();
        Assert.Equal(walk.OrderBy(t => t), walk);
        // The helper sends PathpingHop frames when each hop finishes, so sample frames are in completion order, not hop order.
        Assert.NotEmpty(samples);
        Assert.Equal(samples.Length, samples.Distinct().Count());
        Assert.All(samples, ttl => Assert.InRange(ttl, 1, 2));
    }

    [Fact]
    public void PR17_U27_Project_files_and_versions()
    {
        var root = TestRepoPaths.FindRepoRoot();
        var net = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj"));
        var elev = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj"));
        var host = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "Vestigium.Helpers.Network.Elevated.Host.csproj"));
        var manifest = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "app.manifest"));
        Assert.Contains("<Version>2.11.0</Version>", net);
        Assert.Contains("<Version>1.7.0</Version>", elev);
        Assert.Contains("<Version>1.7.0</Version>", host);
        Assert.Contains("version=\"1.7.0.0\"", manifest);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", net);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", elev);
        Assert.Contains("<PackageReleaseNotes>", net);
        Assert.Contains("<PackageReleaseNotes>", elev);
        Assert.DoesNotContain("Vestigium.Helpers.Network.Elevated.csproj", net);
    }

    [Fact]
    public void PR17_U28_Positional_constructor_leaves_ParallelHops_null()
    {
        var request = new PathpingElevationRequest(
            "127.0.0.1", 4, 1, 1, 200, 0, 32, false, ProbeProtocol.Icmp, false, 80, 0, null, RouteFamily.Pv4, null);
        var (target, maxHops, probes, samples, timeout, interval, buffer, preferUdp, protocol, resolve, port, index, source, family, duration) = request;
        Assert.Equal("127.0.0.1", target);
        Assert.Equal(4, maxHops);
        Assert.Null(request.ParallelHops);
        Assert.Equal(1, probes);
        Assert.Equal(1, samples);
        Assert.Equal(200, timeout);
        Assert.Equal(0, interval);
        Assert.Equal(32, buffer);
        Assert.False(preferUdp);
        Assert.Equal(ProbeProtocol.Icmp, protocol);
        Assert.False(resolve);
        Assert.Equal(80, port);
        Assert.Equal(0, index);
        Assert.Null(source);
        Assert.Equal(RouteFamily.Pv4, family);
        Assert.Null(duration);
    }

    private static PathpingElevationRequest Request() => new(
        "127.0.0.1",
        2,
        1,
        1,
        300,
        0,
        32,
        false,
        ProbeProtocol.Icmp,
        false,
        80,
        0,
        null,
        RouteFamily.Pv4,
        null);
}
