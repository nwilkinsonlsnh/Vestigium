# PR01c — Cross-Platform Elevated Network Helper — Documentation

**Application:** Vestigium.Helpers.Network.Elevated
**Document ID:** VEST-HLP-NETWORK-ELEVATED-PR01-DOC
**Version:** 1
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR01 -- Requirements.md`, `PR01a -- Implementation.md`, `PR01b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

The documents that change with PR01, and the release steps.

---

## 1. Documentation Updates

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md`, `DesignSpec-Rev-1a.md` | Written at close-out from the code, replacing `Placeholder.md`. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Written with usage, the allow-list and the per-system elevation notes. |
| `_Documentation/Vestigium.Documentation/_Solution/Vestigium_ProjectMap.md`, `Vestigium_Composition.md` | The new package and its dependency on `Vestigium.Helpers.Network`. |
| `nwilkinsonlsnh/Vestigium.Web`: `index.html` | The new package, with the website update of Arp PR01. |
| `.github/workflows/publish-nuget.yml` | Added the vNugetPub `Check symbols` step to match `Vestigium.Suite`. |

The brand is written as **Vestigium**. `Vestigium.Helpers.Network.Elevated` is licensed under MIT.

---

## 2. Release

1. Set `<Version>1.0.0</Version>` and `<PackageLicenseExpression>MIT</PackageLicenseExpression>`.
2. Pack locally and check the six `tools/<rid>/` folders.
3. After the feature is squash-merged into `main`, the user publishes with vNugetPub, which runs `.github/workflows/publish-nuget.yml` with Trusted Publishing for `Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj`.
4. In `nwilkinsonlsnh/Vestigium.Suite`, Console PR06 adds `VestigiumNetworkElevatedVersion` 1.0.0 to `Directory.Build.props`.

---

## 3. Website

The new package is listed on `index.html` of `nwilkinsonlsnh/Vestigium.Web` with the website update of Arp PR01.

---

## 4. Revision History

Add a row when this file changes. Do not bump the revision of a living document until the change is accepted.

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR01. |
| 2 | 30 Dec 2026 | Vestigium | Recorded the `publish-nuget.yml` Check symbols update and living docs. |
