using System.Net.Sockets;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Vestigium.Helpers.Network.Elevated;
using Xunit;

namespace Vestigium.Helpers.Network.Elevated.Tests;

public sealed class PR22RouteMetricsElevationTests
{
    // U-17: NetworkRoute with new properties round-trips through ElevationProtocol.JsonOptions
    [Fact]
    public void PR22_U17_NetworkRoute_round_trips_through_elevated_json_options()
    {
        var route = new NetworkRoute(
            AddressFamily.InterNetwork,
            "0.0.0.0",
            0,
            "0.0.0.0",
            "172.16.0.1",
            "Wi-Fi",
            15,
            0,
            false,
            "netmgmt")
        {
            RouteMetric = 0,
            InterfaceMetric = 30,
            EffectiveMetric = 30,
            InterfaceStatus = RouteInterfaceStatus.Up,
            InterfaceAddress = "172.16.0.250",
            InterfaceAddresses = ["172.16.0.250", "172.16.0.251"],
            IsOnLink = false
        };

        var json = JsonSerializer.Serialize(route, ElevationProtocol.JsonOptions);
        var roundTripped = JsonSerializer.Deserialize<NetworkRoute>(json, ElevationProtocol.JsonOptions)!;

        Assert.Equal(route.Metric, roundTripped.Metric);
        Assert.Equal(route.RouteMetric, roundTripped.RouteMetric);
        Assert.Equal(route.InterfaceMetric, roundTripped.InterfaceMetric);
        Assert.Equal(route.EffectiveMetric, roundTripped.EffectiveMetric);
        Assert.Equal(route.InterfaceStatus, roundTripped.InterfaceStatus);
        Assert.Equal(route.InterfaceAddress, roundTripped.InterfaceAddress);
        Assert.Equal(route.InterfaceAddresses, roundTripped.InterfaceAddresses);
        Assert.Equal(route.IsOnLink, roundTripped.IsOnLink);
    }

    // U-18: Older NetworkRoute JSON without new properties loads with defaults under ElevationProtocol.JsonOptions
    [Fact]
    public void PR22_U18_Legacy_NetworkRoute_JSON_loads_with_defaults()
    {
        const string legacyJson = """
        {
          "family": "InterNetwork",
          "destination": "172.16.0.0",
          "prefixLength": 24,
          "mask": "255.255.255.0",
          "gateway": "0.0.0.0",
          "interfaceName": "Wi-Fi",
          "interfaceIndex": 15,
          "metric": 256,
          "isPersistent": false,
          "protocol": "local"
        }
        """;

        var loaded = JsonSerializer.Deserialize<NetworkRoute>(legacyJson, ElevationProtocol.JsonOptions)!;
        Assert.Equal(256, loaded.Metric);
        Assert.Equal(0, loaded.RouteMetric);
        Assert.Null(loaded.InterfaceMetric);
        Assert.Null(loaded.EffectiveMetric);
        Assert.Equal(RouteInterfaceStatus.Unspecified, loaded.InterfaceStatus);
        Assert.Null(loaded.InterfaceAddress);
        Assert.Empty(loaded.InterfaceAddresses);
        Assert.False(loaded.IsOnLink);
    }
}
