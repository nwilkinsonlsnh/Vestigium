using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

// NetworkElevation and NetworkTestHooks are process-wide. This collection runs alone,
// after the parallel collections, so no other test observes an attached fake provider.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedNetworkStateCollection
{
    public const string Name = "CrossPlatform.SharedNetworkState";
}

internal sealed class SharedNetworkStateSnapshot
{
    private readonly INetworkElevationProvider? _provider = NetworkElevation.Current;
    private readonly string? _procRoot = NetworkTestHooks.ProcRoot;

    public void RestoreAndVerify()
    {
        var current = NetworkElevation.Current;
        NetworkTestHooks.ProcRoot = _procRoot;
        Assert.Same(_provider, current);
    }
}
