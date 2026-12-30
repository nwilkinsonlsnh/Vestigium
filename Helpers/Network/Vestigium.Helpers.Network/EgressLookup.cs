using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal sealed record EgressAdapterSnapshot(
    string Id,
    string Name,
    NetworkInterfaceType Type,
    OperationalStatus Status,
    int? Ipv4Index,
    int? Ipv6Index,
    int? PrimaryIndex,
    int? Ipv4Mtu,
    int? Ipv6Mtu,
    IReadOnlyList<IPAddress> UnicastAddresses);

internal interface IEgressSource
{
    IReadOnlyList<EgressAdapterSnapshot> GetAdapters();
    IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family);
    IPAddress? TryGetOsSelectedLocalAddress(IPAddress destination);
}

internal static class EgressLookup
{
    private static readonly AsyncLocal<IEgressSource?> TestOverride = new();

    public static IEgressSource Current => TestOverride.Value ?? DefaultEgressSource.Instance;

    internal static IDisposable UseForTests(IEgressSource source)
    {
        var previous = TestOverride.Value;
        TestOverride.Value = source;
        return new Scope(previous);
    }

    private sealed class Scope(IEgressSource? previous) : IDisposable
    {
        public void Dispose() => TestOverride.Value = previous;
    }

    public static async Task<NetworkEgress?> ResolveAsync(
        string target,
        NetworkEgressQuery? query,
        CancellationToken cancellation)
    {
        var host = HelperGuard.NotBlank(target, nameof(target)).Trim();
        var q = query ?? new NetworkEgressQuery();
        var sourceProvider = Current;

        var adapters = sourceProvider.GetAdapters();
        var pinnedSource = ValidatePin(adapters, q.InterfaceIndex, q.SourceAddress);

        var resolved = await IcmpTransportFactory.ResolveTargetAsync(host, q.Family, q.SourceAddress, cancellation).ConfigureAwait(false);
        if (pinnedSource is not null && pinnedSource.AddressFamily != resolved.AddressFamily)
        {
            throw new ArgumentException(
                $"SourceAddress family ({pinnedSource.AddressFamily}) does not match target family ({resolved.AddressFamily}).",
                nameof(query));
        }

        return ResolveForDestination(sourceProvider, adapters, resolved, q.InterfaceIndex, pinnedSource);
    }

    internal static NetworkEgress? TryResolveForPathMtu(
        IPAddress resolved,
        int interfaceIndex,
        string? sourceAddress,
        out HashSet<IPAddress> localAddresses)
    {
        localAddresses = new HashSet<IPAddress>();
        try
        {
            var sourceProvider = Current;
            var adapters = sourceProvider.GetAdapters();
            foreach (var adapter in adapters)
            {
                foreach (var addr in adapter.UnicastAddresses)
                    localAddresses.Add(NormalizeAddress(addr));
            }

            IPAddress? pinnedSource = null;
            if (!string.IsNullOrWhiteSpace(sourceAddress) && IPAddress.TryParse(sourceAddress.Trim(), out var parsed))
                pinnedSource = parsed;

            return ResolveForDestination(sourceProvider, adapters, resolved, interfaceIndex, pinnedSource);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    internal static IPAddress NormalizeAddress(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    internal static IPAddress? ValidatePin(
        IReadOnlyList<EgressAdapterSnapshot> adapters,
        int interfaceIndex,
        string? sourceAddress)
    {
        if (interfaceIndex < 0)
        {
            NetworkLog.BindRejected(nameof(ValidatePin), $"InterfaceIndex={interfaceIndex}");
            throw new ArgumentOutOfRangeException(nameof(interfaceIndex), "InterfaceIndex cannot be negative. Use 0 to let the stack choose.");
        }

        IPAddress? source = null;
        if (!string.IsNullOrWhiteSpace(sourceAddress))
        {
            if (!IPAddress.TryParse(sourceAddress.Trim(), out source))
            {
                NetworkLog.BindRejected(nameof(ValidatePin), "SourceAddress is not an IP");
                throw new ArgumentException("SourceAddress must be an IPv4 or IPv6 address.", nameof(sourceAddress));
            }
        }

        if (interfaceIndex == 0)
        {
            if (source is null)
                return null;
            if (!adapters.Any(a => AdapterOwnsAddress(a, source)))
            {
                NetworkLog.BindRejected(nameof(ValidatePin), "SourceAddress is not assigned on this host");
                throw new ArgumentException("SourceAddress must belong to a local adapter.", nameof(sourceAddress));
            }

            return source;
        }

        var nic = FindAdapterByIndex(adapters, interfaceIndex, null);
        if (nic is null)
        {
            NetworkLog.BindRejected(nameof(ValidatePin), $"InterfaceIndex={interfaceIndex} is not present");
            throw new ArgumentOutOfRangeException(nameof(interfaceIndex), "InterfaceIndex does not match a local adapter.");
        }

        if (source is not null && !AdapterOwnsAddress(nic, source))
        {
            NetworkLog.BindRejected(nameof(ValidatePin), "SourceAddress is not assigned on the chosen adapter");
            throw new ArgumentException("SourceAddress must belong to the chosen interface.", nameof(sourceAddress));
        }

        return source;
    }

    internal static NetworkEgress? ResolveForDestination(
        IEgressSource sourceProvider,
        IReadOnlyList<EgressAdapterSnapshot> adapters,
        IPAddress resolved,
        int interfaceIndex,
        IPAddress? pinnedSource)
    {
        var family = resolved.AddressFamily;
        EgressAdapterSnapshot? selected = null;
        IPAddress? osLocal = null;

        // 1. Explicit interface index.
        if (interfaceIndex >= 1)
        {
            selected = FindAdapterByIndex(adapters, interfaceIndex, family);
        }
        // 2. Explicit source address.
        else if (pinnedSource is not null)
        {
            selected = adapters.FirstOrDefault(a => AdapterOwnsAddress(a, pinnedSource));
        }
        // 3. Loopback destination.
        else if (IPAddress.IsLoopback(resolved))
        {
            selected = adapters
                .Where(a => a.Type == NetworkInterfaceType.Loopback)
                .OrderByDescending(a => a.Status == OperationalStatus.Up)
                .ThenByDescending(a => a.UnicastAddresses.Any(u => u.AddressFamily == family))
                .FirstOrDefault();
        }
        // 4. Scoped IPv6 link-local destination.
        else if (family == AddressFamily.InterNetworkV6 && resolved.IsIPv6LinkLocal && resolved.ScopeId > 0)
        {
            selected = FindAdapterByIndex(adapters, (int)resolved.ScopeId, family);
        }
        // 5. OS-selected local address via connected UDP socket, then route table fallback.
        else
        {
            osLocal = sourceProvider.TryGetOsSelectedLocalAddress(resolved);
            if (osLocal is not null)
            {
                var matches = adapters.Where(a => AdapterOwnsAddress(a, osLocal)).ToList();
                if (matches.Count == 1)
                    selected = matches[0];
            }

            if (selected is null)
            {
                var routeFamily = family == AddressFamily.InterNetworkV6 ? RouteFamily.Pv6 : RouteFamily.Pv4;
                var routes = sourceProvider.GetRoutes(routeFamily);
                var upAdapters = adapters.Where(a => a.Status == OperationalStatus.Up).ToList();

                var matchingRoutes = routes
                    .Where(r => r.Family == family && MatchesPrefix(resolved, r.Destination, r.PrefixLength))
                    .OrderByDescending(r => r.PrefixLength)
                    .ThenBy(r => r.Metric);

                foreach (var route in matchingRoutes)
                {
                    if (route.InterfaceIndex is > 0)
                    {
                        selected = FindAdapterByIndex(upAdapters, route.InterfaceIndex.Value, family);
                        if (selected is not null)
                            break;
                    }

                    if (!string.IsNullOrWhiteSpace(route.InterfaceName))
                    {
                        selected = upAdapters.FirstOrDefault(a =>
                            string.Equals(a.Name, route.InterfaceName, StringComparison.OrdinalIgnoreCase));
                        if (selected is not null)
                            break;
                    }
                }
            }
        }

        if (selected is null)
            return null;

        var overhead = family == AddressFamily.InterNetworkV6
            ? PathMtuEngine.Ipv6HeaderOverhead
            : PathMtuEngine.Ipv4HeaderOverhead;

        var rawMtu = family == AddressFamily.InterNetworkV6 ? selected.Ipv6Mtu : selected.Ipv4Mtu;
        int? mtu = rawMtu is { } m ? NormalizeMtu(m, family) : null;
        int? maxPayload = mtu.HasValue ? mtu.Value - overhead : null;

        var selectedIndex = family == AddressFamily.InterNetworkV6
            ? (selected.Ipv6Index ?? selected.PrimaryIndex)
            : (selected.Ipv4Index ?? selected.PrimaryIndex);

        var selectedSource = pinnedSource?.ToString()
            ?? (osLocal is not null && AdapterOwnsAddress(selected, osLocal) ? osLocal.ToString() : null)
            ?? PickAdapterSourceAddress(selected, family)?.ToString();

        return new NetworkEgress(
            resolved.ToString(),
            family,
            selected.Id,
            selected.Name,
            selectedIndex,
            selectedSource,
            mtu,
            maxPayload);
    }

    // Windows loopback reports 0xFFFFFFFF ("unlimited"), returned by .NET as -1.
    // Only a value larger than the IP and ICMP headers is a usable MTU.
    internal static int? NormalizeMtu(int mtu, AddressFamily family)
    {
        var overhead = family == AddressFamily.InterNetworkV6
            ? PathMtuEngine.Ipv6HeaderOverhead
            : PathMtuEngine.Ipv4HeaderOverhead;
        return mtu > overhead ? mtu : null;
    }

    internal static int? ReadLinuxFallbackMtu(string adapterName, AddressFamily family)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
            return null;

        var overhead = family == AddressFamily.InterNetworkV6
            ? PathMtuEngine.Ipv6HeaderOverhead
            : PathMtuEngine.Ipv4HeaderOverhead;

        var linuxPath = family == AddressFamily.InterNetworkV6
            ? $"/proc/sys/net/ipv6/conf/{adapterName}/mtu"
            : $"/sys/class/net/{adapterName}/mtu";

        var path = NetworkTestHooks.ProcPath(linuxPath);
        try
        {
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path).Trim();
            return int.TryParse(text, out var val) && val > overhead ? val : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static bool MatchesPrefix(IPAddress address, string networkText, int prefixLength)
    {
        if (prefixLength == 0)
            return true;
        if (!IPAddress.TryParse(networkText, out var network) || network.AddressFamily != address.AddressFamily)
            return false;

        var addrBytes = address.GetAddressBytes();
        var netBytes = network.GetAddressBytes();
        var totalBits = addrBytes.Length * 8;
        if (prefixLength < 0 || prefixLength > totalBits)
            return false;

        var fullBytes = prefixLength / 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (addrBytes[i] != netBytes[i])
                return false;
        }

        var remBits = prefixLength % 8;
        if (remBits > 0)
        {
            var mask = (byte)(0xFF << (8 - remBits));
            if ((addrBytes[fullBytes] & mask) != (netBytes[fullBytes] & mask))
                return false;
        }

        return true;
    }

    private static EgressAdapterSnapshot? FindAdapterByIndex(
        IReadOnlyList<EgressAdapterSnapshot> adapters,
        int index,
        AddressFamily? preferredFamily)
    {
        if (preferredFamily == AddressFamily.InterNetwork)
        {
            var exact = adapters.FirstOrDefault(a => a.Ipv4Index == index);
            if (exact is not null)
                return exact;
        }
        else if (preferredFamily == AddressFamily.InterNetworkV6)
        {
            var exact = adapters.FirstOrDefault(a => a.Ipv6Index == index);
            if (exact is not null)
                return exact;
        }

        return adapters.FirstOrDefault(a =>
            a.PrimaryIndex == index || a.Ipv4Index == index || a.Ipv6Index == index);
    }

    private static bool AdapterOwnsAddress(EgressAdapterSnapshot adapter, IPAddress address)
    {
        var norm = NormalizeAddress(address);
        foreach (var uni in adapter.UnicastAddresses)
        {
            if (NormalizeAddress(uni).Equals(norm))
                return true;
        }

        return false;
    }

    private static IPAddress? PickAdapterSourceAddress(EgressAdapterSnapshot adapter, AddressFamily family)
    {
        IPAddress? fallback = null;
        foreach (var addr in adapter.UnicastAddresses)
        {
            if (addr.AddressFamily != family)
                continue;
            if (family == AddressFamily.InterNetworkV6 && addr.IsIPv6LinkLocal)
            {
                fallback ??= addr;
                continue;
            }

            return addr;
        }

        return fallback;
    }

    private sealed class DefaultEgressSource : IEgressSource
    {
        public static readonly DefaultEgressSource Instance = new();

        public IReadOnlyList<EgressAdapterSnapshot> GetAdapters()
        {
            var list = new List<EgressAdapterSnapshot>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                list.Add(SnapshotAdapter(nic));
            return list;
        }

        public IReadOnlyList<NetworkRoute> GetRoutes(RouteFamily family)
            => NetworkStackEngine.GetRoutes(family);

        public IPAddress? TryGetOsSelectedLocalAddress(IPAddress destination)
        {
            try
            {
                using var socket = new Socket(destination.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect(new IPEndPoint(destination, 9));
                if (socket.LocalEndPoint is IPEndPoint ep
                    && !ep.Address.Equals(IPAddress.Any)
                    && !ep.Address.Equals(IPAddress.IPv6Any))
                {
                    return ep.Address;
                }
            }
            catch (SocketException)
            {
            }

            return null;
        }

        private static EgressAdapterSnapshot SnapshotAdapter(NetworkInterface nic)
        {
            IPInterfaceProperties? props = null;
            try
            {
                props = nic.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
            }

            var unicast = new List<IPAddress>();
            if (props is not null)
            {
                foreach (var u in props.UnicastAddresses)
                {
                    if (u.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                        unicast.Add(u.Address);
                }
            }

            int? v4Idx = null;
            int? v4Mtu = null;
            int? v6Idx = null;
            int? v6Mtu = null;

            if (props is not null)
            {
                try
                {
                    var v4 = props.GetIPv4Properties();
                    if (v4.Index > 0)
                        v4Idx = v4.Index;
                    v4Mtu = NormalizeMtu(v4.Mtu, AddressFamily.InterNetwork);
                }
                catch (NetworkInformationException)
                {
                }
                catch (PlatformNotSupportedException)
                {
                }

                try
                {
                    var v6 = props.GetIPv6Properties();
                    if (v6.Index > 0)
                        v6Idx = v6.Index;
                    v6Mtu = NormalizeMtu(v6.Mtu, AddressFamily.InterNetworkV6);
                }
                catch (NetworkInformationException)
                {
                }
                catch (PlatformNotSupportedException)
                {
                }
            }

            var primaryIdx = v4Idx ?? v6Idx;
            if (primaryIdx is null or <= 0)
            {
                if (OperatingSystem.IsWindows())
                    primaryIdx = TryGetWindowsInterfaceIndex(nic.Id);
                else if (OperatingSystem.IsMacOS())
                    primaryIdx = TryGetMacInterfaceIndex(nic.Name);
                else if (OperatingSystem.IsLinux())
                    primaryIdx = TryReadLinuxSysInt(NetworkTestHooks.ProcPath($"/sys/class/net/{nic.Name}/ifindex"));
            }

            if (OperatingSystem.IsLinux())
            {
                v4Mtu ??= ReadLinuxFallbackMtu(nic.Name, AddressFamily.InterNetwork);
                v6Mtu ??= ReadLinuxFallbackMtu(nic.Name, AddressFamily.InterNetworkV6);
            }
            else if (OperatingSystem.IsMacOS())
            {
                // IPv4 and IPv6 share the interface MTU on macOS.
                if (v6Mtu is null && v4Mtu is > PathMtuEngine.Ipv6HeaderOverhead)
                    v6Mtu = v4Mtu;
                else if (v4Mtu is null && v6Mtu is > PathMtuEngine.Ipv4HeaderOverhead)
                    v4Mtu = v6Mtu;
            }

            return new EgressAdapterSnapshot(
                nic.Id,
                nic.Name,
                nic.NetworkInterfaceType,
                nic.OperationalStatus,
                v4Idx,
                v6Idx,
                primaryIdx,
                v4Mtu,
                v6Mtu,
                unicast);
        }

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

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern int ConvertInterfaceGuidToLuid(ref Guid interfaceGuid, out ulong interfaceLuid);

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern int ConvertInterfaceLuidToIndex(ref ulong interfaceLuid, out uint interfaceIndex);

        [DllImport("libSystem.B.dylib", EntryPoint = "if_nametoindex", CharSet = CharSet.Ansi)]
        private static extern uint MacIfNameToIndex(string ifname);
    }
}
