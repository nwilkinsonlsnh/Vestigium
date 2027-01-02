using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class NetworkInventoryEngine
{
    public static WorkstationNetwork Capture(NetworkAdapterQuery? query = null)
    {
        query ??= new NetworkAdapterQuery();
        var host = Dns.GetHostName();
        string? domain = null;
        try
        {
            domain = IPGlobalProperties.GetIPGlobalProperties().DomainName;
            if (string.IsNullOrWhiteSpace(domain))
                domain = null;
        }
        catch (NetworkInformationException)
        {
        }

        var snapshot = NetworkInventoryWindowsSnapshot.IsWindows ? new NetworkInventoryWindowsSnapshot() : null;
        var adapters = (from nic in NetworkInterface.GetAllNetworkInterfaces()
                        where query.IncludeDown || nic.OperationalStatus == OperationalStatus.Up
                        where Matches(nic, query)
                        where !query.IpConfigView || snapshot is null || !NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig(snapshot.FactsFor(nic))
                        select Map(nic, snapshot)).ToList();
        var stack = NetworkInventoryWindows.ReadStack();
        var search = MergeSearch(NetworkInventoryWindows.ReadSearchList(), adapters);

        return new WorkstationNetwork(
            host,
            domain,
            DateTimeOffset.UtcNow,
            adapters,
            search,
            stack)
        {
            NodeType = NetworkInventoryWindows.ReadNodeType(),
            WinsProxyEnabled = NetworkInventoryWindows.ReadWinsProxyEnabled()
        };
    }

    public static NetworkAdapter CaptureOne(string nameOrId)
    {
        var key = HelperGuard.NotBlank(nameOrId, nameof(nameOrId)).Trim();
        var snapshot = NetworkInventoryWindowsSnapshot.IsWindows ? new NetworkInventoryWindowsSnapshot() : null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (string.Equals(nic.Name, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(nic.Id, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(nic.Description, key, StringComparison.OrdinalIgnoreCase))
            {
                return Map(nic, snapshot);
            }
        }

        HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Adapter, nameof(CaptureOne), $"adapter not found name={key}");
        throw new ArgumentException("Adapter was not found.", nameof(nameOrId));
    }

    private static bool Matches(NetworkInterface nic, NetworkAdapterQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.Name)
            && !string.Equals(nic.Name, query.Name, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(nic.Description, query.Name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(query.Id) switch
        {
            false when !string.Equals(nic.Id, query.Id, StringComparison.OrdinalIgnoreCase) => false,
            _ => !query.IpEnabledOnly || IsIpEnabled(nic)
        };
    }

    private static bool IsIpEnabled(NetworkInterface nic)
        => Supports(nic, NetworkInterfaceComponent.IPv4) || Supports(nic, NetworkInterfaceComponent.IPv6);

    private static IReadOnlyList<string> MergeSearch(IReadOnlyList<string> hive, IReadOnlyList<NetworkAdapter> adapters)
    {
        var list = hive.ToList();
        foreach (var adapter in adapters)
        {
            if (string.IsNullOrWhiteSpace(adapter.DnsSuffix))
                continue;
            var suffix = adapter.DnsSuffix.Trim().Trim('.');
            if (suffix.Length == 0)
                continue;
            if (!list.Exists(x => string.Equals(x, suffix, StringComparison.OrdinalIgnoreCase)))
                list.Add(suffix);
        }

        return list;
    }

    private static NetworkAdapter Map(NetworkInterface nic, NetworkInventoryWindowsSnapshot? snapshot)
    {
        IPInterfaceProperties? props = null;
        try
        {
            props = nic.GetIPProperties();
        }
        catch (NetworkInformationException)
        {
        }

        var unicast = new List<UnicastAddress>();
        if (props is not null)
        {
            foreach (var addr in props.UnicastAddresses)
            {
                if (addr.Address.AddressFamily is not AddressFamily.InterNetwork and not AddressFamily.InterNetworkV6)
                    continue;
                unicast.Add(MapUnicast(addr));
            }
        }

        if (unicast.Count == 0)
            unicast.AddRange(NetworkInventoryWindows.ReadInterfaceAddresses(nic.Id));

        var gateways = props is null
            ? Array.Empty<string>()
            : props.GatewayAddresses
                .Select(g => g.Address?.ToString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var dns = props is null
            ? Array.Empty<string>()
            : props.DnsAddresses
                .Select(a => a.ToString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var wins = ReadWins(props);
        int? index = null;
        int? mtu = null;
        string? suffix = null;
        bool? dnsReg = null;
        if (props is not null)
        {
            suffix = string.IsNullOrWhiteSpace(props.DnsSuffix) ? null : props.DnsSuffix.Trim();
            try
            {
                if (OperatingSystem.IsWindows())
                    dnsReg = props.IsDynamicDnsEnabled;
            }
            catch (PlatformNotSupportedException)
            {
            }

            try
            {
                var v4 = props.GetIPv4Properties();
                if (v4.Index > 0)
                    index = v4.Index;
                if (v4.Mtu > 0)
                    mtu = v4.Mtu;
            }
            catch (NetworkInformationException)
            {
            }
            catch (PlatformNotSupportedException)
            {
            }

            if (index is null or <= 0 || mtu is null)
            {
                try
                {
                    var v6 = props.GetIPv6Properties();
                    if (index is null or <= 0 && v6.Index > 0)
                        index = v6.Index;
                    if (mtu is null && v6.Mtu > 0)
                        mtu = v6.Mtu;
                }
                catch (NetworkInformationException)
                {
                }
                catch (PlatformNotSupportedException)
                {
                }
            }
        }

        if (OperatingSystem.IsWindows() && index is null or <= 0)
            index = TryGetWindowsInterfaceIndex(nic.Id);
        else if (OperatingSystem.IsMacOS() && index is null or <= 0)
            index = TryGetMacInterfaceIndex(nic.Name);
        else if (OperatingSystem.IsLinux())
        {
            if (index is null or <= 0)
                index = TryReadLinuxSysInt($"/sys/class/net/{nic.Name}/ifindex");
            if (mtu is null)
                mtu = TryReadLinuxSysInt($"/sys/class/net/{nic.Name}/mtu");
        }

        NetworkInventoryWindows.ReadInterface(
            nic,
            out var metric,
            out var metricAuto,
            out var autoconfig,
            out var leaseObtained,
            out var leaseExpires);
        if (OperatingSystem.IsWindows() && metric is null && index is > 0)
            metric = NetworkWindowsTables.ReadWindowsInterfaceMetric(2, index.Value);

        var driver = NetworkInventoryWindows.ReadDriver(nic, out var physical);
        var dhcp = ReadDhcp(nic, props, leaseObtained, leaseExpires, snapshot, unicast) with { LeaseRenewed = leaseObtained };

        if (OperatingSystem.IsLinux() && NetworkInventoryWindows.LeaseValueOverrideForTests is null)
        {
            var dbus = LinuxDBus.TryReadAdapterDhcp(nic.Name, index);
            if (dbus is not null)
            {
                dhcp = dbus.Dhcp with { LeaseRenewed = dbus.Dhcp.LeaseObtained };
                if (dns.Length == 0 && dbus.DnsServers.Count > 0)
                    dns = dbus.DnsServers.ToArray();
                if (suffix is null && dbus.DnsSuffix is not null)
                    suffix = dbus.DnsSuffix;
            }
        }
        else if (OperatingSystem.IsMacOS() && NetworkInventoryWindows.LeaseValueOverrideForTests is null)
        {
            var macDhcp = MacSystemConfiguration.TryReadAdapterDhcp(nic.Name);
            if (macDhcp is not null)
            {
                dhcp = macDhcp.Dhcp with { LeaseRenewed = macDhcp.Dhcp.LeaseObtained };
                if (dns.Length == 0 && macDhcp.DnsServers.Count > 0)
                    dns = macDhcp.DnsServers.ToArray();
                if (suffix is null && macDhcp.DnsSuffix is not null)
                    suffix = macDhcp.DnsSuffix;
            }
        }

        if ((gateways.Length == 0 || metric is null) && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            try
            {
                var routes = NetworkStackEngine.GetRoutes(RouteFamily.All);
                var matchingDefaults = routes.Where(r =>
                    r.PrefixLength == 0
                    && ((index is > 0 && r.InterfaceIndex == index)
                        || string.Equals(r.InterfaceName, nic.Name, StringComparison.OrdinalIgnoreCase))).ToList();
                if (gateways.Length == 0 && matchingDefaults.Count > 0)
                {
                    gateways = matchingDefaults
                        .Select(r => r.Gateway)
                        .Where(g => !string.IsNullOrWhiteSpace(g) && g != "0.0.0.0" && g != "::")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
                if (metric is null)
                {
                    var v4Def = matchingDefaults.FirstOrDefault(r => r.Family == AddressFamily.InterNetwork);
                    if (v4Def is not null)
                        metric = v4Def.Metric;
                }
            }
            catch (Exception)
            {
            }
        }

        if (dns.Length == 0 && unicast.Count > 0 && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            var fallbackDns = DnsClient.ReadResolvConfFile("/run/systemd/resolve/resolv.conf");
            if (fallbackDns.Count == 0)
                fallbackDns = DnsClient.ReadResolvConfFile("/etc/resolv.conf");
            if (fallbackDns.Count > 0)
                dns = fallbackDns.ToArray();
        }

        var adapter = new NetworkAdapter(
            nic.Id,
            nic.Name,
            nic.Description,
            nic.NetworkInterfaceType,
            nic.OperationalStatus,
            FormatMac(nic),
            ReadSpeed(nic),
            nic.SupportsMulticast,
            unicast,
            gateways,
            dns,
            dhcp,
            ReadNetbios(nic, snapshot, dhcp.IsEnabled),
            index,
            metric,
            metricAuto,
            autoconfig,
            mtu,
            suffix,
            wins,
            dnsReg,
            physical,
            driver,
            Supports(nic, NetworkInterfaceComponent.IPv4),
            Supports(nic, NetworkInterfaceComponent.IPv6));
        return adapter with { DnsSuffixSearchList = NetworkInventoryWindows.ReadAdapterSearchList(nic.Id) };
    }

    private static bool Supports(NetworkInterface nic, NetworkInterfaceComponent component)
    {
        try
        {
            return nic.Supports(component);
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    private static UnicastAddress MapUnicast(UnicastIPAddressInformation addr)
    {
        var family = addr.Address.AddressFamily;
        var isDhcp = false;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                isDhcp = addr.PrefixOrigin == PrefixOrigin.Dhcp;
            }
            catch (PlatformNotSupportedException)
            {
            }
        }

        if (family == AddressFamily.InterNetwork)
        {
            int? prefix = null;
            try
            {
                var p = addr.PrefixLength;
                if (p is >= 0 and <= 32)
                    prefix = p;
            }
            catch (PlatformNotSupportedException)
            {
            }

            IPAddress? mask = null;
            try
            {
                mask = addr.IPv4Mask;
            }
            catch (PlatformNotSupportedException)
            {
            }

            Ipv4Prefix.Agree(prefix, mask, out var agreedPrefix, out var dotted);
            return new UnicastAddress(family, addr.Address.ToString(), agreedPrefix, dotted, isDhcp);
        }

        var v6Prefix = 0;
        try
        {
            v6Prefix = addr.PrefixLength;
        }
        catch (PlatformNotSupportedException)
        {
        }

        return new UnicastAddress(family, addr.Address.ToString(), v6Prefix, null, isDhcp);
    }

    private static IReadOnlyList<string> ReadWins(IPInterfaceProperties? props)
    {
        if (!OperatingSystem.IsWindows() || props is null)
            return [];

        try
        {
            return props.WinsServersAddresses
                .Select(a => a.ToString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
        catch (PlatformNotSupportedException)
        {
            return [];
        }
    }

    private static DhcpInfo ReadDhcp(
        NetworkInterface nic,
        IPInterfaceProperties? props,
        DateTimeOffset? leaseObtained,
        DateTimeOffset? leaseExpires,
        NetworkInventoryWindowsSnapshot? snapshot,
        IReadOnlyList<UnicastAddress> unicast)
    {
        bool? enabled = null;
        string? server = null;
        var dotnetServers = new List<string>();
        if (OperatingSystem.IsWindows() && props is not null)
        {
            try
            {
                var v4 = props.GetIPv4Properties();
                enabled = v4.IsDhcpEnabled;
            }
            catch (NetworkInformationException)
            {
            }
            catch (PlatformNotSupportedException)
            {
            }

            try
            {
                dotnetServers.AddRange(props.DhcpServerAddresses.Select(a => a.ToString()));
            }
            catch (NetworkInformationException)
            {
            }
        }

        if (snapshot is not null)
        {
            var current = unicast
                .Where(a => a.Family == AddressFamily.InterNetwork)
                .Select(a => a.Address)
                .ToArray();
            server = NetworkInventoryWindowsSnapshot.ChooseDhcpServer(
                dotnetServers,
                enabled,
                () => snapshot.NativeDhcpServer(nic.Id),
                () => snapshot.TcpipValues(nic.Id),
                nic.OperationalStatus == OperationalStatus.Up,
                current);
        }
        else
        {
            server = dotnetServers.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s) && s != "255.255.255.255");
        }

        return new DhcpInfo(enabled, server, leaseObtained, leaseExpires);
    }

    private static NetbiosOverTcp ReadNetbios(NetworkInterface nic, NetworkInventoryWindowsSnapshot? snapshot, bool? dhcpEnabled)
    {
        if (snapshot is not null)
            return snapshot.NetbiosFor(nic.Id, dhcpEnabled);
        if (!OperatingSystem.IsWindows())
            return NetbiosOverTcp.Unknown;

        try
        {
            var id = nic.Id.Trim('{', '}');
            var path = $@"SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_{{{id}}}";
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key?.GetValue("NetbiosOptions") is int option)
            {
                return option switch
                {
                    0 => NetbiosOverTcp.Default,
                    1 => NetbiosOverTcp.Enabled,
                    2 => NetbiosOverTcp.Disabled,
                    _ => NetbiosOverTcp.Unknown
                };
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return NetbiosOverTcp.Unknown;
    }

    private static string? FormatMac(NetworkInterface nic)
    {
        try
        {
            var bytes = nic.GetPhysicalAddress().GetAddressBytes();
            return bytes.Length switch
            {
                0 => null,
                _ => string.Join(":", bytes.Select(b => b.ToString("X2")))
            };
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private static long? ReadSpeed(NetworkInterface nic) => LinkSpeedReader.Read(nic);

    private static int? TryGetWindowsInterfaceIndex(string nicId)
    {
        if (!Guid.TryParse(nicId, out var guid))
            return null;
        try
        {
            if (ConvertInterfaceGuidToLuid(ref guid, out var luid) == 0
                && ConvertInterfaceLuidToIndex(ref luid, out var idx) == 0
                && idx > 0)
            {
                return (int)idx;
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    private static int? TryGetMacInterfaceIndex(string name)
    {
        try
        {
            var idx = MacIfNameToIndex(name);
            return idx > 0 ? (int)idx : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int ConvertInterfaceGuidToLuid(ref Guid interfaceGuid, out ulong interfaceLuid);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int ConvertInterfaceLuidToIndex(ref ulong interfaceLuid, out uint interfaceIndex);

    [DllImport("libSystem.B.dylib", EntryPoint = "if_nametoindex", CharSet = CharSet.Ansi)]
    private static extern uint MacIfNameToIndex(string ifname);

    private static int? TryReadLinuxSysInt(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path).Trim();
            return int.TryParse(text, out var val) && val > 0 ? val : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
