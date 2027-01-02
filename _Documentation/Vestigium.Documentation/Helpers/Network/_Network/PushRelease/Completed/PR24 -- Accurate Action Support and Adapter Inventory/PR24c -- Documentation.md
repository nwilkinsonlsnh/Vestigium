# PR24c — Accurate Action Support and Adapter Inventory — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR24-DOC
**Version:** 1
**Status:** Draft
**Date:** 1 January 2027
**Companions:** `PR24 -- Requirements.md`, `PR24a -- Implementation.md`, `PR24b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

The documents that change with PR24, and the release steps.

## Documents

### 1. Documentation Updates

As in PR23, the living documents and package README are updated at close-out of the feature, when the code can be checked. The roadmap is updated with this documentation.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | This family's roadmap is section 13 of this file; the library family has no `Architecture.md`. The documentation change adds the PR24 row before `later`. At close-out, record the per-platform support rules and that elevation does not change support, and the DHCP lease times as in PR24 R-13, including why the ipconfig first-acquisition time is not exposed. Mark PR24 completed when the feature is accepted. Mark it shipped after publishing. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Support detection, injectable probes, macOS release reporting and the pre-routing unsupported check. DHCP lease times as in PR24 R-13. Version 2.11.0. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.11.0. Explain in plain language that `GetActionSupport()` reports what the system can do, and that elevation only provides rights. |
| `Helpers/Network/Vestigium.Helpers.Network/NetworkActionTypes.cs` and `NetworkHelper.Actions.cs` | Add documentation to `NetworkActionSupport` and `NetworkHelper.GetActionSupport()` stating that the result is independent of elevation. |
| `Helpers/Network/Vestigium.Helpers.Network/NetworkElevation.cs` | Document on `INetworkElevationProvider.SupportedOperations` that it lists the operations the provider can forward and does not add platform support. |
| Vestigium.Suite vIpConfig living documents and help | Suite follow-up PR24.07: after publishing, Nic PR01 (vIpConfig, Suite pull request #88) uses Helpers.Network 2.11.0 and removes its executable workaround. |

Do not rewrite the completed PR15 slice documents. The PR24 documentation supersedes the provider wording of PR15 R-74.

The Elevated living documents and README do not need a version change because Elevated stays 1.7.0.

Only the `Vestigium.Helpers.Network` project file gets new `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.11.0: PR24 (2.11.0): GetActionSupport reports the DHCP and DNS actions that the operating system and its running services actually support, whether or not an elevation provider is attached. Unsupported actions return NotSupported before any privilege check. On Windows, the new DhcpInfo.LeaseRenewed reports the start of the current DHCP lease period from the registry LeaseObtainedTime, and DhcpInfo.LeaseExpires continues to report the registry LeaseTerminatesTime. The existing DhcpInfo.LeaseObtained is retained for compatibility and, on Windows, contains the same value as LeaseRenewed; it is not the first-acquisition time shown by ipconfig /all. Also fixes the Windows adapter metric and DNS cache listing, adds an ipconfig-style adapter list, and adds the node type, WINS proxy and per-adapter DNS suffix search list.

The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR24 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

## 2. Release

1. Set the version on the feature branch: 2.11.0 for Helpers.Network. Leave Elevated and its host at 1.7.0. Both packages keep MIT.
2. Build and run the relevant test projects from source on Windows, Linux and macOS, as `PR24b -- TestSuite.md` describes.
3. Pack `Vestigium.Helpers.Network` locally and check the version, the MIT license, the README and the release notes.
4. After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network` 2.11.0 with vNugetPub. No one else publishes.
5. In Vestigium.Suite, update `VestigiumNetworkVersion` to 2.11.0 and keep `VestigiumNetworkElevatedVersion` at 1.7.0. Then remove the vIpConfig executable workaround from Nic PR01 (Suite pull request #88) and run its tests.

## 3. Website

The `Vestigium.Helpers.Network` entry on `index.html` of `nwilkinsonlsnh/Vestigium.Web` shows 2.11.0 after the user publishes. This is deferred to the website update.

## Revision

### 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |


## Adapter Inventory Documentation

- Roadmap entry PR24 uses the title Accurate Action Support and Adapter Inventory.
- Living Requirements and DesignSpec of Helpers.Network describe the effective Windows adapter metric, the lease times, `NetworkAdapterQuery.IpConfigView`, and the new members `WorkstationNetwork.NodeType`, `WorkstationNetwork.WinsProxyEnabled` and `NetworkAdapter.DnsSuffixSearchList`. Document `DhcpInfo.LeaseRenewed` (Windows registry `LeaseObtainedTime`), the unchanged `DhcpInfo.LeaseExpires` (Windows registry `LeaseTerminatesTime`) and the existing `DhcpInfo.LeaseObtained`, retained for compatibility with the same value. State that the first acquisition shown by `ipconfig /all` is not exposed (BL-027).
- The complete `PackageReleaseNotes` in section 1 include the adapter inventory changes, `DhcpInfo.LeaseRenewed`, the unchanged `DhcpInfo.LeaseExpires` and the retained `DhcpInfo.LeaseObtained`.
