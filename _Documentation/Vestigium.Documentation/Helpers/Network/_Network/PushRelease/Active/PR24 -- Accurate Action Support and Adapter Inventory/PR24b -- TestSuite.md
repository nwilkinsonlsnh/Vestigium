# PR24b — Accurate Action Support and Adapter Inventory — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR24-TEST
**Version:** 1
**Status:** Draft
**Date:** 1 January 2027
**Companions:** `PR24 -- Requirements.md`, `PR24a -- Implementation.md`, `PR24c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

Verification of the PR24 changes. The cases map to section 3 of `PR24 -- Requirements.md`.

## Coverage

### 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR24ActionSupportTests.cs`. Install each platform with `NetworkActionsEngine.UseForTests` and fake detection probes, so Windows, Linux and macOS rules run on every system.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets `PR24ElevatedActionSupportTests.cs`, using the real `ElevatedNetworkProvider` without starting a helper.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` runs its existing Windows regression tests. Build on Linux with `-p:EnableWindowsTargeting=true`.
- Use the existing `SharedNetworkStateCollection` and restore attached providers and platform overrides after each test.
- Run each test project on its own, never the whole solution.
- New test names start with `PR24_` and the case number.
- No test releases or renews a real DHCP lease, flushes a real DNS cache, registers DNS, or starts or stops a system service.

### 2. Cases

For U-01 to U-08, repeat every case in these states and assert that the complete `NetworkActionSupport`, including every reason, is equal: no provider; fake provider attached and disabled; fake provider attached and enabled with all five actions; fake provider attached with no operations. After disposing the provider, assert that the result is still equal.

| ID | Requirement | Case | Expected |
|---|---|---|---|
| U-01 | R-01, R-02, R-04 | Windows platform. | All five true; all reasons null. |
| U-02 | R-01 to R-04, R-10 | Linux with fake probes for all 16 combinations of NetworkManager, systemd-networkd, systemd-resolved and the monitor socket. | Release and renew are true when either DHCP service is present; otherwise false with `Neither NetworkManager nor systemd-networkd is running.` Flush is true only with systemd-resolved. Cache listing is true only with systemd-resolved and the monitor socket. Register DNS is always false. Every reason matches section 3.2. |
| U-03 | R-03, R-04 | Linux with no system bus or a failing D-Bus connection, using a fake probe. | Every service-dependent action is false; no exception escapes. |
| U-04 | R-04 | Record the names and paths requested by the Linux platform. | Only `org.freedesktop.NetworkManager`, `org.freedesktop.network1`, `org.freedesktop.resolve1` and `/run/systemd/resolve/io.systemd.Resolve.Monitor` are queried. Each service is queried once per `GetActionSupport()` call. |
| U-05 | R-01, R-02, R-05 | macOS with a fake file probe: `/usr/sbin/ipconfig` present and absent. | Present: release true. Absent: release false with `/usr/sbin/ipconfig is not available.` Renew and flush true. Cache listing and register DNS false, with their reasons. No process starts. |
| U-06 | R-01, R-02 | Unsupported operating system. | All five false with `Unsupported OS.` |
| U-07 | R-03 | Change a fake Linux probe between two calls, starting and then stopping services. | Each call returns the current state. |
| U-08 | R-01, R-03 | Use `NetworkElevation.UseElevationForTests` with true and false, with and without a provider. | Support does not change. The provider's execute method is never called by `GetActionSupport()`. |
| U-09 | R-06, R-07 | Call each unsupported action on Linux, macOS and an unsupported OS, with no provider, a disabled provider and an enabled provider. For DHCP, use the adapter lookup described in section 2.1. | `NotSupported` with the same reason as `GetActionSupport()`. The provider receives no request. |
| U-10 | R-07, R-08 | Supported actions on a fake platform with a disabled provider, then an enabled provider. | Disabled: `NeedsElevation` and no provider call. Enabled, not elevated: the provider is called once. |
| U-11 | R-08 | Windows-style DNS cache read with a disabled provider, and a Linux-style refused read. | Windows-style read succeeds directly. The refused read returns `NeedsElevation` when disabled and goes to the provider when enabled. |
| U-12 | R-05, R-09 | macOS release with `/usr/sbin/ipconfig` present: no provider; enabled provider without `ReleaseDhcp`; disabled provider; enabled provider with `ReleaseDhcp`. Then repeat with the file absent. | First two: `NeedsElevation` naming `Vestigium.Helpers.Network.Elevated`. Disabled: existing privileged-mode message. Enabled: forwarded. Absent: `NotSupported`. No process starts. |
| U-13 | R-01, R-08 | Real `ElevatedNetworkProvider`, not started, attached over fake Linux and macOS platforms; compare with no provider. Also attach a real provider started with `ElevationOptions.IsElevatedOverride` returning true, and confirm support still does not change. | The same support in every state. `SupportedOperations` still contains the protocol allow-list. |
| U-14 | R-08, R-09 | Run the existing Elevated dispatcher tests for the five actions using their existing fakes, and check the protocol allow-list. | Existing protocol and macOS command behavior remain. Unsupported registers on Linux and macOS still return `NotSupported` from the platform. |
| U-15 | R-04 | Live `NetworkHelper.GetActionSupport()` on the system running the tests, then with a fake provider attached. | Both results are equal. On Linux, flush matches whether `org.freedesktop.resolve1` owns its D-Bus name. Outside Windows, register DNS is false. On macOS, cache listing is false. |
| U-16 | R-11 | Pack `Vestigium.Helpers.Network` locally and run the Elevated tests against the library built from source. | The package is version 2.11.0, MIT, with the release notes. Elevated and its host remain 1.7.0. |

### 2.1 DHCP Execution Tests

`ReleaseDhcpAsync` and `RenewDhcpAsync` look up a real adapter by name before checking support. Add a small internal adapter-lookup seam, similar to `NetworkActionsEngine.UseForTests`, so DHCP execution cases use a fake adapter and run identically on every system. Test both DHCP enabled and DHCP disabled. The production lookup remains `NetworkInventoryEngine.CaptureOne`.

### 3. Existing Tests to Update

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests/PR15AdaptersActionsElevationTests.cs`: `PR15_U50_GetActionSupport_matches_running_system_and_provider` currently asserts that attaching a provider makes `ReleaseDhcp` true. Change it to assert that attaching the provider leaves the whole result unchanged.
- Version assertions in `PR15AdaptersActionsElevationTests.cs`, `PR16PathMtuTests.cs`, `PR23LinkSpeedTests.cs` and the Elevated tests `PR01PlatformAndSessionTests.cs`, `PR17PathpingForwardingTests.cs`, `PR18PathpingProgressTests.cs`, `PR19PathpingSamplesElevationTests.cs` and `PR20PathpingStartElevationTests.cs`.
- Any existing test that expects macOS release without a provider to return `NotSupported`.

### 4. Manual Checks

| ID | Check | Expected |
|---|---|---|
| M-01 | On Linux without systemd-resolved, NetworkManager or systemd-networkd, call `GetActionSupport()` before and after attaching `ElevatedNetworkProvider`. | All five false in both calls. |
| M-02 | On Linux with those services running, compare with `busctl --system list` and `ls /run/systemd/resolve/io.systemd.Resolve.Monitor`. | Support matches the services. Register DNS is false. |
| M-03 | On Windows, call `GetActionSupport()` with and without the provider. | All five true. |
| M-04 | On macOS, call `GetActionSupport()` with and without the provider. | Release, renew and flush are true; cache listing and register DNS are false, in both calls. |
| M-05 | In the Suite follow-up, run vIpConfig `/registerdns` on Linux in normal mode after removing the workaround. | `% Not supported on Linux: Dynamic DNS registration is not supported on Linux.`, with exit code 1. |

## 5. Not covered

Starting and stopping real system services. Suite display is checked in the Suite follow-up.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |


## Adapter Inventory Tests

| Case | Check |
|---|---|
| PR24_U30 | Windows: an adapter with an automatic metric returns the effective metric from `GetIpInterfaceEntry`, not null. A manual `InterfaceMetric` is returned as set. |
| PR24_U31 | Windows live: lease obtained and lease expires match `ipconfig /all` within one second. |
| PR24_U32 | `ReadLeaseTime` converts a Unix-seconds DWORD to the UTC instant, including a value above 2^31 if the registry returns it as a negative int or as a long. |
| PR24_U33 | `IpConfigView: true` excludes NDIS filter interfaces, WAN Miniports and the kernel debug adapter, and keeps loopback and disconnected adapters. `IpConfigView: false` returns the full list. |
| PR24_U34 | Windows live: `GetDnsCacheAsync` succeeds in normal mode and does not return `% Invalid parameter`. |
| PR24_U35 | Node type maps 1, 2, 4 and 8 to Broadcast, Peer-Peer, Mixed and Hybrid; null outside Windows. |
| PR24_U36 | WINS proxy enabled follows `EnableProxy`; null outside Windows. |
| PR24_U37 | Per-adapter DNS suffix search list reads the adapter search list, falls back to the DHCP search list, and is empty when neither exists. |
