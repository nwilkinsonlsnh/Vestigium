# PR22c — Route Metrics and Interface Status — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR22-DOC
**Version:** 3
**Status:** Completed — 1 January 2027
**Follow-up:** PR22.09 is done by the user; PR22.10–PR22.18 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR22 -- Requirements.md`, `PR22a -- Implementation.md`, `PR22b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`

---

## 0. Purpose

The documents that change with PR22, and the release steps.

## Documents

### 1. Documentation Updates

As in PR21, the living documents and package READMEs are updated at close-out of the feature, when the code can be checked. The roadmap is updated with this documentation.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | This family's roadmap is section 13 of this file; the library family has no `Architecture.md`. The documentation change adds the PR22 row before `later`. At close-out, record the new route properties, the active-only filter, and the platform limits. Mark PR22 completed when the feature is accepted. Mark it shipped after publishing. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Route metrics, interface status, interface addresses, on-link routes, the active-only filter, and compatibility. Version 2.9.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.7.0 and its dependency on 2.9.0. Record that `GetRoutes` is not an elevated operation and that protocol version 1 is unchanged. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Record that the helper is rebuilt with 2.9.0 and that no route operation is added. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.9.0. In plain language, explain `RouteMetric`, `InterfaceMetric`, `EffectiveMetric`, `InterfaceStatus`, `InterfaceAddress`, `InterfaceAddresses`, `IsOnLink` and `ActiveOnly`. State that `Metric` is unchanged, that Linux and macOS have no separate interface metric so `EffectiveMetric` equals the route metric, and that `ActiveOnly` defaults to false. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.7.0, its dependency on 2.9.0, and the recommendation to pair them. |
| Vestigium.Suite vRoute and Cli.Core living documents and help | Suite follow-up S-02 to S-09: grouped console view, `--all`, unknown status, shared Adapters workbook sheet in Cli.Core, flat Routes sheet and CSV, nested JSON, workbook filters, Mask width and the summary title. Update at the end of Route PR01. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.9.0: adds the effective route metric, interface metric, interface status, interface addresses and on-link flag, and an `ActiveOnly` query option that defaults to false.
- `Vestigium.Helpers.Network.Elevated` 1.7.0: rebuilt with `Vestigium.Helpers.Network` 2.9.0.

The Elevated changes are part of this slice and do not use an Elevated slice number. The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR22 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

## 2. Release

1. Set the versions on the feature branch: 2.9.0 for Helpers.Network, 1.7.0 for Elevated and its host. Both packages keep MIT.
2. Build and run the relevant test projects from source on Windows, Linux and macOS, as `PR22b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated dependency on 2.9.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub: `Vestigium.Helpers.Network` 2.9.0 first, then `Vestigium.Helpers.Network.Elevated` 1.7.0. No one else publishes.
5. In Vestigium.Suite, update the network package versions to 2.9.0 and 1.7.0 on the Route PR01 branch (S-01).
6. In Vestigium.Suite, make the vRoute Route PR01 fixes (S-02 to S-09).

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.9.0 and 1.7.0 after the user publishes. This is deferred to the website update.

## Revision

### 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Updated the Suite follow-up to the agreed vRoute design. The library API is unchanged. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR22 to Completed. PR22.09 (publishing both packages with vNugetPub) is done by the user. PR22.10–PR22.18 follow in Vestigium.Suite. |
