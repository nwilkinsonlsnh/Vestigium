# PR24a — Accurate Action Support and Adapter Inventory — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR24-IMP
**Version:** 1
**Status:** Draft
**Date:** 1 January 2027
**Companions:** `PR24 -- Requirements.md`, `PR24b -- TestSuite.md`, `PR24c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## Change

The library reports action support from the operating system and its services only. The attached elevation provider decides how an action gets the rights it needs.

## 1. Parts

| Part | Project | Description |
|---|---|---|
| PR24.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR24.02 | Vestigium.Helpers.Network | Add internal injectable detection probes and make each platform's support describe the true platform and service capability, including macOS DHCP release (R-02 to R-06). |
| PR24.03 | Vestigium.Helpers.Network | Stop merging the attached provider's `SupportedOperations` into `GetActionSupport`, and return `NotSupported` from action calls before privilege routing (R-01, R-07 to R-09). |
| PR24.04 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR24 tests, update existing tests, and run the relevant test projects on Windows, Linux and macOS (R-10). |
| PR24.05 | Vestigium.Helpers.Network | Set version 2.11.0 and update release notes, README and living documents (R-11). |
| PR24.06 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.11.0 with vNugetPub. Restore `Active/Placeholder.md` when the slice is moved to `Completed`. |
| PR24.07 | Vestigium.Suite | After PR24 is published, update Vestigium.Suite, including Nic PR01 (vIpConfig, Suite pull request #88), to Helpers.Network 2.11.0 and remove the vIpConfig executable workaround. Keep Elevated 1.7.0. |

## Technical detail

### 2. Detection Probes (PR24.02)

- Add an internal interface `IActionSupportProbe` with `bool IsServiceAvailable(string serviceName)` and `bool FileExists(string path)`.
- The default probe calls `LinuxDBus.IsServiceAvailable` and `File.Exists`. Reuse the service names already defined in `LinuxDBus` by making those constants internal.
- Give `LinuxNetworkActions` an internal constructor that takes the probe. Keep the existing parameterless constructor and `Instance`. `GetSupport` reads the probe once per service per call.
- Give `MacNetworkActions` an internal file probe for `/usr/sbin/ipconfig`, defaulting to `File.Exists`.
- On a test host that is not Linux or macOS, the fake probes must be used without the operating-system guard preventing the fake result. Keep the existing runtime guards on the real probes and on actual execution.
- Keep probes internal. Do not add public API.

### 3. Support and Execution (PR24.03)

- Change `NetworkActionsEngine.GetActionSupport()` to return `NetworkActionsEngine.Current.GetSupport()`.
- Add an internal helper that selects the flag and reason for one `NetworkOperation` from `NetworkActionSupport`.
- In each of the five engine methods, after the existing validation described in Q-03, return `NotSupported` when that action is unsupported. Do this before `NetworkElevation.Route`.
- The existing fake platform in `PR15AdaptersActionsElevationTests` returns all five as supported, so supported routing tests keep working. Any existing test that attaches a fake provider over the real platform must expect the real platform result.
- Remove the provider condition from `RegisterDnsAsync`:
  `!platform.SupportsInProcess(NetworkOperation.RegisterDns) && !(NetworkElevation.Current?.SupportedOperations.Contains(NetworkOperation.RegisterDns) ?? false)`.
- Add a small internal adapter-lookup seam for the two DHCP engine methods, defaulting to `NetworkInventoryEngine.CaptureOne`, for the tests in PR24b section 2.1.
- Leave `MacNetworkActions.SupportsInProcess(NetworkOperation.ReleaseDhcp)` false, so an enabled provider still runs the fixed macOS command when the process is already root.
- Change `MacNetworkActions.ReleaseDhcpAsync` to return `NeedsElevation` when the fixed command exists and `NotSupported` when it does not. It still starts no process.
- Make Linux `GetDnsCacheAsync` use the same support condition as `GetSupport`, including the systemd-resolved D-Bus check.
- Do not edit `Vestigium.Helpers.Network.Elevated` or its host. If the elevated helper process calls back into `NetworkHelper` for flush, cache listing or registration, it uses the copy of Helpers.Network bundled with the existing helper. The caller-side check prevents those unsupported requests from being sent.

### 4. Suite Follow-up (PR24.07)

Only after `Vestigium.Helpers.Network` 2.11.0 is published:
- Set `VestigiumNetworkVersion` to 2.11.0 and update the exact-version tests. Keep `VestigiumNetworkElevatedVersion` at 1.7.0.
- In Nic PR01 (vIpConfig, Vestigium.Suite pull request #88), remove `KnownUnsupported` and `ProcessRunning` from `IpConfigCommand.cs` and remove `IsLive` from `IIpConfigClient` and its implementations.
- Rename or update the vIpConfig tests that exercise support, and remove the workaround note from the vIpConfig `DesignSpec-Rev-1a.md`.
- vIpConfig continues to print `% Not supported on <OS>: <reason>` before the privilege check, using only `GetActionSupport()`.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |


## 5. Adapter Inventory (PR24)

- R-12: in `NetworkInventoryWindows.ReadInterfaceWindows`, when `InterfaceMetric` is absent, read the effective metric with `GetIpInterfaceEntry` for the adapter index, reusing the route-table reader.
- R-13: add an internal Windows lease reader with two injectable sources: `GetAdaptersInfo` and the registry. Call `GetAdaptersInfo` once per inventory snapshot (and once for a single-adapter lookup), handle `ERROR_BUFFER_OVERFLOW` (111) by reallocating, treat `ERROR_NO_DATA` (232) as an empty list, and free the buffer in `finally`. Match `IP_ADAPTER_INFO.AdapterName` to `NetworkInterface.Id` case-insensitively, ignoring surrounding braces; do not match by interface index, which can change.
- R-13 interop: use sequential layout. `IP_ADAPTER_INFO` times are 8-byte `time_t` in a 64-bit process and 4-byte `time_t` in a 32-bit process ([IP_ADAPTER_INFO remarks](https://learn.microsoft.com/en-us/windows/win32/api/iptypes/ns-iptypes-ip_adapter_info)). On x64, `AdapterName` is at offset 12, `DhcpEnabled` at 424 and `LeaseObtained` at 648; on x86 they are at 8, 420 and 612. Convert a valid positive value with `DateTimeOffset.FromUnixTimeSeconds`.
- R-13 selection: use the API value when the call succeeds, the adapter is present, `DhcpEnabled` is nonzero and `LeaseObtained` is a positive, convertible `time_t`. Otherwise use the registry `LeaseObtainedTime`. If neither is available, return `null`. Do not fall back when the API value is valid but differs from the registry.
- R-13 renewal and expiry: add `public DateTimeOffset? LeaseRenewed { get; init; }` to the body of `DhcpInfo`, preserving its existing constructor and `Deconstruct` method for compiled callers, including the published Elevated package. On Windows set it from the registry `LeaseObtainedTime` on every read, independently of the API. Before the first renewal, that registry value is the initial grant; document this in the XML comment. It is `null` when the registry value is missing and on Linux and macOS. Keep `LeaseExpires` from the registry `LeaseTerminatesTime`. Read the API and registry independently, so a missing or unreadable registry key does not discard a valid API value. Registry values are Unix seconds; the recorded values converted correctly.
- R-14: add `IpConfigView` to `NetworkAdapterQuery` and filter hidden, filter and miniport interfaces in `NetworkInventoryEngine.Capture` only when it is set.
- R-15: change `@"\.\rootStandardCimv2"` to `@"\\.\root\StandardCimv2"` in the three WMI scopes of `WindowsNetworkActions.cs`, and check `NetworkWindowsTables.cs` line 428, which uses the same text.
- R-16: append `NodeType` and `WinsProxyEnabled` to `WorkstationNetwork`, and `DnsSuffixSearchList` to `NetworkAdapter`.
