# PR22a — Route Metrics and Interface Status — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR22-IMP
**Version:** 3
**Status:** Completed — 1 January 2027
**Follow-up:** PR22.09 is done by the user; PR22.10–PR22.18 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR22 -- Requirements.md`, `PR22b -- TestSuite.md`, `PR22c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## Change

`GetRoutes` adds the effective metric, the interface metric, the interface status, the interface addresses and an on-link flag to each route. `NetworkRouteQuery.ActiveOnly` keeps only routes whose interface is up. `Metric` and the default list of routes stay the same.

## 1. Parts

| Part | Project | Description |
|---|---|---|
| PR22.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR22.02 | Vestigium.Helpers.Network | Add the new `NetworkRoute` properties, `RouteInterfaceStatus`, and `NetworkRouteQuery.ActiveOnly`, and apply the active-only filter (R-01, R-02, R-08, R-10). |
| PR22.03 | Vestigium.Helpers.Network | On Windows, read the interface metric, interface status and interface addresses, and compute the effective metric (R-03, R-06, R-07, R-09, R-10). |
| PR22.04 | Vestigium.Helpers.Network | On Linux, set the metrics, interface status, interface addresses and preferred source, for both the netlink reader and the `/proc` fallback (R-04, R-06, R-09, R-10). |
| PR22.05 | Vestigium.Helpers.Network | On macOS, set the metrics, interface status, interface addresses and on-link flag (R-04, R-06, R-09, R-10). |
| PR22.06 | Vestigium.Helpers.Network.Elevated | Rebuild the elevated helper with 2.9.0 and confirm the new route properties survive its JSON frames. `GetRoutes` is not an elevated operation (R-11). |
| PR22.07 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR22 tests and run the relevant test projects on Windows, Linux and macOS (R-12). |
| PR22.08 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set versions 2.9.0 and 1.7.0 and update release notes, READMEs and living documents (R-13). |
| PR22.09 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.9.0, then `Vestigium.Helpers.Network.Elevated` 1.7.0, with vNugetPub (R-13). |
| PR22.10 | Vestigium.Suite | Update the Suite to 2.9.0 and 1.7.0 on the Route PR01 branch (S-01). |
| PR22.11 | Vestigium.Suite | vRoute Route PR01: make the console default a grouped view per adapter, with a header (name, index, status, adapter metric), an `Addresses:` line for both families, and a table of Family, Destination, Gateway ("On-link" for direct routes), Metric (effective) and Protocol (S-02). |
| PR22.12 | Vestigium.Suite | vRoute Route PR01: hide down adapters by default and keep unknown adapters, showing "Unknown"; add `--all` to include routes on down adapters, grouped at the bottom (S-03). |
| PR22.13 | Vestigium.Suite | vRoute Route PR01: add the workbook Adapters sheet, one row per adapter, as a shared Cli.Core component for reuse by vIpConfig (S-04). |
| PR22.14 | Vestigium.Suite | vRoute Route PR01: keep the workbook Routes sheet flat, with one complete record per row, including adapter name and index, Route metric, Adapter metric, Effective metric, Status, Interface address, Mask and Persistent (S-05). |
| PR22.15 | Vestigium.Suite | vRoute Route PR01: keep CSV as the flat Routes table, and nest routes under each adapter in JSON (S-06). |
| PR22.16 | Vestigium.Suite | vRoute Route PR01: add workbook filter buttons (S-07). |
| PR22.17 | Vestigium.Suite | vRoute Route PR01: set the Mask column width (S-08). |
| PR22.18 | Vestigium.Suite | vRoute Route PR01: use the summary title "Summary" (S-09). |

## Technical detail

Files are in `Helpers/Network/Vestigium.Helpers.Network/` unless another path is given.

### 2. Types and Filter (PR22.02)

1. In `NetworkStackTypes.cs`, add `public enum RouteInterfaceStatus { Unspecified = 0, Up = 1, Down = 2, Unknown = 3 }`.
2. On `NetworkRoute`, add init-only properties: `int RouteMetric`, `int? InterfaceMetric`, `int? EffectiveMetric`, `RouteInterfaceStatus InterfaceStatus`, `string? InterfaceAddress`, `IReadOnlyList<string> InterfaceAddresses` defaulting to an empty list, and `bool IsOnLink`. Do not add positional parameters.
3. On `NetworkRouteQuery`, add `bool ActiveOnly = false` as the last positional parameter.
4. In `NetworkStackEngine.FilterRoutes`, when `query.ActiveOnly` is true, keep rows whose `InterfaceStatus` is `Up` or `Unknown`.
5. Add one internal helper that fills the interface fields from the adapter list, so the three platform readers share the status and address rules. Match by index when the route has one, otherwise by name. Linux `/proc` routes have a name and no index.

### 3. Windows (PR22.03)

1. In `ReadRoutes2`, keep `Metric` as `MIB_IPFORWARD_ROW2.Metric` at offset 84. Set `RouteMetric` to that value.
2. Call `GetIpInterfaceEntry` with a `MIB_IPINTERFACE_ROW` whose family and interface index are set. Read `Metric`. Cache the result per family and index for the call. On failure, leave `InterfaceMetric` and `EffectiveMetric` null. Otherwise `EffectiveMetric = RouteMetric + InterfaceMetric`.
3. Set `InterfaceStatus` from the adapter's `OperationalStatus`: `Up` is `Up`, any other status is `Down`, and a missing adapter is `Unknown`.
4. Fill `InterfaceAddresses` from the adapter's unicast addresses of the route's family. Set `InterfaceAddress` to the first of them, or null.
5. Set `IsOnLink` when the gateway is `0.0.0.0` or `::`.
6. Confirm the offsets of `MIB_IPINTERFACE_ROW` against the Windows SDK before reading `Metric`.

### 4. Linux (PR22.04)

1. Keep `Metric`. Set `RouteMetric` and `EffectiveMetric` to `Metric`, and `InterfaceMetric` to null.
2. In the netlink parser, read `RTA_PREFSRC` (7) when present and use it as `InterfaceAddress`.
3. Set `InterfaceStatus` to `Up` when the interface flags include `IFF_UP` (0x1) and `IFF_RUNNING` (0x40). If `IFF_UP` is set without `IFF_RUNNING`, use `Down`. If the interface is not found, use `Unknown`. Loopback can report operstate `unknown` while it is up.
4. Fill `InterfaceAddresses` from the interface. If there is no preferred source, use the first address of the route's family.
5. Set `IsOnLink` when the gateway is `0.0.0.0` or `::`.
6. Apply the same rules to the `/proc/net/route` and `/proc/net/ipv6_route` fallback, matching by interface name.

### 5. macOS (PR22.05)

1. Keep `Metric`, which is `rmx_hopcount`. Set `RouteMetric` and `EffectiveMetric` to `Metric`, and `InterfaceMetric` to null.
2. Set `InterfaceStatus` from the interface flags: `Up` when `IFF_UP` and `IFF_RUNNING` are both set, `Down` when the flags are read and that is not true, and `Unknown` when they cannot be read.
3. Fill `InterfaceAddresses` and `InterfaceAddress` from the interface's unicast addresses of the route's family.
4. Set `IsOnLink` when `rtm_flags` does not include `RTF_GATEWAY` (0x2). Keep the existing gateway text.

### 6. Elevated Helper (PR22.06)

1. `GetRoutes` is not in `NetworkOperation`, and the elevated helper does not return routes. Do not add an operation.
2. Rebuild the elevated package and host with the 2.9.0 library. Keep protocol version 1.
3. Check that `NetworkRoute` with the new properties round-trips through `ElevationFrame` JSON options, and that JSON without the new properties loads with the defaults.

### 7. Versions (PR22.08)

- `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`: 2.9.0.
- `Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj` and `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host/Vestigium.Helpers.Network.Elevated.Host.csproj`: 1.7.0. Set the host `app.manifest` to 1.7.0.0.
- Both packages keep MIT.

## Out of scope

The items listed in section 7 of `PR22 -- Requirements.md`.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Updated the Suite follow-up to the agreed vRoute design. The library API is unchanged. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR22 to Completed. PR22.09 (publishing both packages with vNugetPub) is done by the user. PR22.10–PR22.18 follow in Vestigium.Suite. |
