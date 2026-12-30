namespace Vestigium.Helpers.Network;

public static partial class NetworkHelper
{
    public static async Task<IReadOnlyList<NetworkRoute>> GetRoutesAsync(RouteFamily family = RouteFamily.All, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return await Task.Run(() => GetRoutes(family), cancellation).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<NetworkNeighbor>> GetNeighborsAsync(RouteFamily family = RouteFamily.All, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return await Task.Run(() => GetNeighbors(family), cancellation).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<NetworkConnection>> GetConnectionsAsync(NetworkConnectionQuery? query = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return await Task.Run(() => GetConnections(query), cancellation).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<NetworkLmHostEntry>> GetLmHostsAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return await Task.Run(GetLmHosts, cancellation).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<NetworkNetBiosName>> GetNetBiosNamesAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return await Task.Run(GetNetBiosNames, cancellation).ConfigureAwait(false);
    }

    public static async Task<NetworkNetBiosStats> GetNetBiosStatsAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return await Task.Run(GetNetBiosStats, cancellation).ConfigureAwait(false);
    }

    public static IAsyncEnumerable<IcmpTraceHop> TraceStream(
        string target,
        IcmpTraceOptions? options = null,
        CancellationToken cancellationToken = default)
        => IcmpTraceEngine.StreamAsync(target, options, cancellationToken);

    public static Task<IReadOnlyList<NetworkRoute>> GetRoutesAsync(
        NetworkRouteQuery query,
        CancellationToken cancellationToken = default)
        => Task.Run(() => GetRoutes(query), cancellationToken);

    public static Task<IReadOnlyList<NetworkNeighbor>> GetNeighborsAsync(
        NetworkNeighborQuery query,
        CancellationToken cancellationToken = default)
        => Task.Run(() => GetNeighbors(query), cancellationToken);

    public static Task<NeighborProbeResult> ProbeNeighborAsync(
        string address,
        NeighborProbeOptions? options = null,
        CancellationToken cancellationToken = default)
        => NeighborProbeEngine.ProbeAsync(address, options, cancellationToken);
}
