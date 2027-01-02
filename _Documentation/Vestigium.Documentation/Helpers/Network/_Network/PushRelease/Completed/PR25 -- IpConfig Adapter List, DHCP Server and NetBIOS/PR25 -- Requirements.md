# PR25 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR25 — IpConfig Adapter List, DHCP Server and NetBIOS
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR25 fixes three Windows data errors in the adapter inventory: `NetworkAdapterQuery.IpConfigView` still returns interfaces that Windows `ipconfig /all` does not list, `DhcpInfo.Server` can be missing for an adapter with a DHCP lease, and `NetworkAdapter.NetbiosOverTcp` reports `Default` instead of the effective Enabled or Disabled state.

The result is published as `Vestigium.Helpers.Network` 2.12.0. `Vestigium.Helpers.Network.Elevated` stays at 1.7.0. Both packages stay MIT.

The user ran the read-only probe in `PR25b -- TestSuite.md` on the retest PC on 2 Jan 2027. Its results are recorded in section 2.1. The sources are confirmed.

## 2. Motivation

The Windows retest on 2 Jan 2027 of Nic PR01 (vIpConfig, Suite pull request #88 at 1b96e97) used Helpers.Network 2.11.0. The user decided on 2 Jan 2027 that all three errors are fixed in this library slice. Fix the library, not the executable.

| Finding | Observed | Cause or current source |
|---|---|---|
| Adapter list | vIpConfig `--all` and all three exports returned 22 adapters. The default view returned 11. | `NetworkInventoryWindows.IsHiddenFromIpConfigWindows` looks only for a network class registry entry whose `NetCfgInstanceId` equals the interface ID. If there is none, it keeps the interface. Filter interfaces have their own GUIDs. Since .NET 9, `NetworkInterface.GetAllNetworkInterfaces()` passes `GAA_FLAG_INCLUDE_ALL_INTERFACES` to `GetAdaptersAddresses`. |
| DHCP server | Wi-Fi `A8000_NETGEAR` (index 15) showed `-`; JSON `dhcpServer` was `null`. Expected 172.16.0.1. | `NetworkInventoryEngine.ReadDhcp` reads only `IPInterfaceProperties.DhcpServerAddresses`. |
| NetBIOS over Tcpip | Wi-Fi, Ethernet and McAfee VPN showed `Default`. Windows `ipconfig /all` showed `Enabled` for Wi-Fi. | `NetworkInventoryEngine.ReadNetbios` maps `NetbiosOptions` 0 to `NetbiosOverTcp.Default` without resolving the DHCP setting. |
| DNS cache | `--display-dns` succeeded without `% Invalid parameter` and returned 0 entries. | Not a bug. The probe found 0 entries in `MSFT_DNSClientCache`; the cache was genuinely empty. |

The 22 adapters were:

- Three adapters to keep: Wi-Fi `A8000_NETGEAR` (15, Up), `Ethernet` (16, Realtek Gaming 2.5GbE Family Controller, Down) and `McAfee VPN` (10, TAP-Windows Adapter V9, Down).
- Loopback `Loopback Pseudo-Interface 1` (1, Up), which is also hidden.
- Fifteen NDIS filter interfaces (indexes 17–31): six on WAN Miniports and three each on Wi-Fi, Ethernet and McAfee VPN. They are WFP Native MAC Layer LightWeight Filter, WFP 802.3 MAC Layer LightWeight Filter, QoS Packet Scheduler and Native WiFi Filter Driver interfaces.
- Three inactive tunnel interfaces: Teredo (13), Microsoft IP-HTTPS Platform Interface (5) and 6to4 (2), all Down.

Windows `ipconfig /all` in the same capture listed three adapters: Ethernet, McAfee VPN and A8000_NETGEAR. It did not list the loopback. PR24 R-14 kept the loopback. On 2 Jan 2027 at 8:22 AM ET the user decided: "Hide Everywhere... we will add a filter to show Loopback(s) please update backlog". PR25 hides loopback in `IpConfigView`, so vIpConfig hides it in the default view, `--down`, `--all` and every export. Showing loopbacks again is a filter idea in central backlog BL-029.

The same Windows `ipconfig /all` output did **not** contain a DHCP Server line. An earlier capture on the same PC did: both Windows `ipconfig /all` and vIpConfig reported DHCP server 172.16.0.1 for the Wi-Fi adapter. The gateway 172.16.0.1 is a separate value and is not used to infer the DHCP server. The reason both programs omitted the server in the later capture is not known. The probe found the server in the registry and WMI (section 2.1).

### 2.1 Probe Evidence (2 Jan 2027)

The user ran the original probe successfully on the retest PC.

- `GetIfTable2` returned 31 interfaces. The original proposed rules kept exactly four:
  - 16 Ethernet: Realtek, class `PCI\VEN_10EC...`, characteristics 0x4, `HardwareInterface` true, Down.
  - 1 Loopback: type 24.
  - 10 McAfee VPN: class `tap0901`, characteristics 0x1, type 53, Down.
  - 15 A8000_NETGEAR: class `USB\VID_0846&PID_9060`, characteristics 0x84, type 71, `HardwareInterface` true, Up.
- Hidden: 2 6to4, 5 IP-HTTPS and 13 Teredo were not returned by the default `GetAdaptersAddresses` call; all three are type 131, `TunnelType` 0, Down. 3, 4, 7, 8, 9, 11, 12 and 14 are WAN Miniports (characteristics 0x29). 6 is kdnic (0x9). 17–31 are filter interfaces (`FilterInterface` true).
- Windows `ipconfig /all` listed only Ethernet, McAfee VPN and A8000_NETGEAR, with no loopback and no DHCP Server line.
- **Expected `IpConfigView` result on this PC: 3 adapters**, exactly Ethernet (16), McAfee VPN (10) and A8000_NETGEAR (15). With `IncludeDown` false, only A8000_NETGEAR.
- DHCP for Wi-Fi: .NET `DhcpServerAddresses` and `GetAdaptersAddresses` `Dhcpv4Server` were both empty. Registry `DhcpServer` was 172.16.0.1, with `DhcpIPAddress` 172.16.0.250, and WMI `DHCPServer` was 172.16.0.1. The proposed rule returned 172.16.0.1 from the registry.
- NetBIOS: Ethernet, McAfee VPN and Wi-Fi had `NetbiosOptions` 0 and no `DHCPNetbiosOptions`. The registry rule gave Enabled, matching Windows `ipconfig /all` for Wi-Fi. `GetAdaptersAddresses` flag 0x40 (`NetbiosOverTcpipEnabled`) was Enabled for those three and Disabled for loopback.
- DNS cache: `MSFT_DNSClientCache` had 0 entries. The cache was genuinely empty; there is no DNS bug.

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

### 3.1 General Rules

| ID | Requirement |
|---|---|
| R-01 | The adapter-list change applies only on Windows when `NetworkAdapterQuery.IpConfigView` is true. The default query (`IpConfigView` false) keeps the full list for existing callers such as vRoute, vPing and NicIQ. Linux and macOS are unchanged for the adapter list, DHCP server and NetBIOS. Lookup of one adapter by `CaptureOne` keeps finding any adapter. |
| R-02 | All reads are read-only, need no elevation, start no process and change no network or registry setting. Take each native table once per `Capture` call, and do not cache it between calls. Match interfaces by GUID, ignoring braces and case, not by adapter name or description. |

### 3.2 Adapter List

| ID | Requirement |
|---|---|
| R-03 | Microsoft documents the fields below, but not the internal algorithm of `ipconfig.exe`. On Windows, `IpConfigView` decides each interface in this order; the first matching rule wins. This supersedes the detection sentence of PR24 R-14, which allowed only the adapter class registry. |
| R-03.1 | **Loopback:** if the interface type is `IF_TYPE_SOFTWARE_LOOPBACK` (24), hide it, matching Windows `ipconfig`. This replaces the PR24 decision to keep loopback. Use `MIB_IF_ROW2.Type`, or `NetworkInterface.NetworkInterfaceType` when no native row exists. A filter to show loopbacks is central backlog BL-029. |
| R-03.2 | **Filter interface:** read `MIB_IF_ROW2` with `GetIfTable2` (or `GetIfEntry2`). If `InterfaceAndOperStatusFlags.FilterInterface` (bit 1, mask 0x02) is set, hide it. Microsoft defines this flag as "The network interface is for a filter module." |
| R-03.3 | **Existing registry rules:** keep the PR24 rules for an entry that does match: hide when `Characteristics` has `NCF_HIDDEN` (0x8) or `NCF_FILTER` (0x400), when `ComponentId` is `kdnic`, or when `ComponentId` is one of the existing WAN Miniport component IDs. |
| R-03.4 | **IP binding:** call `GetAdaptersAddresses` with family `AF_UNSPEC` (0) and **without** `GAA_FLAG_INCLUDE_ALL_INTERFACES` (0x0100). If the interface is not in that list, hide it. Microsoft documents that, without this flag, the function returns only interfaces bound to the requested address family. Filter interfaces and interfaces not bound to TCP/IP are thereby excluded. |
| R-03.5 | **Inactive transition tunnels:** if `MIB_IF_ROW2.Type` is `IF_TYPE_TUNNEL` (131) and `TunnelType` is `TUNNEL_TYPE_6TO4` (11), `TUNNEL_TYPE_ISATAP` (13), `TUNNEL_TYPE_TEREDO` (14) or `TUNNEL_TYPE_IPHTTPS` (15), hide the interface when `OperStatus` is not `IfOperStatusUp` (1). This uses the tunnel's own status only; it does not depend on the caller's `IncludeDown`. On the retest PC these three tunnels reported `TunnelType` 0 and were already hidden by rule 4. A type 131 interface with `TunnelType` 0 is not hidden by rule 5 alone. |
| R-03.6 | **Otherwise keep.** Keep disconnected physical adapters and virtual adapters such as TAP and Hyper-V adapters, PPP connections, and other tunnel types. Keep an active (Up) transition tunnel that passes rules 2–4, because Windows `ipconfig` can list tunnel adapters when they are active. |
| R-04 | Do not use `HardwareInterface` or `ConnectorPresent` to decide: both are clear for the virtual McAfee VPN adapter and loopback. Do not require an IP address or a physical address: disconnected adapters must remain. If one native call fails, apply the remaining rules and do not return an empty list because of that failure. `ERROR_NO_DATA` (232) from `GetAdaptersAddresses` is an empty list; any other error is a failure. Retry `ERROR_BUFFER_OVERFLOW` (111) with the returned size, a bounded number of times. |

### 3.3 DHCP Server

| ID | Requirement |
|---|---|
| R-05 | On Windows, for every adapter query, `DhcpInfo.Server` is the first usable IPv4 address from these sources, in order: |
| R-05.1 | The existing `IPInterfaceProperties.DhcpServerAddresses`. |
| R-05.2 | `IP_ADAPTER_ADDRESSES.Dhcpv4Server` from `GetAdaptersAddresses`. Microsoft documents it as the IPv4 address of the DHCP server for an IPv4 address configured using DHCP. |
| R-05.3 | The documented registry value `DhcpServer` (REG_SZ) under `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\<InterfaceGuid>`. Microsoft describes it as the IP address of the DHCP server that granted the lease on `DhcpIPAddress`. WMI `Win32_NetworkAdapterConfiguration.DHCPServer` maps to this same registry value; the probe reads WMI for comparison, and the library does not need a WMI query. |
| R-06 | A usable address is an IPv4 address other than 0.0.0.0 and 255.255.255.255. Ignore missing, unreadable or invalid values. Use a fallback only when `DhcpInfo.IsEnabled` is not false. The registry can retain an old value, so use the registry fallback only when the interface is Up, `EnableDHCP` is 1, and `DhcpIPAddress` equals one of the adapter's current IPv4 unicast addresses and is not in 169.254.0.0/16. If no source has a usable value, return `null`. Never substitute the default gateway or a DNS server. On the retest PC the Wi-Fi adapter 172.16.0.250 must report 172.16.0.1. Lease times are unchanged. |

### 3.4 NetBIOS over Tcpip

| ID | Requirement |
|---|---|
| R-07 | On Windows, `NetworkAdapter.NetbiosOverTcp` reports the effective state. The primary source is the documented flag `IP_ADAPTER_NETBIOS_OVER_TCPIP_ENABLED` (0x0040) in `IP_ADAPTER_ADDRESSES.Flags`, from `GetAdaptersAddresses` (Windows Vista and later). Microsoft documents it as "The adapter is enabled for NetBIOS over TCP/IP." If the flag is set, return `Enabled`; if it is clear, return `Disabled`. A clear flag is a valid result and does not trigger the fallback. |

Use the adapter's entry from the `GetAdaptersAddresses` call with `GAA_FLAG_INCLUDE_ALL_INTERFACES` (0x0100), as the probe did. If that call fails or does not contain the adapter, use the entry from the default `GetAdaptersAddresses` call. If neither list returns the adapter, or the returned structure is too short to contain `Flags`, use the registry fallback below.

Registry fallback: read `HKLM\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_<InterfaceGuid>`:

| `NetbiosOptions` | Condition | Result |
|---|---|---|
| 1 | Any | `Enabled` |
| 2 | Any | `Disabled` |
| 0 | DHCP is explicitly disabled on the adapter (static configuration) | `Enabled` |
| 0 | Otherwise, `DHCPNetbiosOptions` in the same key is 2 | `Disabled` |
| 0 | Otherwise, `DHCPNetbiosOptions` is 1 or missing | `Enabled` |
| Missing | The key exists and `DHCPNetbiosOptions` is 1 or 2 | `Enabled` or `Disabled`, respectively; if DHCP is explicitly disabled, `Enabled` |
| Missing | No NetBT key, unreadable key, or both values missing | `Unknown`, as today |
| Any other value | | `Unknown`, as today |

Microsoft, [NetbiosOptions (unattended setup)](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-netbt-interfaces-interface-netbiosoptions): 0 uses the DHCP setting if available, 1 enables NetBIOS, and 2 disables it. Microsoft, [NetbiosOptions registry reference](https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-server-2003/cc776524(v=ws.10)): the default option uses the NetBIOS setting specified by the DHCP server; with a static IP address, or if the DHCP server provides no NetBIOS setting, NetBT is enabled. The same page names `DHCPNetbiosOptions`. Microsoft, [DHCPNetbiosOptions](https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-server-2003/cc781341(v=ws.10)): 1 is enabled, 2 is disabled, and the default is 1. The registry value differs from the DHCP wire option: in [MS-DHCPE vendor option 0x01](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-dhcpe/ef7676b1-5568-4afc-836a-7eca63a10a3a), 0 enables and 2 disables. Do not decode the registry as the wire option.

The older DHCPNetbiosOptions page says that entry is ignored if `NetbiosOptions` exists. Read together with the current unattended-setup page and `SetTcpipNetbios`, an explicit 1 or 2 overrides it, and 0 defers to DHCP.

The probe on 2 Jan 2027 showed that the native flag and the registry rule agree: Enabled for Ethernet, McAfee VPN and Wi-Fi. For loopback the native flag was Disabled.

### 3.5 DNS Cache, Tests and Release

| ID | Requirement |
|---|---|
| R-08 | Do not change the DNS cache code. The probe on 2 Jan 2027 confirmed that `MSFT_DNSClientCache` had 0 entries, so the empty result was correct. `PR25b -- TestSuite.md` retains an optional regression check. Change the DNS cache code only if a later check proves a mismatch that repeats, and record the evidence here first. |
| R-09 | Add the tests in `PR25b -- TestSuite.md`. Native and registry reads sit behind internal injectable readers, so the Windows rules run on every system. |
| R-10 | Publish `Vestigium.Helpers.Network` 2.12.0. Do not change or republish `Vestigium.Helpers.Network.Elevated`; it and its host stay 1.7.0. Keep every public member, name, type and position. Keep the public enum value `NetbiosOverTcp.Default` for binary compatibility; the Windows reader no longer returns it. |

### 3.6 Versions and Release Notes

| Package | Current | After PR25 | Reason |
|---|---|---|---|
| `Vestigium.Helpers.Network` | 2.11.0 | 2.12.0 | Minor bump, as for previous slices, so Suite can depend on a published version containing the fixes. |
| `Vestigium.Helpers.Network.Elevated` | 1.7.0 | 1.7.0, unchanged | The fix is in Helpers.Network. No protocol message, operation number or public API used by the published helper changes. Elevated 1.7.0 accepts Helpers.Network 2.9.0 or later. |
| `Vestigium.Helpers.Network.Elevated.Host` | 1.7.0 | 1.7.0, unchanged | It ships inside the Elevated package and does not change. |

If implementation shows that the helper itself must change, stop and record the reason in this document before changing the Elevated version.

`PackageReleaseNotes` for `Vestigium.Helpers.Network` 2.12.0:

> PR25 (2.12.0): On Windows, IpConfigView excludes loopback, NDIS filter interfaces, interfaces not bound to IP and inactive transition tunnels, and keeps disconnected adapters. DhcpInfo.Server falls back to GetAdaptersAddresses and the Windows registry. NetbiosOverTcp reports the effective Enabled or Disabled state.

## 4. Decisions

| ID | Date | Status | Source | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2027-01-02 | Decided | User triage rule | Fix the extra adapters, the missing DHCP server and NetBIOS Default in a new library slice. | Wrong data is fixed now, in the library. |
| Q-02 | 2027-01-02 | Decided | User | User-chosen adapter filters go to central backlog BL-029 for brainstorming. | Not part of this wrong-data fix. |
| Q-03 | 2027-01-02 | Decided | User | Hide loopback in `IpConfigView` (8:22 AM ET): "Hide Everywhere... we will add a filter to show Loopback(s) please update backlog". Supersedes the initial proposal and the loopback behavior of PR24 R-14. | Matches Windows `ipconfig`. The filter is central backlog BL-029. |
| Q-04 | 2027-01-02 | Resolved | User | The probe on the retest PC confirmed the sources (section 2.1). DHCP source order is unchanged. | The registry supplied 172.16.0.1 when .NET and `Dhcpv4Server` were empty. |
| Q-05 | 2027-01-02 | Decided | Design | Helpers.Network 2.12.0; Elevated remains 1.7.0. | Section 3.6. |
| Q-06 | 2027-01-02 | Resolved | User | The empty DNS cache result is correct. No DNS change. | `MSFT_DNSClientCache` had 0 entries. |
| Q-07 | 2027-01-02 | Decided | User | NetBIOS uses `GetAdaptersAddresses` `NetbiosOverTcpipEnabled` (0x0040) first, with the registry rule as fallback. | The native flag is documented and matched the registry and `ipconfig` in the probe. |

### 4.1 Compatibility

- No existing public member changes its name, type or position.
- Windows callers of `IpConfigView: true` receive fewer adapters and no loopback.
- Windows callers receive a DHCP server where one was previously missing, and `Enabled` or `Disabled` from the native flag wherever the native adapter entry is available. Where the native entry is unavailable and the registry setting was 0, the registry fallback returns `Enabled` or `Disabled` instead of `Default`.

## 5. Test Cases

See `PR25b -- TestSuite.md`.

## 6. Affected Documents

See `PR25c -- Documentation.md`.

## 7. Out of scope

- User-chosen adapter filters (central backlog BL-029).
- Presentation changes to vIpConfig (central backlog BL-030 to BL-034).
- Lease obtained (BL-027) and last reboot (BL-028).
- DNS cache code changes, unless R-08 proves a bug.
- Any change now to Vestigium.Suite. The follow-up is PR25.07.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR24, merged into `main` as `dd4ced4`. The numbering is per project: `_Network/PushRelease/Completed` ends at PR24, and `Active` contained only `Placeholder.md`.

The documentation is on `documentation/PR25-IpConfig-Adapter-List-DHCP-and-NetBIOS`, from `main` at `dd4ced4`. The implementation is on `feature/PR25-IpConfig-Adapter-List-DHCP-and-NetBIOS`, after this documentation is squash-merged into `main`. The pre-implementation probe has confirmed the sources.

| Part | Project | Description |
|---|---|---|
| PR25.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. The read-only probe has been run on the retest PC and this documentation records its results. |
| PR25.02 | Vestigium.Helpers.Network | Add the internal Windows snapshot of `GetIfTable2` and `GetAdaptersAddresses`, and apply the `IpConfigView` rules (R-01 to R-04). |
| PR25.03 | Vestigium.Helpers.Network | Add the DHCP server fallbacks and resolve the effective NetBIOS state (R-05 to R-07). |
| PR25.04 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR25 tests, update existing tests, and run the relevant test projects on Windows, Linux and macOS (R-08, R-09). |
| PR25.05 | Vestigium.Helpers.Network | Set version 2.12.0 and update release notes, README and living documents (R-10). |
| PR25.06 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.12.0 with vNugetPub. Restore `Active/Placeholder.md` when the slice is moved to `Completed`. |
| PR25.07 | Vestigium.Suite | After PR25 is published, update Nic PR01 (vIpConfig, Suite pull request #88) to Helpers.Network 2.12.0, and update its tests and living documents for hidden loopbacks. No executable workaround is added. Keep Elevated 1.7.0. |

## 9. Slices

- [x] `PR25a -- Implementation.md` — the change
- [x] `PR25b -- TestSuite.md` — what proves it
- [x] `PR25c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 2 Jan 2027 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR25. |
| 2 | 2 Jan 2027 | Nathaniel Wilkinson | Recorded the Windows probe results; hide loopback in IpConfigView; use the native NetBIOS flag first; confirmed the DNS cache was empty. |

## 11. References

- [GetAdaptersAddresses](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getadaptersaddresses)
- [IP_ADAPTER_ADDRESSES_LH](https://learn.microsoft.com/en-us/windows/win32/api/iptypes/ns-iptypes-ip_adapter_addresses_lh)
- [MIB_IF_ROW2](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/ns-netioapi-mib_if_row2)
- [TUNNEL_TYPE](https://learn.microsoft.com/en-us/windows/win32/api/ifdef/ne-ifdef-tunnel_type)
- [TCP/IP and NBT configuration parameters](https://learn.microsoft.com/en-us/troubleshoot/windows-client/networking/tcpip-and-nbt-configuration-parameters), entry `DhcpServer`
- [Disable NetBIOS over TCP/IP by using DHCP](https://learn.microsoft.com/en-us/troubleshoot/windows-server/networking/disable-netbios-tcp-ip-using-dhcp)
- [.NET runtime issue 122751](https://github.com/dotnet/runtime/issues/122751): since .NET 9, `GetAllNetworkInterfaces` includes all NDIS interfaces.
