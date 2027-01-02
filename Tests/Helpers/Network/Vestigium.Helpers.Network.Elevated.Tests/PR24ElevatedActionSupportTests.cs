using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR24ElevatedActionSupportTests
{
    private static readonly NetworkOperation[] Five =
    [
        NetworkOperation.ReleaseDhcp,
        NetworkOperation.RenewDhcp,
        NetworkOperation.FlushDnsCache,
        NetworkOperation.GetDnsCache,
        NetworkOperation.RegisterDns
    ];

    [Fact]
    public async Task PR24_U13_real_provider_does_not_change_support()
    {
        var platforms = new INetworkActionsPlatform[]
        {
            new LinuxNetworkActions(new EmptyProbe()),
            new MacNetworkActions(_ => true)
        };
        foreach (var platform in platforms)
        {
            using var _ = NetworkActionsEngine.UseForTests(platform);
            var baseline = NetworkHelper.GetActionSupport();

            var idle = new ElevatedNetworkProvider();
            using (NetworkElevation.Attach(idle))
            {
                Assert.Equal(baseline, NetworkHelper.GetActionSupport());
                foreach (var op in Five)
                    Assert.Contains(op, idle.SupportedOperations);
            }

            var started = new ElevatedNetworkProvider(new ElevationOptions { IsElevatedOverride = () => true });
            var start = await started.StartAsync();
            Assert.True(start.Succeeded || started.IsEnabled);
            using (NetworkElevation.Attach(started))
                Assert.Equal(baseline, NetworkHelper.GetActionSupport());
            await started.DisposeAsync();
        }
    }

    [Fact]
    public void PR24_U14_protocol_allow_list_still_contains_the_five_actions()
    {
        var provider = new ElevatedNetworkProvider();
        foreach (var op in Five)
            Assert.Contains(op, provider.SupportedOperations);
    }

    private sealed class EmptyProbe : IActionSupportProbe
    {
        public bool IsServiceAvailable(string serviceName) => false;
        public bool FileExists(string path) => false;
    }
}
