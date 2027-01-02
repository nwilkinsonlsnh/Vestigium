using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Vestigium.Helpers.Network;

/// <summary>One <c>MIB_IF_ROW2</c> row, reduced to the fields PR25 uses.</summary>
internal sealed record NativeInterfaceRow(
    string Id,
    uint Type,
    int TunnelType,
    bool FilterInterface,
    uint OperStatus);

/// <summary>One <c>IP_ADAPTER_ADDRESSES</c> entry, reduced to the fields PR25 uses.</summary>
internal sealed record NativeAdapterEntry(
    string Id,
    bool? NetbiosOverTcpipEnabled,
    string? Dhcpv4Server);

internal sealed record AdapterClassEntry(int Characteristics, string ComponentId);

internal sealed record TcpipInterfaceValues(int? EnableDhcp, string? DhcpIpAddress, string? DhcpServer);

internal sealed record NetbtInterfaceValues(bool KeyExists, int? NetbiosOptions, int? DhcpNetbiosOptions);

/// <summary>
/// Facts for the pure <c>IpConfigView</c> decision. A null native value means the native row is unavailable.
/// <see cref="InDefaultIpList"/> is null when the default <c>GetAdaptersAddresses</c> call failed.
/// </summary>
internal sealed record IpConfigFacts(
    NetworkInterfaceType ManagedType,
    uint? NativeType,
    int? TunnelType,
    bool? FilterInterface,
    uint? NativeOperStatus,
    AdapterClassEntry? Class,
    bool? InDefaultIpList);

/// <summary>
/// One lazy Windows snapshot of <c>GetIfTable2</c>, both <c>GetAdaptersAddresses</c> lists and the adapter class registry.
/// Created per <c>Capture</c> or <c>CaptureOne</c> call and never cached between calls.
/// </summary>
internal sealed class NetworkInventoryWindowsSnapshot
{
    internal const uint IncludeAllInterfaces = 0x0100;
    internal const uint NetbiosOverTcpipEnabledFlag = 0x0040;

    private static readonly HashSet<string> WanMiniportComponents = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms_l2tp", "ms_pptp", "ms_pppoe", "ms_sstp", "ms_agilevpn",
        "ms_ndiswan", "ms_ndiswanip", "ms_ndiswanipv6", "ms_ndiswanbh"
    };

    /// <summary>Test hook. When set, supplies the interface table instead of <c>GetIfTable2</c>. A null result is a failed read.</summary>
    internal static Func<IReadOnlyList<NativeInterfaceRow>?>? InterfaceRowsOverrideForTests;

    /// <summary>Test hook. The argument is true for the call with <c>GAA_FLAG_INCLUDE_ALL_INTERFACES</c>. A null result is a failed read.</summary>
    internal static Func<bool, IReadOnlyList<NativeAdapterEntry>?>? AdapterEntriesOverrideForTests;

    /// <summary>Test hook. Supplies adapter class registry entries keyed by interface GUID.</summary>
    internal static Func<IReadOnlyDictionary<string, AdapterClassEntry>>? ClassEntriesOverrideForTests;

    internal static Func<string, TcpipInterfaceValues?>? TcpipValuesOverrideForTests;

    internal static Func<string, NetbtInterfaceValues?>? NetbtValuesOverrideForTests;

    /// <summary>Test hook. Runs the Windows rules on another operating system.</summary>
    internal static bool ForceWindowsForTests;

    internal static int InterfaceTableReadsForTests;
    internal static int DefaultAddressReadsForTests;
    internal static int AllAddressReadsForTests;

    internal static bool IsWindows => ForceWindowsForTests || OperatingSystem.IsWindows();

    internal static void ResetOverridesForTests()
    {
        InterfaceRowsOverrideForTests = null;
        AdapterEntriesOverrideForTests = null;
        ClassEntriesOverrideForTests = null;
        TcpipValuesOverrideForTests = null;
        NetbtValuesOverrideForTests = null;
        ForceWindowsForTests = false;
        InterfaceTableReadsForTests = 0;
        DefaultAddressReadsForTests = 0;
        AllAddressReadsForTests = 0;
    }

    private IReadOnlyDictionary<string, NativeInterfaceRow>? _rows;
    private bool _rowsRead;
    private IReadOnlyDictionary<string, NativeAdapterEntry>? _all;
    private bool _allRead;
    private IReadOnlyDictionary<string, NativeAdapterEntry>? _bound;
    private bool _boundRead;
    private IReadOnlyDictionary<string, AdapterClassEntry>? _classes;

    internal static string NormalizeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return "";
        return Guid.TryParse(id.Trim(), out var guid)
            ? guid.ToString("D")
            : id.Trim().Trim('{', '}').ToLowerInvariant();
    }

    private static IReadOnlyDictionary<string, T> Index<T>(IReadOnlyList<T> items, Func<T, string> id)
    {
        var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            map[NormalizeId(id(item))] = item;
        return map;
    }

    /// <summary>Interface rows keyed by GUID, or null when the read failed.</summary>
    internal IReadOnlyDictionary<string, NativeInterfaceRow>? Rows
    {
        get
        {
            if (!_rowsRead)
            {
                _rowsRead = true;
                InterfaceTableReadsForTests++;
                IReadOnlyList<NativeInterfaceRow>? rows;
                if (InterfaceRowsOverrideForTests is { } fake)
                    rows = fake();
                else if (OperatingSystem.IsWindows())
                    rows = ReadInterfaceTable();
                else
                    rows = null;
                _rows = rows is null ? null : Index(rows, r => r.Id);
            }
            return _rows;
        }
    }

    /// <summary>Entries from <c>GetAdaptersAddresses</c> with <c>GAA_FLAG_INCLUDE_ALL_INTERFACES</c>, or null when the read failed.</summary>
    internal IReadOnlyDictionary<string, NativeAdapterEntry>? AllEntries
    {
        get
        {
            if (!_allRead)
            {
                _allRead = true;
                AllAddressReadsForTests++;
                var entries = ReadEntries(true);
                _all = entries is null ? null : Index(entries, e => e.Id);
            }
            return _all;
        }
    }

    /// <summary>Entries from the default <c>GetAdaptersAddresses</c> call, or null when the read failed.</summary>
    internal IReadOnlyDictionary<string, NativeAdapterEntry>? BoundEntries
    {
        get
        {
            if (!_boundRead)
            {
                _boundRead = true;
                DefaultAddressReadsForTests++;
                var entries = ReadEntries(false);
                _bound = entries is null ? null : Index(entries, e => e.Id);
            }
            return _bound;
        }
    }

    private static IReadOnlyList<NativeAdapterEntry>? ReadEntries(bool includeAll)
    {
        if (AdapterEntriesOverrideForTests is { } fake)
            return fake(includeAll);
        if (OperatingSystem.IsWindows())
            return ReadAdapterAddresses(includeAll);
        return null;
    }

    private IReadOnlyDictionary<string, AdapterClassEntry> Classes => _classes ??= ReadClasses();

    private IReadOnlyDictionary<string, AdapterClassEntry> ReadClasses()
    {
        if (ClassEntriesOverrideForTests is { } fake)
        {
            var normalized = new Dictionary<string, AdapterClassEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in fake())
                normalized[NormalizeId(pair.Key)] = pair.Value;
            return normalized;
        }
        if (OperatingSystem.IsWindows())
            return ReadClassesWindows();
        return new Dictionary<string, AdapterClassEntry>(StringComparer.OrdinalIgnoreCase);
    }

    internal IpConfigFacts FactsFor(NetworkInterface nic)
    {
        var id = NormalizeId(nic.Id);
        NativeInterfaceRow? row = null;
        Rows?.TryGetValue(id, out row);
        Classes.TryGetValue(id, out var adapterClass);
        bool? inDefault = BoundEntries is null ? null : BoundEntries.ContainsKey(id);
        return new IpConfigFacts(
            nic.NetworkInterfaceType,
            row?.Type,
            row?.TunnelType,
            row?.FilterInterface,
            row?.OperStatus,
            adapterClass,
            inDefault);
    }

    /// <summary>PR25 R-03. The first matching rule wins.</summary>
    internal static bool IsHiddenFromIpConfig(IpConfigFacts facts)
    {
        // R-03.1 loopback
        if (facts.NativeType is uint nativeType)
        {
            if (nativeType == 24)
                return true;
        }
        else if (facts.ManagedType == NetworkInterfaceType.Loopback)
        {
            return true;
        }

        // R-03.2 filter interface
        if (facts.FilterInterface == true)
            return true;

        // R-03.3 existing registry exclusions
        if (facts.Class is { } adapterClass)
        {
            if ((adapterClass.Characteristics & (0x8 | 0x400)) != 0)
                return true;
            var component = adapterClass.ComponentId.Trim();
            if (component.Equals("kdnic", StringComparison.OrdinalIgnoreCase))
                return true;
            if (WanMiniportComponents.Contains(component))
                return true;
        }

        // R-03.4 not bound to IP
        if (facts.InDefaultIpList == false)
            return true;

        // R-03.5 inactive transition tunnel
        if (facts.NativeType == 131
            && facts.TunnelType is 11 or 13 or 14 or 15
            && facts.NativeOperStatus is uint status
            && status != 1)
        {
            return true;
        }

        return false;
    }

    // ----- DHCP server (R-05, R-06) -----

    internal static string? UsableIpv4(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!IPAddress.TryParse(value.Trim(), out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            return null;
        var text = address.ToString();
        return text is "0.0.0.0" or "255.255.255.255" ? null : text;
    }

    /// <summary>
    /// Chooses the DHCP server. <paramref name="nativeServer"/> is read only when needed.
    /// </summary>
    internal static string? ChooseDhcpServer(
        IEnumerable<string> dotnetServers,
        bool? dhcpEnabled,
        Func<string?> nativeServer,
        Func<TcpipInterfaceValues?> registry,
        bool interfaceUp,
        IReadOnlyCollection<string> currentIpv4)
    {
        foreach (var candidate in dotnetServers)
        {
            if (UsableIpv4(candidate) is { } usable)
                return usable;
        }

        if (dhcpEnabled == false)
            return null;

        if (UsableIpv4(nativeServer()) is { } native)
            return native;

        if (!interfaceUp)
            return null;
        var values = registry();
        if (values is null || values.EnableDhcp != 1)
            return null;
        var leased = UsableIpv4(values.DhcpIpAddress);
        if (leased is null || leased.StartsWith("169.254.", StringComparison.Ordinal))
            return null;
        if (!currentIpv4.Any(a => string.Equals(UsableIpv4(a), leased, StringComparison.Ordinal)))
            return null;
        return UsableIpv4(values.DhcpServer);
    }

    internal string? NativeDhcpServer(string id)
    {
        var key = NormalizeId(id);
        if (AllEntries is { } all && all.TryGetValue(key, out var entry) && UsableIpv4(entry.Dhcpv4Server) is not null)
            return entry.Dhcpv4Server;
        if (BoundEntries is { } bound && bound.TryGetValue(key, out var other))
            return other.Dhcpv4Server;
        return null;
    }

    internal TcpipInterfaceValues? TcpipValues(string id)
    {
        var key = NormalizeId(id);
        if (TcpipValuesOverrideForTests is { } fake)
            return fake(key);
        if (!OperatingSystem.IsWindows() || !Guid.TryParse(key, out var guid))
            return null;
        return ReadTcpipWindows(guid);
    }

    // ----- NetBIOS (R-07) -----

    /// <summary>Native flag for the adapter, or null when no native entry is available.</summary>
    internal bool? NativeNetbios(string id)
    {
        var key = NormalizeId(id);
        if (AllEntries is { } all && all.TryGetValue(key, out var entry))
            return entry.NetbiosOverTcpipEnabled;
        if (BoundEntries is { } bound && bound.TryGetValue(key, out var other))
            return other.NetbiosOverTcpipEnabled;
        return null;
    }

    internal NetbtInterfaceValues? NetbtValues(string id)
    {
        var key = NormalizeId(id);
        if (NetbtValuesOverrideForTests is { } fake)
            return fake(key);
        if (!OperatingSystem.IsWindows() || !Guid.TryParse(key, out var guid))
            return null;
        return ReadNetbtWindows(guid);
    }

    /// <summary>Registry fallback table in R-07.</summary>
    internal static NetbiosOverTcp ResolveNetbiosFromRegistry(NetbtInterfaceValues? netbt, TcpipInterfaceValues? tcpip)
    {
        if (netbt is null || !netbt.KeyExists)
            return NetbiosOverTcp.Unknown;

        var staticConfiguration = tcpip?.EnableDhcp == 0;
        switch (netbt.NetbiosOptions)
        {
            case 1:
                return NetbiosOverTcp.Enabled;
            case 2:
                return NetbiosOverTcp.Disabled;
            case 0:
                if (staticConfiguration)
                    return NetbiosOverTcp.Enabled;
                return netbt.DhcpNetbiosOptions == 2 ? NetbiosOverTcp.Disabled : NetbiosOverTcp.Enabled;
            case null:
                if (netbt.DhcpNetbiosOptions is 1 or 2)
                {
                    if (staticConfiguration)
                        return NetbiosOverTcp.Enabled;
                    return netbt.DhcpNetbiosOptions == 2 ? NetbiosOverTcp.Disabled : NetbiosOverTcp.Enabled;
                }
                return NetbiosOverTcp.Unknown;
            default:
                return NetbiosOverTcp.Unknown;
        }
    }

    internal NetbiosOverTcp NetbiosFor(string id, bool? dhcpEnabled)
    {
        if (NativeNetbios(id) is bool enabled)
            return enabled ? NetbiosOverTcp.Enabled : NetbiosOverTcp.Disabled;
        var netbt = NetbtValues(id);
        TcpipInterfaceValues? tcpip = null;
        if (dhcpEnabled is bool known)
            tcpip = new TcpipInterfaceValues(known ? 1 : 0, null, null);
        else if (netbt is not null)
            tcpip = TcpipValues(id);
        return ResolveNetbiosFromRegistry(netbt, tcpip);
    }

    // ----- Native reads -----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 257)] public char[] Alias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 257)] public char[] Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
        public uint Mtu;
        public uint Type;
        public int TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte Flags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterAddresses
    {
        public uint Length;
        public uint IfIndex;
        public IntPtr Next;
        public IntPtr AdapterName;
        public IntPtr FirstUnicastAddress;
        public IntPtr FirstAnycastAddress;
        public IntPtr FirstMulticastAddress;
        public IntPtr FirstDnsServerAddress;
        public IntPtr DnsSuffix;
        public IntPtr Description;
        public IntPtr FriendlyName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] PhysicalAddress;
        public uint PhysicalAddressLength;
        public uint Flags;
        public uint Mtu;
        public uint IfType;
        public uint OperStatus;
        public uint Ipv6IfIndex;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public uint[] ZoneIndices;
        public IntPtr FirstPrefix;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public IntPtr FirstWinsServerAddress;
        public IntPtr FirstGatewayAddress;
        public uint Ipv4Metric;
        public uint Ipv6Metric;
        public ulong Luid;
        public IntPtr Dhcpv4Server;
        public int Dhcpv4ServerLength;
        public uint CompartmentId;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetIfTable2(out IntPtr table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr memory);

    [DllImport("iphlpapi.dll")]
    private static extern int GetAdaptersAddresses(uint family, uint flags, IntPtr reserved, IntPtr addresses, ref int size);

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<NativeInterfaceRow>? ReadInterfaceTable()
    {
        IntPtr table = IntPtr.Zero;
        try
        {
            if (GetIfTable2(out table) != 0 || table == IntPtr.Zero)
                return null;
            var list = new List<NativeInterfaceRow>();
            var count = Marshal.ReadInt32(table);
            var size = Marshal.SizeOf<MibIfRow2>();
            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibIfRow2>(IntPtr.Add(table, 8 + i * size));
                list.Add(new NativeInterfaceRow(
                    row.InterfaceGuid.ToString("D"),
                    row.Type,
                    row.TunnelType,
                    (row.Flags & 0x02) != 0,
                    row.OperStatus));
            }
            return list;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
        finally
        {
            if (table != IntPtr.Zero)
                FreeMibTable(table);
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<NativeAdapterEntry>? ReadAdapterAddresses(bool includeAll)
    {
        var size = 15_000;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var rc = GetAdaptersAddresses(0, includeAll ? IncludeAllInterfaces : 0, IntPtr.Zero, buffer, ref size);
                if (rc == 111)
                    continue;
                if (rc == 232)
                    return [];
                if (rc != 0)
                    return null;

                var list = new List<NativeAdapterEntry>();
                var flagsEnd = (int)Marshal.OffsetOf<AdapterAddresses>(nameof(AdapterAddresses.Flags)) + sizeof(uint);
                var dhcpEnd = (int)Marshal.OffsetOf<AdapterAddresses>(nameof(AdapterAddresses.Dhcpv4ServerLength)) + sizeof(int);
                var pointer = buffer;
                while (pointer != IntPtr.Zero)
                {
                    var entry = Marshal.PtrToStructure<AdapterAddresses>(pointer);
                    var id = Marshal.PtrToStringAnsi(entry.AdapterName) ?? "";
                    bool? netbios = entry.Length >= flagsEnd
                        ? (entry.Flags & NetbiosOverTcpipEnabledFlag) != 0
                        : null;
                    string? dhcp = null;
                    if (entry.Length >= dhcpEnd && entry.Dhcpv4Server != IntPtr.Zero && entry.Dhcpv4ServerLength >= 8
                        && Marshal.ReadInt16(entry.Dhcpv4Server) == (short)AddressFamily.InterNetwork)
                    {
                        var bytes = new byte[4];
                        Marshal.Copy(IntPtr.Add(entry.Dhcpv4Server, 4), bytes, 0, 4);
                        dhcp = new IPAddress(bytes).ToString();
                    }
                    list.Add(new NativeAdapterEntry(id, netbios, dhcp));
                    pointer = entry.Next;
                }
                return list;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
            {
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyDictionary<string, AdapterClassEntry> ReadClassesWindows()
    {
        var map = new Dictionary<string, AdapterClassEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}");
            if (root is null)
                return map;
            foreach (var name in root.GetSubKeyNames())
            {
                if (name.Length == 0 || !char.IsDigit(name[0]))
                    continue;
                using var key = root.OpenSubKey(name);
                if (key?.GetValue("NetCfgInstanceId") is not string instance || string.IsNullOrWhiteSpace(instance))
                    continue;
                var characteristics = key.GetValue("Characteristics") is int c ? c : 0;
                var component = (key.GetValue("ComponentId") as string)?.Trim() ?? "";
                map[NormalizeId(instance)] = new AdapterClassEntry(characteristics, component);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
        return map;
    }

    [SupportedOSPlatform("windows")]
    private static TcpipInterfaceValues? ReadTcpipWindows(Guid guid)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{{{guid.ToString("D").ToUpperInvariant()}}}");
            if (key is null)
                return null;
            return new TcpipInterfaceValues(
                key.GetValue("EnableDHCP") is int enabled ? enabled : null,
                key.GetValue("DhcpIPAddress") as string,
                key.GetValue("DhcpServer") as string);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static NetbtInterfaceValues? ReadNetbtWindows(Guid guid)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_{{{guid.ToString("D").ToUpperInvariant()}}}");
            if (key is null)
                return new NetbtInterfaceValues(false, null, null);
            return new NetbtInterfaceValues(
                true,
                key.GetValue("NetbiosOptions") is int option ? option : null,
                key.GetValue("DHCPNetbiosOptions") is int dhcp ? dhcp : null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }
}
