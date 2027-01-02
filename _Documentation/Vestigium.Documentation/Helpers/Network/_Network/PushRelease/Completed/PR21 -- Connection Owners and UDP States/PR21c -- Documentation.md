# PR21c — Connection Owners and UDP States — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR21-DOC
**Version:** 2
**Status:** Completed — 1 January 2027
**Follow-up:** PR21.09 is done by the user; PR21.10–PR21.11 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR21 -- Requirements.md`, `PR21a -- Implementation.md`, `PR21b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR21, and the release steps.

## Documents

### 1. Documentation Updates

As in PR20, the living documents and package READMEs are updated at close-out of the feature, when the code can be checked. The roadmap is updated with this documentation.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | This family's roadmap is section 13 of this file; the library family has no `Architecture.md`. The documentation change adds the PR21 row before `later`. At close-out, record direct reading of connection rows with their owners, empty UDP states, `TcpConnectionState`, `OwnerStatus`, the listening filter and the platform limits. Mark PR21 shipped after publishing. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Windows, Linux and macOS connection readers, duplicate rows, state mapping, owner rules, filtering, errors and compatibility. Version 2.8.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.6.0 and its dependency on 2.8.0. Record that the helper returns the corrected connection rows and owner status. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Record that `OwnerStatus` passes through the existing frames, that the caller reapplies filters, and that protocol version 1 is unchanged. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.8.0. In plain language, explain `TcpConnectionState`, empty UDP states, `OwnerStatus`, duplicate rows and `ListeningOnly`. State that UDP `State` changed from `Listen` to `null`. Explain that Windows does not provide UDP remote endpoints through its documented tables, and that macOS and Linux can hide other users' owners. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.6.0, its dependency on 2.8.0, and the recommendation to pair them. Note that administrator rights do not add Windows UDP remote endpoints or owners to connections that have none. |
| Vestigium.Suite Netstat living documents and vNetstat help | Suite follow-up S-02 and S-03: plain-word states, listening description, owner labels and Windows limit. Update at the end of Netstat PR01. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.8.0: reads each network connection directly with its own owning program, keeps repeated system rows, leaves UDP states empty, and adds `TcpConnectionState` and `OwnerStatus`. Listening filter returns TCP listening ports and UDP ports with no remote endpoint. Adds connected UDP remote endpoints on macOS. Windows, Linux and macOS.
- `Vestigium.Helpers.Network.Elevated` 1.6.0: runs the connection list of `Vestigium.Helpers.Network` 2.8.0 and returns each connection with its own owner and owner status.

The Elevated changes are part of this slice and do not use an Elevated slice number. The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR21 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

## 2. Release

1. Set the versions on the feature branch: 2.8.0 for Helpers.Network, 1.6.0 for Elevated and its host. Both packages keep MIT.
2. Build and run the relevant test projects from source on Windows, Linux and macOS, as `PR21b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated dependency on 2.8.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub: `Vestigium.Helpers.Network` 2.8.0 first, then `Vestigium.Helpers.Network.Elevated` 1.6.0. No one else publishes.
5. In Vestigium.Suite, on `feature/PR01-Connections-and-Protocol-Statistics`, update `VestigiumNetworkVersion` to 2.8.0 and `VestigiumNetworkElevatedVersion` to 1.6.0 in `Directory.Build.props` (S-01).
6. In Vestigium.Suite, update vNetstat in Netstat PR01 (S-02, S-03).

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.8.0 and 1.6.0 after the user publishes. This is deferred to the website update.

## Revision

### 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR21 to Completed. PR21.09 (publishing both packages with vNugetPub) is done by the user. PR21.10–PR21.11 follow in Vestigium.Suite. |
