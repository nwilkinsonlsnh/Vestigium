using System.Net.NetworkInformation;
using Microsoft.Win32;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR24AdapterInventoryTests
{
    [Fact]
    public async Task PR24_U11_dns_cache_read_routing()
    {
        using var elevation = NetworkElevation.UseElevationForTests(false);
        var disabled = new FakeProvider(false);
        using var attached = NetworkElevation.Attach(disabled);
        using (NetworkActionsEngine.UseForTests(new FakeDnsPlatform(NetworkActionStatus.Succeeded, supported: true)))
        {
            var r = await NetworkHelper.GetDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.Succeeded, r.Status);
            Assert.Equal(0, disabled.Calls);
        }

        using (NetworkActionsEngine.UseForTests(new FakeDnsPlatform(NetworkActionStatus.NeedsElevation, supported: true)))
        {
            var r = await NetworkHelper.GetDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.NeedsElevation, r.Status);
            Assert.Equal(0, disabled.Calls);
        }

        var enabled = new FakeProvider(true);
        using (NetworkElevation.Attach(enabled))
        using (NetworkActionsEngine.UseForTests(new FakeDnsPlatform(NetworkActionStatus.NeedsElevation, supported: true)))
        {
            var r = await NetworkHelper.GetDnsCacheAsync();
            Assert.Equal(1, enabled.Calls);
            Assert.Equal(NetworkActionStatus.Succeeded, r.Status);
        }
    }

    [Fact]
    public void PR24_U16_package_is_2_11_0_and_elevated_stays_1_7_0()
    {
        var root = FindRoot();
        var net = File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj"));
        Assert.Contains("<Version>2.11.0</Version>", net);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", net);
        Assert.Contains("PR24 (2.11.0):", net);
        Assert.Contains("<Version>1.7.0</Version>", File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated", "Vestigium.Helpers.Network.Elevated.csproj")));
        Assert.Contains("<Version>1.7.0</Version>", File.ReadAllText(Path.Combine(root, "Helpers", "Network", "Vestigium.Helpers.Network.Elevated.Host", "Vestigium.Helpers.Network.Elevated.Host.csproj")));
    }

    [Fact]
    public void PR24_U30_windows_metric_uses_effective_interface_metric()
    {
        if (!OperatingSystem.IsWindows())
            return;

        foreach (var adapter in NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true)))
        {
            if (adapter.InterfaceIndex is not > 0)
                continue;
            var registryMetric = ReadInterfaceMetric(adapter.Id);
            if (registryMetric is int manual && adapter.Ipv4MetricIsAutomatic == false)
            {
                Assert.Equal(manual, adapter.Ipv4Metric);
                continue;
            }

            var effective = NetworkWindowsTables.ReadWindowsInterfaceMetric(2, adapter.InterfaceIndex.Value);
            if (effective is null)
                continue;
            Assert.Equal(effective, adapter.Ipv4Metric);
        }
    }

    [Fact]
    public void PR24_U31_windows_lease_matches_registry()
    {
        if (!OperatingSystem.IsWindows())
            return;

        foreach (var adapter in NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true)))
        {
            if (adapter.Dhcp.IsEnabled != true)
                continue;
            var obtained = ReadLease(adapter.Id, "LeaseObtainedTime");
            var expires = ReadLease(adapter.Id, "LeaseTerminatesTime");
            if (obtained is null && expires is null)
                continue;
            Assert.Equal(obtained, adapter.Dhcp.LeaseRenewed);
            Assert.Equal(expires, adapter.Dhcp.LeaseExpires);
            Assert.Equal(adapter.Dhcp.LeaseRenewed, adapter.Dhcp.LeaseObtained);
            var wmi = ReadWmiLease(adapter.Id);
            if (wmi.Obtained is not null && adapter.Dhcp.LeaseRenewed is not null)
                Assert.True(Math.Abs((wmi.Obtained.Value - adapter.Dhcp.LeaseRenewed.Value).TotalSeconds) <= 1);
            if (wmi.Expires is not null && adapter.Dhcp.LeaseExpires is not null)
                Assert.True(Math.Abs((wmi.Expires.Value - adapter.Dhcp.LeaseExpires.Value).TotalSeconds) <= 1);
        }
    }

    [Fact]
    public async Task PR24_U34_windows_dns_cache_lists_in_normal_mode()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var result = await NetworkHelper.GetDnsCacheAsync();
        Assert.Equal(NetworkActionStatus.Succeeded, result.Status);
        Assert.DoesNotContain("Invalid parameter", result.Detail ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PR24_U33_ipconfig_view_hides_filters_and_keeps_loopback()
    {
        Assert.False(new NetworkAdapterQuery().IpConfigView);
        var all = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
        var view = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true) { IpConfigView = true });
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(all.Select(a => a.Id), view.Select(a => a.Id));
            return;
        }

        var nics = NetworkInterface.GetAllNetworkInterfaces().ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var adapter in all)
        {
            if (!nics.TryGetValue(adapter.Id, out var nic))
                continue;
            var hidden = NetworkInventoryWindows.IsHiddenFromIpConfig(nic);
            Assert.Equal(!hidden, view.Any(v => v.Id == adapter.Id));
        }

        Assert.Contains(view, a => a.Type == NetworkInterfaceType.Loopback || a.Name.Contains("Loopback", StringComparison.OrdinalIgnoreCase));
        Assert.True(view.Count <= all.Count);
    }

    [Theory]
    [InlineData(1, "Broadcast")]
    [InlineData(2, "Peer-Peer")]
    [InlineData(4, "Mixed")]
    [InlineData(8, "Hybrid")]
    [InlineData(null, "Hybrid")]
    public void PR24_U35_node_type_mapping(int? code, string expected)
        => Assert.Equal(expected, NetworkInventoryWindows.NodeTypeName(code));

    [Fact]
    public void PR24_U35_node_type_outside_windows_is_null()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Null(NetworkHelper.GetWorkstation().NodeType);
        else
            Assert.Contains(NetworkHelper.GetWorkstation().NodeType, new[] { "Broadcast", "Peer-Peer", "Mixed", "Hybrid", null });
    }

    [Fact]
    public void PR24_U36_wins_proxy_outside_windows_is_null()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Null(NetworkHelper.GetWorkstation().WinsProxyEnabled);
        else
            Assert.NotNull(NetworkHelper.GetWorkstation().WinsProxyEnabled);
    }

    [Fact]
    public void PR24_U37_search_list_prefers_adapter_then_dhcp()
    {
        Assert.Equal(["corp.example", "lab.example"], NetworkInventoryWindows.ChooseSearchList("corp.example, lab.example", "dhcp.example"));
        Assert.Equal(["dhcp.example"], NetworkInventoryWindows.ChooseSearchList(" ", "dhcp.example"));
        Assert.Empty(NetworkInventoryWindows.ChooseSearchList(null, null));
        if (!OperatingSystem.IsWindows())
            Assert.All(NetworkHelper.GetAdapters(), a => Assert.Empty(a.DnsSuffixSearchList));
    }

    [Fact]
    public void PR24_U40_each_adapter_keeps_its_own_lease_and_sees_a_renewal()
    {
        var adapters = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
        if (adapters.Count < 2)
            return;
        var first = adapters[0].Id;
        var second = adapters[1].Id;
        NetworkInventoryWindows.LeaseValueOverrideForTests = (id, name) =>
        {
            if (string.Equals(id, first, StringComparison.OrdinalIgnoreCase))
                return name == "LeaseObtainedTime" ? 1798800014 : 1799059214;
            if (string.Equals(id, second, StringComparison.OrdinalIgnoreCase))
                return name == "LeaseObtainedTime" ? 1798800100 : 1799059300;
            return null;
        };
        try
        {
            var read = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
            var a = read.Single(x => x.Id == first);
            var b = read.Single(x => x.Id == second);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798800014), a.Dhcp.LeaseRenewed);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1799059214), a.Dhcp.LeaseExpires);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798800100), b.Dhcp.LeaseRenewed);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1799059300), b.Dhcp.LeaseExpires);

            NetworkInventoryWindows.LeaseValueOverrideForTests = (id, name) =>
            {
                if (string.Equals(id, first, StringComparison.OrdinalIgnoreCase))
                    return name == "LeaseObtainedTime" ? 1798800500 : 1799059700;
                if (string.Equals(id, second, StringComparison.OrdinalIgnoreCase))
                    return name == "LeaseObtainedTime" ? 1798800100 : 1799059300;
                return null;
            };
            var renewed = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true)).Single(x => x.Id == first);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798800500), renewed.Dhcp.LeaseRenewed);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1799059700), renewed.Dhcp.LeaseExpires);
            Assert.Equal(renewed.Dhcp.LeaseRenewed, renewed.Dhcp.LeaseObtained);
        }
        finally
        {
            NetworkInventoryWindows.LeaseValueOverrideForTests = null;
        }
    }

    private static int? ReadInterfaceMetric(string id)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}");
        return key?.GetValue("InterfaceMetric") as int?;
    }

    private static DateTimeOffset? ReadLease(string id, string name)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}");
        return NetworkInventoryWindows.LeaseTimeFromRegistryValue(key?.GetValue(name));
    }


    private static (DateTimeOffset? Obtained, DateTimeOffset? Expires) ReadWmiLease(string id)
    {
        try
        {
            var asm = System.Reflection.Assembly.Load("System.Management");
            var searcherType = asm.GetType("System.Management.ManagementObjectSearcher")!;
            var query = "SELECT SettingID, DHCPLeaseObtained, DHCPLeaseExpires FROM Win32_NetworkAdapterConfiguration WHERE DHCPEnabled = TRUE";
            var searcher = Activator.CreateInstance(searcherType, query)!;
            var collection = searcherType.GetMethod("Get", Type.EmptyTypes)!.Invoke(searcher, null)!;
            foreach (var item in (System.Collections.IEnumerable)collection)
            {
                var indexer = item.GetType().GetProperty("Item")!;
                var setting = indexer.GetValue(item, ["SettingID"]) as string;
                if (!string.Equals(setting, id, StringComparison.OrdinalIgnoreCase))
                    continue;
                return (ParseCim(indexer.GetValue(item, ["DHCPLeaseObtained"]) as string), ParseCim(indexer.GetValue(item, ["DHCPLeaseExpires"]) as string));
            }
        }
        catch (Exception)
        {
        }
        return (null, null);
    }

    private static DateTimeOffset? ParseCim(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 14)
            return null;
        var local = DateTime.ParseExact(value[..14], "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var offset = TimeSpan.Zero;
        var signAt = value.IndexOfAny(['+', '-'], 14);
        if (signAt > 0 && int.TryParse(value[(signAt + 1)..], out var minutes))
            offset = TimeSpan.FromMinutes(value[signAt] == '-' ? -minutes : minutes);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset).ToUniversalTime();
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
    }

    private sealed class FakeProvider(bool enabled) : INetworkElevationProvider
    {
        public bool IsEnabled => enabled;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation> { NetworkOperation.GetDnsCache };
        public int Calls { get; private set; }
        public Task<TResult> ExecuteAsync<TRequest, TResult>(NetworkOperation operation, TRequest request, Action<object>? onProgress, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult((TResult)(object)new DnsCacheResult(NetworkActionStatus.Succeeded, [], null));
        }
    }

    private sealed class FakeDnsPlatform(NetworkActionStatus status, bool supported) : INetworkActionsPlatform
    {
        public bool SupportsInProcess(NetworkOperation operation) => operation != NetworkOperation.GetDnsCache || status == NetworkActionStatus.Succeeded;
        public NetworkActionSupport GetSupport() => new(true, true, true, supported, true);
        public Task<NetworkActionResult> ReleaseDhcpAsync(NetworkAdapter adapter, CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, null));
        public Task<NetworkActionResult> RenewDhcpAsync(NetworkAdapter adapter, CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, null));
        public Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, null, null));
        public Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token) => Task.FromResult(new DnsCacheResult(status, [], status == NetworkActionStatus.Succeeded ? null : "refused"));
        public Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token) => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, null, null));
    }
}
