using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR22RouteMetricsTests
{
    // U-01: Reflect over 2.8.0 public members of NetworkRoute and NetworkRouteQuery
    [Fact]
    public void PR22_U01_Public_API_is_additive_and_preserves_2_8_0_members()
    {
        var routeType = typeof(NetworkRoute);
        var routeCtor = routeType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single(c => c.GetParameters().Length == 10);
        var rp = routeCtor.GetParameters();
        Assert.Equal(new[]
        {
            "Family", "Destination", "PrefixLength", "Mask", "Gateway",
            "InterfaceName", "InterfaceIndex", "Metric", "IsPersistent", "Protocol"
        }, rp.Select(p => p.Name).ToArray());

        // Deconstruct still has 10 parameters
        var deconstruct = routeType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == "Deconstruct" && m.GetParameters().Length == 10);
        Assert.NotNull(deconstruct);

        // New init-only properties exist with exact types
        Assert.Equal(typeof(int), routeType.GetProperty("RouteMetric")!.PropertyType);
        Assert.Equal(typeof(int?), routeType.GetProperty("InterfaceMetric")!.PropertyType);
        Assert.Equal(typeof(int?), routeType.GetProperty("EffectiveMetric")!.PropertyType);
        Assert.Equal(typeof(RouteInterfaceStatus), routeType.GetProperty("InterfaceStatus")!.PropertyType);
        Assert.Equal(typeof(string), routeType.GetProperty("InterfaceAddress")!.PropertyType);
        Assert.Equal(typeof(IReadOnlyList<string>), routeType.GetProperty("InterfaceAddresses")!.PropertyType);
        Assert.Equal(typeof(bool), routeType.GetProperty("IsOnLink")!.PropertyType);

        // Enum values
        Assert.Equal(0, (int)RouteInterfaceStatus.Unspecified);
        Assert.Equal(1, (int)RouteInterfaceStatus.Up);
        Assert.Equal(2, (int)RouteInterfaceStatus.Down);
        Assert.Equal(3, (int)RouteInterfaceStatus.Unknown);

        // NetworkRouteQuery keeps 6 original parameters + ActiveOnly last defaulting to false
        var queryCtor = typeof(NetworkRouteQuery).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single(c => c.GetParameters().Length == 7);
        var qp = queryCtor.GetParameters();
        Assert.Equal(new[]
        {
            "Family", "Destination", "InterfaceIndex", "InterfaceName", "Gateway", "DefaultOnly", "ActiveOnly"
        }, qp.Select(p => p.Name).ToArray());
        Assert.True(qp[6].HasDefaultValue);
        Assert.Equal(false, qp[6].DefaultValue);

        var defaultQuery = new NetworkRouteQuery();
        Assert.False(defaultQuery.ActiveOnly);
    }

    // U-02: RouteMetric equals Metric on each platform reader
    [Fact]
    public void PR22_U02_RouteMetric_equals_Metric_across_platform_readers()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(15, "Wi-Fi", RouteInterfaceStatus.Up, ["172.16.0.250"], ["fe80::1"]),
            new RouteInterfaceInfo(2, "eth0", RouteInterfaceStatus.Up, ["10.0.0.5"], ["fe80::2"]),
        ]);

        var winRaw = new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "172.16.0.1", "Wi-Fi", 15, 256, false, "netmgmt");
        var winEnriched = NetworkWindowsTables.EnrichWindowsRoute(winRaw, catalog, 30);
        Assert.Equal(256, winEnriched.Metric);
        Assert.Equal(256, winEnriched.RouteMetric);

        var nlBuf = BuildNetlinkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "10.0.0.1", null, 2, 100);
        var nlRoute = Assert.Single(NetworkLinuxNetlink.ParseRouteMessages(nlBuf, catalog));
        Assert.Equal(100, nlRoute.Metric);
        Assert.Equal(100, nlRoute.RouteMetric);

        Assert.True(NetworkLinuxTables.TryParseIpv4Route("eth0	00000000	0100000A	0003	0	0	120	00000000	0	0	0", out var proc4));
        Assert.Equal(120, proc4.Metric);
        Assert.Equal(120, proc4.RouteMetric);

        var macBuf = BuildMacRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "10.0.0.1", 2, rtmFlags: 0x3, hopcount: 42);
        var macRoute = Assert.Single(NetworkMacTables.ParseRoutingTable(macBuf, catalog, neighborsOnly: false));
        Assert.Equal(42, macRoute.Metric);
        Assert.Equal(42, macRoute.RouteMetric);
    }

    // U-03: Windows effective metric matches route print (0+30=30, 256+30=286, 256+75=331)
    [Fact]
    public void PR22_U03_Windows_effective_metric_equals_route_metric_plus_interface_metric()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(15, "Wi-Fi", RouteInterfaceStatus.Up, ["172.16.0.250"], []),
            new RouteInterfaceInfo(1, "Loopback Pseudo-Interface 1", RouteInterfaceStatus.Up, ["127.0.0.1"], ["::1"]),
        ]);

        var r1 = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "172.16.0.1", "Wi-Fi", 15, 0, false, "netmgmt"),
            catalog, 30);
        var r2 = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "172.16.0.0", 24, "255.255.255.0", "0.0.0.0", "Wi-Fi", 15, 256, false, "local"),
            catalog, 30);
        var r3 = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "127.0.0.0", 8, "255.0.0.0", "0.0.0.0", "Loopback Pseudo-Interface 1", 1, 256, false, "local"),
            catalog, 75);

        Assert.Equal((0, 0, 30, 30), (r1.Metric, r1.RouteMetric, r1.InterfaceMetric, r1.EffectiveMetric));
        Assert.Equal((256, 256, 30, 286), (r2.Metric, r2.RouteMetric, r2.InterfaceMetric, r2.EffectiveMetric));
        Assert.Equal((256, 256, 75, 331), (r3.Metric, r3.RouteMetric, r3.InterfaceMetric, r3.EffectiveMetric));
    }

    // U-04: Windows interface entry unreadable -> InterfaceMetric and EffectiveMetric are null
    [Fact]
    public void PR22_U04_Windows_unreadable_interface_metric_leaves_nullable_metrics_null()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(15, "Wi-Fi", RouteInterfaceStatus.Up, ["172.16.0.250"], []),
        ]);
        var raw = new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "172.16.0.1", "Wi-Fi", 15, 256, false, "netmgmt");
        var enriched = NetworkWindowsTables.EnrichWindowsRoute(raw, catalog, interfaceMetric: null);

        Assert.Equal(256, enriched.Metric);
        Assert.Equal(256, enriched.RouteMetric);
        Assert.Null(enriched.InterfaceMetric);
        Assert.Null(enriched.EffectiveMetric);
    }

    // U-05: Linux netlink, Linux /proc, and macOS routes -> InterfaceMetric null, EffectiveMetric == RouteMetric
    [Fact]
    public void PR22_U05_Linux_and_macOS_have_null_InterfaceMetric_and_EffectiveMetric_equals_RouteMetric()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(2, "eth0", RouteInterfaceStatus.Up, ["10.0.0.5"], ["2001:db8::5"]),
        ]);

        var nl = Assert.Single(NetworkLinuxNetlink.ParseRouteMessages(
            BuildNetlinkRoute(AddressFamily.InterNetwork, "10.0.0.0", 24, "0.0.0.0", "10.0.0.5", 2, 100), catalog));
        Assert.Null(nl.InterfaceMetric);
        Assert.Equal(100, nl.EffectiveMetric);

        Assert.True(NetworkLinuxTables.TryParseIpv4Route("eth0	0000000A	00000000	0001	0	0	50	00FFFFFF	0	0	0", out var p4));
        var p4e = RouteInterfaceCatalog.Enrich(p4, catalog, null, p4.Metric);
        Assert.Null(p4e.InterfaceMetric);
        Assert.Equal(50, p4e.EffectiveMetric);

        Assert.True(NetworkLinuxTables.TryParseIpv6Route(
            "fe800000000000000000000000000000 40 00000000000000000000000000000000 00 00000000000000000000000000000000 00000100 00000001 00000000 00000001 eth0",
            out var p6));
        var p6e = RouteInterfaceCatalog.Enrich(p6, catalog, null, p6.Metric);
        Assert.Null(p6e.InterfaceMetric);
        Assert.Equal(256, p6e.EffectiveMetric);

        var mac = Assert.Single(NetworkMacTables.ParseRoutingTable(
            BuildMacRoute(AddressFamily.InterNetwork, "10.0.0.0", 24, "0.0.0.0", 2, rtmFlags: 0x1, hopcount: 7), catalog, neighborsOnly: false));
        Assert.Null(mac.InterfaceMetric);
        Assert.Equal(7, mac.EffectiveMetric);
    }

    // U-06: Windows adapters up, disconnected, missing -> Up, Down, Unknown
    [Fact]
    public void PR22_U06_Windows_operational_status_maps_to_Up_Down_Unknown()
    {
        Assert.Equal(RouteInterfaceStatus.Up, RouteInterfaceCatalog.StatusFromOperationalStatus(OperationalStatus.Up));
        Assert.Equal(RouteInterfaceStatus.Down, RouteInterfaceCatalog.StatusFromOperationalStatus(OperationalStatus.Down));
        Assert.Equal(RouteInterfaceStatus.Down, RouteInterfaceCatalog.StatusFromOperationalStatus(OperationalStatus.Dormant));
        Assert.Equal(RouteInterfaceStatus.Down, RouteInterfaceCatalog.StatusFromOperationalStatus(OperationalStatus.NotPresent));

        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(15, "Wi-Fi", RouteInterfaceCatalog.StatusFromOperationalStatus(OperationalStatus.Up), ["172.16.0.250"], []),
            new RouteInterfaceInfo(16, "Ethernet", RouteInterfaceCatalog.StatusFromOperationalStatus(OperationalStatus.Down), ["169.254.1.2"], []),
        ]);

        var up = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "172.16.0.1", "Wi-Fi", 15, 0, false, "netmgmt"), catalog, 30);
        var down = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "169.254.0.0", 16, "255.255.0.0", "0.0.0.0", "Ethernet", 16, 256, false, "local"), catalog, 25);
        var missing = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "10.0.0.0", 8, "255.0.0.0", "0.0.0.0", null, 99, 256, false, "local"), catalog, null);

        Assert.Equal(RouteInterfaceStatus.Up, up.InterfaceStatus);
        Assert.Equal(RouteInterfaceStatus.Down, down.InterfaceStatus);
        Assert.Equal(RouteInterfaceStatus.Unknown, missing.InterfaceStatus);
    }

    // U-07: Linux flags (loopback UP+RUNNING, bridge UP without RUNNING, missing) & RTNH_F_LINKDOWN
    [Fact]
    public void PR22_U07_Linux_flags_and_linkdown_map_to_Up_Down_Unknown()
    {
        // Loopback: IFF_UP (0x1) | IFF_LOOPBACK (0x8) | IFF_RUNNING (0x40) = 0x49
        Assert.Equal(RouteInterfaceStatus.Up, RouteInterfaceCatalog.StatusFromFlags(0x10049));
        // Bridge with no carrier: IFF_UP (0x1) | IFF_BROADCAST (0x2) | IFF_MULTICAST (0x1000) = 0x1003 (no IFF_RUNNING)
        Assert.Equal(RouteInterfaceStatus.Down, RouteInterfaceCatalog.StatusFromFlags(0x1003));

        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(1, "lo", RouteInterfaceCatalog.StatusFromFlags(0x10049), ["127.0.0.1"], ["::1"]),
            new RouteInterfaceInfo(3, "docker0", RouteInterfaceCatalog.StatusFromFlags(0x1003), ["172.17.0.1"], []),
        ]);

        var loRoute = Assert.Single(NetworkLinuxNetlink.ParseRouteMessages(
            BuildNetlinkRoute(AddressFamily.InterNetwork, "127.0.0.0", 8, "0.0.0.0", "127.0.0.1", 1, 0), catalog));
        var dockerRoute = Assert.Single(NetworkLinuxNetlink.ParseRouteMessages(
            BuildNetlinkRoute(AddressFamily.InterNetwork, "172.17.0.0", 16, "0.0.0.0", "172.17.0.1", 3, 0, rtmFlags: 0x10), catalog));
        var missingRoute = Assert.Single(NetworkLinuxNetlink.ParseRouteMessages(
            BuildNetlinkRoute(AddressFamily.InterNetwork, "10.9.0.0", 16, "0.0.0.0", null, 99, 0), catalog));

        Assert.Equal(RouteInterfaceStatus.Up, loRoute.InterfaceStatus);
        Assert.Equal(RouteInterfaceStatus.Down, dockerRoute.InterfaceStatus);
        Assert.Equal(RouteInterfaceStatus.Unknown, missingRoute.InterfaceStatus);
    }

    // U-08: macOS flags up+running, up not running, unreadable
    [Fact]
    public void PR22_U08_macOS_interface_flags_map_to_Up_Down_Unknown()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(4, "en0", RouteInterfaceCatalog.StatusFromFlags(0x8863), ["192.168.1.10"], ["fe80::1"]),
            new RouteInterfaceInfo(5, "en1", RouteInterfaceCatalog.StatusFromFlags(0x8823), [], []),
        ]);

        var up = Assert.Single(NetworkMacTables.ParseRoutingTable(
            BuildMacRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "192.168.1.1", 4, rtmFlags: 0x3, hopcount: 0), catalog, false));
        var down = Assert.Single(NetworkMacTables.ParseRoutingTable(
            BuildMacRoute(AddressFamily.InterNetwork, "10.1.0.0", 16, "0.0.0.0", 5, rtmFlags: 0x1, hopcount: 0), catalog, false));
        var unknown = Assert.Single(NetworkMacTables.ParseRoutingTable(
            BuildMacRoute(AddressFamily.InterNetwork, "10.2.0.0", 16, "0.0.0.0", 77, rtmFlags: 0x1, hopcount: 0), catalog, false));

        Assert.Equal(RouteInterfaceStatus.Up, up.InterfaceStatus);
        Assert.Equal(RouteInterfaceStatus.Down, down.InterfaceStatus);
        Assert.Equal(RouteInterfaceStatus.Unknown, unknown.InterfaceStatus);
    }

    // U-09: ActiveOnly filtering combined with other query filters
    [Fact]
    public void PR22_U09_ActiveOnly_excludes_only_Down_and_combines_with_other_filters()
    {
        var routes = new List<NetworkRoute>
        {
            new(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "172.16.0.1", "Wi-Fi", 15, 0, false, "netmgmt")
                { InterfaceStatus = RouteInterfaceStatus.Up },
            new(AddressFamily.InterNetwork, "10.10.0.0", 16, "255.255.0.0", "0.0.0.0", "Ethernet", 16, 256, false, "local")
                { InterfaceStatus = RouteInterfaceStatus.Down },
            new(AddressFamily.InterNetworkV6, "::", 0, "::", "fe80::1", "VPN", 10, 0, false, "netmgmt")
                { InterfaceStatus = RouteInterfaceStatus.Unknown },
        };

        Assert.Equal(3, NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(ActiveOnly: false)).Count);

        var active = NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(ActiveOnly: true));
        Assert.Equal(2, active.Count);
        Assert.DoesNotContain(active, r => r.InterfaceStatus == RouteInterfaceStatus.Down);
        Assert.Contains(active, r => r.InterfaceStatus == RouteInterfaceStatus.Up);
        Assert.Contains(active, r => r.InterfaceStatus == RouteInterfaceStatus.Unknown);

        var activeV4Default = NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(
            Family: RouteFamily.Pv4, DefaultOnly: true, InterfaceIndex: 15, ActiveOnly: true));
        Assert.Single(activeV4Default);
        Assert.Equal("Wi-Fi", activeV4Default[0].InterfaceName);
    }

    // U-10: GetRoutes(RouteFamily.All) keeps down routes (default ActiveOnly = false)
    [Fact]
    public void PR22_U10_Default_query_keeps_down_routes()
    {
        var routes = new List<NetworkRoute>
        {
            new(AddressFamily.InterNetwork, "172.17.0.0", 16, "255.255.0.0", "0.0.0.0", "docker0", 3, 0, false, "kernel")
                { InterfaceStatus = RouteInterfaceStatus.Down },
        };
        var result = NetworkStackEngine.FilterRoutes(routes, new NetworkRouteQuery(Family: RouteFamily.All));
        Assert.Single(result);
        Assert.Equal(RouteInterfaceStatus.Down, result[0].InterfaceStatus);
    }

    // U-11: InterfaceAddresses only lists addresses matching the route's address family
    [Fact]
    public void PR22_U11_InterfaceAddresses_matches_route_family_only()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(15, "Wi-Fi", RouteInterfaceStatus.Up, ["172.16.0.250", "172.16.0.251"], ["fe80::1%15", "2001:db8::1"]),
        ]);

        var v4 = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "172.16.0.1", "Wi-Fi", 15, 0, false, "netmgmt"), catalog, 30);
        var v6 = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetworkV6, "::", 0, "::", "fe80::ff", "Wi-Fi", 15, 0, false, "netmgmt"), catalog, 30);

        Assert.Equal(["172.16.0.250", "172.16.0.251"], v4.InterfaceAddresses);
        Assert.Equal("172.16.0.250", v4.InterfaceAddress);
        Assert.Equal(["fe80::1%15", "2001:db8::1"], v6.InterfaceAddresses);
        Assert.Equal("fe80::1%15", v6.InterfaceAddress);
    }

    // U-12: Linux netlink RTA_PREFSRC overrides first address; /proc uses first address of family
    [Fact]
    public void PR22_U12_Linux_netlink_prefsrc_and_proc_first_address()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(2, "eth0", RouteInterfaceStatus.Up, ["10.0.0.10", "10.0.0.20"], []),
        ]);

        var nl = Assert.Single(NetworkLinuxNetlink.ParseRouteMessages(
            BuildNetlinkRoute(AddressFamily.InterNetwork, "10.0.0.0", 24, "0.0.0.0", "10.0.0.20", 2, 100), catalog));
        Assert.Equal("10.0.0.20", nl.InterfaceAddress);
        Assert.Equal(["10.0.0.10", "10.0.0.20"], nl.InterfaceAddresses);

        Assert.True(NetworkLinuxTables.TryParseIpv4Route("eth0	0000000A	00000000	0001	0	0	100	00FFFFFF	0	0	0", out var proc));
        var procEnriched = RouteInterfaceCatalog.Enrich(proc, catalog, null, proc.Metric);
        Assert.Equal("10.0.0.10", procEnriched.InterfaceAddress);
        Assert.Equal(["10.0.0.10", "10.0.0.20"], procEnriched.InterfaceAddresses);
    }

    // U-13: Interface with no address of family, and down interface that still has addresses
    [Fact]
    public void PR22_U13_Empty_addresses_and_down_interface_with_addresses()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(10, "VPN", RouteInterfaceStatus.Up, [], []),
            new RouteInterfaceInfo(16, "Ethernet", RouteInterfaceStatus.Down, ["169.254.1.2"], []),
        ]);

        var noAddr = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "10.0.0.0", 8, "255.0.0.0", "0.0.0.0", "VPN", 10, 0, false, "local"), catalog, 5);
        Assert.Null(noAddr.InterfaceAddress);
        Assert.Empty(noAddr.InterfaceAddresses);

        var downWithAddr = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "169.254.0.0", 16, "255.255.0.0", "0.0.0.0", "Ethernet", 16, 256, false, "local"), catalog, 25);
        Assert.Equal(RouteInterfaceStatus.Down, downWithAddr.InterfaceStatus);
        Assert.Equal("169.254.1.2", downWithAddr.InterfaceAddress);
        Assert.Equal(["169.254.1.2"], downWithAddr.InterfaceAddresses);
    }

    // U-14: On-link detection on Windows, Linux, and macOS (RTF_GATEWAY)
    [Fact]
    public void PR22_U14_IsOnLink_detection_across_platforms()
    {
        var catalog = new RouteInterfaceCatalog([
            new RouteInterfaceInfo(2, "eth0", RouteInterfaceStatus.Up, ["10.0.0.5"], ["fe80::2"]),
        ]);

        // Windows & Linux gateways
        Assert.True(RouteInterfaceCatalog.IsOnLinkGateway(AddressFamily.InterNetwork, "0.0.0.0"));
        Assert.False(RouteInterfaceCatalog.IsOnLinkGateway(AddressFamily.InterNetwork, "10.0.0.1"));
        Assert.True(RouteInterfaceCatalog.IsOnLinkGateway(AddressFamily.InterNetworkV6, "::"));
        Assert.False(RouteInterfaceCatalog.IsOnLinkGateway(AddressFamily.InterNetworkV6, "fe80::1"));

        var winOnLink = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "10.0.0.0", 24, "255.255.255.0", "0.0.0.0", "eth0", 2, 256, false, "local"), catalog, 25);
        Assert.True(winOnLink.IsOnLink);
        Assert.Equal("0.0.0.0", winOnLink.Gateway);

        var winViaGw = NetworkWindowsTables.EnrichWindowsRoute(
            new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "10.0.0.1", "eth0", 2, 0, false, "netmgmt"), catalog, 25);
        Assert.False(winViaGw.IsOnLink);
        Assert.Equal("10.0.0.1", winViaGw.Gateway);

        // macOS RTF_GATEWAY (0x2)
        var macOnLink = Assert.Single(NetworkMacTables.ParseRoutingTable(
            BuildMacRoute(AddressFamily.InterNetwork, "10.0.0.0", 24, "0.0.0.0", 2, rtmFlags: 0x1, hopcount: 0), catalog, false));
        Assert.True(macOnLink.IsOnLink);
        Assert.Equal("0.0.0.0", macOnLink.Gateway);

        var macViaGw = Assert.Single(NetworkMacTables.ParseRoutingTable(
            BuildMacRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "10.0.0.1", 2, rtmFlags: 0x3, hopcount: 0), catalog, false));
        Assert.False(macViaGw.IsOnLink);
        Assert.Equal("10.0.0.1", macViaGw.Gateway);
    }

    // U-15: Caller-created NetworkRoute and legacy JSON without new properties get expected defaults
    [Fact]
    public void PR22_U15_Caller_created_and_legacy_JSON_routes_have_expected_defaults()
    {
        var manual = new NetworkRoute(AddressFamily.InterNetwork, "0.0.0.0", 0, "0.0.0.0", "192.168.1.1", "eth0", 2, 10, false, "kernel");
        Assert.Equal(0, manual.RouteMetric);
        Assert.Null(manual.InterfaceMetric);
        Assert.Null(manual.EffectiveMetric);
        Assert.Equal(RouteInterfaceStatus.Unspecified, manual.InterfaceStatus);
        Assert.Null(manual.InterfaceAddress);
        Assert.Empty(manual.InterfaceAddresses);
        Assert.False(manual.IsOnLink);

        const string oldJson = """
        {
          "family": 2,
          "destination": "0.0.0.0",
          "prefixLength": 0,
          "mask": "0.0.0.0",
          "gateway": "192.168.1.1",
          "interfaceName": "eth0",
          "interfaceIndex": 2,
          "metric": 10,
          "isPersistent": false,
          "protocol": "kernel"
        }
        """;
        var loaded = JsonSerializer.Deserialize<NetworkRoute>(oldJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(10, loaded.Metric);
        Assert.Equal(0, loaded.RouteMetric);
        Assert.Null(loaded.InterfaceMetric);
        Assert.Null(loaded.EffectiveMetric);
        Assert.Equal(RouteInterfaceStatus.Unspecified, loaded.InterfaceStatus);
        Assert.Null(loaded.InterfaceAddress);
        Assert.Empty(loaded.InterfaceAddresses);
        Assert.False(loaded.IsOnLink);
    }

    // U-16: Live routes on current OS
    [Fact]
    public void PR22_U16_Live_routes_have_status_metrics_and_loopback_is_Up()
    {
        var routes = NetworkHelper.GetRoutes(RouteFamily.All);
        Assert.NotEmpty(routes);

        foreach (var r in routes)
        {
            Assert.Equal(r.Metric, r.RouteMetric);
            Assert.NotEqual(RouteInterfaceStatus.Unspecified, r.InterfaceStatus);
            if (OperatingSystem.IsWindows())
            {
                if (r.InterfaceMetric is { } im)
                    Assert.Equal(r.RouteMetric + im, r.EffectiveMetric);
                else
                    Assert.Null(r.EffectiveMetric);
            }
            else
            {
                Assert.Null(r.InterfaceMetric);
                Assert.Equal(r.RouteMetric, r.EffectiveMetric);
            }
        }

        var loopback = routes.Where(r =>
            r.Destination.StartsWith("127.", StringComparison.Ordinal) ||
            string.Equals(r.Destination, "::1", StringComparison.Ordinal)).ToList();
        if (loopback.Count > 0)
            Assert.All(loopback, r => Assert.Equal(RouteInterfaceStatus.Up, r.InterfaceStatus));

        var active = NetworkHelper.GetRoutes(new NetworkRouteQuery(ActiveOnly: true));
        Assert.DoesNotContain(active, r => r.InterfaceStatus == RouteInterfaceStatus.Down);
    }

    private static byte[] BuildNetlinkRoute(
        AddressFamily fam,
        string dst,
        byte dstLen,
        string gw,
        string? prefSrc,
        int oif,
        int metric,
        uint rtmFlags = 0)
    {
        using var attrs = new MemoryStream();
        void WriteAttr(ushort type, byte[] data)
        {
            var len = (ushort)(4 + data.Length);
            var hdr = new byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(0, 2), len);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(2, 2), type);
            attrs.Write(hdr);
            attrs.Write(data);
            var pad = ((len + 3) & ~3) - len;
            if (pad > 0) attrs.Write(new byte[pad]);
        }

        WriteAttr(1, IPAddress.Parse(dst).GetAddressBytes()); // RTA_DST
        if (gw is not ("0.0.0.0" or "::"))
            WriteAttr(5, IPAddress.Parse(gw).GetAddressBytes()); // RTA_GATEWAY
        if (prefSrc is not null)
            WriteAttr(7, IPAddress.Parse(prefSrc).GetAddressBytes()); // RTA_PREFSRC
        var oifBytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(oifBytes, oif);
        WriteAttr(4, oifBytes); // RTA_OIF
        var prioBytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prioBytes, metric);
        WriteAttr(6, prioBytes); // RTA_PRIORITY

        var attrBytes = attrs.ToArray();
        var totalLen = 16 + 12 + attrBytes.Length;
        var buf = new byte[totalLen];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)totalLen);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), 24); // RTM_NEWROUTE
        buf[16] = fam == AddressFamily.InterNetworkV6 ? (byte)10 : (byte)2;
        buf[17] = dstLen;
        buf[20] = 254; // RT_TABLE_MAIN
        buf[21] = 2;   // RTPROT_KERNEL
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), rtmFlags);
        attrBytes.CopyTo(buf, 28);
        return buf;
    }

    private static byte[] BuildMacRoute(
        AddressFamily fam,
        string dst,
        int prefix,
        string gw,
        ushort ifIndex,
        int rtmFlags,
        uint hopcount)
    {
        using var sas = new MemoryStream();
        int rtaMask = 0x1 | 0x4; // RTA_DST | RTA_NETMASK
        var hasGw = (rtmFlags & 0x2) != 0 && gw is not ("0.0.0.0" or "::");
        if (hasGw) rtaMask |= 0x2; // RTA_GATEWAY

        void WriteSaV4(string ip)
        {
            var sa = new byte[16];
            sa[0] = 16;
            sa[1] = 2; // AF_INET
            IPAddress.Parse(ip).GetAddressBytes().CopyTo(sa, 4);
            sas.Write(sa);
        }

        WriteSaV4(dst);
        if (hasGw) WriteSaV4(gw);
        if (prefix == 0)
            sas.Write(new byte[4]);
        else
            WriteSaV4(Ipv4Prefix.MaskFromPrefix(prefix));

        var saBytes = sas.ToArray();
        var msgLen = (ushort)(92 + saBytes.Length);
        var buf = new byte[msgLen];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), msgLen);
        buf[2] = 5; // RTM_VERSION
        buf[3] = 4; // RTM_GET
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), ifIndex);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8, 4), rtmFlags);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), rtaMask);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(36, 4), hopcount);
        saBytes.CopyTo(buf, 92);
        return buf;
    }
}
