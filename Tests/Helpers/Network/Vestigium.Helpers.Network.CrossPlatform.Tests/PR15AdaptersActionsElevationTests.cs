using System.Net.NetworkInformation;
using System.Net.Sockets;
using Xunit;
using static Vestigium.Helpers.Network.CrossPlatform.Tests.PR15PlatformAndIcmpTests;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR15AdaptersActionsElevationTests : IDisposable
{
    private readonly SharedNetworkStateSnapshot _sharedState = new();

    public void Dispose() => _sharedState.RestoreAndVerify();

    private static string FindNetworkCsproj()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Vestigium.Helpers.Network.csproj.");
    }

    [Fact]
    public void PR15_U45_Every_adapter_with_an_address_has_an_InterfaceIndex()
    {
        var ws = NetworkHelper.GetWorkstation();
        Assert.NotEmpty(ws.Adapters);
        foreach (var a in ws.Adapters.Where(a => a.UnicastAddresses.Count > 0))
            Assert.True(a.InterfaceIndex is > 0, $"Adapter {a.Name} has addresses but no InterfaceIndex.");
    }

    [Fact]
    public void PR15_U46_Project_file_is_2_2_0_and_MIT()
    {
        var xml = File.ReadAllText(FindNetworkCsproj());
        Assert.Contains("<Version>2.10.0</Version>", xml);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", xml);
    }

    [Fact]
    public void PR15_U47_Linux_and_macOS_DHCP_fixtures_fill_server_and_lease_times()
    {
        var nm = LinuxDBus.ParseNetworkManagerDhcp(new Dictionary<string, string>
        {
            ["dhcp_server_identifier"] = "192.168.1.1",
            ["dhcp_lease_time"] = "3600",
            ["expiry"] = "1800000000",
            ["domain_name_servers"] = "1.1.1.1 8.8.8.8",
            ["domain_name"] = "corp.local"
        });
        Assert.True(nm.Dhcp.IsEnabled);
        Assert.Equal("192.168.1.1", nm.Dhcp.Server);
        Assert.NotNull(nm.Dhcp.LeaseObtained);
        Assert.NotNull(nm.Dhcp.LeaseExpires);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], nm.DnsServers);
        Assert.Equal("corp.local", nm.DnsSuffix);

        var nd = LinuxDBus.ParseNetworkdDescribe(
            "{\"DHCPv4Client\":{\"Lease\":{\"ServerAddress\":[10,0,0,1],\"LifetimeUSec\":3600000000}},\"DNS\":[\"9.9.9.9\"],\"SearchDomains\":[{\"Domain\":\"lan.local\"}]}");
        Assert.NotNull(nd);
        Assert.True(nd!.Dhcp.IsEnabled);
        Assert.Equal("10.0.0.1", nd.Dhcp.Server);
        Assert.Contains("9.9.9.9", nd.DnsServers);
        Assert.Equal("lan.local", nd.DnsSuffix);

        var macXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<plist version=""1.0""><dict>
  <key>IPAddress</key><string>192.168.1.50</string>
  <key>ServerIdentifier</key><string>192.168.1.1</string>
  <key>LeaseStartDate</key><date>2026-12-30T00:00:00Z</date>
  <key>LeaseLength</key><integer>86400</integer>
  <key>DomainNameServers</key><array><string>1.1.1.1</string></array>
  <key>DomainName</key><string>home.arpa</string>
</dict></plist>";
        var mac = MacSystemConfiguration.ParseDhcpLeasePlist(macXml);
        Assert.NotNull(mac);
        Assert.True(mac!.Dhcp.IsEnabled);
        Assert.Equal("192.168.1.1", mac.Dhcp.Server);
        Assert.NotNull(mac.Dhcp.LeaseObtained);
        Assert.NotNull(mac.Dhcp.LeaseExpires);
        Assert.Equal(["1.1.1.1"], mac.DnsServers);
        Assert.Equal("home.arpa", mac.DnsSuffix);
    }

    [Fact]
    public async Task PR15_U48_Release_and_Renew_DHCP_against_fake_platform()
    {
        var anyAdapter = NetworkHelper.GetWorkstation().Adapters.First();
        var fake = new FakeActionsPlatform();
        using var _ = NetworkActionsEngine.UseForTests(fake);

        if (anyAdapter.Dhcp.IsEnabled == false)
        {
            var r = await NetworkHelper.ReleaseDhcpAsync(anyAdapter.Name);
            Assert.Equal(NetworkActionStatus.NotApplicable, r.Status);
        }
        else
        {
            var r1 = await NetworkHelper.ReleaseDhcpAsync(anyAdapter.Name);
            Assert.Equal(NetworkActionStatus.Succeeded, r1.Status);
            var r2 = await NetworkHelper.RenewDhcpAsync(anyAdapter.Name);
            Assert.Equal(NetworkActionStatus.Succeeded, r2.Status);
        }
    }

    [Fact]
    public void PR15_U49_Dns_cache_fixture_and_unsupported_actions()
    {
        var okJson = "{\"parameters\":{\"dump\":[{\"cache\":[{\"key\":{\"name\":\"example.com\",\"type\":1},\"ttl\":120,\"rrs\":[{\"address\":[93,184,216,34]}]}]}]}}";
        var parsed = LinuxNetworkActions.ParseSystemdVarlinkDumpCache(okJson);
        Assert.Equal(NetworkActionStatus.Succeeded, parsed.Status);
        Assert.Single(parsed.Entries);
        Assert.Equal("example.com", parsed.Entries[0].Name);
        Assert.Equal("A", parsed.Entries[0].Type);
        Assert.Equal("93.184.216.34", parsed.Entries[0].Data);

        var denied = LinuxNetworkActions.ParseSystemdVarlinkDumpCache("{\"error\":\"io.systemd.Resolve.PermissionDenied\"}");
        Assert.Equal(NetworkActionStatus.NeedsElevation, denied.Status);
    }

    [Fact]
    public void PR15_U50_GetActionSupport_matches_running_system_and_provider()
    {
        var sup = NetworkHelper.GetActionSupport();
        if (OperatingSystem.IsWindows())
            Assert.True(sup.FlushDnsCache && sup.GetDnsCache && sup.RegisterDns);
        else
            Assert.False(sup.RegisterDns);

        var prov = new FakeElevationProvider(enabled: true, [NetworkOperation.ReleaseDhcp]);
        using var _ = NetworkElevation.Attach(prov);
        Assert.True(NetworkHelper.GetActionSupport().ReleaseDhcp);
    }

    [Fact]
    public async Task PR15_U51_Elevation_provider_disabled_and_enabled_routing()
    {
        var fakePlatform = new FakeActionsPlatform();
        using var _p = NetworkActionsEngine.UseForTests(fakePlatform);

        // Disabled provider blocks privileged action with NeedsElevation (R-78).
        var disabled = new FakeElevationProvider(enabled: false, [NetworkOperation.FlushDnsCache]);
        using (NetworkElevation.Attach(disabled))
        {
            var r = await NetworkHelper.FlushDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.NeedsElevation, r.Status);
            Assert.Equal(0, disabled.Calls);
        }

        // Enabled provider serves the action when not already elevated.
        var enabled = new FakeElevationProvider(enabled: true, [NetworkOperation.FlushDnsCache]);
        using (NetworkElevation.Attach(enabled))
        {
            var r = await NetworkHelper.FlushDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.Succeeded, r.Status);
            if (!NetworkHelper.IsElevated)
                Assert.Equal(1, enabled.Calls);
        }

        // Without a provider, runs in-process (R-79).
        var direct = await NetworkHelper.FlushDnsCacheAsync();
        Assert.Equal(NetworkActionStatus.Succeeded, direct.Status);
    }

    [Fact]
    public async Task PR15_U52_Refused_default_Linux_trace_falls_back_to_UDP_with_ElevationSuggested()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var forbidden = new FakeIcmpTransport(_ => new IcmpProbeReply(
            IcmpEchoStatus.ProtocolForbidden, "127.0.0.1", 0, 0, 0, false, false, true, "refused"));
        using var _ = IcmpTransportFactory.UseForTests(forbidden);

        var res = await NetworkHelper.IcmpTrace("127.0.0.1", new IcmpTraceOptions
        {
            MaxHops = 1,
            ProbesPerHop = 1,
            Timeout = TimeSpan.FromMilliseconds(200),
            ResolveNames = false
        }).RunAsync();
        Assert.Equal(ProbeProtocol.Udp, res.ProbeProtocol);
        Assert.True(res.ElevationSuggested);
    }

    [Fact]
    public void PR15_U53_Project_file_has_no_reference_to_Elevated()
    {
        var xml = File.ReadAllText(FindNetworkCsproj());
        Assert.DoesNotContain("PackageReference Include=\"Vestigium.Helpers.Network.Elevated\"", xml);
        Assert.DoesNotContain("ProjectReference Include=\"*Vestigium.Helpers.Network.Elevated", xml);
    }

    [Fact]
    public async Task PR15_U54_GetDnsCache_with_disabled_provider_allows_Windows_and_refuses_Linux_denied()
    {
        var disabled = new FakeElevationProvider(enabled: false, [NetworkOperation.GetDnsCache]);
        using var _e = NetworkElevation.Attach(disabled);

        // Windows-style direct read succeeds even when provider is attached and disabled (Q-12).
        var winLike = new FakeActionsPlatform { DnsCacheStatus = NetworkActionStatus.Succeeded };
        using (NetworkActionsEngine.UseForTests(winLike))
        {
            var r = await NetworkHelper.GetDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.Succeeded, r.Status);
            Assert.Single(r.Entries);
        }

        // Linux-style refused read returns NeedsElevation when provider is disabled.
        var linRefused = new FakeActionsPlatform { DnsCacheStatus = NetworkActionStatus.NeedsElevation };
        using (NetworkActionsEngine.UseForTests(linRefused))
        {
            var r = await NetworkHelper.GetDnsCacheAsync();
            Assert.Equal(NetworkActionStatus.NeedsElevation, r.Status);
        }
    }

    private sealed class FakeActionsPlatform : INetworkActionsPlatform
    {
        public NetworkActionStatus DnsCacheStatus { get; set; } = NetworkActionStatus.Succeeded;
        public bool SupportsInProcess(NetworkOperation operation) => true;
        public NetworkActionSupport GetSupport() => new(true, true, true, true, true);
        public Task<NetworkActionResult> ReleaseDhcpAsync(NetworkAdapter adapter, CancellationToken token)
            => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, "fake-release"));
        public Task<NetworkActionResult> RenewDhcpAsync(NetworkAdapter adapter, CancellationToken token)
            => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, adapter.Name, "fake-renew"));
        public Task<NetworkActionResult> FlushDnsCacheAsync(CancellationToken token)
            => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, null, "fake-flush"));
        public Task<DnsCacheResult> GetDnsCacheAsync(CancellationToken token)
            => Task.FromResult(DnsCacheStatus == NetworkActionStatus.Succeeded
                ? new DnsCacheResult(NetworkActionStatus.Succeeded, [new DnsCacheEntry("example.com", "A", 60, "93.184.216.34")], null)
                : new DnsCacheResult(DnsCacheStatus, [], "refused"));
        public Task<NetworkActionResult> RegisterDnsAsync(CancellationToken token)
            => Task.FromResult(new NetworkActionResult(NetworkActionStatus.Succeeded, null, "fake-register"));
    }

    private sealed class FakeElevationProvider(bool enabled, IEnumerable<NetworkOperation> ops) : INetworkElevationProvider
    {
        public bool IsEnabled => enabled;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation>(ops);
        public int Calls { get; private set; }

        public Task<TResult> ExecuteAsync<TRequest, TResult>(
            NetworkOperation operation,
            TRequest request,
            Action<object>? onProgress,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (typeof(TResult) == typeof(NetworkActionResult))
                return Task.FromResult((TResult)(object)new NetworkActionResult(NetworkActionStatus.Succeeded, null, "via-provider"));
            throw new NotSupportedException();
        }
    }
}
