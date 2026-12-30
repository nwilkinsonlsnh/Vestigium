# PR01c — Network Diagnostics Gaps and Cross-Platform Support — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR01-DOC
**Version:** 1
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR01 -- Requirements.md`, `PR01a -- Implementation.md`, `PR01b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR01, and the release steps.

---

## 1. Documentation Updates

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | Platforms are Windows, Linux and macOS. Decisions 1b, 18, 19, 44, 46, 47, 48, 52, 80, 89, 92 and 93 are amended, and new decisions record the new APIs. The roadmap lists this slice as 2.2.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | The platform readers, the ICMP transport, the new files and version 2.2.0. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.2.0, the supported platforms and examples of the new APIs. |

The living documents describe earlier passes numbered up to PR14 from before this folder. This slice is PR01 of the `PushRelease` folder, and the roadmap names it with version 2.2.0 so the two are not confused.

The brand is written as **Vestigium**. `Vestigium.Helpers.Network` is licensed under MIT.

---

## 2. Release

1. Set `<Version>2.2.0</Version>` and `<PackageLicenseExpression>MIT</PackageLicenseExpression>` in `Vestigium.Helpers.Network.csproj` on the feature branch.
2. Pack locally and check the package.
3. After the feature is squash-merged into `main`, the user publishes with vNugetPub, which runs `.github/workflows/publish-nuget.yml` with Trusted Publishing for `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`.
4. In `nwilkinsonlsnh/Vestigium.Suite`, Console PR06 sets `VestigiumNetworkVersion` in `Directory.Build.props` from 1.7.0 to 2.2.0 and changes the direct 2.1.1 references in `Vestigium.Suite.Network.Ping.Core.csproj` and `Vestigium.Suite.Network.Shell.csproj` to `$(VestigiumNetworkVersion)`.

---

## 3. Website

The `Vestigium.Helpers.Network` entry on `index.html` of `nwilkinsonlsnh/Vestigium.Web` shows 2.2.0 with the website update of Arp PR01.

---

## 4. Revision History

Add a row when this file changes. Do not bump the revision of a living document until the change is accepted.

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR01. |
