using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network;

internal sealed record RouteInterfaceInfo(
    int? Index,
    string Name,
    RouteInterfaceStatus Status,
    IReadOnlyList<string> Ipv4Addresses,
    IReadOnlyList<string> Ipv6Addresses,
    int? Ipv6Index = null);

internal sealed class RouteInterfaceCatalog
{
    internal const uint IffUp = 0x1;
    internal const uint IffRunning = 0x40;

    private readonly Dictionary<int, RouteInterfaceInfo> _byIndex = new();
    private readonly Dictionary<string, RouteInterfaceInfo> _byName = new(StringComparer.OrdinalIgnoreCase);

    public RouteInterfaceCatalog(IEnumerable<RouteInterfaceInfo> interfaces)
    {
        foreach (var info in interfaces)
        {
            if (info.Index is { } idx && idx > 0)
                _byIndex.TryAdd(idx, info);
            if (info.Ipv6Index is { } idx6 && idx6 > 0)
                _byIndex.TryAdd(idx6, info);
            if (!string.IsNullOrEmpty(info.Name))
                _byName.TryAdd(info.Name, info);
        }
    }

    public RouteInterfaceInfo? Find(int? interfaceIndex, string? interfaceName)
    {
        if (interfaceIndex is { } idx && idx > 0 && _byIndex.TryGetValue(idx, out var byIdx))
            return byIdx;
        if (!string.IsNullOrWhiteSpace(interfaceName) && _byName.TryGetValue(interfaceName, out var byName))
            return byName;
        return null;
    }

    public string? FindName(int? interfaceIndex)
        => interfaceIndex is { } idx && idx > 0 && _byIndex.TryGetValue(idx, out var info) ? info.Name : null;

    public static RouteInterfaceStatus StatusFromOperationalStatus(OperationalStatus status)
        => status == OperationalStatus.Up ? RouteInterfaceStatus.Up : RouteInterfaceStatus.Down;

    public static RouteInterfaceStatus StatusFromFlags(uint flags)
        => (flags & (IffUp | IffRunning)) == (IffUp | IffRunning)
            ? RouteInterfaceStatus.Up
            : RouteInterfaceStatus.Down;

    public static bool IsOnLinkGateway(AddressFamily family, string gateway)
        => family == AddressFamily.InterNetworkV6
            ? string.Equals(gateway, "::", StringComparison.Ordinal)
            : string.Equals(gateway, "0.0.0.0", StringComparison.Ordinal);

    public static NetworkRoute Enrich(
        NetworkRoute route,
        RouteInterfaceCatalog? catalog,
        int? interfaceMetric,
        int? effectiveMetric,
        string? preferredSource = null,
        bool? isOnLinkOverride = null,
        RouteInterfaceStatus? statusOverride = null)
    {
        var info = catalog?.Find(route.InterfaceIndex, route.InterfaceName);
        var addresses = info is null
            ? (IReadOnlyList<string>)[]
            : (route.Family == AddressFamily.InterNetworkV6 ? info.Ipv6Addresses : info.Ipv4Addresses);
        var primaryAddress = !string.IsNullOrWhiteSpace(preferredSource)
            ? preferredSource
            : (addresses.Count > 0 ? addresses[0] : null);
        var status = statusOverride ?? info?.Status ?? RouteInterfaceStatus.Unknown;
        var isOnLink = isOnLinkOverride ?? IsOnLinkGateway(route.Family, route.Gateway);
        var ifName = route.InterfaceName ?? info?.Name;

        return route with
        {
            InterfaceName = ifName,
            RouteMetric = route.Metric,
            InterfaceMetric = interfaceMetric,
            EffectiveMetric = effectiveMetric,
            InterfaceStatus = status,
            InterfaceAddress = primaryAddress,
            InterfaceAddresses = addresses,
            IsOnLink = isOnLink
        };
    }

    public static RouteInterfaceCatalog CollectFromSystem(IReadOnlyDictionary<string, uint>? unixFlags = null)
    {
        var list = new List<RouteInterfaceInfo>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                int? idx4 = null;
                int? idx6 = null;
                var v4Addrs = new List<string>();
                var v6Addrs = new List<string>();

                try
                {
                    var props = nic.GetIPProperties();
                    try
                    {
                        var v4 = props.GetIPv4Properties();
                        if (v4 is not null && v4.Index > 0)
                            idx4 = v4.Index;
                    }
                    catch (NetworkInformationException) { }
                    catch (PlatformNotSupportedException) { }

                    try
                    {
                        var v6 = props.GetIPv6Properties();
                        if (v6 is not null && v6.Index > 0)
                            idx6 = v6.Index;
                    }
                    catch (NetworkInformationException) { }
                    catch (PlatformNotSupportedException) { }

                    foreach (var uni in props.UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                            v4Addrs.Add(uni.Address.ToString());
                        else if (uni.Address.AddressFamily == AddressFamily.InterNetworkV6)
                            v6Addrs.Add(uni.Address.ToString());
                    }
                }
                catch (NetworkInformationException) { }
                catch (PlatformNotSupportedException) { }

                var status = OperatingSystem.IsWindows()
                    ? StatusFromOperationalStatus(nic.OperationalStatus)
                    : (unixFlags is not null && unixFlags.TryGetValue(nic.Name, out var flags)
                        ? StatusFromFlags(flags)
                        : RouteInterfaceStatus.Unknown);

                list.Add(new RouteInterfaceInfo(idx4 ?? idx6, nic.Name, status, v4Addrs, v6Addrs, idx6));
            }
        }
        catch (NetworkInformationException)
        {
        }

        return new RouteInterfaceCatalog(list);
    }

    public static IReadOnlyDictionary<string, uint>? ReadUnixInterfaceFlags()
    {
        if (OperatingSystem.IsLinux())
            return ReadIfAddrsFlags(LinuxGetIfAddrs, LinuxFreeIfAddrs);
        if (OperatingSystem.IsMacOS())
            return ReadIfAddrsFlags(MacGetIfAddrs, MacFreeIfAddrs);
        return null;
    }

    private delegate int GetIfAddrsDelegate(out nint ifap);

    private static IReadOnlyDictionary<string, uint>? ReadIfAddrsFlags(
        GetIfAddrsDelegate getIfAddrs,
        Action<nint> freeIfAddrs)
    {
        try
        {
            if (getIfAddrs(out var head) != 0 || head == 0)
                return null;
            try
            {
                var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
                var cur = head;
                while (cur != 0)
                {
                    // struct ifaddrs (64-bit Linux and macOS):
                    // 0: ifa_next (ptr), 8: ifa_name (ptr), 16: ifa_flags (uint)
                    var next = Marshal.ReadIntPtr(cur, 0);
                    var namePtr = Marshal.ReadIntPtr(cur, nint.Size);
                    var flags = unchecked((uint)Marshal.ReadInt32(cur, nint.Size * 2));
                    if (namePtr != 0)
                    {
                        var name = Marshal.PtrToStringUTF8(namePtr);
                        if (!string.IsNullOrEmpty(name))
                            map[name] = flags;
                    }
                    cur = next;
                }
                return map;
            }
            finally
            {
                freeIfAddrs(head);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("libc", EntryPoint = "getifaddrs", SetLastError = true)]
    private static extern int LinuxGetIfAddrs(out nint ifap);

    [DllImport("libc", EntryPoint = "freeifaddrs")]
    private static extern void LinuxFreeIfAddrs(nint ifap);

    [DllImport("libSystem.dylib", EntryPoint = "getifaddrs", SetLastError = true)]
    private static extern int MacGetIfAddrs(out nint ifap);

    [DllImport("libSystem.dylib", EntryPoint = "freeifaddrs")]
    private static extern void MacFreeIfAddrs(nint ifap);
}
