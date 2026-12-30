using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR16PathMtuForwardingTests
{
    [Fact]
    public async Task PR16_U30_OperationDispatcher_and_host_forward_new_PathMtu_options_and_return_fields()
    {
        var dispatcher = new OperationDispatcher(capabilitiesOnly: false);
        var req = new PathMtuElevationRequest(
            "127.0.0.1",
            2000,
            64,
            1472,
            true,
            0,
            null,
            RouteFamily.Pv4,
            10_000,
            10)
        {
            LimitToAdapterMtu = true,
            StartWithMaxPayload = true
        };

        // 1. A controlled adapter makes the cap observable on every platform.
        var cappedReq = req with { MaxPayload = 2000 };
        var sent = new List<int>();
        var transport = new ForwardingTransport(sent);
        using (EgressLookup.UseForTests(new ForwardingEgressSource(
            EgressLookup.NormalizeMtu(1400, AddressFamily.InterNetwork))))
        using (IcmpTransportFactory.UseForTests(transport))
        {
            var capped = await Dispatch(dispatcher, cappedReq);
            AssertCapped(capped, 1400, 2000);
            Assert.Equal(new[] { 1372 }, sent);

            sent.Clear();
            var uncapped = await Dispatch(dispatcher, cappedReq with { LimitToAdapterMtu = false });
            Assert.Equal(1400, uncapped.AdapterMtu);
            Assert.Equal(2000, uncapped.RequestedMaxPayload);
            Assert.Equal(2000, uncapped.EffectiveMaxPayload);
            Assert.Equal(new[] { 2000 }, sent);

            sent.Clear();
            var classic = await Dispatch(dispatcher, cappedReq with { StartWithMaxPayload = false });
            Assert.Equal(1372, classic.EffectiveMaxPayload);
            Assert.NotEmpty(sent);
            Assert.Equal(64, sent[0]);
            Assert.True(classic.Tries[0].Passed);
            Assert.All(classic.Tries, t => Assert.True(t.Payload <= 1372));

            // Windows loopback reports 0xFFFFFFFF, which .NET reads as -1.
            sent.Clear();
            using (EgressLookup.UseForTests(new ForwardingEgressSource(
                EgressLookup.NormalizeMtu(-1, AddressFamily.InterNetwork))))
            {
                var unknown = await Dispatch(dispatcher, cappedReq);
                Assert.Equal(NetworkJobStatus.Success, unknown.Status);
                Assert.Null(unknown.AdapterMtu);
                Assert.Equal(2000, unknown.RequestedMaxPayload);
                Assert.Equal(2000, unknown.EffectiveMaxPayload);
                Assert.Equal(new[] { 2000 }, sent);
            }
        }

        // 2. Real loopback through the in-process dispatcher.
        var egress = await NetworkHelper.GetEgressAsync("127.0.0.1");
        Assert.NotNull(egress);
        var result = await Dispatch(dispatcher, req);
        AssertRealLoopback(egress, result);

        // 3. Round-trip through the separate SameUserHostLauncher process.
        var launcher = new SameUserHostLauncher();
        await using var provider = new ElevatedNetworkProvider(new ElevationOptions
        {
            Launcher = launcher,
            IsElevatedOverride = () => false,
            IdleTimeout = TimeSpan.FromSeconds(30)
        });

        var start = await provider.StartAsync(ElevationSessionKind.Interactive);
        Assert.True(start.Succeeded, $"Host failed to start: {start.Status} {start.Reason}");

        var hostResult = await provider.ExecuteAsync<PathMtuElevationRequest, PathMtuResult>(
            NetworkOperation.PathMtu,
            req,
            null,
            CancellationToken.None);
        AssertRealLoopback(egress, hostResult);

        // The separate host cannot see the in-process test seams. Use a real local
        // adapter with a known MTU, when present, to verify the cap across the host too.
        var known = await FindKnownLocalAdapterAsync();
        if (known is not null)
        {
            var requested = known.Mtu!.Value - 28 + 1;
            var knownReq = req with
            {
                Target = known.ResolvedAddress,
                InterfaceIndex = known.InterfaceIndex!.Value,
                SourceAddress = known.SourceAddress,
                MaxPayload = requested,
                TimeoutMs = 500,
                MaxDurationMs = 1000,
                MaxProbes = 1
            };
            var knownHost = await provider.ExecuteAsync<PathMtuElevationRequest, PathMtuResult>(
                NetworkOperation.PathMtu,
                knownReq,
                null,
                CancellationToken.None);
            Assert.Equal(known.Mtu, knownHost.AdapterMtu);
            Assert.Equal(requested, knownHost.RequestedMaxPayload);
            Assert.Equal(known.Mtu.Value - 28, knownHost.EffectiveMaxPayload);
            Assert.NotEmpty(knownHost.Tries);
            Assert.Equal(known.Mtu.Value - 28, knownHost.Tries[0].Payload);
        }
    }

    private static async Task<PathMtuResult> Dispatch(OperationDispatcher dispatcher, PathMtuElevationRequest req)
    {
        var response = await dispatcher.DispatchAsync(
            NetworkOperation.PathMtu,
            ElevationFrame.SerializePayload(req),
            (_, _) => Task.CompletedTask,
            CancellationToken.None);
        return ElevationFrame.DeserializePayload<PathMtuResult>(response);
    }

    private static void AssertCapped(PathMtuResult result, int mtu, int requested)
    {
        Assert.Equal(NetworkJobStatus.Success, result.Status);
        Assert.Equal(mtu, result.AdapterMtu);
        Assert.Equal(requested, result.RequestedMaxPayload);
        Assert.Equal(mtu - 28, result.EffectiveMaxPayload);
        var first = Assert.Single(result.Tries);
        Assert.Equal(mtu - 28, first.Payload);
        Assert.True(first.Passed);
        Assert.Equal(PathMtuOutcome.Passed, first.Outcome);
        Assert.Equal(mtu, first.Size);
        Assert.Null(first.TooBigOrigin);
    }

    private static void AssertRealLoopback(NetworkEgress egress, PathMtuResult result)
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.Id == egress.AdapterId);
        if (OperatingSystem.IsWindows())
        {
            // Windows loopback normally reports 0xFFFFFFFF (-1), meaning no usable MTU.
            var raw = nic.GetIPProperties().GetIPv4Properties().Mtu;
            int? expected = raw > 28 ? raw : null;
            Assert.Equal(expected, result.AdapterMtu);
        }
        else
        {
            // Linux and macOS report a usable loopback MTU.
            Assert.True(result.AdapterMtu is > 28, $"Expected positive loopback MTU, got {result.AdapterMtu}.");
        }

        Assert.Equal(egress.Mtu, result.AdapterMtu);
        Assert.Equal(1472, result.RequestedMaxPayload);
        var effective = result.AdapterMtu is { } mtu ? Math.Min(1472, mtu - 28) : 1472;
        Assert.Equal(effective, result.EffectiveMaxPayload);
        Assert.NotEmpty(result.Tries);
        Assert.Equal(effective, result.Tries[0].Payload);
    }

    private static async Task<NetworkEgress?> FindKnownLocalAdapterAsync()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            IPInterfaceProperties props;
            int mtu;
            int index;
            try
            {
                props = nic.GetIPProperties();
                if (!nic.Supports(NetworkInterfaceComponent.IPv4))
                    continue;
                var ipv4 = props.GetIPv4Properties();
                mtu = ipv4.Mtu;
                index = ipv4.Index;
            }
            catch (NetworkInformationException)
            {
                continue;
            }
            catch (PlatformNotSupportedException)
            {
                continue;
            }

            if (index <= 0 || mtu - 28 < 64 || mtu - 28 >= IcmpEchoOptions.MaxBufferSize)
                continue;

            foreach (var unicast in props.UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                    continue;
                var text = address.ToString();
                var egress = await NetworkHelper.GetEgressAsync(
                    text,
                    new NetworkEgressQuery(InterfaceIndex: index, SourceAddress: text, Family: RouteFamily.Pv4));
                if (egress is not null && egress.Mtu == mtu && egress.InterfaceIndex == index)
                    return egress;
            }
        }

        return null;
    }

    private sealed class ForwardingEgressSource(int? mtu) : IEgressSource
    {
        public IReadOnlyList<EgressAdapterSnapshot> GetAdapters() =>
        [
            new EgressAdapterSnapshot(
                "lo", "lo", NetworkInterfaceType.Loopback, OperationalStatus.Up,
                1, 1, 1, mtu, null, [IPAddress.Loopback])
        ];

        public IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family) => [];

        public IPAddress? TryGetOsSelectedLocalAddress(IPAddress destination) => IPAddress.Loopback;
    }

    private sealed class ForwardingTransport(List<int> sent) : IIcmpTransport
    {
        public Task<IcmpProbeReply> SendAsync(IcmpProbeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            sent.Add(request.Payload.Length);
            return Task.FromResult(new IcmpProbeReply(
                IcmpEchoStatus.Success, request.Destination.ToString(), 1, 1.0, 64, false, false, false,
                "127.0.0.1 response"));
        }
    }

    [Fact]
    public void PR16_U31_Old_1_0_0_format_messages_deserialize_cleanly_and_nulls_are_omitted()
    {
        Assert.Equal(1, ElevationProtocol.ProtocolVersion);

        // 1.0.0-format request without LimitToAdapterMtu or StartWithMaxPayload.
        const string oldReqJson = """
            {
              "target": "127.0.0.1",
              "timeoutMs": 2000,
              "minPayload": 64,
              "maxPayload": 1472,
              "hasExplicitMaxPayload": true,
              "interfaceIndex": 0,
              "family": "Pv4",
              "maxDurationMs": 60000,
              "maxProbes": 64
            }
            """;
        var reqElem = JsonSerializer.Deserialize<JsonElement>(oldReqJson);
        var req = ElevationFrame.DeserializePayload<PathMtuElevationRequest>(reqElem);
        Assert.Null(req.LimitToAdapterMtu);
        Assert.Null(req.StartWithMaxPayload);
        Assert.Null(RequestValidator.ValidatePathMtu(req));

        // 1.0.0-format result without AdapterMtu, RequestedMaxPayload, EffectiveMaxPayload, TooBigOrigin, ReplyAddress, Detail.
        const string oldResJson = """
            {
              "jobId": "pmtu-old",
              "target": "127.0.0.1",
              "resolvedAddress": "127.0.0.1",
              "status": "Success",
              "largestPayload": 1472,
              "hitCeiling": true,
              "mtu": 1500,
              "tries": [
                {
                  "payload": 1472,
                  "passed": true,
                  "outcome": "Passed",
                  "status": "Success",
                  "roundtripTimeMs": 1,
                  "size": 1500
                }
              ]
            }
            """;
        var resElem = JsonSerializer.Deserialize<JsonElement>(oldResJson);
        var res = ElevationFrame.DeserializePayload<PathMtuResult>(resElem);
        Assert.Equal(1500, res.Mtu);
        Assert.Null(res.AdapterMtu);
        Assert.Null(res.RequestedMaxPayload);
        Assert.Null(res.EffectiveMaxPayload);
        Assert.Single(res.Tries);
        Assert.Null(res.Tries[0].TooBigOrigin);
        Assert.Null(res.Tries[0].ReplyAddress);
        Assert.Null(res.Tries[0].Detail);

        // Null fields are omitted on serialization.
        var minimal = new PathMtuResult("j", "127.0.0.1", "127.0.0.1", NetworkJobStatus.Success, 1472, true, []);
        var serialized = JsonSerializer.Serialize(minimal, ElevationProtocol.JsonOptions);
        Assert.DoesNotContain("adapterMtu", serialized);
        Assert.DoesNotContain("requestedMaxPayload", serialized);
        Assert.DoesNotContain("effectiveMaxPayload", serialized);
    }
}
