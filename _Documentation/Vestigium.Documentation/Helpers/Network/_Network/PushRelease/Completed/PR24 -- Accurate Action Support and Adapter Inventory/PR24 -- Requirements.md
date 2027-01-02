# PR24 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR24 — Accurate Action Support and Adapter Inventory
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR24 makes `NetworkHelper.GetActionSupport()` return the DHCP and DNS actions that the operating system and its running services actually support. The result is the same whether or not an elevation provider is attached. Elevation affects only the privilege requirement.

Done means that Windows, Linux and macOS report the capabilities in section 3.2 with and without a provider, and that an unsupported action returns `NotSupported` before any privilege check. The result is published as `Vestigium.Helpers.Network` 2.11.0. `Vestigium.Helpers.Network.Elevated` stays at 1.7.0. Both packages stay MIT.

After PR24 is published, Vestigium.Suite pull request #88 (Nic PR01, vIpConfig) will remove its executable workaround and use the library result. That Suite pull request is not changed by this documentation.

## 2. Motivation

Nic PR01 found wrong support data in Helpers.Network 2.10.0. The Vestigium console attaches `ElevatedNetworkProvider` at startup, even in normal mode. With it attached, `GetActionSupport()` reported all five actions as supported on a Linux host with no systemd-resolved, NetworkManager or systemd-networkd, including `RegisterDns`, which Linux does not support at all. vIpConfig added a temporary executable check. The user's rule is to fix the library, not the executable, and wrong data is fixed now.

| Place | What 2.10.0 does | Audit finding |
|---|---|---|
| `NetworkActionsEngine.GetActionSupport` | Starts with `Current.GetSupport()`. When a provider is attached, it sets each action to true when the platform supports it or the provider's `SupportedOperations` contains it, and clears the reason. | A provider can turn an unsupported action into a supported one and erase the reason. |
| `ElevatedNetworkProvider.SupportedOperations` | Returns `RequestValidator.AllowedOperations`, which contains all five actions, or `SocketOnlyOperations`, which contains none of them. | This is the set of operations the helper protocol allows. It does not depend on the operating system or on running services. |
| `LinuxNetworkActions.GetSupport` | Checks the D-Bus services and the systemd-resolved varlink socket. | Correct without a provider. Overridden by the merge when a provider is attached. |
| `MacNetworkActions.GetSupport` | Reports `ReleaseDhcp` false with `macOS has no public DHCP release API; attach Vestigium.Helpers.Network.Elevated.` | macOS can release DHCP through the fixed command `/usr/sbin/ipconfig`, which only the Elevated package runs. The reported support therefore depends on attachment. `GetDnsCache` and `RegisterDns` are false, but the attached provider marks both true. |
| `WindowsNetworkActions.GetSupport` | Reports all five actions as supported. | Correct for Windows, except that the attached provider masks every later check. |
| `UnsupportedNetworkActions.GetSupport` | Reports all five as unsupported. | Overridden by the merge when a provider is attached. |
| `NetworkActionsEngine` action methods | Route release, renew and flush by privilege first. `RegisterDns` treats an attached provider that lists the operation as support. | An unsupported action can return `NeedsElevation` when the provider is disabled, or be forwarded to the helper, instead of returning `NotSupported`. |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 General Rules

| ID | Requirement |
|---|---|
| R-01 | `NetworkHelper.GetActionSupport()` returns exactly `Current.GetSupport()`. For the same operating system and service state, all five flags and all five reasons are identical with no provider, with an attached disabled provider, with an attached enabled provider, with an already elevated process, with a capabilities-only (setcap) provider, and with a custom `INetworkElevationProvider`. This replaces the phrase "including those an attached provider supplies" in PR15 R-74. |
| R-02 | A supported action has a `null` reason. An unsupported action has the non-empty reason in section 3.2. Missing rights, a disabled provider, a capabilities-only provider and a custom provider that cannot forward an operation never change support. |
| R-03 | Support is read again on every call and is not cached, so starting or stopping a service changes the next result. Reading support needs no rights, starts no process, starts no helper, does not trigger D-Bus activation, and changes no network or DNS state. If detecting a service finds the system bus missing, or the probe throws, that service counts as unavailable. |

### 3.2 Platform Rules and Detection

Choose the platform with the existing `NetworkPlatform.Dispatch`: Windows, Linux, macOS, or any other operating system.

| Platform | Action | Supported when | Detection | Reason when unsupported |
|---|---|---|---|---|
| Windows | All five: ReleaseDhcp, RenewDhcp, FlushDnsCache, GetDnsCache, RegisterDns | Always | The operating system is Windows. DHCP uses iphlpapi; DNS uses the built-in DNS client and WMI classes `MSFT_DNSClientCache` and `MSFT_DNSClient`. Do not probe or start Windows services. | None. |
| Linux | ReleaseDhcp | NetworkManager or systemd-networkd is running | `LinuxDBus.IsServiceAvailable`: if `/run/dbus/system_bus_socket` exists, call `org.freedesktop.DBus.NameHasOwner` on `org.freedesktop.NetworkManager` and `org.freedesktop.network1`. | `Neither NetworkManager nor systemd-networkd is running.` |
| Linux | RenewDhcp | Same as ReleaseDhcp | Same as ReleaseDhcp. | `Neither NetworkManager nor systemd-networkd is running.` |
| Linux | FlushDnsCache | systemd-resolved is running | `NameHasOwner` on `org.freedesktop.resolve1`. | `systemd-resolved is not running.` |
| Linux | GetDnsCache | systemd-resolved is running and exposes its monitor socket (systemd 254 or later) | `NameHasOwner` on `org.freedesktop.resolve1`, and `File.Exists("/run/systemd/resolve/io.systemd.Resolve.Monitor")`. Both must be true. Do not connect to the socket and do not dump the cache to read support. | `systemd-resolved 254 or later (io.systemd.Resolve.Monitor) is not available.` |
| Linux | RegisterDns | Never | The operating system is Linux. | `Dynamic DNS registration is not supported on Linux.` |
| macOS | ReleaseDhcp | The fixed system command exists | `File.Exists("/usr/sbin/ipconfig")`, without running it. | `/usr/sbin/ipconfig is not available.` |
| macOS | RenewDhcp | Always | macOS SystemConfiguration `SCNetworkInterfaceForceConfigurationRefresh` is the in-process implementation; the elevated provider uses `/usr/sbin/ipconfig set <interface> DHCP`. | None. |
| macOS | FlushDnsCache | Always | macOS provides `mDNSResponder` as a system service, flushed with SIGHUP. Do not enumerate processes to read support. | None. |
| macOS | GetDnsCache | Never | macOS has no public cache listing. | `macOS does not expose a public DNS cache listing API.` |
| macOS | RegisterDns | Never | macOS has no public dynamic DNS registration. | `Dynamic DNS registration is not supported on macOS.` |
| Any other OS | All five | Never | `UnsupportedNetworkActions`. | `Unsupported OS.` |

| ID | Requirement |
|---|---|
| R-04 | Implement the Windows, Linux and macOS rules exactly as in the table above. On Linux, `NameHasOwner` reports only a service that currently owns the name. A service that is installed but stopped, or only activatable, is not available. Do not detect Linux services by scanning `/proc` or process names. If the system bus is missing, every Linux service is unavailable. |
| R-05 | On macOS, DHCP release is a platform capability even though only `Vestigium.Helpers.Network.Elevated` executes it. Report it as supported whenever `/usr/sbin/ipconfig` exists, with or without a provider. Replace the old reason `macOS has no public DHCP release API; attach Vestigium.Helpers.Network.Elevated.` |
| R-06 | Support describes the computer, not one adapter. Do not make support depend on whether an adapter exists, is up, or has DHCP enabled. At execution time, an adapter without DHCP, or a macOS interface that is not found, still returns `NotApplicable`. A permission failure during the action remains `NeedsElevation`, and another runtime failure remains `Failed`. |

Privilege remains separate:

| Platform | ReleaseDhcp, RenewDhcp, FlushDnsCache, RegisterDns | GetDnsCache |
|---|---|---|
| Windows | Require administrator rights. | Reads without administrator rights. |
| Linux | Require root rights. | systemd-resolved requires administrator authentication (`org.freedesktop.resolve1.dump-cache`). |
| macOS | Require root rights. | Not applicable: unsupported. |

### 3.3 Execution and the Elevated Path

| ID | Requirement |
|---|---|
| R-07 | `ReleaseDhcpAsync`, `RenewDhcpAsync`, `FlushDnsCacheAsync`, `GetDnsCacheAsync` and `RegisterDnsAsync` check the platform's current support before routing for elevation. If the action is unsupported, they return `NotSupported` with the reason from section 3.2 (empty entries for the DNS cache), before returning `NeedsElevation` and without forwarding to the provider. This applies with and without a provider. Existing argument validation stays first. DHCP keeps its existing earlier steps, as Q-03 describes. |
| R-08 | For a supported action, keep the existing routing in `NetworkElevation.Route`. `INetworkElevationProvider.SupportedOperations` and `ElevatedNetworkProvider.SupportedOperations` keep their name, type and protocol meaning: the operations the provider is allowed to forward. They no longer influence `GetActionSupport()`. A capabilities-only provider still cannot run DHCP or DNS actions; a supported action then returns `NeedsElevation`. |
| R-09 | macOS release without a provider, or with an enabled provider that does not forward `ReleaseDhcp`: when `/usr/sbin/ipconfig` exists, return `NeedsElevation` with `macOS DHCP release requires Vestigium.Helpers.Network.Elevated. Attach it and run 'enable' to elevate.` With a disabled provider, keep the existing disabled-provider message. With an enabled provider, forward the existing `DhcpActionElevationRequest`. Helpers.Network itself still starts no process on macOS. When the helper receives any of the five actions, the already published Elevated 1.7.0 helper keeps its existing platform checks and returns its existing results; the new library stops forwarding unsupported actions before they reach it. |

### 3.4 Tests and Release

| ID | Requirement |
|---|---|
| R-10 | Add the tests in `PR24b -- TestSuite.md`. Service detection is behind internal injectable probes, so every platform's rules run on every system. |
| R-11 | Publish `Vestigium.Helpers.Network` 2.11.0. Do not change or republish `Vestigium.Helpers.Network.Elevated`; it and its host stay 1.7.0. Keep every public member, name, type and position. |

### 3.5 Versions and Release Notes

| Package | Current | After PR24 | Reason |
|---|---|---|---|
| `Vestigium.Helpers.Network` | 2.10.0 | 2.11.0 | Minor bump, as for the previous Helpers.Network slices, so Suite can depend on a published version that contains the fixes and the additive inventory fields. |
| `Vestigium.Helpers.Network.Elevated` | 1.7.0 | 1.7.0, unchanged | The whole fix is in Helpers.Network, in the application process, before a request is forwarded. No protocol message, operation number, public API or internal member used by the published helper changes. `SupportedOperations` keeps its protocol meaning. Elevated 1.7.0 depends on `Vestigium.Helpers.Network` 2.9.0 or later, with no upper limit, so NuGet resolves it with 2.11.0. Republishing is not needed. |
| `Vestigium.Helpers.Network.Elevated.Host` | 1.7.0 | 1.7.0, unchanged | It ships inside the Elevated package and does not change. |

If implementation shows that the helper itself must change, stop and record the reason in this document before changing the Elevated version.

`PackageReleaseNotes` for `Vestigium.Helpers.Network` 2.11.0:

> PR24 (2.11.0): GetActionSupport reports the DHCP and DNS actions that the operating system and its running services actually support, whether or not an elevation provider is attached. Unsupported actions return NotSupported before any privilege check. On Windows, the new DhcpInfo.LeaseRenewed reports the start of the current DHCP lease period from the registry LeaseObtainedTime, and DhcpInfo.LeaseExpires continues to report the registry LeaseTerminatesTime. The existing DhcpInfo.LeaseObtained is retained for compatibility and, on Windows, contains the same value as LeaseRenewed; it is not the first-acquisition time shown by ipconfig /all. Also fixes the Windows adapter metric and DNS cache listing, adds an ipconfig-style adapter list, and adds the node type, WINS proxy and per-adapter DNS suffix search list.

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2027-01-01 | Decided | User | Fix action support in the library now. | Wrong data is fixed now. Fix the library, not the executable. |
| Q-02 | 2027-01-01 | Resolved | Design | Report macOS DHCP release as supported when `/usr/sbin/ipconfig` exists, even without a provider. An execution without the provider returns `NeedsElevation`. | The platform can perform the action. Only the rights and the provider that runs it are missing. |
| Q-03 | 2027-01-01 | Resolved | Design | DHCP execution keeps its current first steps: validate the name, find the adapter, and return `NotApplicable` when DHCP is disabled. Then check platform support, before elevation routing. | This keeps existing argument, lookup and per-adapter results. |
| Q-04 | 2027-01-01 | Resolved | Design | Linux DNS cache listing requires both the systemd-resolved D-Bus name and the monitor socket. | A leftover socket without a running service cannot list the cache. |
| Q-05 | 2027-01-01 | Resolved | Design | Helpers.Network 2.11.0; Elevated remains 1.7.0. | Section 3.5. |
| Q-06 | 2027-01-01 | Superseded by Q-07 | User | On Windows, NetworkAdapter lease obtained must match ipconfig: use GetAdaptersInfo IP_ADAPTER_INFO.LeaseObtained, falling back to the registry only when unavailable. Add DhcpInfo.LeaseRenewed from the registry LeaseObtainedTime. Lease expires stays as it is. | The retest PC showed that the registry holds the last renewal, while ipconfig keeps the original acquisition time (section 11.4). |
| Q-07 | 2027-01-01 | Decided | User | "lets put Lease Renewed and Lease Expires in PR24 and Back Log Lease Obtained and Last Reboot" (8:30 PM ET). PR24 provides Lease renewed and Lease expires from the registry. The ipconfig-equivalent Lease obtained and Last reboot go to the central backlog as BL-027 and BL-028. | GetAdaptersInfo returns the same lease times as the registry and WMI; no documented API exposes the first acquisition in the current session (section 11.4). |

### 4.1 Compatibility

- No existing public member changes its name, type or position.
- Callers with a provider attached now receive false for actions the platform cannot perform.
- Callers on macOS without a provider receive true for DHCP release when `/usr/sbin/ipconfig` exists.
- Windows results do not change, because Windows already reports all five actions as supported.

## 5. Test Cases

See `PR24b -- TestSuite.md`.

## 6. Affected Documents

See `PR24c -- Documentation.md`.

## 7. Out of scope

- Any change now to Vestigium.Suite, including Suite pull request #88. The follow-up is PR24.07.
- The first DHCP acquisition in the current session, which `ipconfig /all` shows as "Lease Obtained" (central backlog BL-027), and the system last reboot time (central backlog BL-028).
- Adding new DHCP or DNS actions, adding register DNS to Linux or macOS, or adding a DNS cache listing to macOS.
- Other elevated operations, such as ICMP, trace, path MTU and pathping.
- Changing the elevated protocol or `ElevatedNetworkProvider`.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR23, merged into `main` as `1f09ec3`. The numbering is per project: `_Network/PushRelease/Completed` ends at PR23, and neither `Active` nor `Completed` contains PR24.

The documentation is on `documentation/PR24-Accurate-Action-Support`, from `main` at `1f09ec3`. The implementation is on `feature/PR24-Accurate-Action-Support`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR24.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR24.02 | Vestigium.Helpers.Network | Add internal injectable detection probes and make each platform's support describe the true platform and service capability, including macOS DHCP release (R-02 to R-06). |
| PR24.03 | Vestigium.Helpers.Network | Stop merging the attached provider's `SupportedOperations` into `GetActionSupport`, and return `NotSupported` from action calls before privilege routing (R-01, R-07 to R-09). |
| PR24.04 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR24 tests, update existing tests, and run the relevant test projects on Windows, Linux and macOS (R-10). |
| PR24.05 | Vestigium.Helpers.Network | Set version 2.11.0 and update release notes, README and living documents (R-11). |
| PR24.06 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.11.0 with vNugetPub. Restore `Active/Placeholder.md` when the slice is moved to `Completed`. |
| PR24.07 | Vestigium.Suite | After PR24 is published, update Vestigium.Suite, including Nic PR01 (vIpConfig, Suite pull request #88), to Helpers.Network 2.11.0 and remove the vIpConfig executable workaround. Keep Elevated 1.7.0. |

## 9. Slices

- [x] `PR24a -- Implementation.md` — the change
- [x] `PR24b -- TestSuite.md` — what proves it
- [x] `PR24c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR24: Accurate Action Support. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Widened to Accurate Action Support and Adapter Inventory: Windows lease obtained, adapter metric, adapter list, DNS cache WMI namespace, and the missing ipconfig /all fields. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Recorded the retest PC lease readout and set the source of the original lease acquisition; added DhcpInfo.LeaseRenewed. |
| 4 | 1 Jan 2027 | Nathaniel Wilkinson | Removed the GetAdaptersInfo lease change; PR24 provides Lease renewed and Lease expires from the registry. Lease obtained (ipconfig-equivalent) and Last reboot moved to the backlog. |


## 11. Adapter Inventory (added 1 Jan 2027)

The Windows retest of Nic PR01 (vIpConfig, Suite pull request #88) found wrong adapter data from Helpers.Network 2.10.0. Wrong data is fixed in the library. PR24 therefore also fixes the adapter inventory and adds the `ipconfig /all` fields the library does not expose yet. The title becomes **Accurate Action Support and Adapter Inventory**.

### 11.1 Findings

| Finding | 2.10.0 behavior | Cause | Owner |
|---|---|---|---|
| Lease times | vIpConfig shows `2027-01-01 05:40:14` under "Lease obtained"; `ipconfig /all` shows Thursday, December 24, 2026 5:40:13 PM. Lease expires matches `ipconfig /all`. | The library reads and converts the registry correctly. The registry `LeaseObtainedTime` is the start of the current lease period (the last renewal), while `ipconfig /all` shows the first acquisition in the current session. See section 11.4. | Library: expose the value as Lease renewed (R-13). The ipconfig-equivalent value is backlog BL-027. |
| Adapter metric | `-` on every Windows adapter. | `ReadInterfaceWindows` reads only the registry value `InterfaceMetric`, which Windows writes only when the metric is set by hand. An automatic metric is not stored there. The effective metric is `MIB_IPINTERFACE_ROW.Metric` from `GetIpInterfaceEntry`, which the route tables already read in `NetworkWindowsTables.ReadWindowsInterfaceMetric`. | Library. |
| Adapter list | 31 adapters, including NDIS filter interfaces (WFP Native MAC Layer LightWeight Filter, QoS Packet Scheduler, and similar), WAN Miniports and kernel debug adapters. `ipconfig /all` lists the real adapters only. | `NetworkInventoryEngine.Capture` returns every `NetworkInterface.GetAllNetworkInterfaces()` row and removes only down adapters when `IncludeDown` is false. It does not separate filter and miniport interfaces. | Library. |
| DNS cache listing | `/displaydns` fails on Windows with `% Invalid parameter`. | `WindowsNetworkActions` opens the WMI scope `@"\.\rootStandardCimv2"`, which is not a valid namespace. The namespace is `\\.\root\StandardCimv2`. `ReadWindowsDnsCache`, `RegisterWindowsDns` and the WMI part of `FlushWindowsDnsCache` use the same wrong scope. Flush still works because it falls back to `DnsFlushResolverCache`. | Library. Not caused by the slash: `/all` was parsed and ran. |

### 11.2 Requirements

| ID | Requirement |
|---|---|
| R-12 | On Windows, `NetworkAdapter.Ipv4Metric` is the effective IPv4 interface metric, the same value `Get-NetIPInterface` and the route tables report. Read `InterfaceMetric` from the registry when it is set; otherwise read `MIB_IPINTERFACE_ROW.Metric` with `GetIpInterfaceEntry` for the adapter's interface index. `Ipv4MetricIsAutomatic` stays true when the registry has no manual metric. Linux keeps `null` for the adapter metric, as Nic PR01 shows `-` there. |
| R-13 | On Windows, add `DhcpInfo.LeaseRenewed` (`DateTimeOffset?`) from the registry `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\<InterfaceGuid>\LeaseObtainedTime`: the last renewal, or the initial grant if the lease has not been renewed. `DhcpInfo.LeaseExpires` stays the registry `LeaseTerminatesTime`. Both match the registry and WMI `Win32_NetworkAdapterConfiguration.DHCPLeaseObtained` and `DHCPLeaseExpires` within 1 second. A missing or unreadable value is `null`. Times are UTC `DateTimeOffset`; the caller converts to local time. Retain the existing `DhcpInfo.LeaseObtained` for compatibility, with unchanged values and an accurate description (section 11.4). On Linux and macOS, existing lease values stay unchanged, and `LeaseRenewed` exposes the same existing lease-start value. |
| R-14 | Add `NetworkAdapterQuery.IpConfigView` (default `false`). When true, `GetAdapters` returns the adapters `ipconfig /all` lists: physical and virtual adapters that are bound to TCP/IP, including loopback and disconnected adapters, and excluding NDIS lightweight filter interfaces, WAN Miniport interfaces, the kernel debug network adapter and other hidden interfaces. The default stays `false`, so existing callers, including vRoute, vPing and NicIQ, keep the current list. On Linux and macOS the option returns the same list as today. Detect hidden interfaces on Windows from the adapter class registry (`Characteristics` and the component id), not from the adapter name. |
| R-15 | Fix the WMI namespace in `WindowsNetworkActions` to `\\.\root\StandardCimv2` for the DNS cache listing, DNS registration and the WMI flush. `GetDnsCacheAsync` on Windows returns the cache entries in normal mode. |
| R-16 | Expose the `ipconfig /all` fields that are missing, as new optional members appended to the existing records, so existing positional construction keeps working: |

| Field | Where | 2.10.0 |
|---|---|---|
| Host name | `WorkstationNetwork.HostName` | Available. |
| Primary DNS suffix | `WorkstationNetwork.DomainName` | Available. |
| Node type | `NetworkHelper.GetNetBiosStats().NodeType` returns `B-node`, `P-node`, `M-node` or `H-node` on Windows. | Available through the NetBIOS API. PR24 adds `WorkstationNetwork.NodeType` with the `ipconfig` words: Broadcast, Peer-Peer, Mixed, Hybrid. `null` outside Windows. |
| IP routing enabled | `WorkstationNetwork.Stack.IpEnableRouter` | Available. |
| WINS proxy enabled | Not exposed. | Add `WorkstationNetwork.WinsProxyEnabled` (`bool?`), from `HKLM\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\EnableProxy`. `null` outside Windows. |
| DNS suffix search list | `WorkstationNetwork.DnsSuffixSearchList` | Available. |
| Connection-specific DNS suffix | `NetworkAdapter.DnsSuffix` | Available. |
| Connection-specific DNS suffix search list | Not exposed per adapter. | Add `NetworkAdapter.DnsSuffixSearchList` (`IReadOnlyList<string>`): the adapter's `SearchList` if set, otherwise its `DhcpDomainSearchList`, split on commas or spaces. Empty when none. |
| Media state | `NetworkAdapter.Status` | Available. The caller shows "Media disconnected" when the status is Down. |
| NetBIOS over Tcpip | `NetworkAdapter.NetbiosOverTcp` | Available. |
| Autoconfiguration enabled | `NetworkAdapter.Ipv4AutoconfigEnabled` | Available. |
| DHCP enabled, DHCP server, lease expires, DNS servers, gateways, physical address | Existing members | Available, subject to R-13. |
| Lease obtained, as shown by `ipconfig /all` | Not exposed. | Not added in PR24; central backlog BL-027. |
| Lease renewed | Not exposed. | Add `DhcpInfo.LeaseRenewed` (`DateTimeOffset?`) from the registry `LeaseObtainedTime` (R-13). |

New members are additive. Helpers.Network 2.11.0 still covers them. Elevated stays 1.7.0 because no elevated protocol or API changes.

The library defines no slash-named actions or options, so the decision to remove slash switches does not change the library.

### 11.3 Suite follow-up (not part of this documentation change)

After 2.11.0 is published, Nic PR01 on Suite pull request #88: remove the action-support workaround; request `IpConfigView: true`; show the new fields; render `--all` as a Field | Value table per adapter in `ipconfig /all` order, with "Lease renewed" where the current vIpConfig shows "Lease obtained", then "Lease expires" right after it, with one row per value for addresses, DNS servers and gateways; keep xlsx and csv flat, one row per adapter, and JSON nested; replace the slash switches with `--all`, `--display-dns`, `--flush-dns`, `--release`, `--renew` and `--register-dns`, and remove `AllowSlashSwitches`; give the export adapter sheet a distinct name so the workbook does not contain `Adapters` and `Adapters (2)`; write `-` for a missing MTU in CSV.

This supersedes the earlier plan to show "Lease obtained" followed by "Lease renewed" and "Lease expires". vIpConfig `--all` shows "Lease renewed" and then "Lease expires", and does not show a value labeled "Lease obtained" until BL-027 is done. The flat xlsx/csv export replaces its "Lease obtained" column with "Lease renewed", followed by "Lease expires". The nested JSON replaces `leaseObtained` with `leaseRenewed`, followed by `leaseExpires`. Update the vIpConfig help, DesignSpec and Requirements accordingly. A missing value shows `-`. Add tests for the labels, order and exports.

### 11.4 Lease Time Evidence and Source (1 Jan 2027)

The user ran read-only checks on the retest PC for adapter A8000_NETGEAR. Registry values are under `HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\<InterfaceGuid>`. All local times below are ET (UTC-5).

| Value | Raw | Local time |
|---|---|---|
| Registry `LeaseObtainedTime` | 1798800014 | 2027-01-01 05:40:14 |
| Registry `LeaseTerminatesTime` | 1799059214 | 2027-01-04 05:40:14 |
| Registry `T1` | 1798929614 | 2027-01-02 17:40:14 |
| Registry `T2` | 1799026814 | 2027-01-03 20:40:14 |
| Registry `Lease` | 259200 seconds (3 days) | — |
| `GetAdaptersInfo` `IP_ADAPTER_INFO.LeaseObtained` (struct size 704) | — | 2027-01-01 05:40:14 |
| `GetAdaptersInfo` `IP_ADAPTER_INFO.LeaseExpires` | — | 2027-01-04 05:40:14 |
| WMI `Win32_NetworkAdapterConfiguration.DHCPLeaseObtained` | — | Same as registry `LeaseObtainedTime` |
| WMI `Win32_NetworkAdapterConfiguration.DHCPLeaseExpires` | — | Same as registry `LeaseTerminatesTime` |
| `ipconfig /all` Lease Obtained | — | Thursday, December 24, 2026 5:40:13 PM |
| `ipconfig /all` Lease Expires | — | Monday, January 4, 2027 5:40:14 AM |
| `LastBootUpTime` | — | December 24, 2026 5:39:56 PM |
| DHCP-Client/Admin log, first event | — | December 24, 2026 5:40:13 PM |

`LeaseTerminatesTime` minus `LeaseObtainedTime` is exactly 259200 seconds, and `T1` and `T2` are one half and seven eighths of the lease after `LeaseObtainedTime`. The registry value is the start of the current lease period. The library already converts it correctly; this is not a time-zone error. `GetAdaptersInfo`, the registry and WMI return the same lease times, so PR24 keeps reading the registry and adds no `GetAdaptersInfo` code.

**Why the ipconfig "Lease Obtained" is not exposed:** `ipconfig /all` shows the first acquisition in the current session, kept across renewals. On the retest PC it was 17 seconds after the last boot. The DHCP client service holds that time in memory, and there is no documented API for it. The DHCP-Client/Admin log on that PC contained only SSID events (50065 and 50067), no lease events. Exposing an equivalent value is central backlog BL-027.

**Existing `DhcpInfo.LeaseObtained`:** kept, because it is a public positional member of a published record. Removing or repurposing it would break existing callers, including the published Elevated package. New code, including vIpConfig, uses `LeaseRenewed`. Its XML comment must say: on Windows, this is the registry `LeaseObtainedTime`, the start of the current DHCP lease period, and it equals `LeaseRenewed`; it is retained for compatibility and is not the first-acquisition time that `ipconfig /all` shows as "Lease Obtained". Linux and macOS retain their existing meaning. Do not mark it `[Obsolete]` in PR24, so existing callers do not get new warnings.
