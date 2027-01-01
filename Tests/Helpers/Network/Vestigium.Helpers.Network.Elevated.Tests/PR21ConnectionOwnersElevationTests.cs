using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;
using Xunit;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR21ConnectionOwnersElevationTests
{
    [Fact]
    public async Task PR21_U22_Elevated_helper_returns_rows_duplicates_owners_and_OwnerStatus_through_JSON_frame()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var dispatcher = new OperationDispatcher();
        var req = new GetConnectionsElevationRequest(TransportProtocol.Tcp, true, false, RouteFamily.Pv4, port, null, null);
        var reqElem = await RoundTripFrameAsync(req);
        var resElem = await dispatcher.DispatchAsync(NetworkOperation.GetConnections, reqElem, (_, _) => Task.CompletedTask, CancellationToken.None);
        var rtRes = await RoundTripFrameAsync(resElem);
        var rows = ElevationFrame.DeserializePayload<IReadOnlyList<NetworkConnection>>(rtRes);

        var match = Assert.Single(rows, r => r.LocalPort == port && r.ProcessId == Environment.ProcessId);
        Assert.Equal(ConnectionOwnerStatus.Identified, match.OwnerStatus);
        Assert.False(match.OwnerHidden);
        Assert.Equal(TcpState.Listen, match.TcpConnectionState);

        // Duplicate rows and explicit OwnerStatus survive the JSON frame
        IReadOnlyList<NetworkConnection> synthetic =
        [
            new(TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 3702, null, null, null, 9668, "svchost") { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 3702, null, null, null, 9668, "svchost") { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "10.0.0.2", 50000, "10.0.0.3", 443, "TimeWait", null, null) { OwnerStatus = ConnectionOwnerStatus.NoOwner },
        ];
        var rtSynth = await RoundTripFrameAsync(ElevationFrame.SerializePayload(synthetic));
        var back = ElevationFrame.DeserializePayload<IReadOnlyList<NetworkConnection>>(rtSynth);
        Assert.Equal(3, back.Count);
        Assert.Equal(ConnectionOwnerStatus.Identified, back[0].OwnerStatus);
        Assert.Equal(ConnectionOwnerStatus.Identified, back[1].OwnerStatus);
        Assert.Equal(ConnectionOwnerStatus.NoOwner, back[2].OwnerStatus);
        Assert.Null(back[0].State);
        Assert.Null(back[0].TcpConnectionState);
        Assert.Equal(TcpState.TimeWait, back[2].TcpConnectionState);
    }

    [Fact]
    public void PR21_U23_Older_JSON_without_OwnerStatus_and_UDP_Listen_loads_and_filters_correctly()
    {
        var oldJson = """
            [
              {"protocol":"Udp","family":"InterNetwork","localAddress":"0.0.0.0","localPort":5353,"state":"Listen","processId":100,"processName":"mdns","ownerHidden":false},
              {"protocol":"Udp","family":"InterNetwork","localAddress":"10.0.0.2","localPort":49515,"remoteAddress":"172.217.112.4","remotePort":443,"state":"Listen","processId":200,"processName":"browser","ownerHidden":false},
              {"protocol":"Tcp","family":"InterNetwork","localAddress":"0.0.0.0","localPort":80,"state":"Listen","processId":4,"processName":"System","ownerHidden":false}
            ]
            """;

        var rows = JsonSerializer.Deserialize<IReadOnlyList<NetworkConnection>>(oldJson, ElevationProtocol.JsonOptions)!;
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(ConnectionOwnerStatus.Unspecified, r.OwnerStatus));
        Assert.Null(rows[0].TcpConnectionState);
        Assert.Null(rows[1].TcpConnectionState);
        Assert.Equal(TcpState.Listen, rows[2].TcpConnectionState);

        // TCP-only listening excludes the older UDP rows
        var tcpListen = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(TransportProtocol.Tcp, ListeningOnly: true));
        Assert.Single(tcpListen);
        Assert.Equal(80, tcpListen[0].LocalPort);

        // ListeningOnly excludes connected UDP row even when older helper stamped State = "Listen"
        var listen = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(ListeningOnly: true));
        Assert.Equal([5353, 80], listen.Select(r => r.LocalPort).ToArray());

        // Caller re-filters rows returned by an older elevated helper
        var provider = new OldHelperProvider(rows);
        using var _e = NetworkElevation.UseElevationForTests(false);
        using var _ = NetworkElevation.Attach(provider);
        var viaElev = NetworkStackEngine.GetConnections(
            new NetworkConnectionQuery(ListeningOnly: true),
            (_, _) => [new NetworkConnection(TransportProtocol.Tcp, AddressFamily.InterNetwork, "0.0.0.0", 22, null, null, "Listen", null, null) { OwnerStatus = ConnectionOwnerStatus.Hidden, OwnerHidden = true }]);
        Assert.Equal([5353, 80], viaElev.Select(r => r.LocalPort).ToArray());
    }

    private static async Task<JsonElement> RoundTripFrameAsync<T>(T value)
    {
        using var ms = new MemoryStream();
        var msg = new ElevationMessage
        {
            Kind = ElevationMessageKind.Response,
            Id = "pr21",
            Payload = ElevationFrame.SerializePayload(value)
        };
        await ElevationFrame.WriteAsync(ms, msg, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        ms.Position = 0;
        var back = await ElevationFrame.ReadAsync(ms, ElevationProtocol.MaxResponseFrameBytes, CancellationToken.None);
        return back!.Payload!.Value;
    }

    private sealed class OldHelperProvider(IReadOnlyList<NetworkConnection> rows) : INetworkElevationProvider
    {
        public bool IsEnabled => true;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation> { NetworkOperation.GetConnections };
        public Task<TResult> ExecuteAsync<TRequest, TResult>(
            NetworkOperation operation,
            TRequest request,
            Action<object>? onProgress,
            CancellationToken cancellationToken)
            => Task.FromResult((TResult)(object)rows);
    }
}
