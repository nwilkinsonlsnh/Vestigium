# PR25b — IpConfig Adapter List, DHCP Server and NetBIOS — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR25-TEST
**Version:** 1
**Status:** Draft
**Date:** 2 January 2027
**Companions:** `PR25 -- Requirements.md`, `PR25a -- Implementation.md`, `PR25c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

Verification of the PR25 changes. The cases map to section 3 of `PR25 -- Requirements.md`.

## Coverage

### 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR25AdapterInventoryTests.cs`, with fake native and registry readers, so the Windows rules run on every system.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` runs live Windows tests and existing Windows regression tests. Build on Linux with `-p:EnableWindowsTargeting=true`.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` runs its existing tests to confirm compatibility.
- Use the existing `SharedNetworkStateCollection` and restore overrides after each test.
- Run each test project on its own, never the whole solution.
- New test names start with `PR25_` and the case number.
- No test releases or renews a real DHCP lease, flushes a real DNS cache, registers DNS, writes the registry, or starts or stops a system service.

### 2. Fixture from the 2 Jan 2027 Retest

The index, name, description and status come from the retest output and exports. The probe on 2 Jan 2027 (Requirements section 2.1) confirmed the flags below and the types of the kept adapters and tunnels. Give each row a distinct synthetic GUID.

| Index | Adapter | Status | Type | TunnelType | FilterInterface | Expected |
|---|---|---|---|---|---|---|
| 15 | A8000_NETGEAR | Up | 71 (Wi-Fi) | 0 | No | Keep |
| 1 | Loopback Pseudo-Interface 1 | Up | 24 (Loopback) | 0 | No | Hide (loopback) |
| 26 | Local Area Connection* 6-WFP Native MAC Layer LightWeight Filter-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 27 | Local Area Connection* 6-QoS Packet Scheduler-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 28 | Local Area Connection* 7-WFP Native MAC Layer LightWeight Filter-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 29 | Local Area Connection* 7-QoS Packet Scheduler-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 30 | Local Area Connection* 8-WFP Native MAC Layer LightWeight Filter-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 31 | Local Area Connection* 8-QoS Packet Scheduler-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 23 | A8000_NETGEAR-WFP Native MAC Layer LightWeight Filter-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 24 | A8000_NETGEAR-Native WiFi Filter Driver-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 25 | A8000_NETGEAR-WFP 802.3 MAC Layer LightWeight Filter-0000 | Up | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 16 | Ethernet | Down | 6 (Ethernet) | 0 | No | Keep |
| 10 | McAfee VPN | Down | 53 (proprietary virtual) | 0 | No | Keep |
| 20 | Ethernet-WFP Native MAC Layer LightWeight Filter-0000 | Down | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 21 | Ethernet-QoS Packet Scheduler-0000 | Down | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 22 | Ethernet-WFP 802.3 MAC Layer LightWeight Filter-0000 | Down | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 17 | McAfee VPN-WFP Native MAC Layer LightWeight Filter-0000 | Down | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 18 | McAfee VPN-QoS Packet Scheduler-0000 | Down | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 19 | McAfee VPN-WFP 802.3 MAC Layer LightWeight Filter-0000 | Down | 6 (Ethernet) | 0 | Yes | Hide (filter) |
| 13 | Teredo Tunneling Pseudo-Interface | Down | 131 (Tunnel) | 0 | No | Hide (not in default IP list) |
| 5 | Microsoft IP-HTTPS Platform Interface | Down | 131 (Tunnel) | 0 | No | Hide (not in default IP list) |
| 2 | 6to4 Adapter | Down | 131 (Tunnel) | 0 | No | Hide (not in default IP list) |
| 3 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 4 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 6 | Kernel debug network adapter | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (kernel debug adapter) |
| 7 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 8 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 9 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 11 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 12 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |
| 14 | WAN Miniport | Down | 6 (Ethernet, synthetic) | 0 | No | Hide (WAN Miniport) |

**Expected `IpConfigView` result on the retest PC: 3 adapters**, Ethernet (16), McAfee VPN (10) and A8000_NETGEAR (15).

The 15 filter interfaces (17–31) have `FilterInterface` set. In the fixture, these filter interfaces and the three tunnels (2, 5, 13) are absent from the default `GetAdaptersAddresses` list; the probe confirmed this for the tunnels. The three kept adapters are present in that list.

Network class registry values from the probe:
- 15 A8000_NETGEAR: `USB\VID_0846&PID_9060`, 0x84, `HardwareInterface` true.
- 16 Ethernet: `PCI\VEN_10EC...`, 0x4, `HardwareInterface` true. Use a synthetic full component ID beginning with `PCI\VEN_10EC`.
- 10 McAfee VPN: `tap0901`, 0x1.
- 3, 4, 7, 8, 9, 11, 12, 14: WAN Miniports, 0x29, with one of the existing WAN Miniport component IDs.
- 6: `kdnic`, 0x9.
- 17–31: no matching registry entry is needed; `FilterInterface` hides them.

The probe summary did not record the names, status or types of the nine WAN Miniport and kdnic interfaces, or the types of the filter interfaces. Those few fixture fields are synthetic and do not affect the decision.

### 3. Cases

| ID | Requirement | Case | Expected |
|---|---|---|---|
| PR25_U01 | R-03 | Full fixture above, Windows rules, `IpConfigView: true`, `IncludeDown: true`. | Exactly 3 adapters, indexes 16, 10 and 15: Ethernet, McAfee VPN and A8000_NETGEAR. Ethernet and McAfee VPN remain Down. |
| PR25_U02 | R-03 | Same fixture, `IncludeDown: false`. | Exactly index 15: Wi-Fi. |
| PR25_U03 | R-01 | Same fixture with `IpConfigView: false`. | All 31 interfaces, including loopback. |
| PR25_U04 | R-02, R-03 | Each of the 15 filter interfaces alone with `FilterInterface` set, first absent from and then present in the default `GetAdaptersAddresses` list; no registry entry. | Hidden in both cases. |
| PR25_U05 | R-03 | A filter interface with `FilterInterface` clear and absent from the default `GetAdaptersAddresses` list. | Hidden by rule 4. |
| PR25_U06 | R-03 | Rename every fixture adapter, swapping names between a real adapter and a filter interface. | The same interfaces are kept or hidden. Names play no part. |
| PR25_U07 | R-01, R-03 | Loopback inside and outside the default `GetAdaptersAddresses` list; loopback with no native interface row; with `IncludeDown` true and false. Then `IpConfigView: false`. | Hidden from `IpConfigView` in every case. The default query still returns it. |
| PR25_U08 | R-03, R-04 | Disconnected TAP adapter (type 53, `HardwareInterface` and `ConnectorPresent` clear, no address), a disconnected Wi-Fi adapter, and a PPP connection, all in the default `GetAdaptersAddresses` list. | All kept. |
| PR25_U09 | R-03 | Each of Teredo, ISATAP, 6to4 and IP-HTTPS, first Down and then Up; another tunnel type, Down; a type 131 interface with `TunnelType` 0, first absent from and then present in the default IP list while Down; registry entries for a hidden adapter, WAN Miniport and kdnic. | Down transition tunnels hidden; Up transition tunnels kept; other tunnel type kept; `TunnelType` 0 hidden by rule 4 when absent and, if present, not hidden by rule 5; existing registry exclusions hidden. |
| PR25_U10 | R-04 | `GetAdaptersAddresses` fails; separately `GetIfTable2` fails; both fail. | The remaining rules apply. No exception, and the real adapters remain. |
| PR25_U11 | R-02 | Match IDs written as uppercase, lowercase, with braces and without braces. Capture the full fixture. | Each native row matches its adapter. Each native table is read once per capture, and again on the next capture. |
| PR25_U12 | R-05 | Wi-Fi 172.16.0.250, DHCP enabled. .NET DHCP server 172.16.0.1. | 172.16.0.1; no fallback needed. |
| PR25_U13 | R-05 | .NET returns no DHCP server; native `Dhcpv4Server` is 172.16.0.1. Separately, native and .NET are empty and registry `DhcpServer` is 172.16.0.1, `EnableDHCP` 1, `DhcpIPAddress` 172.16.0.250, adapter Up. Repeat through `CaptureOne`. | 172.16.0.1 in every case. The second case is the confirmed state of the retest PC. |
| PR25_U14 | R-05, R-06 | Different values in the three sources; unusable values empty, invalid, 0.0.0.0 and 255.255.255.255. | The first usable value in source order. |
| PR25_U15 | R-06 | No primary DHCP server; registry holds an old server. Cases: static adapter; Down adapter; Up adapter with only 169.254.132.126; `DhcpIPAddress` different from the current address; missing or unreadable registry key. The gateway is 172.16.0.1. | `null` in every case. The gateway is not used. |
| PR25_U16 | R-07 | Native entry unavailable (registry fallback). `NetbiosOptions` 0, DHCP enabled, `DHCPNetbiosOptions` missing, then 1, then 2. | Enabled, Enabled, Disabled. The first case is the retest Wi-Fi behavior. |
| PR25_U17 | R-07 | Native entry unavailable. `NetbiosOptions` 1 with `DHCPNetbiosOptions` 2; `NetbiosOptions` 2 with `DHCPNetbiosOptions` 1; `NetbiosOptions` 0 with DHCP disabled and an old `DHCPNetbiosOptions` 2. | Enabled, Disabled, Enabled. |
| PR25_U18 | R-07, R-10 | Native entry unavailable. Missing NetBT key or unreadable key; key with neither value; missing `NetbiosOptions` with `DHCPNetbiosOptions` 2; unexpected `NetbiosOptions` 7. | Unknown, Unknown, Disabled, Unknown. Existing numeric values of `NetbiosOverTcp` are unchanged. |
| PR25_U19 | R-01 | Linux and macOS through existing fakes. | Adapter lists, DHCP servers and NetBIOS values unchanged; no Windows native call. |
| PR25_U20 | R-02 to R-07 | Windows live: read the native tables and compare with .NET interfaces. | `IpConfigView` returns no loopback; the default query returns loopback. No interface returned by `IpConfigView` has `FilterInterface` set. Interface indices and types are sensible, which confirms the interop layouts. A DHCP server, when present, is a valid IPv4 address. No adapter reports `NetbiosOverTcp.Default`. NetBIOS matches the native flag 0x0040 for every adapter in the native list. |
| PR25_U21 | R-07 | Native flag 0x0040 set for Ethernet, McAfee VPN and Wi-Fi, with `NetbiosOptions` 0 and no `DHCPNetbiosOptions`; native flag clear for loopback. Repeat through `CaptureOne`. | Enabled for the three adapters; Disabled for loopback. The registry is not read. |
| PR25_U22 | R-07 | Native flag set while registry says Disabled; native flag clear while registry says Enabled. | Enabled and Disabled, respectively: the native flag wins. |
| PR25_U23 | R-07 | Adapter missing from the all-interfaces list but present in the default list; all-interfaces call fails while the default call succeeds; both calls fail; returned structure too short for `Flags`. | The first two use the default list's flag. The last two use the registry fallback. |

### 4. Existing Tests to Update

- `PR24_U33_ipconfig_view_hides_filters_and_keeps_loopback`: rename it and change its assertion from keeping loopback in the Windows `IpConfigView` to hiding it, while asserting that the default query still returns it. Update any PR24 test that expects an interface without a registry entry to be kept unconditionally.
- `PR24_U16_package_is_2_11_0_and_elevated_stays_1_7_0`: update to expect 2.12.0 and the PR25 release notes; Elevated remains 1.7.0.
- Update existing tests that expect Windows `NetbiosOptions` 0 to return `NetbiosOverTcp.Default`.

## 5. Pre-implementation Probe

**M-00 (completed on 2 Jan 2027):** the user ran this probe successfully on the retest PC; Requirements section 2.1 records the results. The script below is the original version that was run, which kept loopback and marked the registry-derived NetBIOS value as its proposal. The current rules are in Requirements R-03 and R-07. To rerun it, on the retest PC, open a normal PowerShell window and run the script below. It only reads system information. `Add-Type` compiles the interop helper in that session; use a new window to run it again.

The original probe was to confirm and record:

1. The proposed list contains only A8000_NETGEAR, Loopback Pseudo-Interface 1, Ethernet and McAfee VPN, and agrees with the Windows `ipconfig /all` output above it, apart from loopback. In particular, DefaultIp is true for the disconnected Ethernet and McAfee VPN adapters, and Filter is true for the filter interfaces.
2. At least one DHCP source for A8000_NETGEAR reports 172.16.0.1, and `ProposedDhcp` is 172.16.0.1.
3. The Wi-Fi `NetbiosOptions`, `DHCPNetbiosOptions` and native NetBIOS flag agree with `ProposedNetbios` Enabled and with Windows `ipconfig /all`.

The results were recorded, and `PR25 -- Requirements.md` was updated for the user's loopback decision and the NetBIOS source.

```powershell
& {
$ErrorActionPreference = 'Continue'

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class VestigiumPr25Probe {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MibIfRow2 {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 514)] public byte[] Alias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 514)] public byte[] Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
        public uint Mtu, Type;
        public int TunnelType;
        public uint MediaType, PhysicalMediumType, AccessType, DirectionType;
        public byte Flags;
        public uint OperStatus, AdminStatus, MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed, ReceiveLinkSpeed;
        public ulong InOctets, InUcastPkts, InNUcastPkts, InDiscards, InErrors, InUnknownProtos;
        public ulong InUcastOctets, InMulticastOctets, InBroadcastOctets;
        public ulong OutOctets, OutUcastPkts, OutNUcastPkts, OutDiscards, OutErrors;
        public ulong OutUcastOctets, OutMulticastOctets, OutBroadcastOctets, OutQLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AdapterAddresses {
        public uint Length, IfIndex;
        public IntPtr Next, AdapterName, FirstUnicastAddress, FirstAnycastAddress, FirstMulticastAddress, FirstDnsServerAddress;
        public IntPtr DnsSuffix, Description, FriendlyName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] PhysicalAddress;
        public uint PhysicalAddressLength, Flags, Mtu, IfType, OperStatus, Ipv6IfIndex;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public uint[] ZoneIndices;
        public IntPtr FirstPrefix;
        public ulong TransmitLinkSpeed, ReceiveLinkSpeed;
        public IntPtr FirstWinsServerAddress, FirstGatewayAddress;
        public uint Ipv4Metric, Ipv6Metric;
        public ulong Luid;
        public IntPtr Dhcpv4Server;
        public int Dhcpv4ServerLength;
        public uint CompartmentId;
    }

    public class Row {
        public string Id, Name, Description;
        public uint Index, Type, OperStatus;
        public int TunnelType;
        public bool Filter, Hardware;
    }
    public class IpRow {
        public string Id, Name, Dhcpv4Server;
        public uint Index, Flags, IfType;
    }

    [DllImport("iphlpapi.dll")] static extern int GetIfTable2(out IntPtr table);
    [DllImport("iphlpapi.dll")] static extern void FreeMibTable(IntPtr memory);
    [DllImport("iphlpapi.dll")] static extern int GetAdaptersAddresses(uint family, uint flags, IntPtr reserved, IntPtr addresses, ref int size);

    static string Text(byte[] b) {
        string s = System.Text.Encoding.Unicode.GetString(b);
        int z = s.IndexOf('\0');
        return z < 0 ? s : s.Substring(0, z);
    }

    public static List<Row> Interfaces() {
        IntPtr table;
        int rc = GetIfTable2(out table);
        if (rc != 0) throw new System.ComponentModel.Win32Exception(rc);
        var list = new List<Row>();
        try {
            int count = Marshal.ReadInt32(table);
            int size = Marshal.SizeOf(typeof(MibIfRow2));
            for (int i = 0; i < count; i++) {
                var m = (MibIfRow2)Marshal.PtrToStructure(IntPtr.Add(table, 8 + i * size), typeof(MibIfRow2));
                list.Add(new Row {
                    Id = m.InterfaceGuid.ToString("B"), Name = Text(m.Alias), Description = Text(m.Description),
                    Index = m.InterfaceIndex, Type = m.Type, TunnelType = m.TunnelType,
                    OperStatus = m.OperStatus, Filter = (m.Flags & 2) != 0, Hardware = (m.Flags & 1) != 0
                });
            }
        } finally { FreeMibTable(table); }
        return list;
    }

    public static List<IpRow> Ip(uint flags) {
        int size = 15000;
        for (int attempt = 0; attempt < 4; attempt++) {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try {
                int rc = GetAdaptersAddresses(0, flags, IntPtr.Zero, buffer, ref size);
                if (rc == 111) continue;
                var list = new List<IpRow>();
                if (rc == 232) return list;
                if (rc != 0) throw new System.ComponentModel.Win32Exception(rc);
                IntPtr p = buffer;
                while (p != IntPtr.Zero) {
                    var a = (AdapterAddresses)Marshal.PtrToStructure(p, typeof(AdapterAddresses));
                    string id = Marshal.PtrToStringAnsi(a.AdapterName);
                    Guid g;
                    if (Guid.TryParse(id, out g)) id = g.ToString("B");
                    string dhcp = null;
                    if (a.Dhcpv4Server != IntPtr.Zero && a.Dhcpv4ServerLength >= 8) {
                        int family = Marshal.ReadInt16(a.Dhcpv4Server);
                        if (family == 2) {
                            byte[] bytes = new byte[4];
                            Marshal.Copy(IntPtr.Add(a.Dhcpv4Server, 4), bytes, 0, 4);
                            dhcp = new System.Net.IPAddress(bytes).ToString();
                        }
                    }
                    list.Add(new IpRow {
                        Id = id, Name = Marshal.PtrToStringUni(a.FriendlyName), Index = a.IfIndex,
                        Flags = a.Flags, IfType = a.IfType, Dhcpv4Server = dhcp
                    });
                    p = a.Next;
                }
                return list;
            } finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new InvalidOperationException("GetAdaptersAddresses: buffer size kept changing.");
    }
}
'@

function Get-ReadOnlyValues([string]$Path) {
    try { return Get-ItemProperty -LiteralPath $Path -ErrorAction Stop } catch { return $null }
}
function Normalize-Id([string]$Id) {
    $g = [Guid]::Empty
    if ([Guid]::TryParse($Id, [ref]$g)) { return $g.ToString('B') }
    return $Id
}

Write-Output '=== Windows ipconfig /all ==='
ipconfig /all

$allIp = @{}
foreach ($x in [VestigiumPr25Probe]::Ip(0x0100)) { $allIp[$x.Id] = $x }
$boundIp = @{}
foreach ($x in [VestigiumPr25Probe]::Ip(0)) { $boundIp[$x.Id] = $x }

$managed = @{}
foreach ($n in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
    $managed[(Normalize-Id $n.Id)] = $n
}
$classes = @{}
Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue |
    Where-Object { $_.PSChildName -match '^\d+$' } | ForEach-Object {
        $v = Get-ReadOnlyValues $_.PSPath
        if ($v -and $v.NetCfgInstanceId) { $classes[(Normalize-Id $v.NetCfgInstanceId)] = $v }
    }
$wmi = @{}
Get-CimInstance Win32_NetworkAdapterConfiguration -ErrorAction SilentlyContinue | ForEach-Object {
    if ($_.SettingID) { $wmi[(Normalize-Id $_.SettingID)] = $_ }
}
$wan = @('ms_l2tp','ms_pptp','ms_pppoe','ms_sstp','ms_agilevpn','ms_ndiswan','ms_ndiswanip','ms_ndiswanipv6','ms_ndiswanbh')

$adapters = @()
$config = @()
foreach ($i in [VestigiumPr25Probe]::Interfaces()) {
    $class = $classes[$i.Id]
    $tcp = Get-ReadOnlyValues "Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($i.Id)"
    $nbt = Get-ReadOnlyValues "Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_$($i.Id)"
    $ip = $allIp[$i.Id]
    $nic = $managed[$i.Id]
    $w = $wmi[$i.Id]

    $reason = 'Keep'
    if ($i.Type -eq 24) { $reason = 'Keep (loopback)' }
    elseif ($i.Filter) { $reason = 'Hide: filter interface' }
    elseif ($class -and ((([int]$class.Characteristics -band 0x408) -ne 0) -or ($class.ComponentId -eq 'kdnic') -or ($wan -contains $class.ComponentId))) {
        $reason = 'Hide: hidden, filter, kernel debug or WAN Miniport'
    }
    elseif (-not $boundIp.ContainsKey($i.Id)) { $reason = 'Hide: not in default GetAdaptersAddresses' }
    elseif ($i.Type -eq 131 -and @(11, 13, 14, 15) -contains $i.TunnelType -and $i.OperStatus -ne 1) {
        $reason = 'Hide: inactive transition tunnel'
    }

    $adapters += [pscustomobject]@{
        Index = $i.Index; Name = $i.Name; InDotNet = [bool]$nic
        DefaultIp = $boundIp.ContainsKey($i.Id); AllIp = $allIp.ContainsKey($i.Id)
        Type = $i.Type; Tunnel = $i.TunnelType; Filter = $i.Filter; Hardware = $i.Hardware
        Up = ($i.OperStatus -eq 1)
        Class = $(if ($class) { 'yes: {0} / 0x{1:X}' -f $class.ComponentId, [int]$class.Characteristics } else { 'none' })
        Proposed = $reason
    }

    if (-not $nic) { continue }
    $dotnetDhcp = @()
    $unicast = @()
    try {
        $props = $nic.GetIPProperties()
        $dotnetDhcp = @($props.DhcpServerAddresses | ForEach-Object { $_.ToString() })
        $unicast = @($props.UnicastAddresses | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' } | ForEach-Object { $_.Address.ToString() })
    } catch {}
    $usable = {
        param($value)
        $parsed = $null
        if ($value -and [System.Net.IPAddress]::TryParse([string]$value, [ref]$parsed)) {
            return ($parsed.AddressFamily -eq 'InterNetwork' -and $parsed.ToString() -notin @('0.0.0.0','255.255.255.255'))
        }
        return $false
    }
    $dhcp = $null; $source = 'none'
    foreach ($v in $dotnetDhcp) { if (-not $dhcp -and (& $usable $v)) { $dhcp = $v; $source = '.NET' } }
    if (-not $dhcp -and $ip -and (& $usable $ip.Dhcpv4Server)) { $dhcp = $ip.Dhcpv4Server; $source = 'GetAdaptersAddresses.Dhcpv4Server' }
    if (-not $dhcp -and $tcp -and $i.OperStatus -eq 1 -and [int]$tcp.EnableDHCP -eq 1 -and
        $tcp.DhcpIPAddress -and $tcp.DhcpIPAddress -notlike '169.254.*' -and
        ($unicast -contains $tcp.DhcpIPAddress) -and (& $usable $tcp.DhcpServer)) {
        $dhcp = $tcp.DhcpServer; $source = 'Registry Tcpip DhcpServer'
    }

    $effective = 'Unknown'
    if ($nbt) {
        if ($nbt.NetbiosOptions -eq 1) { $effective = 'Enabled' }
        elseif ($nbt.NetbiosOptions -eq 2) { $effective = 'Disabled' }
        elseif ($null -eq $nbt.NetbiosOptions -or $nbt.NetbiosOptions -eq 0) {
            $static = $tcp -and $null -ne $tcp.EnableDHCP -and [int]$tcp.EnableDHCP -eq 0
            if ($static) { $effective = 'Enabled' }
            elseif ($nbt.DHCPNetbiosOptions -eq 2) { $effective = 'Disabled' }
            else { $effective = 'Enabled' }
            if ($null -eq $nbt.NetbiosOptions -and $null -eq $nbt.DHCPNetbiosOptions) { $effective = 'Unknown' }
        }
    }

    $config += [pscustomobject]@{
        Index = $i.Index; Name = $i.Name
        DotNetDhcp = ($dotnetDhcp -join ', ')
        NativeDhcp = $(if ($ip) { $ip.Dhcpv4Server })
        RegistryDhcp = $(if ($tcp) { $tcp.DhcpServer })
        RegistryDhcpIp = $(if ($tcp) { $tcp.DhcpIPAddress })
        WmiDhcp = $(if ($w) { $w.DHCPServer })
        ProposedDhcp = $dhcp; DhcpSource = $source
        NetbiosOptions = $(if ($nbt) { $nbt.NetbiosOptions })
        DHCPNetbiosOptions = $(if ($nbt) { $nbt.DHCPNetbiosOptions })
        NativeNetbios = $(if ($ip) { if (($ip.Flags -band 0x40) -ne 0) { 'Enabled' } else { 'Disabled' } })
        ProposedNetbios = $effective
        NetbtValues = $(if ($nbt) { ($nbt.PSObject.Properties | Where-Object { $_.Name -like '*etbios*' -or $_.Name -like '*NetBT*' } | ForEach-Object { '{0}={1}' -f $_.Name, $_.Value }) -join '; ' })
    }
}

Write-Output '=== a) Adapter sources ==='
$adapters | Sort-Object Index | Format-Table Index, InDotNet, DefaultIp, AllIp, Type, Tunnel, Filter, Hardware, Up, Class, Proposed, Name -AutoSize | Out-String -Width 320
Write-Output 'Proposed PR25 list (interfaces returned by .NET):'
$adapters | Where-Object { $_.InDotNet -and $_.Proposed -like 'Keep*' } | ForEach-Object { Write-Output ("  {0}  {1}" -f $_.Index, $_.Name) }

Write-Output '=== b/c) DHCP server and NetBIOS, proposed visible adapters ==='
$visible = @($adapters | Where-Object { $_.Proposed -like 'Keep*' } | ForEach-Object { $_.Index })
$config | Where-Object { $visible -contains $_.Index } | Sort-Object Index | Format-List | Out-String -Width 320

Write-Output '=== d) DNS cache (informational) ==='
try {
    $cache = @(Get-CimInstance -Namespace root/StandardCimv2 -ClassName MSFT_DNSClientCache -ErrorAction Stop)
    Write-Output ("MSFT_DNSClientCache entries: {0}" -f $cache.Count)
} catch { Write-Output ("MSFT_DNSClientCache error: {0}" -f $_.Exception.Message) }
}
```

## 6. Manual Checks

- **M-01 (required before publishing):** on the retest PC, with Helpers.Network 2.12.0, compare `GetAdapters` with `IpConfigView: true` against Windows `ipconfig /all`. The lists match exactly: 3 adapters, Ethernet (16), McAfee VPN (10) and A8000_NETGEAR (15), with no loopback. vIpConfig hides loopback in its default view, `--down`, `--all` and exports. The default query still returns the full list, including loopback.
- **M-02 (required before publishing):** Wi-Fi reports the DHCP server 172.16.0.1 and NetBIOS `Enabled`. Compare with the registry values and WMI from the probe.
- **M-03 (DNS cache; optional regression check):** run the following in normal mode, without flushing the DNS cache. Do not flush it afterwards.

```powershell
Resolve-DnsName example.com
ipconfig /displaydns
& $exe ipconfig --display-dns
ipconfig /displaydns
```

  Set `$exe` to the built `vestigium.exe` that uses the Helpers.Network build under test. The library itself can be checked with `NetworkHelper.GetDnsCacheAsync`. Compare the `example.com` records, their types and their data.
  - If Windows and Vestigium show the same records, or both are empty, pass.
  - If Windows shows a record and Vestigium does not, repeat the sequence immediately, because short-lived records expire. Treat it as a bug only if the record is present in both Windows outputs and in `Get-DnsClientCache`, and Vestigium repeatedly omits it. Record the mismatch in `PR25 -- Requirements.md` before changing DNS cache code (R-08).
  - The probe on 2 Jan 2027 found 0 entries in `MSFT_DNSClientCache`. The 0 entries reported earlier were correct: the cache was confirmed empty, and there is no DNS bug.

## 7. Not covered

- User-chosen adapter filters (central backlog BL-029).
- Changes to Linux and macOS behavior.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 2 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 2 Jan 2027 | Nathaniel Wilkinson | Recorded the Windows probe results; hide loopback in IpConfigView; use the native NetBIOS flag first; confirmed the DNS cache was empty. |
