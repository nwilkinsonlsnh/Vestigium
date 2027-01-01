# PR22b — Route Metrics and Interface Status — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR22-TEST
**Version:** 3
**Status:** Completed — 1 January 2027
**Follow-up:** PR22.09 is done by the user; PR22.10–PR22.18 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR22 -- Requirements.md`, `PR22a -- Implementation.md`, `PR22c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR22 changes. The cases map to section 3 of `PR22 -- Requirements.md`.

## Coverage

### 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR22RouteMetricsTests.cs`. Use recorded interface data and route fixtures so the rules run on every system, and live routes on the system running the test.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets `PR22RouteMetricsElevationTests.cs`. Use `ElevationFrame` JSON options.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps the Windows regression tests. Build on Linux with `-p:EnableWindowsTargeting=true`.
- Run each test project on its own, never the whole solution.
- New test names start with `PR22_` and the case number. Skip live IPv6 cases when IPv6 is unavailable.

## 2. Cases

| ID | Requirement | Case | Expected |
|---|---|---|---|
| U-01 | R-01, R-02 | Reflect over the 2.8.0 public members of `NetworkRoute` and `NetworkRouteQuery`. | All existing members, constructors and `NetworkRoute` deconstruction remain unchanged. `ActiveOnly` is the last query parameter and defaults to false. |
| U-02 | R-02 | Routes from each platform reader. | `RouteMetric` equals `Metric`. |
| U-03 | R-03 | Windows route metric 0 with interface metric 30, route metric 256 with interface metric 30, and route metric 256 with interface metric 75. | `EffectiveMetric` is 30, 286 and 331. `InterfaceMetric` is 30, 30 and 75. `Metric` stays 0, 256 and 256. |
| U-04 | R-03 | Windows interface entry cannot be read. | `InterfaceMetric` and `EffectiveMetric` are null. The route is still returned. |
| U-05 | R-04 | Linux netlink and `/proc` routes, and macOS routes. | `InterfaceMetric` is null and `EffectiveMetric` equals `RouteMetric`. |
| U-06 | R-06, R-07 | Windows adapters that are up, disconnected, and missing. | Status is `Up`, `Down` and `Unknown`. |
| U-07 | R-06 | Linux loopback with operstate `unknown` and flags `IFF_UP` and `IFF_RUNNING`; a bridge with `IFF_UP` and no `IFF_RUNNING`; an interface that is not found. | `Up`, `Down` and `Unknown`. |
| U-08 | R-06 | macOS interface flags up and running, up but not running, and unreadable. | `Up`, `Down` and `Unknown`. |
| U-09 | R-08 | A mix of up, down and unknown routes, with `ActiveOnly` false and true, combined with family, interface and default-route filters. | False returns every route. True removes only `Down` routes and keeps the other filters. |
| U-10 | R-08 | `GetRoutes(RouteFamily.All)` with a down interface present. | The down route is still returned. |
| U-11 | R-09 | An interface with one IPv4 address and one IPv6 address, and a route of each family. | Each route lists only the addresses of its own family. |
| U-12 | R-09 | Linux netlink route with `RTA_PREFSRC`, and a `/proc` route without it. | The netlink route uses the preferred source as `InterfaceAddress`. The `/proc` route uses the first address of its family. |
| U-13 | R-09 | Interface with no address of the route's family, including a down interface that still has an address. | `InterfaceAddress` is null and `InterfaceAddresses` is empty when there is no address. A down interface still returns its addresses. |
| U-14 | R-10 | Gateways `0.0.0.0`, `::`, and a real next hop, on each platform. macOS route with and without `RTF_GATEWAY`. | `IsOnLink` is true only when there is no next-hop gateway. `Gateway` is unchanged. |
| U-15 | R-01 | Caller-created `NetworkRoute`, and JSON saved without the new properties. | Defaults: `RouteMetric` 0, nullable metrics null, `InterfaceStatus` `Unspecified`, `InterfaceAddress` null, empty `InterfaceAddresses`, `IsOnLink` false. |
| U-16 | R-03, R-06, R-09 | Live routes on the system running the test, including loopback. | Loopback is `Up`. Each route has a status. On Windows, `EffectiveMetric` equals `RouteMetric + InterfaceMetric` when the interface metric is present. |
| U-17 | R-11 | Serialize and deserialize a `NetworkRoute` with the new properties through the elevated JSON options. | Every new property survives. |
| U-18 | R-11 | Deserialize older `NetworkRoute` JSON without the new properties. | The data loads with the defaults in U-15. |

## 3. Existing Tests to Update

- Version assertions move to 2.9.0 and 1.7.0.
- Existing route tests keep expecting the 2.8.0 rows and `Metric` values when `ActiveOnly` is not set.

## 4. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the Windows job also runs `Vestigium.Helpers.Network.Tests`. No new workflow is needed.

## 5. Manual Cases

These are done on the user's Windows PC, and later with vRoute in the Suite follow-up.

| ID | Case | Expected |
|---|---|---|
| M-01 | On Windows, run `route print` and compare the Metric column with `EffectiveMetric`. | Wi-Fi routes show 30 and 286 where the route metric is 0 and 256. Loopback shows 331 where the route metric is 256. |
| M-02 | Compare the route count with `route print`, with and without `ActiveOnly`. | Without the filter, routes on disconnected adapters such as McAfee VPN index 10 and Ethernet index 16 are still returned. With `ActiveOnly`, the count matches the Active Routes list. |
| M-03 | Compare `InterfaceAddress` with the Interface column of `route print`, such as `172.16.0.250`. | The addresses match. If an interface has several addresses and the first one differs, record which address Windows shows. |
| M-04 | Compare on-link routes, whose Gateway column says "On-link". | `IsOnLink` is true for those routes and false for routes with a gateway. |
| M-05 | On Linux, compare a down interface that still has a route, and loopback. | The down interface is `Down`. Loopback is `Up`. |
| M-06 | In the Suite follow-up, run vRoute by default and with `--all`, including adapters that are up, down and unknown. | The default is grouped by adapter as S-02 describes, hides down adapters and shows unknown adapters as "Unknown". `--all` puts down adapters and their routes at the bottom. Direct routes show "On-link", and Metric shows the effective metric (S-02, S-03). |
| M-07 | Export the same routes to a workbook, CSV and JSON. | The workbook has one Adapters row per adapter and one flat Routes row per route, with the columns in S-04 and S-05. CSV is the flat Routes table, and JSON nests routes under each adapter (S-06). The workbook has filter buttons, the adjusted Mask width and the summary title "Summary" (S-07 to S-09). |

## 6. Not covered

Choosing which of several interface addresses Windows shows, beyond recording the result of M-03. Suite display, export and workbook changes are checked in the Suite follow-up (M-06, M-07).

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Updated the Suite follow-up to the agreed vRoute design. The library API is unchanged. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR22 to Completed. PR22.09 (publishing both packages with vNugetPub) is done by the user. PR22.10–PR22.18 follow in Vestigium.Suite. |
