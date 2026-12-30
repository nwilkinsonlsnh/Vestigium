using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class NetworkActionsEngine
{
    private static readonly AsyncLocal<INetworkActionsPlatform?> TestOverride = new();

    public static INetworkActionsPlatform Current =>
        TestOverride.Value ?? NetworkPlatform.Dispatch<INetworkActionsPlatform>(
            static () => WindowsNetworkActions.Instance,
            static () => LinuxNetworkActions.Instance,
            static () => MacNetworkActions.Instance,
            static () => UnsupportedNetworkActions.Instance);

    internal static IDisposable UseForTests(INetworkActionsPlatform platform)
    {
        var previous = TestOverride.Value;
        TestOverride.Value = platform;
        return new Scope(previous);
    }

    private sealed class Scope(INetworkActionsPlatform? previous) : IDisposable
    {
        public void Dispose() => TestOverride.Value = previous;
    }

    public static async Task<NetworkActionResult> ReleaseDhcpAsync(string adapterName, CancellationToken token)
    {
        var name = HelperGuard.NotBlank(adapterName, nameof(adapterName)).Trim();
        var adapter = NetworkInventoryEngine.CaptureOne(name);
        if (adapter.Dhcp.IsEnabled == false)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter.");

        var platform = Current;
        var route = NetworkElevation.Route(NetworkOperation.ReleaseDhcp, platform.SupportsInProcess(NetworkOperation.ReleaseDhcp));
        if (route == ElevationRoute.BlockedDisabled)
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapter.Name, "Privileged mode is required. Run 'enable' to elevate.");
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<DhcpActionElevationRequest, NetworkActionResult>(
                NetworkOperation.ReleaseDhcp, new DhcpActionElevationRequest(adapter.Name), null, token).ConfigureAwait(false);

        return await platform.ReleaseDhcpAsync(adapter, token).ConfigureAwait(false);
    }

    public static async Task<NetworkActionResult> RenewDhcpAsync(string adapterName, CancellationToken token)
    {
        var name = HelperGuard.NotBlank(adapterName, nameof(adapterName)).Trim();
        var adapter = NetworkInventoryEngine.CaptureOne(name);
        if (adapter.Dhcp.IsEnabled == false)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter.");

        var platform = Current;
        var route = NetworkElevation.Route(NetworkOperation.RenewDhcp, platform.SupportsInProcess(NetworkOperation.RenewDhcp));
        if (route == ElevationRoute.BlockedDisabled)
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapter.Name, "Privileged mode is required. Run 'enable' to elevate.");
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<DhcpActionElevationRequest, NetworkActionResult>(
                NetworkOperation.RenewDhcp, new DhcpActionElevationRequest(adapter.Name), null, token).ConfigureAwait(false);

        return await platform.RenewDhcpAsync(adapter, token).ConfigureAwait(false);
    }

    public static async Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token)
    {
        var platform = Current;
        var route = NetworkElevation.Route(NetworkOperation.FlushDnsCache, platform.SupportsInProcess(NetworkOperation.FlushDnsCache));
        if (route == ElevationRoute.BlockedDisabled)
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, "Privileged mode is required. Run 'enable' to elevate.");
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<EmptyElevationRequest, NetworkActionResult>(
                NetworkOperation.FlushDnsCache, new EmptyElevationRequest(), null, token).ConfigureAwait(false);

        return await platform.FlushDnsCacheAsync(token).ConfigureAwait(false);
    }

    public static async Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token)
    {
        var platform = Current;
        // R-72 / R-80 / Q-12: GetDnsCache runs in-process without rights where allowed (Windows).
        // Only if the system refuses the read (NeedsElevation, e.g. Linux systemd-resolved) do we consult the elevation provider.
        var direct = await platform.GetDnsCacheAsync(token).ConfigureAwait(false);
        if (direct.Status != NetworkActionStatus.NeedsElevation)
            return direct;

        var route = NetworkElevation.Route(NetworkOperation.GetDnsCache, supportedInProcess: true);
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<EmptyElevationRequest, DnsCacheResult>(
                NetworkOperation.GetDnsCache, new EmptyElevationRequest(), null, token).ConfigureAwait(false);

        return direct;
    }

    public static async Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token)
    {
        var platform = Current;
        if (!platform.SupportsInProcess(NetworkOperation.RegisterDns)
            && !(NetworkElevation.Current?.SupportedOperations.Contains(NetworkOperation.RegisterDns) ?? false))
        {
            return await platform.RegisterDnsAsync(token).ConfigureAwait(false);
        }

        var route = NetworkElevation.Route(NetworkOperation.RegisterDns, platform.SupportsInProcess(NetworkOperation.RegisterDns));
        if (route == ElevationRoute.BlockedDisabled)
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, "Privileged mode is required. Run 'enable' to elevate.");
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<EmptyElevationRequest, NetworkActionResult>(
                NetworkOperation.RegisterDns, new EmptyElevationRequest(), null, token).ConfigureAwait(false);

        return await platform.RegisterDnsAsync(token).ConfigureAwait(false);
    }

    public static NetworkActionSupport GetActionSupport()
    {
        var baseSupport = Current.GetSupport();
        var provider = NetworkElevation.Current;
        if (provider is null)
            return baseSupport;

        var ops = provider.SupportedOperations;
        return baseSupport with
        {
            ReleaseDhcp = baseSupport.ReleaseDhcp || ops.Contains(NetworkOperation.ReleaseDhcp),
            ReleaseDhcpReason = baseSupport.ReleaseDhcp || ops.Contains(NetworkOperation.ReleaseDhcp) ? null : baseSupport.ReleaseDhcpReason,
            RenewDhcp = baseSupport.RenewDhcp || ops.Contains(NetworkOperation.RenewDhcp),
            RenewDhcpReason = baseSupport.RenewDhcp || ops.Contains(NetworkOperation.RenewDhcp) ? null : baseSupport.RenewDhcpReason,
            FlushDnsCache = baseSupport.FlushDnsCache || ops.Contains(NetworkOperation.FlushDnsCache),
            FlushDnsCacheReason = baseSupport.FlushDnsCache || ops.Contains(NetworkOperation.FlushDnsCache) ? null : baseSupport.FlushDnsCacheReason,
            GetDnsCache = baseSupport.GetDnsCache || ops.Contains(NetworkOperation.GetDnsCache),
            GetDnsCacheReason = baseSupport.GetDnsCache || ops.Contains(NetworkOperation.GetDnsCache) ? null : baseSupport.GetDnsCacheReason,
            RegisterDns = baseSupport.RegisterDns || ops.Contains(NetworkOperation.RegisterDns),
            RegisterDnsReason = baseSupport.RegisterDns || ops.Contains(NetworkOperation.RegisterDns) ? null : baseSupport.RegisterDnsReason
        };
    }
}

public static partial class NetworkHelper
{
    public static bool IsElevated => NetworkElevation.IsProcessElevated();

    public static Task<NetworkActionResult> ReleaseDhcpAsync(string adapter, CancellationToken cancellationToken = default)
        => NetworkActionsEngine.ReleaseDhcpAsync(adapter, cancellationToken);

    public static Task<NetworkActionResult> RenewDhcpAsync(string adapter, CancellationToken cancellationToken = default)
        => NetworkActionsEngine.RenewDhcpAsync(adapter, cancellationToken);

    public static Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken cancellationToken = default)
        => NetworkActionsEngine.FlushDnsCacheAsync(cancellationToken);

    public static Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken cancellationToken = default)
        => NetworkActionsEngine.GetDnsCacheAsync(cancellationToken);

    public static Task<NetworkActionResult> RegisterDnsAsync(CancellationToken cancellationToken = default)
        => NetworkActionsEngine.RegisterDnsAsync(cancellationToken);

    public static NetworkActionSupport GetActionSupport()
        => NetworkActionsEngine.GetActionSupport();
}
