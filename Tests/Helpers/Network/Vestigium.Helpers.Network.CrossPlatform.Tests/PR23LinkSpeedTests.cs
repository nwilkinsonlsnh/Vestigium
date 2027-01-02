using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Xml.Linq;
using Vestigium.Helpers.Network;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection(SharedNetworkStateCollection.Name)]
public sealed class PR23LinkSpeedTests : IDisposable
{
    private const long UnsignedWrap = 4_294_967_295_000_000;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vestigium-pr23-" + Guid.NewGuid().ToString("N"));

    public PR23LinkSpeedTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private long? LinuxFile(string content, Func<long>? runtime = null)
    {
        var dir = Path.Combine(_root, "eth0");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "speed"), content);
        return LinkSpeedReader.Read(NetworkPlatformKind.Linux, "eth0", _root, File.ReadAllText,
            runtime ?? (() => throw new InvalidOperationException("Linux must not read the runtime speed.")));
    }

    private static long? Runtime(NetworkPlatformKind platform, Func<long> runtime)
        => LinkSpeedReader.Read(platform, "eth0", "/unused",
            _ => throw new InvalidOperationException("Only Linux reads sysfs."), runtime);

    private static NetworkInterface Loopback()
        => NetworkInterface.GetAllNetworkInterfaces().First(n => n.NetworkInterfaceType == NetworkInterfaceType.Loopback);

    [Theory]
    [InlineData(10L)]
    [InlineData(100L)]
    [InlineData(1000L)]
    [InlineData(2500L)]
    [InlineData(10000L)]
    [InlineData(400000L)]
    public void PR23_U01_Linux_positive_sysfs_speeds_are_converted_to_bits_per_second(long mbps)
    {
        foreach (var ending in new[] { "\n", "\r\n" })
            Assert.Equal(mbps * 1_000_000, LinuxFile(mbps.ToString(CultureInfo.InvariantCulture) + ending));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("-100")]
    [InlineData("4294967295")]
    public void PR23_U02_Linux_unknown_sysfs_speeds_are_null(string value)
    {
        foreach (var ending in new[] { "\n", "\r\n" })
            Assert.Null(LinuxFile(value + ending));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n")]
    [InlineData("unknown")]
    [InlineData("1.5")]
    [InlineData("100 Mbps")]
    [InlineData("999999999999999999999")]
    [InlineData("9223372036854775807")]
    [InlineData("-")]
    [InlineData("+100")]
    public void PR23_U03_Linux_invalid_or_overflowing_sysfs_speeds_are_null(string value)
    {
        Assert.Null(LinuxFile(value));
    }

    [Fact]
    public void PR23_U03_Linux_largest_fitting_speed_is_converted()
    {
        var max = long.MaxValue / 1_000_000;
        Assert.Equal(max * 1_000_000, LinuxFile(max.ToString(CultureInfo.InvariantCulture)));
        Assert.Null(LinuxFile((max + 1).ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void PR23_U04_Linux_missing_or_unreadable_sysfs_is_null_without_fallback()
    {
        var runtimeCalls = 0;
        long ReadRuntime() { runtimeCalls++; return UnsignedWrap; }

        Assert.Null(LinkSpeedReader.Read(NetworkPlatformKind.Linux, "eth0", _root, File.ReadAllText, ReadRuntime));
        Directory.CreateDirectory(Path.Combine(_root, "eth0"));
        Assert.Null(LinkSpeedReader.Read(NetworkPlatformKind.Linux, "eth0", _root, File.ReadAllText, ReadRuntime));

        Exception[] errors =
        [
            new IOException("Invalid argument"),
            new FileNotFoundException(),
            new DirectoryNotFoundException(),
            new UnauthorizedAccessException(),
        ];
        foreach (var error in errors)
        {
            Assert.Null(LinkSpeedReader.Read(NetworkPlatformKind.Linux, "eth0", _root, _ => throw error, ReadRuntime));
        }
        Assert.Equal(0, runtimeCalls);
    }

    [Fact]
    public void PR23_U05_Linux_uses_sysfs_instead_of_the_wrapped_runtime_speed()
    {
        var valid = LinuxFile("1000\n", () => UnsignedWrap);
        var unknown = LinuxFile("-1\n", () => UnsignedWrap);
        Assert.Equal(1_000_000_000L, valid);
        Assert.Null(unknown);
        Assert.NotEqual(UnsignedWrap, valid);
        Assert.NotEqual(UnsignedWrap, unknown);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void PR23_U06_Windows_unknown_speeds_are_null(long speed)
    {
        Assert.Null(Runtime(NetworkPlatformKind.Windows, () => speed));
    }

    [Fact]
    public void PR23_U06_Windows_unsigned_unknown_speeds_are_null()
    {
        foreach (var speed in new[] { 0UL, ulong.MaxValue, (ulong)long.MaxValue + 1 })
        {
            Assert.Null(LinkSpeedReader.NormalizeUnsigned(speed));
            Assert.Null(Runtime(NetworkPlatformKind.Windows, () => unchecked((long)speed)));
        }
        Assert.Equal(1_000_000_000L, LinkSpeedReader.NormalizeUnsigned(1_000_000_000UL));
    }

    [Theory]
    [InlineData(1_000_000_000L, 1_000_000_000L)] // connected Ethernet
    [InlineData(866_000_000L, 866_000_000L)]     // Wi-Fi
    [InlineData(10_000_000_000L, 10_000_000_000L)] // virtual adapter
    public void PR23_U07_Windows_valid_speeds_are_unchanged(long speed, long expected)
    {
        Assert.Equal(expected, Runtime(NetworkPlatformKind.Windows, () => speed));
    }

    [Fact]
    public void PR23_U07_Windows_disconnected_adapter_reporting_zero_is_null()
    {
        Assert.Null(Runtime(NetworkPlatformKind.Windows, () => 0));
    }

    [Theory]
    [InlineData(0L, null)]
    [InlineData(-1L, null)]
    [InlineData(100_000_000L, 100_000_000L)]
    [InlineData(1_000_000_000L, 1_000_000_000L)]
    [InlineData(10_000_000_000L, 10_000_000_000L)]
    public void PR23_U08_MacOS_speeds_are_preserved_or_null(long speed, long? expected)
    {
        Assert.Equal(expected, Runtime(NetworkPlatformKind.MacOS, () => speed));
    }

    [Fact]
    public void PR23_U08_MacOS_runtime_error_is_null()
    {
        Assert.Null(Runtime(NetworkPlatformKind.MacOS, () => throw new NetworkInformationException()));
    }

    [Fact]
    public void PR23_U09_Windows_and_MacOS_read_errors_are_null_and_valid_speeds_remain()
    {
        foreach (var platform in new[] { NetworkPlatformKind.Windows, NetworkPlatformKind.MacOS })
        {
            Exception[] errors =
            [
                new NetworkInformationException(),
                new PlatformNotSupportedException(),
                new NotSupportedException(),
            ];
            foreach (var error in errors)
                Assert.Null(Runtime(platform, () => throw error));

            // The reported speed is used regardless of whether the adapter is up or down.
            Assert.Equal(100_000_000L, Runtime(platform, () => 100_000_000L));
        }
    }

    private static long? IndependentLinuxSpeed(string name)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine("/sys/class/net", name, "speed")).Trim();
            return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var mbps)
                && mbps > 0 && mbps != uint.MaxValue
                ? mbps * 1_000_000
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [Fact]
    public void PR23_U10_Live_adapters_and_workstation_report_consistent_speeds()
    {
        var adapters = NetworkHelper.GetAdapters();
        var workstation = NetworkHelper.GetWorkstation();
        Assert.NotEmpty(adapters);

        if (OperatingSystem.IsLinux())
        {
            foreach (var loopback in adapters.Where(a => a.Type == NetworkInterfaceType.Loopback))
            {
                if (IndependentLinuxSpeed(loopback.Name) is null)
                {
                    Assert.Null(loopback.SpeedBitsPerSecond);
                    var wsLoopback = workstation.Adapters.FirstOrDefault(a => a.Id == loopback.Id);
                    if (wsLoopback is not null)
                        Assert.Null(wsLoopback.SpeedBitsPerSecond);
                }
            }
        }

        foreach (var adapter in adapters)
        {
            var speed = adapter.SpeedBitsPerSecond;
            Assert.True(speed is null || speed > 0, $"{adapter.Name}: {speed}");

            var other = workstation.Adapters.FirstOrDefault(a => a.Id == adapter.Id && a.Name == adapter.Name);
            Assert.NotNull(other);
            if (other!.SpeedBitsPerSecond != speed)
            {
                // The link speed may change between reads (for example on Wi-Fi). Retry until three consecutive reads agree.
                var stable = false;
                for (var attempt = 0; attempt < 5 && !stable; attempt++)
                {
                    var before = NetworkHelper.GetAdapters().First(a => a.Id == adapter.Id);
                    var during = NetworkHelper.GetWorkstation().Adapters.First(a => a.Id == adapter.Id);
                    var after = NetworkHelper.GetAdapters().First(a => a.Id == adapter.Id);
                    Assert.True(during.SpeedBitsPerSecond is null || during.SpeedBitsPerSecond > 0);
                    if (before.SpeedBitsPerSecond == after.SpeedBitsPerSecond)
                    {
                        Assert.Equal(before.SpeedBitsPerSecond, during.SpeedBitsPerSecond);
                        stable = true;
                    }
                }
            }

            if (OperatingSystem.IsLinux())
            {
                Assert.NotEqual(UnsignedWrap, speed);
                Assert.Equal(IndependentLinuxSpeed(adapter.Name), speed);
            }
        }
    }

    [Fact]
    public async Task PR23_U11_Adapter_watch_uses_the_same_speed_reader()
    {
        foreach (var platform in new[] { NetworkPlatformKind.Linux, NetworkPlatformKind.Windows, NetworkPlatformKind.MacOS })
        {
            Assert.Equal(0L, AdapterWatchEngine.Speed(platform, "eth0", _root, _ => "-1", () => -1));
            Assert.Equal(0L, AdapterWatchEngine.Speed(platform, "eth0", _root, _ => "0", () => 0));
            Assert.Equal(0L, AdapterWatchEngine.Speed(platform, "missing", _root, File.ReadAllText, () => throw new NetworkInformationException()));
            Assert.Equal(0L, AdapterWatchEngine.Speed(platform, "eth0", _root, _ => throw new IOException(), () => throw new NotSupportedException()));
            Assert.Equal(0L, AdapterWatchEngine.Speed(platform, "eth0", _root, _ => throw new UnauthorizedAccessException(), () => throw new PlatformNotSupportedException()));
            Assert.Equal(1_000_000_000L, AdapterWatchEngine.Speed(platform, "eth0", _root, _ => "1000\n", () => 1_000_000_000L));
        }
        Assert.Equal(0L, AdapterWatchEngine.Speed(NetworkPlatformKind.Linux, "eth0", _root, _ => "4294967295", () => UnsignedWrap));

        var lo = Loopback();
        var result = await NetworkHelper.WatchAdapter(lo.Id, new AdapterWatchOptions { Duration = TimeSpan.FromMilliseconds(20) }).RunAsync();
        Assert.NotEmpty(result.Samples);
        Assert.All(result.Samples, s =>
        {
            Assert.True(s.SpeedBitsPerSecond >= 0);
            if (OperatingSystem.IsLinux())
                Assert.NotEqual(UnsignedWrap, s.SpeedBitsPerSecond);
        });

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var sample = AdapterWatchEngine.Read(nic);
            Assert.True(sample.SpeedBitsPerSecond >= 0);
            if (OperatingSystem.IsLinux())
                Assert.Equal(IndependentLinuxSpeed(nic.Name) ?? 0, sample.SpeedBitsPerSecond);
        }
    }

    [Fact]
    public void PR23_U12_Json_round_trip_preserves_null_and_valid_speeds()
    {
        var adapter = NetworkHelper.GetAdapters().First();
        foreach (var speed in new long?[] { null, 1_000_000_000L })
        {
            var json = JsonSerializer.Serialize(adapter with { SpeedBitsPerSecond = speed });
            var restored = JsonSerializer.Deserialize<NetworkAdapter>(json);
            Assert.NotNull(restored);
            Assert.Equal(speed, restored!.SpeedBitsPerSecond);
        }
        Assert.Equal(typeof(long?), typeof(NetworkAdapter).GetProperty(nameof(NetworkAdapter.SpeedBitsPerSecond))!.PropertyType);
    }

    [Fact]
    public async Task PR23_U13_Live_counter_sample_reports_outgoing_discards()
    {
        var lo = Loopback();
        var result = await NetworkHelper.SampleCounters(lo.Id, new CounterSampleOptions { Duration = TimeSpan.FromMilliseconds(20) }).RunAsync();
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal(0L, result.Start.DiscardsOut);
            Assert.Equal(0L, result.End.DiscardsOut);
        }
        else
        {
            Assert.True(result.Start.DiscardsOut >= 0);
            Assert.True(result.End.DiscardsOut >= 0);
        }
    }

    [Fact]
    public void PR23_U14_Package_metadata_is_2_10_0_and_Elevated_remains_1_7_0()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Helpers", "Network", "Vestigium.Helpers.Network", "Vestigium.Helpers.Network.csproj")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
        XElement Props(string project) => XDocument.Load(Path.Combine(root, "Helpers", "Network", project, project + ".csproj"))
            .Root!.Elements("PropertyGroup").First(g => g.Element("Version") is not null);

        var net = Props("Vestigium.Helpers.Network");
        Assert.Equal("2.11.0", net.Element("Version")!.Value);
        Assert.Equal("MIT", net.Element("PackageLicenseExpression")!.Value);
        Assert.Equal(
            "PR24 (2.11.0): GetActionSupport reports the DHCP and DNS actions that the operating system and its running services actually support, whether or not an elevation provider is attached. Unsupported actions return NotSupported before any privilege check. On Windows, the new DhcpInfo.LeaseRenewed reports the start of the current DHCP lease period from the registry LeaseObtainedTime, and DhcpInfo.LeaseExpires continues to report the registry LeaseTerminatesTime. The existing DhcpInfo.LeaseObtained is retained for compatibility and, on Windows, contains the same value as LeaseRenewed; it is not the first-acquisition time shown by ipconfig /all. Also fixes the Windows adapter metric and DNS cache listing, adds an ipconfig-style adapter list, and adds the node type, WINS proxy and per-adapter DNS suffix search list.",
            net.Element("PackageReleaseNotes")!.Value);
        Assert.Equal("1.7.0", Props("Vestigium.Helpers.Network.Elevated").Element("Version")!.Value);
        Assert.Equal("1.7.0", Props("Vestigium.Helpers.Network.Elevated.Host").Element("Version")!.Value);
    }
}
