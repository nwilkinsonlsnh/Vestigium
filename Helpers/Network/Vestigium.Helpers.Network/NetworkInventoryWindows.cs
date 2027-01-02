using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Vestigium.Helpers.Network;

internal static class NetworkInventoryWindows
{
    private const string NetClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
    private const string TcpipParameters = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
    private const int NcfPhysical = 0x4;
    private const int NcfHidden = 0x8;
    private const int NcfFilter = 0x400;
    private static readonly HashSet<string> WanMiniportComponents = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms_l2tp", "ms_pptp", "ms_pppoe", "ms_sstp", "ms_agilevpn",
        "ms_ndiswan", "ms_ndiswanip", "ms_ndiswanipv6", "ms_ndiswanbh"
    };

    public static IReadOnlyList<string> ReadSearchList()
    {
        if (!OperatingSystem.IsWindows())
            return [];
        return ReadSearchListWindows();
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> ReadSearchListWindows()
    {
        var found = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(TcpipParameters);
            AddSplit(found, key?.GetValue("SearchList") as string);
            AddSplit(found, key?.GetValue("NV SearchList") as string);
            AddOne(found, key?.GetValue("Domain") as string);
            AddOne(found, key?.GetValue("DhcpDomain") as string);

            using var interfaces = Registry.LocalMachine.OpenSubKey(TcpipParameters + @"\Interfaces");
            if (interfaces is not null)
            {
                foreach (var name in interfaces.GetSubKeyNames())
                {
                    using var iface = interfaces.OpenSubKey(name);
                    AddSplit(found, iface?.GetValue("DhcpDomainSearchList") as string);
                    AddOne(found, iface?.GetValue("Domain") as string);
                    AddOne(found, iface?.GetValue("DhcpDomain") as string);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return found;
    }

    public static TcpipStackInfo? ReadStack()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        return ReadStackWindows();
    }

    [SupportedOSPlatform("windows")]
    private static TcpipStackInfo? ReadStackWindows()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(TcpipParameters);
            if (key is null)
                return null;

            var router = ReadDword(key, "IPEnableRouter");
            var sync = ReadDword(key, "SyncDomainWithMembership");
            return new TcpipStackInfo(
                Text(key, "Hostname") ?? Text(key, "NV Hostname"),
                Text(key, "Domain"),
                Text(key, "NV Domain"),
                Text(key, "DhcpDomain"),
                Text(key, "NameServer"),
                SplitList(key.GetValue("DhcpNameServer") as string),
                router is null ? null : router != 0,
                sync is null ? null : sync != 0);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    /// <summary>Test seam: when set, supplies registry lease DWORDs by adapter id and value name.</summary>
    internal static Func<string, string, int?>? LeaseValueOverrideForTests;

    public static void ReadInterface(
        NetworkInterface nic,
        out int? metric,
        out bool? metricIsAutomatic,
        out bool? autoconfig,
        out DateTimeOffset? leaseObtained,
        out DateTimeOffset? leaseExpires)
    {
        metric = null;
        metricIsAutomatic = OperatingSystem.IsWindows() ? true : null;
        autoconfig = null;
        leaseObtained = null;
        leaseExpires = null;
        if (LeaseValueOverrideForTests is { } fake)
        {
            leaseObtained = LeaseTimeFromRegistryValue(fake(nic.Id, "LeaseObtainedTime"));
            leaseExpires = LeaseTimeFromRegistryValue(fake(nic.Id, "LeaseTerminatesTime"));
            if (!OperatingSystem.IsWindows())
                return;
        }
        else if (!OperatingSystem.IsWindows())
            return;

        ReadInterfaceWindows(nic, out metric, out metricIsAutomatic, out autoconfig, out leaseObtained, out leaseExpires);
        if (LeaseValueOverrideForTests is { } fakeAgain)
        {
            leaseObtained = LeaseTimeFromRegistryValue(fakeAgain(nic.Id, "LeaseObtainedTime"));
            leaseExpires = LeaseTimeFromRegistryValue(fakeAgain(nic.Id, "LeaseTerminatesTime"));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadInterfaceWindows(
        NetworkInterface nic,
        out int? metric,
        out bool? metricIsAutomatic,
        out bool? autoconfig,
        out DateTimeOffset? leaseObtained,
        out DateTimeOffset? leaseExpires)
    {
        metric = null;
        metricIsAutomatic = true;
        autoconfig = null;
        leaseObtained = null;
        leaseExpires = null;
        try
        {
            var id = nic.Id.Trim();
            var path = $@"{TcpipParameters}\Interfaces\{id}";
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is null)
                return;

            metric = ReadDword(key, "InterfaceMetric");
            var autoMetric = ReadDword(key, "AutoMetric");
            if (autoMetric is not null)
                metricIsAutomatic = autoMetric != 0;
            else
                metricIsAutomatic = metric is null;

            var autoCfg = ReadDword(key, "IPAutoconfigurationEnabled");
            if (autoCfg is not null)
                autoconfig = autoCfg != 0;
            else if (ReadDword(key, "EnableDHCP") == 1)
                autoconfig = true;

            leaseObtained = ReadLeaseTime(key, "LeaseObtainedTime");
            leaseExpires = ReadLeaseTime(key, "LeaseTerminatesTime");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    public static AdapterDriver? ReadDriver(NetworkInterface nic, out bool? physical)
    {
        physical = null;
        if (!OperatingSystem.IsWindows())
            return null;
        return ReadDriverWindows(nic, out physical);
    }

    [SupportedOSPlatform("windows")]
    private static AdapterDriver? ReadDriverWindows(NetworkInterface nic, out bool? physical)
    {
        physical = null;
        try
        {
            var id = nic.Id;
            using var root = Registry.LocalMachine.OpenSubKey(NetClass);
            if (root is null)
                return null;

            foreach (var name in root.GetSubKeyNames())
            {
                if (name.Length == 0 || !char.IsDigit(name[0]))
                    continue;

                using var key = root.OpenSubKey(name);
                if (key is null)
                    continue;

                var instance = key.GetValue("NetCfgInstanceId") as string;
                if (string.IsNullOrWhiteSpace(instance)
                    || !string.Equals(instance, id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var characteristics = ReadDword(key, "Characteristics");
                if (characteristics is not null)
                    physical = (characteristics.Value & NcfPhysical) != 0;

                var dateRaw = key.GetValue("DriverDate") as string;
                return new AdapterDriver(
                    Text(key, "ProviderName"),
                    Text(key, "DriverVersion"),
                    ParseDriverDate(dateRaw),
                    Text(key, "DriverDesc"),
                    Text(key, "InfPath"),
                    Text(key, "MatchingDeviceId") ?? Text(key, "DeviceInstanceID"),
                    Text(key, "Service"));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return null;
    }

    private static void AddSplit(List<string> target, string? raw)
    {
        foreach (var item in SplitList(raw))
            AddOne(target, item);
    }

    private static void AddOne(List<string> target, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var item = value.Trim().Trim('.');
        if (item.Length == 0)
            return;
        if (!target.Exists(x => string.Equals(x, item, StringComparison.OrdinalIgnoreCase)))
            target.Add(item);
    }

    private static IReadOnlyList<string> SplitList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw
            .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    [SupportedOSPlatform("windows")]
    internal static IReadOnlyList<string> ChooseSearchList(string? manual, string? dhcp)
    {
        var chosen = !string.IsNullOrWhiteSpace(manual) ? manual : dhcp;
        return SplitList(chosen);
    }

    public static IReadOnlyList<string> ReadAdapterSearchList(string id)
    {
        if (!OperatingSystem.IsWindows())
            return [];
        return ReadAdapterSearchListWindows(id);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> ReadAdapterSearchListWindows(string id)
    {
        try
        {
            var path = $@"{TcpipParameters}\Interfaces\{id.Trim()}";
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is null)
                return [];
            return ChooseSearchList(key.GetValue("SearchList") as string, key.GetValue("DhcpDomainSearchList") as string);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return [];
        }
    }

    internal static string? NodeTypeName(int? code) => code switch
    {
        1 => "Broadcast",
        2 => "Peer-Peer",
        4 => "Mixed",
        8 => "Hybrid",
        null => "Hybrid",
        _ => null
    };

    public static string? ReadNodeType()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        return ReadNodeTypeWindows();
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadNodeTypeWindows()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\NetBT\Parameters");
            return NodeTypeName(ReadNodeCode(key));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int? ReadNodeCode(RegistryKey? key)
    {
        if (key?.GetValue("NodeType") is int node)
            return node;
        if (key?.GetValue("DhcpNodeType") is int dhcp)
            return dhcp;
        return null;
    }

    public static bool? ReadWinsProxyEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        return ReadWinsProxyEnabledWindows();
    }

    [SupportedOSPlatform("windows")]
    private static bool? ReadWinsProxyEnabledWindows()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\NetBT\Parameters");
            if (key is null)
                return null;
            var value = ReadDword(key, "EnableProxy");
            return value is null ? false : value != 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public static bool IsHiddenFromIpConfig(NetworkInterface nic)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            return false;
        return IsHiddenFromIpConfigWindows(nic);
    }

    [SupportedOSPlatform("windows")]
    private static bool IsHiddenFromIpConfigWindows(NetworkInterface nic)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(NetClass);
            if (root is null)
                return false;
            foreach (var name in root.GetSubKeyNames())
            {
                if (name.Length == 0 || !char.IsDigit(name[0]))
                    continue;
                using var key = root.OpenSubKey(name);
                if (key is null)
                    continue;
                var instance = key.GetValue("NetCfgInstanceId") as string;
                if (string.IsNullOrWhiteSpace(instance) || !string.Equals(instance, nic.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                var characteristics = ReadDword(key, "Characteristics") ?? 0;
                if ((characteristics & (NcfHidden | NcfFilter)) != 0)
                    return true;
                var component = (key.GetValue("ComponentId") as string)?.Trim() ?? "";
                if (component.Equals("kdnic", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (WanMiniportComponents.Contains(component))
                    return true;
                return false;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    private static int? ReadDword(RegistryKey key, string name)
        => key.GetValue(name) is int value ? value : null;

    [SupportedOSPlatform("windows")]
    private static string? Text(RegistryKey key, string name)
    {
        var value = key.GetValue(name) as string;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? ReadLeaseTime(RegistryKey key, string name)
    {
        var raw = key.GetValue(name);
        return LeaseTimeFromRegistryValue(raw);
    }

    internal static DateTimeOffset? LeaseTimeFromRegistryValue(object? raw)
    {
        if (raw is not int dword || dword <= 0)
            return null;

        try
        {
            if (dword >= 1_500_000_000)
                return DateTimeOffset.FromUnixTimeSeconds(dword);
            return new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(dword);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ParseDriverDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim();
        string[] formats = ["M-d-yyyy", "MM-dd-yyyy", "yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy"];
        if (DateTimeOffset.TryParseExact(
                text,
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var exact))
        {
            return exact;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var loose)
            ? loose
            : null;
    }

    public static IReadOnlyList<UnicastAddress> ReadInterfaceAddresses(string id)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(id))
            return [];
        return ReadInterfaceAddressesWindows(id);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<UnicastAddress> ReadInterfaceAddressesWindows(string id)
    {
        var found = new List<UnicastAddress>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(TcpipParameters + @"\Interfaces\" + id);
            Add(found, key?.GetValue("DhcpIPAddress"), AddressFamily.InterNetwork, true, key?.GetValue("DhcpSubnetMask"));
            Add(found, key?.GetValue("IPAddress"), AddressFamily.InterNetwork, false, key?.GetValue("SubnetMask"));
        }
        catch (Exception)
        {
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\" + id);
            Add(found, key?.GetValue("DhcpIPAddress"), AddressFamily.InterNetworkV6, true);
            Add(found, key?.GetValue("IPAddress"), AddressFamily.InterNetworkV6, false);
        }
        catch (Exception)
        {
        }

        return found
            .GroupBy(a => a.Address, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static void Add(List<UnicastAddress> found, object? value, AddressFamily family, bool dhcp, object? masks = null)
    {
        var maskList = Values(masks).ToArray();
        var index = 0;
        foreach (var raw in Values(value))
        {
            var maskText = index < maskList.Length ? maskList[index] : null;
            index++;
            if (!IPAddress.TryParse(raw, out var ip) || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                continue;
            if (ip.AddressFamily != family)
                continue;
            if (family == AddressFamily.InterNetwork)
            {
                // Same rule as the adapter path: prefix and dotted mask always agree, and an IPv4 row always has a mask.
                IPAddress? mask = IPAddress.TryParse(maskText, out var m) && m.AddressFamily == AddressFamily.InterNetwork ? m : null;
                Ipv4Prefix.Agree(null, mask, out var prefix, out var dotted);
                found.Add(new UnicastAddress(family, ip.ToString(), prefix, dotted, dhcp));
                continue;
            }

            found.Add(new UnicastAddress(family, ip.ToString(), 0, null, dhcp));
        }
    }

    private static IEnumerable<string> Values(object? value)
    {
        if (value is string one && !string.IsNullOrWhiteSpace(one))
        {
            yield return one.Trim();
            yield break;
        }

        if (value is string[] many)
        {
            foreach (var item in many)
            {
                if (!string.IsNullOrWhiteSpace(item))
                    yield return item.Trim();
            }
        }
    }
}
