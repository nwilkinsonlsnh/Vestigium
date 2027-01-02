using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class NetworkActionsEngine
{
    private static readonly AsyncLocal<INetworkActionsPlatform?> TestOverride = new();
    private static readonly AsyncLocal<Func<string, NetworkAdapter>?> AdapterLookupOverride = new();

    private static NetworkAdapter LookupAdapter(string name)
        => (AdapterLookupOverride.Value ?? NetworkInventoryEngine.CaptureOne)(name);

    /// <summary>Test seam for the DHCP adapter lookup. Production uses <see cref="NetworkInventoryEngine.CaptureOne"/>.</summary>
    internal static IDisposable UseAdapterLookupForTests(Func<string, NetworkAdapter> lookup)
    {
        var previous = AdapterLookupOverride.Value;
        AdapterLookupOverride.Value = lookup;
        return new LookupScope(previous);
    }

    private sealed class LookupScope(Func<string, NetworkAdapter>? previous) : IDisposable
    {
        public void Dispose() => AdapterLookupOverride.Value = previous;
    }

    internal static (bool Supported, string? Reason) SupportOf(NetworkActionSupport support, NetworkOperation operation) => operation switch
    {
        NetworkOperation.ReleaseDhcp => (support.ReleaseDhcp, support.ReleaseDhcpReason),
        NetworkOperation.RenewDhcp => (support.RenewDhcp, support.RenewDhcpReason),
        NetworkOperation.FlushDnsCache => (support.FlushDnsCache, support.FlushDnsCacheReason),
        NetworkOperation.GetDnsCache => (support.GetDnsCache, support.GetDnsCacheReason),
        NetworkOperation.RegisterDns => (support.RegisterDns, support.RegisterDnsReason),
        _ => (false, "Unsupported OS.")
    };

    private static string ReasonOf(INetworkActionsPlatform platform, NetworkOperation operation)
        => SupportOf(platform.GetSupport(), operation).Reason ?? "Not supported.";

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
        var adapter = LookupAdapter(name);
        if (adapter.Dhcp.IsEnabled == false)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter.");

        var platform = Current;
        if (!SupportOf(platform.GetSupport(), NetworkOperation.ReleaseDhcp).Supported)
            return new NetworkActionResult(NetworkActionStatus.NotSupported, adapter.Name, ReasonOf(platform, NetworkOperation.ReleaseDhcp));
        var route = NetworkElevation.Route(NetworkOperation.ReleaseDhcp, platform.SupportsInProcess(NetworkOperation.ReleaseDhcp));
        if (route == ElevationRoute.BlockedDisabled)
        {
            var provider = NetworkElevation.Current;
            if (provider is { IsEnabled: true } && !platform.SupportsInProcess(NetworkOperation.ReleaseDhcp))
                return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapter.Name, "macOS DHCP release requires Vestigium.Helpers.Network.Elevated. Attach it and run 'enable' to elevate.");
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, adapter.Name, "Privileged mode is required. Run 'enable' to elevate.");
        }
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<DhcpActionElevationRequest, NetworkActionResult>(
                NetworkOperation.ReleaseDhcp, new DhcpActionElevationRequest(adapter.Name), null, token).ConfigureAwait(false);

        return await platform.ReleaseDhcpAsync(adapter, token).ConfigureAwait(false);
    }

    public static async Task<NetworkActionResult> RenewDhcpAsync(string adapterName, CancellationToken token)
    {
        var name = HelperGuard.NotBlank(adapterName, nameof(adapterName)).Trim();
        var adapter = LookupAdapter(name);
        if (adapter.Dhcp.IsEnabled == false)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapter.Name, "DHCP is not enabled on this adapter.");

        var platform = Current;
        if (!SupportOf(platform.GetSupport(), NetworkOperation.RenewDhcp).Supported)
            return new NetworkActionResult(NetworkActionStatus.NotSupported, adapter.Name, ReasonOf(platform, NetworkOperation.RenewDhcp));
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
        if (!SupportOf(platform.GetSupport(), NetworkOperation.FlushDnsCache).Supported)
            return new NetworkActionResult(NetworkActionStatus.NotSupported, null, ReasonOf(platform, NetworkOperation.FlushDnsCache));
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
        if (!SupportOf(platform.GetSupport(), NetworkOperation.GetDnsCache).Supported)
            return new DnsCacheResult(NetworkActionStatus.NotSupported, [], ReasonOf(platform, NetworkOperation.GetDnsCache));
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
        if (!SupportOf(platform.GetSupport(), NetworkOperation.RegisterDns).Supported)
            return new NetworkActionResult(NetworkActionStatus.NotSupported, null, ReasonOf(platform, NetworkOperation.RegisterDns));

        var route = NetworkElevation.Route(NetworkOperation.RegisterDns, platform.SupportsInProcess(NetworkOperation.RegisterDns));
        if (route == ElevationRoute.BlockedDisabled)
            return new NetworkActionResult(NetworkActionStatus.NeedsElevation, null, "Privileged mode is required. Run 'enable' to elevate.");
        if (route == ElevationRoute.UseProvider)
            return await NetworkElevation.Current!.ExecuteAsync<EmptyElevationRequest, NetworkActionResult>(
                NetworkOperation.RegisterDns, new EmptyElevationRequest(), null, token).ConfigureAwait(false);

        return await platform.RegisterDnsAsync(token).ConfigureAwait(false);
    }

    public static NetworkActionSupport GetActionSupport()
        => Current.GetSupport();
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

    /// <summary>
    /// Reports the DHCP and DNS actions the operating system and its running services support.
    /// Elevation only supplies rights; attaching or enabling an elevation provider does not change this result.
    /// </summary>
    public static NetworkActionSupport GetActionSupport()
        => NetworkActionsEngine.GetActionSupport();
}
