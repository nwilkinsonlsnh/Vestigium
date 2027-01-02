# PR23c — Unknown Link Speed, Progress Race, CA1416 and Intermittent Failures — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR23-DOC
**Version:** 1
**Status:** Completed — 1 January 2027
**Date:** 1 January 2027
**Companions:** `PR23 -- Requirements.md`, `PR23a -- Implementation.md`, `PR23b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

The documents that change with PR23, and the release steps.

## Documents

### 1. Documentation Updates

As in PR21 and PR22, the living documents and package README are updated at close-out of the feature, when the code can be checked. The roadmap is updated with this documentation.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | This family's roadmap is section 13 of this file; the library family has no `Architecture.md`. The documentation change adds the PR23 row before `later`. At close-out, record how unknown link speeds are reported. Mark PR23 completed when the feature is accepted. Mark it shipped after publishing. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Linux sysfs speed reading, Windows and macOS normalization, adapter watch speed, and the CA1416 fix. Version 2.10.0. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.10.0. In plain language, explain that an unknown link speed is `null`, and `0` in adapter watch samples. |
| `Helpers/Network/Vestigium.Helpers.Network/NetworkInventory.cs` and `AdapterWatchTypes.cs` | Document on the existing `SpeedBitsPerSecond` members that an unknown speed is `null` for an adapter and `0` for a watch sample. |
| Vestigium.Suite `_Documentation/Vestigium.Suite.Documentation/Backlog.md` | Update BL-003 and BL-004 before the library merge, in a separate Suite documentation pull request. |
| Vestigium.Suite vIpConfig living documents and help | Suite follow-up PR23.08: Nic PR01 uses Helpers.Network 2.10.0 and shows `-` for an unknown speed. |

The Elevated living documents and README do not need a version change because Elevated stays 1.7.0.

Only the `Vestigium.Helpers.Network` project file gets new `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.10.0: PR23 (2.10.0): Returns null for unknown or unreadable network adapter link speeds on Linux, Windows and macOS, gives each NetworkJob progress callback its own progress snapshot and delivers those callbacks before the job finishes, fixes the CA1416 compiler warning in CounterSampleEngine.cs, and fixes five intermittent failures: elevated pathping sample order, Linux route fixture isolation, the echo-series rate-window check, shared logger event 14515, and a path ping that returned Success when the caller cancelled while a reverse-DNS lookup was still blocked.

The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR23 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

## 2. Release

1. Set the version on the feature branch: 2.10.0 for Helpers.Network. Leave Elevated and its host at 1.7.0. Both packages keep MIT.
2. Build and run the relevant test projects from source on Windows, Linux and macOS, as `PR23b -- TestSuite.md` describes.
3. Pack `Vestigium.Helpers.Network` locally and check the version, the MIT license, the README and the release notes.
4. After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network` 2.10.0 with vNugetPub. No one else publishes.
5. Before the library merge, update BL-003 and BL-004 in the Vestigium.Suite central backlog.
6. In Vestigium.Suite, update `VestigiumNetworkVersion` to 2.10.0 and keep `VestigiumNetworkElevatedVersion` at 1.7.0, then implement Nic PR01 (vIpConfig).

## 3. Website

The `Vestigium.Helpers.Network` entry on `index.html` of `nwilkinsonlsnh/Vestigium.Web` shows 2.10.0 after the user publishes. This is deferred to the website update.

## Revision

### 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Added the BL-003 NetworkJob progress race to PR23. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Added the four intermittent failures fixed before publishing. |
| 4 | 1 Jan 2027 | Nathaniel Wilkinson | Added the path ping cancellation race during a blocked reverse-DNS lookup. |
| 5 | 1 Jan 2027 | Nathaniel Wilkinson | Closed out PR23 and moved the slice to Completed. |
