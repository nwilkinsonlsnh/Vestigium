# PR16c — Path MTU Search Control and Refusal Origin — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR16-DOC
**Version:** 1
**Status:** Draft
**Date:** 30 December 2026
**Companions:** `PR16 -- Requirements.md`, `PR16a -- Implementation.md`, `PR16b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR16, and the release steps.

---

## 1. Documentation Updates

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | New decisions record the adapter MTU limit, the largest-size-first search, the refusal origin and the Windows heuristic. The roadmap lists this slice as PR16 with version 2.3.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | The egress lookup, the two search orders, the refusal origin in the ICMP transport and version 2.3.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | The forwarded path MTU options and the compatibility of optional fields, as part of Helpers.Network PR16. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | The dispatcher forwarding, the shared budget and version 1.1.0. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.3.0, `GetEgressAsync` in the surface table, and an example of `PathMtu` with both options and the new result fields. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.1.0, its dependency on `Vestigium.Helpers.Network` 2.3.0, and the behavior with an older helper. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.3.0: adds the public egress interface lookup, the adapter MTU limit and largest-size-first search for path MTU, and reports whether a too-big packet was refused locally or on the path. Windows, Linux and macOS.
- `Vestigium.Helpers.Network.Elevated` 1.1.0: forwards the new path MTU options of `Vestigium.Helpers.Network` 2.3.0 and returns the new result fields.

XML documentation comments describe every new public member, including the meaning of null and the Windows heuristic.

This slice follows Helpers.Network PR15, the latest slice in the project's `Completed` folder. The Elevated changes are part of this slice and do not use an Elevated slice number.

The brand is written as **Vestigium**. `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` are licensed under MIT.

---

## 2. Release

1. Set `<Version>2.3.0</Version>` in `Vestigium.Helpers.Network.csproj`, and `<Version>1.1.0</Version>` in `Vestigium.Helpers.Network.Elevated.csproj` and `Vestigium.Helpers.Network.Elevated.Host.csproj`, on the feature branch. Both packages keep `<PackageLicenseExpression>MIT</PackageLicenseExpression>`.
2. Build and test both libraries from source on Windows, Linux and macOS, as `PR16b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated package's dependency on 2.3.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub, which runs `.github/workflows/publish-nuget.yml` with Trusted Publishing for `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`, then for `Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj`. No one else publishes.
5. In `nwilkinsonlsnh/Vestigium.Suite`, the separate Trace PR02 slice sets `VestigiumNetworkVersion` from 2.2.0 to 2.3.0 and `VestigiumNetworkElevatedVersion` from 1.0.0 to 1.1.0 in `Directory.Build.props`. vTrace then turns on both options by default and shows the `Adapter MTU` row, the cap note when `--max-payload` exceeds the adapter MTU, `Too big (this PC)` with time `-`, `Too big (path)`, and `Passed (largest)`.

---

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.3.0 and 1.1.0 after the user publishes, with the website update of Trace PR02.

---

## 4. Revision History

Add a row when this file changes. Do not bump the revision of a living document until the change is accepted.

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 30 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR16. |
