# PR25c — IpConfig Adapter List, DHCP Server and NetBIOS — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR25-DOC
**Version:** 1
**Status:** Draft
**Date:** 2 January 2027
**Companions:** `PR25 -- Requirements.md`, `PR25a -- Implementation.md`, `PR25b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

The documents that change with PR25, and the release steps.

## Documents

### 1. Documentation Updates

As in PR24, the living documents and package README are updated at close-out of the feature, when the code can be checked. The roadmap is updated with this documentation.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | This family's roadmap is in this file. The documentation change adds the PR25 row before `later`. At close-out, replace the PR24 description of `IpConfigView` detection with PR25 R-03 and R-04, and record the DHCP server and NetBIOS rules. Mark PR25 completed when the feature is accepted. Mark it shipped after publishing. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Native Windows snapshot, adapter-list rules, DHCP server fallbacks and effective NetBIOS state. Version 2.12.0. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.12.0. Explain which Windows adapters `IpConfigView` returns and that loopback is hidden. |
| `Helpers/Network/Vestigium.Helpers.Network/NetworkInventory.cs` | Update the XML comment on `NetworkAdapterQuery.IpConfigView`. Document `DhcpInfo.Server` fallbacks and `NetbiosOverTcp`: Windows returns the effective state, primarily from `IP_ADAPTER_NETBIOS_OVER_TCPIP_ENABLED` and otherwise from the registry; `Default` is retained for compatibility. |
| Vestigium.Suite vIpConfig living documents and help | Suite follow-up PR25.07: after publishing, Nic PR01 (vIpConfig, Suite pull request #88) uses Helpers.Network 2.12.0. |

Do not rewrite the completed PR24 slice documents. PR25 supersedes the detection sentence of PR24 R-14.

The Elevated living documents and README do not need a version change because Elevated stays 1.7.0.

Only the `Vestigium.Helpers.Network` project file gets new `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.12.0: PR25 (2.12.0): On Windows, IpConfigView excludes loopback, NDIS filter interfaces, interfaces not bound to IP and inactive transition tunnels, and keeps disconnected adapters. DhcpInfo.Server falls back to GetAdaptersAddresses and the Windows registry. NetbiosOverTcp reports the effective Enabled or Disabled state.

The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR25 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

## 2. Release

1. Set the version on the feature branch: 2.12.0 for Helpers.Network. Leave Elevated and its host at 1.7.0. Both packages keep MIT.
2. Build and run the relevant test projects from source on Windows, Linux and macOS, as `PR25b -- TestSuite.md` describes.
3. Pack `Vestigium.Helpers.Network` locally and check the version, the MIT license, the README and the release notes.
4. After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network` 2.12.0 with vNugetPub. No one else publishes.
5. In Vestigium.Suite, update `VestigiumNetworkVersion` to 2.12.0 and keep `VestigiumNetworkElevatedVersion` at 1.7.0. Run the vIpConfig tests and repeat the Windows retest.

## 3. Website

The `Vestigium.Helpers.Network` entry on `index.html` of `nwilkinsonlsnh/Vestigium.Web` shows 2.12.0 after the user publishes. This is deferred to the website update.

## Revision

### 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 2 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 2 Jan 2027 | Nathaniel Wilkinson | Recorded the Windows probe results; hide loopback in IpConfigView; use the native NetBIOS flag first; confirmed the DNS cache was empty. |
