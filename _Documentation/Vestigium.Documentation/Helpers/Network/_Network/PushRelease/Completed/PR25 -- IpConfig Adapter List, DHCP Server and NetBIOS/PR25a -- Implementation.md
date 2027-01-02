# PR25a — IpConfig Adapter List, DHCP Server and NetBIOS — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR25-IMP
**Version:** 1
**Status:** Draft
**Date:** 2 January 2027
**Companions:** `PR25 -- Requirements.md`, `PR25b -- TestSuite.md`, `PR25c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## Change

The library selects the Windows ipconfig adapter list, without loopback, from native interface and IP-binding data, finds the DHCP server from documented fallback sources, and reports the effective NetBIOS state.

## 1. Parts

| Part | Project | Description |
|---|---|---|
| PR25.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. The read-only probe has been run on the retest PC and this documentation records its results. |
| PR25.02 | Vestigium.Helpers.Network | Add the internal Windows snapshot of `GetIfTable2` and `GetAdaptersAddresses`, and apply the `IpConfigView` rules (R-01 to R-04). |
| PR25.03 | Vestigium.Helpers.Network | Add the DHCP server fallbacks and resolve the effective NetBIOS state (R-05 to R-07). |
| PR25.04 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR25 tests, update existing tests, and run the relevant test projects on Windows, Linux and macOS (R-08, R-09). |
| PR25.05 | Vestigium.Helpers.Network | Set version 2.12.0 and update release notes, README and living documents (R-10). |
| PR25.06 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.12.0 with vNugetPub. Restore `Active/Placeholder.md` when the slice is moved to `Completed`. |
| PR25.07 | Vestigium.Suite | After PR25 is published, update Nic PR01 (vIpConfig, Suite pull request #88) to Helpers.Network 2.12.0, and update its tests and living documents for hidden loopbacks. No executable workaround is added. Keep Elevated 1.7.0. |

## Technical detail

### 2. Windows Snapshot (PR25.02)

- Add an internal Windows snapshot reader, for example `NetworkInventoryWindowsSnapshot`, used by `NetworkInventoryEngine` and `NetworkInventoryWindows`. Build it lazily: one `GetIfTable2` call when `IpConfigView` filters the list or DHCP needs the registry fallback; one `GetAdaptersAddresses` call without `GAA_FLAG_INCLUDE_ALL_INTERFACES` when filtering or when the other adapter list did not supply a needed value; and one `GetAdaptersAddresses` call with `GAA_FLAG_INCLUDE_ALL_INTERFACES` for NetBIOS flags and native DHCP servers. Store `Flags` from each adapter entry whose `Length` includes that field.
- Declare `MIB_IF_ROW2` and `IP_ADAPTER_ADDRESSES` with sequential layouts that are correct on x64, x86 and ARM64. `MIB_IF_TABLE2` has a 4-byte `NumEntries`, and its rows start at offset 8. On 64-bit Windows `MIB_IF_ROW2` is 1352 bytes. Check `IP_ADAPTER_ADDRESSES.Length` before reading later fields such as `Dhcpv4Server`.
- Free every `GetIfTable2` table with `FreeMibTable` and every `GetAdaptersAddresses` buffer with `Marshal.FreeHGlobal`, in `finally` blocks.
- Normalize interface IDs by parsing them as GUIDs.
- Remove the early return in `NetworkInventoryWindows.IsHiddenFromIpConfig` that keeps loopback, and hide loopback as rule 1.
- Change the filter in `NetworkInventoryEngine.Capture` so that, when `query.IpConfigView` is true on Windows, it evaluates the ordered rules R-03 against one snapshot. Keep the existing PR24 registry evaluation as rule 3. Read the network class registry once per capture, or reuse the existing lookup.
- Put the decision itself in an internal pure function that takes a plain record: interface ID, type, native type, tunnel type, filter flag, operational status, registry characteristics and component, and whether the interface is in the default `GetAdaptersAddresses` list. Tests on Linux call this function with the fixture in `PR25b -- TestSuite.md`.
- Use the same snapshot for DHCP and NetBIOS in that capture. `CaptureOne` creates its own lazily built snapshot.

### 3. DHCP Server and NetBIOS (PR25.03)

- R-05, R-06: keep the existing reading of `props.DhcpServerAddresses` in `NetworkInventoryEngine.ReadDhcp`, ignoring unusable addresses on Windows. If it yields no usable address, read the native `Dhcpv4Server` for the same GUID, then the registry values `EnableDHCP`, `DhcpIPAddress` and `DhcpServer`. Read the sockaddr only when its family is `AF_INET` (2) and its length is at least 8.
- R-07: in `NetworkInventoryEngine.ReadNetbios`, first read the native `IP_ADAPTER_ADDRESSES.Flags` and test mask 0x0040. Only when no native entry is available, read both `NetbiosOptions` and `DHCPNetbiosOptions` and pass them, with the DHCP enabled state, to an internal pure function implementing the fallback table in R-07.
- Inject fake readers through internal test hooks, following the existing `LeaseValueOverrideForTests` pattern. Restore the real readers after every test.
- Do not change `NetworkAdapterQuery`, public records or the enum values.

### 4. Suite Follow-up (PR25.07)

- After 2.12.0 is published, update `VestigiumNetworkVersion` to 2.12.0. vIpConfig already maps `NetbiosOverTcp.Enabled` and `Disabled` to `Enabled` and `Disabled`, so it needs no filtering or fallback code. Update vIpConfig tests, help and living documents that expect loopback to appear. Rerun the Suite tests for vIpConfig, Console and vRoute separately.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 2 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 2 Jan 2027 | Nathaniel Wilkinson | Recorded the Windows probe results; hide loopback in IpConfigView; use the native NetBIOS flag first; confirmed the DNS cache was empty. |
