# PR24 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR24 — Accurate Action Support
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
| `Vestigium.Helpers.Network` | 2.10.0 | 2.11.0 | Minor bump, as for the previous Helpers.Network slices, so Suite can depend on a published version that contains the fix. The public API stays the same. |
| `Vestigium.Helpers.Network.Elevated` | 1.7.0 | 1.7.0, unchanged | The whole fix is in Helpers.Network, in the application process, before a request is forwarded. No protocol message, operation number, public API or internal member used by the published helper changes. `SupportedOperations` keeps its protocol meaning. Elevated 1.7.0 depends on `Vestigium.Helpers.Network` 2.9.0 or later, with no upper limit, so NuGet resolves it with 2.11.0. Republishing is not needed. |
| `Vestigium.Helpers.Network.Elevated.Host` | 1.7.0 | 1.7.0, unchanged | It ships inside the Elevated package and does not change. |

If implementation shows that the helper itself must change, stop and record the reason in this document before changing the Elevated version.

`PackageReleaseNotes` for `Vestigium.Helpers.Network` 2.11.0:

> PR24 (2.11.0): GetActionSupport reports the DHCP and DNS actions that the operating system and its running services actually support, whether or not an elevation provider is attached. Unsupported actions return NotSupported before any privilege check.

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2027-01-01 | Decided | User | Fix action support in the library now. | Wrong data is fixed now. Fix the library, not the executable. |
| Q-02 | 2027-01-01 | Resolved | Design | Report macOS DHCP release as supported when `/usr/sbin/ipconfig` exists, even without a provider. An execution without the provider returns `NeedsElevation`. | The platform can perform the action. Only the rights and the provider that runs it are missing. |
| Q-03 | 2027-01-01 | Resolved | Design | DHCP execution keeps its current first steps: validate the name, find the adapter, and return `NotApplicable` when DHCP is disabled. Then check platform support, before elevation routing. | This keeps existing argument, lookup and per-adapter results. |
| Q-04 | 2027-01-01 | Resolved | Design | Linux DNS cache listing requires both the systemd-resolved D-Bus name and the monitor socket. | A leftover socket without a running service cannot list the cache. |
| Q-05 | 2027-01-01 | Resolved | Design | Helpers.Network 2.11.0; Elevated remains 1.7.0. | Section 3.5. |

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
