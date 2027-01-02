using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR18PathpingProgressTests
{
    [Fact]
    public async Task PR18_U13_Helper_sends_PathpingHop_in_completion_order_and_caller_keeps_OnHop_ordered()
    {
        var fake = new DelayedFirstHopTransport();
        using var _t = IcmpTransportFactory.UseForTests(fake);

        var dispatcher = new OperationDispatcher();
        var frameTtls = new List<int>();
        var req = new PathpingElevationRequest(
            "198.51.100.3", 3, 1, 1, 500, 0, 32, false, ProbeProtocol.Icmp, false, 80, 0, null, RouteFamily.Pv4, null)
        {
            ParallelHops = 3
        };

        var response = await dispatcher.DispatchAsync(
            NetworkOperation.Pathping,
            ElevationFrame.SerializePayload(req),
            (type, payload) =>
            {
                if (type == "PathpingHop")
                {
                    var hop = payload.Deserialize<PathpingHop>(ElevationProtocol.JsonOptions)!;
                    frameTtls.Add(hop.Ttl);
                }
                return Task.CompletedTask;
            },
            CancellationToken.None);

        var result = ElevationFrame.DeserializePayload<PathpingResult>(response);
        Assert.Equal([1, 2, 3], result.Hops.Select(h => h.Ttl));
        Assert.Equal(3, frameTtls.Count);
        // Hop 1 was delayed 220 ms while hops 2 and 3 finished in 10 ms, so hop 1 arrives last.
        Assert.Equal(1, frameTtls[^1]);
    }

    [Fact]
    public void PR18_U15_Project_files_have_2_5_0_1_3_0_MIT_and_release_notes()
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
