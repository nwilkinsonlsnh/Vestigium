using System.Net.NetworkInformation;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR25AdapterInventoryTests : IDisposable
{
    private sealed record FixtureRow(
        int Index,
        string Name,
        bool Up,
        NetworkInterfaceType ManagedType,
        uint NativeType,
        int TunnelType,
        bool Filter,
        bool InDefaultIpList,
        AdapterClassEntry? Class,
        bool Keep);

    private static string Id(int index) => $"00000000-0000-0000-0000-{index:D12}";

    private static FixtureRow[] Fixture()
    {
        var rows = new List<FixtureRow>
        {
            new(15, "A8000_NETGEAR", true, NetworkInterfaceType.Wireless80211, 71, 0, false, true, new AdapterClassEntry(0x84, @"USB\VID_0846&PID_9060"), true),
            new(1, "Loopback Pseudo-Interface 1", true, NetworkInterfaceType.Loopback, 24, 0, false, true, null, false),
            new(16, "Ethernet", false, NetworkInterfaceType.Ethernet, 6, 0, false, true, new AdapterClassEntry(0x4, @"PCI\VEN_10EC"), true),
            new(10, "McAfee VPN", false, NetworkInterfaceType.Ethernet, 53, 0, false, true, new AdapterClassEntry(0x1, "tap0901"), true),
            new(13, "Teredo Tunneling Pseudo-Interface", false, NetworkInterfaceType.Tunnel, 131, 0, false, false, null, false),
            new(5, "Microsoft IP-HTTPS Platform Interface", false, NetworkInterfaceType.Tunnel, 131, 0, false, false, null, false),
            new(2, "6to4 Adapter", false, NetworkInterfaceType.Tunnel, 131, 0, false, false, null, false),
        };
        foreach (var index in new[] { 26, 27, 28, 29, 30, 31, 23, 24, 25, 20, 21, 22, 17, 18, 19 })
            rows.Add(new FixtureRow(index, "Filter " + index, index >= 23, NetworkInterfaceType.Ethernet, 6, 0, true, false, null, false));
        foreach (var index in new[] { 3, 4, 7, 8, 9, 11, 12, 14 })
            rows.Add(new FixtureRow(index, "WAN Miniport " + index, false, NetworkInterfaceType.Ethernet, 6, 0, false, true, new AdapterClassEntry(0x29, "ms_ndiswanip"), false));
        rows.Add(new FixtureRow(6, "Kernel debug network adapter", false, NetworkInterfaceType.Ethernet, 6, 0, false, true, new AdapterClassEntry(0x9, "kdnic"), false));
        return rows.ToArray();
    }

    private static IpConfigFacts Facts(FixtureRow row) => new(
        row.ManagedType,
        row.NativeType,
        row.TunnelType,
        row.Filter,
        row.Up ? 1u : 2u,
        row.Class,
        row.InDefaultIpList);

    public void Dispose() => NetworkInventoryWindowsSnapshot.ResetOverridesForTests();

    [Fact]
    public void PR25_U01_fixture_keeps_exactly_three_adapters()
    {
        var fixture = Fixture();
        Assert.Equal(31, fixture.Length);
        var kept = fixture.Where(r => !NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(Facts(r))).Select(r => r.Index).Order().ToArray();
        Assert.Equal(new[] { 10, 15, 16 }, kept);
        Assert.All(fixture.Where(r => r.Index is 10 or 16), r => Assert.False(r.Up));
    }

    [Fact]
    public void PR25_U02_fixture_without_down_adapters_keeps_only_wifi()
    {
        var kept = Fixture()
            .Where(r => r.Up && !NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(Facts(r)))
            .Select(r => r.Index)
            .ToArray();
        Assert.Equal(new[] { 15 }, kept);
    }

    [Fact]
    public void PR25_U03_default_query_keeps_the_full_list_including_loopback()
    {
        Assert.False(new NetworkAdapterQuery().IpConfigView);
        var all = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
        var implicitAll = NetworkHelper.GetWorkstation().Adapters;
        Assert.Equal(all.Select(a => a.Id).Order(), implicitAll.Select(a => a.Id).Order());
        if (NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Loopback))
            Assert.Contains(all, a => a.Type == NetworkInterfaceType.Loopback);
    }

    [Fact]
    public void PR25_U04_filter_interfaces_are_hidden_with_or_without_the_default_ip_list()
    {
        foreach (var row in Fixture().Where(r => r.Filter))
        {
            var absent = Facts(row) with { InDefaultIpList = false, Class = null };
            var present = Facts(row) with { InDefaultIpList = true, Class = null };
            Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(absent));
            Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(present));
        }
    }

    [Fact]
    public void PR25_U05_interface_absent_from_default_ip_list_is_hidden()
    {
        var facts = new IpConfigFacts(NetworkInterfaceType.Ethernet, 6, 0, false, 1, null, false);
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(facts));
    }

    [Fact]
    public void PR25_U06_names_do_not_affect_the_decision()
    {
        var fixture = Fixture();
        var renamed = fixture.Select((row, i) => row with { Name = fixture[(i + 1) % fixture.Length].Name }).ToArray();
        Assert.Equal(
            fixture.Select(r => NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(Facts(r))),
            renamed.Select(r => NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(Facts(r))));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PR25_U07_loopback_is_hidden_from_ipconfig_view(bool hasNativeRow, bool inDefault)
    {
        var facts = new IpConfigFacts(
            NetworkInterfaceType.Loopback,
            hasNativeRow ? 24u : null,
            hasNativeRow ? 0 : null,
            hasNativeRow ? false : null,
            hasNativeRow ? 1u : null,
            null,
            inDefault);
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(facts));
    }

    [Fact]
    public void PR25_U08_disconnected_virtual_and_ppp_adapters_are_kept()
    {
        var tap = new IpConfigFacts(NetworkInterfaceType.Ethernet, 53, 0, false, 2, new AdapterClassEntry(0x1, "tap0901"), true);
        var wifi = new IpConfigFacts(NetworkInterfaceType.Wireless80211, 71, 0, false, 2, new AdapterClassEntry(0x84, @"USB\VID_0846&PID_9060"), true);
        var ppp = new IpConfigFacts(NetworkInterfaceType.Ppp, 23, 0, false, 1, null, true);
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(tap));
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(wifi));
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(ppp));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    public void PR25_U09_inactive_transition_tunnels_are_hidden_and_active_ones_are_kept(int tunnel)
    {
        var down = new IpConfigFacts(NetworkInterfaceType.Tunnel, 131, tunnel, false, 2, null, true);
        var up = down with { NativeOperStatus = 1 };
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(down));
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(up));
    }

    [Fact]
    public void PR25_U09_other_tunnels_and_registry_exclusions()
    {
        var other = new IpConfigFacts(NetworkInterfaceType.Tunnel, 131, 2, false, 2, null, true);
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(other));

        var zeroDownAbsent = new IpConfigFacts(NetworkInterfaceType.Tunnel, 131, 0, false, 2, null, false);
        var zeroDownPresent = zeroDownAbsent with { InDefaultIpList = true };
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(zeroDownAbsent));
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(zeroDownPresent));

        var hidden = new IpConfigFacts(NetworkInterfaceType.Ethernet, 6, 0, false, 1, new AdapterClassEntry(0x8, "anything"), true);
        var wan = hidden with { Class = new AdapterClassEntry(0x29, "ms_sstp") };
        var kdnic = hidden with { Class = new AdapterClassEntry(0x9, "kdnic") };
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(hidden));
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(wan));
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(kdnic));
    }

    [Fact]
    public void PR25_U10_failed_native_reads_apply_the_remaining_rules()
    {
        var wifi = new IpConfigFacts(NetworkInterfaceType.Wireless80211, null, null, null, null, new AdapterClassEntry(0x84, @"USB\VID_0846&PID_9060"), null);
        var loopback = new IpConfigFacts(NetworkInterfaceType.Loopback, null, null, null, null, null, null);
        var wan = new IpConfigFacts(NetworkInterfaceType.Ethernet, null, null, null, null, new AdapterClassEntry(0x29, "ms_ndiswan"), null);
        Assert.False(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(wifi));
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(loopback));
        Assert.True(NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(wan));
    }

    [Fact]
    public void PR25_U11_ids_match_regardless_of_case_and_braces_and_tables_are_read_once()
    {
        var guid = Guid.Parse("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE");
        Assert.Equal(
            NetworkInventoryWindowsSnapshot.NormalizeId(guid.ToString("D")),
            NetworkInventoryWindowsSnapshot.NormalizeId(guid.ToString("B").ToUpperInvariant()));
        Assert.Equal(
            NetworkInventoryWindowsSnapshot.NormalizeId("{" + guid.ToString("D") + "}"),
            NetworkInventoryWindowsSnapshot.NormalizeId(guid.ToString("D").ToUpperInvariant()));

        NetworkInventoryWindowsSnapshot.ResetOverridesForTests();
        NetworkInventoryWindowsSnapshot.ForceWindowsForTests = true;
        NetworkInventoryWindowsSnapshot.InterfaceRowsOverrideForTests = () => [];
        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = _ => [];
        NetworkInventoryWindowsSnapshot.ClassEntriesOverrideForTests = () => new Dictionary<string, AdapterClassEntry>();
        var snapshot = new NetworkInventoryWindowsSnapshot();
        _ = snapshot.Rows;
        _ = snapshot.Rows;
        _ = snapshot.BoundEntries;
        _ = snapshot.BoundEntries;
        _ = snapshot.AllEntries;
        _ = snapshot.AllEntries;
        Assert.Equal(1, NetworkInventoryWindowsSnapshot.InterfaceTableReadsForTests);
        Assert.Equal(1, NetworkInventoryWindowsSnapshot.DefaultAddressReadsForTests);
        Assert.Equal(1, NetworkInventoryWindowsSnapshot.AllAddressReadsForTests);

        var next = new NetworkInventoryWindowsSnapshot();
        _ = next.Rows;
        Assert.Equal(2, NetworkInventoryWindowsSnapshot.InterfaceTableReadsForTests);
    }

    [Fact]
    public void PR25_U12_dotnet_dhcp_server_is_used_first()
    {
        var server = NetworkInventoryWindowsSnapshot.ChooseDhcpServer(
            ["172.16.0.1"], true, () => "10.0.0.1", () => new TcpipInterfaceValues(1, "172.16.0.250", "10.0.0.2"), true, ["172.16.0.250"]);
        Assert.Equal("172.16.0.1", server);
    }

    [Fact]
    public void PR25_U13_fallbacks_find_the_registry_dhcp_server()
    {
        var native = NetworkInventoryWindowsSnapshot.ChooseDhcpServer(
            [], true, () => "172.16.0.1", () => null, true, ["172.16.0.250"]);
        Assert.Equal("172.16.0.1", native);

        var registry = NetworkInventoryWindowsSnapshot.ChooseDhcpServer(
            [], true, () => null, () => new TcpipInterfaceValues(1, "172.16.0.250", "172.16.0.1"), true, ["172.16.0.250"]);
        Assert.Equal("172.16.0.1", registry);
    }

    [Fact]
    public void PR25_U14_first_usable_source_wins()
    {
        var server = NetworkInventoryWindowsSnapshot.ChooseDhcpServer(
            ["", "0.0.0.0", "255.255.255.255", "not-an-address"],
            true,
            () => "172.16.0.9",
            () => new TcpipInterfaceValues(1, "172.16.0.250", "172.16.0.1"),
            true,
            ["172.16.0.250"]);
        Assert.Equal("172.16.0.9", server);
    }

    [Fact]
    public void PR25_U15_stale_registry_dhcp_server_is_not_used()
    {
        TcpipInterfaceValues Old() => new(1, "172.16.0.250", "172.16.0.1");
        Assert.Null(NetworkInventoryWindowsSnapshot.ChooseDhcpServer([], false, () => null, Old, true, ["172.16.0.250"]));
        Assert.Null(NetworkInventoryWindowsSnapshot.ChooseDhcpServer([], true, () => null, Old, false, ["172.16.0.250"]));
        Assert.Null(NetworkInventoryWindowsSnapshot.ChooseDhcpServer([], true, () => null, () => new TcpipInterfaceValues(1, "169.254.132.126", "172.16.0.1"), true, ["169.254.132.126"]));
        Assert.Null(NetworkInventoryWindowsSnapshot.ChooseDhcpServer([], true, () => null, () => new TcpipInterfaceValues(1, "172.16.0.99", "172.16.0.1"), true, ["172.16.0.250"]));
        Assert.Null(NetworkInventoryWindowsSnapshot.ChooseDhcpServer([], true, () => null, () => null, true, ["172.16.0.250"]));
        Assert.Null(NetworkInventoryWindowsSnapshot.ChooseDhcpServer([], true, () => null, () => new TcpipInterfaceValues(0, "172.16.0.250", "172.16.0.1"), true, ["172.16.0.250"]));
    }

    [Theory]
    [InlineData(null, NetbiosOverTcp.Enabled)]
    [InlineData(1, NetbiosOverTcp.Enabled)]
    [InlineData(2, NetbiosOverTcp.Disabled)]
    public void PR25_U16_default_netbios_follows_dhcp(int? dhcpNetbios, NetbiosOverTcp expected)
    {
        var result = NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(
            new NetbtInterfaceValues(true, 0, dhcpNetbios),
            new TcpipInterfaceValues(1, null, null));
        Assert.Equal(expected, result);
    }

    [Fact]
    public void PR25_U17_explicit_netbios_options_win()
    {
        Assert.Equal(NetbiosOverTcp.Enabled, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(true, 1, 2), new TcpipInterfaceValues(1, null, null)));
        Assert.Equal(NetbiosOverTcp.Disabled, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(true, 2, 1), new TcpipInterfaceValues(1, null, null)));
        Assert.Equal(NetbiosOverTcp.Enabled, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(true, 0, 2), new TcpipInterfaceValues(0, null, null)));
    }

    [Fact]
    public void PR25_U18_missing_netbios_values()
    {
        Assert.Equal(NetbiosOverTcp.Unknown, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(null, null));
        Assert.Equal(NetbiosOverTcp.Unknown, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(false, null, null), null));
        Assert.Equal(NetbiosOverTcp.Unknown, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(true, null, null), new TcpipInterfaceValues(1, null, null)));
        Assert.Equal(NetbiosOverTcp.Disabled, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(true, null, 2), new TcpipInterfaceValues(1, null, null)));
        Assert.Equal(NetbiosOverTcp.Unknown, NetworkInventoryWindowsSnapshot.ResolveNetbiosFromRegistry(new NetbtInterfaceValues(true, 7, null), new TcpipInterfaceValues(1, null, null)));
        Assert.Equal(0, (int)NetbiosOverTcp.Unknown);
        Assert.Equal(1, (int)NetbiosOverTcp.Disabled);
        Assert.Equal(2, (int)NetbiosOverTcp.Enabled);
        Assert.Equal(3, (int)NetbiosOverTcp.Default);
    }

    [Fact]
    public void PR25_U19_non_windows_does_not_apply_windows_rules_unless_forced()
    {
        if (OperatingSystem.IsWindows())
            return;
        Assert.False(NetworkInventoryWindowsSnapshot.IsWindows);
        var all = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
        var view = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true) { IpConfigView = true });
        Assert.Equal(all.Select(a => a.Id), view.Select(a => a.Id));
    }

    [Fact]
    public void PR25_U20_windows_live_view_hides_loopback_and_matches_native_netbios()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var all = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true));
        var view = NetworkHelper.GetAdapters(new NetworkAdapterQuery(IncludeDown: true) { IpConfigView = true });
        Assert.Contains(all, a => a.Type == NetworkInterfaceType.Loopback);
        Assert.DoesNotContain(view, a => a.Type == NetworkInterfaceType.Loopback);
        Assert.True(view.Count <= all.Count);
        Assert.All(view, a => Assert.NotEqual(NetbiosOverTcp.Default, a.NetbiosOverTcp));
        Assert.All(all, a => Assert.NotEqual(NetbiosOverTcp.Default, a.NetbiosOverTcp));

        var snapshot = new NetworkInventoryWindowsSnapshot();
        var rows = snapshot.Rows;
        Assert.NotNull(rows);
        Assert.All(rows!.Values, r => Assert.True(r.Type > 0));
        foreach (var adapter in view)
        {
            if (rows.TryGetValue(NetworkInventoryWindowsSnapshot.NormalizeId(adapter.Id), out var row))
                Assert.False(row.FilterInterface);
        }

        foreach (var adapter in all)
        {
            if (snapshot.NativeNetbios(adapter.Id) is bool enabled)
                Assert.Equal(enabled ? NetbiosOverTcp.Enabled : NetbiosOverTcp.Disabled, adapter.NetbiosOverTcp);
            if (adapter.Dhcp?.Server is string server)
            {
                Assert.True(System.Net.IPAddress.TryParse(server, out var parsed));
                Assert.Equal(System.Net.Sockets.AddressFamily.InterNetwork, parsed!.AddressFamily);
            }
        }
    }

    [Fact]
    public void PR25_U21_native_netbios_flag_is_primary()
    {
        NetworkInventoryWindowsSnapshot.ForceWindowsForTests = true;
        var registryReads = 0;
        NetworkInventoryWindowsSnapshot.NetbtValuesOverrideForTests = _ =>
        {
            registryReads++;
            return new NetbtInterfaceValues(true, 0, null);
        };
        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = all =>
        [
            new NativeAdapterEntry(Id(16), true, null),
            new NativeAdapterEntry(Id(10), true, null),
            new NativeAdapterEntry(Id(15), true, null),
            new NativeAdapterEntry(Id(1), false, null),
        ];
        var snapshot = new NetworkInventoryWindowsSnapshot();
        Assert.Equal(NetbiosOverTcp.Enabled, snapshot.NetbiosFor(Id(16), true));
        Assert.Equal(NetbiosOverTcp.Enabled, snapshot.NetbiosFor("{" + Id(10).ToUpperInvariant() + "}", true));
        Assert.Equal(NetbiosOverTcp.Enabled, snapshot.NetbiosFor(Id(15), true));
        Assert.Equal(NetbiosOverTcp.Disabled, snapshot.NetbiosFor(Id(1), false));
        Assert.Equal(0, registryReads);
    }

    [Fact]
    public void PR25_U22_native_flag_wins_over_registry()
    {
        NetworkInventoryWindowsSnapshot.NetbtValuesOverrideForTests = id =>
            NetworkInventoryWindowsSnapshot.NormalizeId(id) == Id(15)
                ? new NetbtInterfaceValues(true, 2, null)
                : new NetbtInterfaceValues(true, 1, null);
        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = _ =>
        [
            new NativeAdapterEntry(Id(15), true, null),
            new NativeAdapterEntry(Id(16), false, null),
        ];
        var snapshot = new NetworkInventoryWindowsSnapshot();
        Assert.Equal(NetbiosOverTcp.Enabled, snapshot.NetbiosFor(Id(15), true));
        Assert.Equal(NetbiosOverTcp.Disabled, snapshot.NetbiosFor(Id(16), true));
    }

    [Fact]
    public void PR25_U23_netbios_falls_back_when_native_flag_is_unavailable()
    {
        NetworkInventoryWindowsSnapshot.NetbtValuesOverrideForTests = _ => new NetbtInterfaceValues(true, 0, null);
        NetworkInventoryWindowsSnapshot.TcpipValuesOverrideForTests = _ => new TcpipInterfaceValues(1, null, null);

        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = all => all
            ? [new NativeAdapterEntry(Id(10), true, null)]
            : [new NativeAdapterEntry(Id(15), false, null)];
        var missingFromAll = new NetworkInventoryWindowsSnapshot();
        Assert.Equal(NetbiosOverTcp.Disabled, missingFromAll.NetbiosFor(Id(15), true));

        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = all => all
            ? null
            : [new NativeAdapterEntry(Id(15), true, null)];
        var allFailed = new NetworkInventoryWindowsSnapshot();
        Assert.Equal(NetbiosOverTcp.Enabled, allFailed.NetbiosFor(Id(15), true));

        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = _ => null;
        var bothFailed = new NetworkInventoryWindowsSnapshot();
        Assert.Equal(NetbiosOverTcp.Enabled, bothFailed.NetbiosFor(Id(15), true));

        NetworkInventoryWindowsSnapshot.AdapterEntriesOverrideForTests = _ => [new NativeAdapterEntry(Id(15), null, null)];
        NetworkInventoryWindowsSnapshot.NetbtValuesOverrideForTests = _ => new NetbtInterfaceValues(true, 2, null);
        var tooShort = new NetworkInventoryWindowsSnapshot();
        Assert.Equal(NetbiosOverTcp.Disabled, tooShort.NetbiosFor(Id(15), true));
    }
}
