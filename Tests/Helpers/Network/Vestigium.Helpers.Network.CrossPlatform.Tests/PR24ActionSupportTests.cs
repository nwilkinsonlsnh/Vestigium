using System.Net.NetworkInformation;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR24ActionSupportTests
{
    private static readonly NetworkOperation[] Five =
    [
        NetworkOperation.ReleaseDhcp,
        NetworkOperation.RenewDhcp,
        NetworkOperation.FlushDnsCache,
        NetworkOperation.GetDnsCache,
        NetworkOperation.RegisterDns
    ];

    private static void AssertSameSupport(NetworkActionSupport expected, NetworkActionSupport actual)
        => Assert.Equal(expected, actual);

    private static void ForEachProviderState(Action assert)
    {
        assert();
        foreach (var state in new (bool Enabled, NetworkOperation[] Ops)[]
        {
            (false, Five),
            (true, Five),
            (true, [])
        })
        {
            var provider = new FakeElevationProvider(state.Enabled, state.Ops);
            using (NetworkElevation.Attach(provider))
                assert();
            Assert.Equal(0, provider.Calls);
        }
        assert();
    }

    [Fact]
    public void PR24_U01_windows_support_is_all_five()
    {
        var platform = new WindowsNetworkActions();
        using var _ = NetworkActionsEngine.UseForTests(platform);
        ForEachProviderState(() =>
        {
            var s = NetworkHelper.GetActionSupport();
            Assert.True(s.ReleaseDhcp && s.RenewDhcp && s.FlushDnsCache && s.GetDnsCache && s.RegisterDns);
            Assert.Null(s.ReleaseDhcpReason);
            Assert.Null(s.RenewDhcpReason);
            Assert.Null(s.FlushDnsCacheReason);
            Assert.Null(s.GetDnsCacheReason);
            Assert.Null(s.RegisterDnsReason);
        });
    }

    [Fact]
    public void PR24_U02_linux_service_combinations()
    {
        for (var mask = 0; mask < 16; mask++)
        {
            var probe = new FakeProbe
            {
                NetworkManager = (mask & 1) != 0,
                Networkd = (mask & 2) != 0,
                Resolved = (mask & 4) != 0,
                Monitor = (mask & 8) != 0
            };
            using var _ = NetworkActionsEngine.UseForTests(new LinuxNetworkActions(probe));
            ForEachProviderState(() =>
            {
                var s = NetworkHelper.GetActionSupport();
                var dhcp = probe.NetworkManager || probe.Networkd;
                Assert.Equal(dhcp, s.ReleaseDhcp);
                Assert.Equal(dhcp, s.RenewDhcp);
                Assert.Equal(probe.Resolved, s.FlushDnsCache);
                Assert.Equal(probe.Resolved && probe.Monitor, s.GetDnsCache);
                Assert.False(s.RegisterDns);
                Assert.Equal(dhcp ? null : "Neither NetworkManager nor systemd-networkd is running.", s.ReleaseDhcpReason);
                Assert.Equal(dhcp ? null : "Neither NetworkManager nor systemd-networkd is running.", s.RenewDhcpReason);
                Assert.Equal(probe.Resolved ? null : "systemd-resolved is not running.", s.FlushDnsCacheReason);
                Assert.Equal(probe.Resolved && probe.Monitor ? null : "systemd-resolved 254 or later (io.systemd.Resolve.Monitor) is not available.", s.GetDnsCacheReason);
                Assert.Equal("Dynamic DNS registration is not supported on Linux.", s.RegisterDnsReason);
            });
        }
    }

    [Fact]
    public void PR24_U03_linux_missing_bus_or_failing_probe()
    {
        var probe = new FakeProbe { Fail = true };
        using var _ = NetworkActionsEngine.UseForTests(new LinuxNetworkActions(probe));
        var s = NetworkHelper.GetActionSupport();
        Assert.False(s.ReleaseDhcp || s.RenewDhcp || s.FlushDnsCache || s.GetDnsCache || s.RegisterDns);
    }

    [Fact]
    public void PR24_U04_linux_queries_only_known_services_once()
    {
        var probe = new FakeProbe { NetworkManager = true, Resolved = true, Monitor = true };
        using var _ = NetworkActionsEngine.UseForTests(new LinuxNetworkActions(probe));
        NetworkHelper.GetActionSupport();
        Assert.Equal(
            ["org.freedesktop.NetworkManager", "org.freedesktop.network1", "org.freedesktop.resolve1"],
            probe.Services);
        Assert.Equal([LinuxNetworkActions.ResolvedVarlinkSocket], probe.Paths);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PR24_U05_macos_release_follows_ipconfig(bool present)
    {
        var mac = new MacNetworkActions(path => present && path == "/usr/sbin/ipconfig");
        using var _ = NetworkActionsEngine.UseForTests(mac);
        ForEachProviderState(() =>
        {
            var s = NetworkHelper.GetActionSupport();
            Assert.Equal(present, s.ReleaseDhcp);
            Assert.Equal(present ? null : "/usr/sbin/ipconfig is not available.", s.ReleaseDhcpReason);
            Assert.True(s.RenewDhcp && s.FlushDnsCache);
            Assert.False(s.GetDnsCache || s.RegisterDns);
            Assert.Equal("macOS does not expose a public DNS cache listing API.", s.GetDnsCacheReason);
            Assert.Equal("Dynamic DNS registration is not supported on macOS.", s.RegisterDnsReason);
        });
    }

    [Fact]
    public void PR24_U06_unsupported_os()
    {
        using var _ = NetworkActionsEngine.UseForTests(UnsupportedNetworkActions.Instance);
        ForEachProviderState(() =>
        {
            var s = NetworkHelper.GetActionSupport();
            Assert.False(s.ReleaseDhcp || s.RenewDhcp || s.FlushDnsCache || s.GetDnsCache || s.RegisterDns);
            Assert.Equal("Unsupported OS.", s.ReleaseDhcpReason);
            Assert.Equal("Unsupported OS.", s.RegisterDnsReason);
        });
    }

    [Fact]
    public void PR24_U07_linux_support_is_read_again()
    {
        var probe = new FakeProbe();
        using var _ = NetworkActionsEngine.UseForTests(new LinuxNetworkActions(probe));
        Assert.False(NetworkHelper.GetActionSupport().FlushDnsCache);
        probe.Resolved = true;
        Assert.True(NetworkHelper.GetActionSupport().FlushDnsCache);
        probe.Resolved = false;
        Assert.False(NetworkHelper.GetActionSupport().FlushDnsCache);
    }

    [Fact]
    public void PR24_U08_elevation_override_does_not_change_support()
    {
        var probe = new FakeProbe();
        using var platform = NetworkActionsEngine.UseForTests(new LinuxNetworkActions(probe));
        foreach (var elevated in new[] { false, true })
        {
            using var _ = NetworkElevation.UseElevationForTests(elevated);
            var before = NetworkHelper.GetActionSupport();
            var provider = new FakeElevationProvider(true, Five);
            using (NetworkElevation.Attach(provider))
            {
                AssertSameSupport(before, NetworkHelper.GetActionSupport());
                Assert.Equal(0, provider.Calls);
            }
        }
    }

    [Fact]
    public async Task PR24_U09_unsupported_actions_return_not_supported_before_privilege()
    {
        var adapter = FakeAdapter(dhcp: true);
        using var lookup = NetworkActionsEngine.UseAdapterLookupForTests(_ => adapter);
        var platforms = new INetworkActionsPlatform[]
        {
            new LinuxNetworkActions(new FakeProbe()),
            new MacNetworkActions(_ => false),
            UnsupportedNetworkActions.Instance
        };
        foreach (var platform in platforms)
        {
            using var _ = NetworkActionsEngine.UseForTests(platform);
            var support = NetworkHelper.GetActionSupport();
            foreach (var providerState in new FakeElevationProvider?[] { null, new(false, Five), new(true, Five) })
            {
                using var attached = providerState is null ? null : NetworkElevation.Attach(providerState);
                if (!support.ReleaseDhcp)
                {
                    var r = await NetworkHelper.ReleaseDhcpAsync(adapter.Name);
                    Assert.Equal(NetworkActionStatus.NotSupported, r.Status);
                    Assert.Equal(support.ReleaseDhcpReason, r.Detail);
                }
                if (!support.RenewDhcp)
                {
                    var r = await NetworkHelper.RenewDhcpAsync(adapter.Name);
                    Assert.Equal(NetworkActionStatus.NotSupported, r.Status);
                    Assert.Equal(support.RenewDhcpReason, r.Detail);
                }
                if (!support.FlushDnsCache)
                {
                    var r = await NetworkHelper.FlushDnsCacheAsync();
                    Assert.Equal(NetworkActionStatus.NotSupported, r.Status);
                    Assert.Equal(support.FlushDnsCacheReason, r.Detail);
                }
                if (!support.GetDnsCache)
                {
                    var r = await NetworkHelper.GetDnsCacheAsync();
                    Assert.Equal(NetworkActionStatus.NotSupported, r.Status);
                    Assert.Equal(support.GetDnsCacheReason, r.Detail);
                }
                if (!support.RegisterDns)
                {
                    var r = await NetworkHelper.RegisterDnsAsync();
                    Assert.Equal(NetworkActionStatus.NotSupported, r.Status);
                    Assert.Equal(support.RegisterDnsReason, r.Detail);
                }
                if (providerState is not null)
                    Assert.Equal(0, providerState.Calls);
            }
        }
    }

    [Fact]
    public async Task PR24_U09_dhcp_disabled_stays_not_applicable()
    {
        using var lookup = NetworkActionsEngine.UseAdapterLookupForTests(_ => FakeAdapter(dhcp: false));
        using var _ = NetworkActionsEngine.UseForTests(new LinuxNetworkActions(new FakeProbe()));
        var r = await NetworkHelper.ReleaseDhcpAsync("eth0");
        Assert.Equal(NetworkActionStatus.NotApplicable, r.Status);
    }

    [Fact]
    public async Task PR24_U10_supported_action_keeps_privilege_routing()
    {
        using var platform = NetworkActionsEngine.UseForTests(new FakeSupportedPlatform());
        using var elevation = NetworkElevation.UseElevationForTests(false);
        var disabled = new FakeElevationProvider(false, Five);
        using (NetworkElevation.Attach(disabled))
        {
            var r = await NetworkHelper.FlushDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.NeedsElevation, r.Status);
            Assert.Equal(0, disabled.Calls);
        }
        var enabled = new FakeElevationProvider(true, Five);
        using (NetworkElevation.Attach(enabled))
        {
            var r = await NetworkHelper.FlushDnsCacheAsync();
            Assert.Equal(1, enabled.Calls);
            Assert.Equal(NetworkActionStatus.Succeeded, r.Status);
        }
    }

    [Fact]
    public async Task PR24_U12_macos_release_routing()
    {
        var adapter = FakeAdapter(dhcp: true);
        using var lookup = NetworkActionsEngine.UseAdapterLookupForTests(_ => adapter);
        using var elevation = NetworkElevation.UseElevationForTests(false);
        using (NetworkActionsEngine.UseForTests(new MacNetworkActions(_ => true)))
        {
            var none = await NetworkHelper.ReleaseDhcpAsync(adapter.Name);
            Assert.Equal(NetworkActionStatus.NeedsElevation, none.Status);
            Assert.Contains("Vestigium.Helpers.Network.Elevated", none.Detail);

            var without = new FakeElevationProvider(true, [NetworkOperation.RenewDhcp]);
            using (NetworkElevation.Attach(without))
            {
                var r = await NetworkHelper.ReleaseDhcpAsync(adapter.Name);
                Assert.Equal(NetworkActionStatus.NeedsElevation, r.Status);
                Assert.Contains("Vestigium.Helpers.Network.Elevated", r.Detail);
                Assert.Equal(0, without.Calls);
            }

            var disabled = new FakeElevationProvider(false, Five);
            using (NetworkElevation.Attach(disabled))
            {
                var r = await NetworkHelper.ReleaseDhcpAsync(adapter.Name);
                Assert.Equal(NetworkActionStatus.NeedsElevation, r.Status);
                Assert.Contains("Privileged mode", r.Detail);
            }

            var enabled = new FakeElevationProvider(true, Five);
            using (NetworkElevation.Attach(enabled))
            {
                var r = await NetworkHelper.ReleaseDhcpAsync(adapter.Name);
                Assert.Equal(1, enabled.Calls);
            }
        }

        using (NetworkActionsEngine.UseForTests(new MacNetworkActions(_ => false)))
        {
            var r = await NetworkHelper.ReleaseDhcpAsync(adapter.Name);
            Assert.Equal(NetworkActionStatus.NotSupported, r.Status);
            Assert.Equal("/usr/sbin/ipconfig is not available.", r.Detail);
        }
    }

    [Fact]
    public void PR24_U15_live_support_ignores_attached_provider()
    {
        var before = NetworkHelper.GetActionSupport();
        var provider = new FakeElevationProvider(true, Five);
        using (NetworkElevation.Attach(provider))
            Assert.Equal(before, NetworkHelper.GetActionSupport());
        if (OperatingSystem.IsLinux())
            Assert.Equal(LinuxDBus.HasResolved(), before.FlushDnsCache);
        if (!OperatingSystem.IsWindows())
            Assert.False(before.RegisterDns);
        if (OperatingSystem.IsMacOS())
            Assert.False(before.GetDnsCache);
    }

    [Fact]
    public void PR24_U32_lease_dword_conversion()
    {
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798800014), NetworkInventoryWindows.LeaseTimeFromRegistryValue(1798800014));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1799059214), NetworkInventoryWindows.LeaseTimeFromRegistryValue(1799059214));
        Assert.Null(NetworkInventoryWindows.LeaseTimeFromRegistryValue(null));
        Assert.Null(NetworkInventoryWindows.LeaseTimeFromRegistryValue(0));
    }

    [Fact]
    public void PR24_U38_fake_registry_lease_times()
    {
        NetworkInventoryWindows.LeaseValueOverrideForTests = (_, name) => name == "LeaseObtainedTime" ? 1798800014 : 1799059214;
        try
        {
            var adapters = NetworkHelper.GetAdapters();
            var withLease = adapters.Where(a => a.Dhcp.LeaseRenewed is not null).ToList();
            Assert.NotEmpty(withLease);
            foreach (var a in withLease)
            {
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798800014), a.Dhcp.LeaseRenewed);
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1799059214), a.Dhcp.LeaseExpires);
                Assert.Equal(a.Dhcp.LeaseRenewed, a.Dhcp.LeaseObtained);
            }
        }
        finally
        {
            NetworkInventoryWindows.LeaseValueOverrideForTests = null;
        }
    }

    [Fact]
    public void PR24_U39_missing_fake_registry_values_are_null()
    {
        NetworkInventoryWindows.LeaseValueOverrideForTests = (_, _) => null;
        try
        {
            foreach (var a in NetworkHelper.GetAdapters())
            {
                Assert.Null(a.Dhcp.LeaseRenewed);
                Assert.Null(a.Dhcp.LeaseExpires);
            }
        }
        finally
        {
            NetworkInventoryWindows.LeaseValueOverrideForTests = null;
        }

        NetworkInventoryWindows.LeaseValueOverrideForTests = (_, name) => name == "LeaseObtainedTime" ? 1798800014 : null;
        try
        {
            var a = NetworkHelper.GetAdapters().First();
            Assert.NotNull(a.Dhcp.LeaseRenewed);
            Assert.Null(a.Dhcp.LeaseExpires);
        }
        finally
        {
            NetworkInventoryWindows.LeaseValueOverrideForTests = null;
        }
    }

    [Fact]
    public void PR24_U41_dhcpinfo_constructor_and_lease_renewed()
    {
        var obtained = DateTimeOffset.FromUnixTimeSeconds(1798800014);
        var info = new DhcpInfo(true, "1.1.1.1", obtained, obtained.AddDays(3));
        Assert.Equal(obtained, info.LeaseObtained);
        Assert.Null(info.LeaseRenewed);
        info = info with { LeaseRenewed = obtained };
        Assert.Equal(obtained, info.LeaseRenewed);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            foreach (var a in NetworkHelper.GetAdapters())
                Assert.Equal(a.Dhcp.LeaseObtained, a.Dhcp.LeaseRenewed);
        }
    }

    [Fact]
    public void PR24_U33_ipconfig_view_default_is_false()
    {
        Assert.False(new NetworkAdapterQuery().IpConfigView);
        var all = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
        var view = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true) { IpConfigView = true });
        if (!OperatingSystem.IsWindows())
            Assert.Equal(all.Select(a => a.Id), view.Select(a => a.Id));
        else
            Assert.True(view.Count <= all.Count);
    }

    [Fact]
    public void PR24_U35_node_type_outside_windows_is_null()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Null(NetworkHelper.GetWorkstation().NodeType);
    }

    [Fact]
    public void PR24_U36_wins_proxy_outside_windows_is_null()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Null(NetworkHelper.GetWorkstation().WinsProxyEnabled);
    }

    private static NetworkAdapter FakeAdapter(bool dhcp) => new(
        "{TEST}", "eth0", "test", NetworkInterfaceType.Ethernet, OperationalStatus.Up,
        null, null, true, [], [], [],
        new DhcpInfo(dhcp, null, null, null),
        NetbiosOverTcp.Unknown, 1, null, null, null, null, null, [], null, null, null, true, true);

    private sealed class FakeProbe : IActionSupportProbe
    {
        public bool NetworkManager { get; set; }
        public bool Networkd { get; set; }
        public bool Resolved { get; set; }
        public bool Monitor { get; set; }
        public bool Fail { get; set; }
        public List<string> Services { get; } = [];
        public List<string> Paths { get; } = [];

        public bool IsServiceAvailable(string serviceName)
        {
            Services.Add(serviceName);
            if (Fail) return false;
            return serviceName switch
            {
                "org.freedesktop.NetworkManager" => NetworkManager,
                "org.freedesktop.network1" => Networkd,
                "org.freedesktop.resolve1" => Resolved,
                _ => false
            };
        }

        public bool FileExists(string path)
        {
            Paths.Add(path);
            return Monitor;
        }
    }

    private sealed class FakeElevationProvider(bool enabled, IEnumerable<NetworkOperation> ops) : INetworkElevationProvider
    {
        public bool IsEnabled => enabled;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation>(ops);
        public int Calls { get; private set; }
        public Task<TResult> ExecuteAsync<TRequest, TResult>(NetworkOperation operation, TRequest request, Action<object>? onProgress, CancellationToken cancellationToken)
        {
            Calls++;
            if (typeof(TResult) == typeof(NetworkActionResult))
                return Task.FromResult((TResult)(object)new NetworkActionResult(NetworkActionStatus.Succeeded, null, "via-provider"));
            if (typeof(TResult) == typeof(DnsCacheResult))
                return Task.FromResult((TResult)(object)new DnsCacheResult(NetworkActionStatus.Succeeded, [], null));
            throw new NotSupportedException();
        }
    }

    private sealed class FakeSupportedPlatform : INetworkActionsPlatform
    {
        public bool SupportsInProcess(NetworkOperation operation) => true;
        public NetworkActionSupport GetSupport() => new(true, true, true, true, true);
        public Task<NetworkActionResult> ReleaseDhcpAsync(NetworkAdapter adapter, CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, "ok"));
        public Task<NetworkActionResult> RenewDhcpAsync(NetworkAdapter adapter, CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, "ok"));
        public Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, null, "ok"));
        public Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token) => Task.FromResult(new DnsCacheResult(NetworkActionStatus.Succeeded, [], null));
        public Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, null, "ok"));
    }
}
