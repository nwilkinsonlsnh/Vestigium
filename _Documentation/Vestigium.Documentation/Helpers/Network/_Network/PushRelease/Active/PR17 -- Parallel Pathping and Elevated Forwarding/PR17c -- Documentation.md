# PR17c — Parallel Pathping and Elevated Forwarding — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR17-DOC
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR17 -- Requirements.md`, `PR17a -- Implementation.md`, `PR17b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR17, and the release steps.

---

## 1. Documentation Updates

As in PR16, the living documents and package READMEs are updated at close-out of the feature, when the code can be checked.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | New decisions record the parallel default of `Pathping`, whole path ping forwarding and the internal elevation test override. The roadmap lists this slice as PR17 with version 2.4.0, together with `Vestigium.Helpers.Network.Elevated` 1.2.0, before the `later` row. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Parallel discovery and sampling, ordered reporting, path ping forwarding, the test override and version 2.4.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.2.0 and its dependency on 2.4.0, as PR17.03 of Helpers.Network PR17. Section 2 records that the whole path ping is forwarded with the optional `ParallelHops`, and the accepted ranges for probes, interval and parallel hops. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Status names Helpers.Network PR17 (1.2.0). The dispatcher and validator rows record `Pathping` forwarding, ordered progress and the new limits. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.4.0 and an example of `Pathping` with `PathpingOptions.ParallelHops`, including how to set 1 for one hop at a time. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.2.0, its dependency on `Vestigium.Helpers.Network` 2.4.0, and the `Pathping` operation running the whole path ping. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.4.0: discovers and samples several path ping hops at the same time with `PathpingOptions.ParallelHops` (default 10), and forwards the whole path ping to the elevated helper when needed. Windows, Linux and macOS.
- `Vestigium.Helpers.Network.Elevated` 1.2.0: runs the whole path ping of `Vestigium.Helpers.Network` 2.4.0 with forwarded `ParallelHops`, and accepts 1 to 30 probes per hop and sample intervals from 0 ms.

XML documentation comments describe every new public member, including the default of 10 and the meaning of null.

This slice follows Helpers.Network PR16, the latest slice in the project's `Completed` folder. The Elevated changes are part of this slice and do not use an Elevated slice number. The Elevated documentation has no separate roadmap, and its `PushRelease/Active` folder keeps its `Placeholder.md`.

When this folder moves to `Completed`, the same `Placeholder.md` that was in `_Network/PushRelease/Active` before this slice is restored there, as PR16 did.

The separate PathPing PR01 documentation in `nwilkinsonlsnh/Vestigium.Suite` is updated in that slice: name 2.4.0 and 1.2.0 instead of 2.2.0, depend on Helpers.Network PR17, and read `ElevationSuggested` from `PathpingResult.Walk`.

---

## 2. Release

1. Set `<Version>2.4.0</Version>` in `Vestigium.Helpers.Network.csproj`, and `<Version>1.2.0</Version>` in `Vestigium.Helpers.Network.Elevated.csproj` and `Vestigium.Helpers.Network.Elevated.Host.csproj`, on the feature branch. Both packages keep `<PackageLicenseExpression>MIT</PackageLicenseExpression>`.
2. Build and test both libraries from source on Windows, Linux and macOS, as `PR17b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated package's dependency on 2.4.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub, which runs `.github/workflows/publish-nuget.yml` with Trusted Publishing for `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`, then for `Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj`. No one else publishes.
5. In `nwilkinsonlsnh/Vestigium.Suite`, the separate PathPing PR01 slice sets `VestigiumNetworkVersion` from 2.3.0 to 2.4.0 and `VestigiumNetworkElevatedVersion` from 1.1.0 to 1.2.0 in `Directory.Build.props`. vPathPing uses the default of 10 parallel hops.

---

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.4.0 and 1.2.0 after the user publishes.

---

## 4. Revision History

Add a row when this file changes. Do not bump the revision of a living document until the change is accepted.

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR17. |
