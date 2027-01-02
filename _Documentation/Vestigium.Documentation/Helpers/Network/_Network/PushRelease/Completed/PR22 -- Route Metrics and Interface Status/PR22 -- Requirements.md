# PR22 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Completed — 1 January 2027
**Follow-up:** PR22.09 is done by the user; PR22.10–PR22.18 follow in Vestigium.Suite.
**Release:** PR22 — Route Metrics and Interface Status
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR22 adds the route details that Windows `route print` shows and that `NetworkRoute` does not yet carry: the effective metric, whether the route's interface is up, the interface's own IP address, and whether the route is on-link. It also adds a query option that keeps only routes whose interface is up. Existing callers keep the same rows and the same `Metric` value unless they ask for the new filter.

The result is published as `Vestigium.Helpers.Network` 2.9.0, a minor version because the public API only gains new members. `Vestigium.Helpers.Network.Elevated` moves to 1.7.0 because it is built with the library and ships the library beside the helper. Both packages stay MIT.

## 2. Motivation

The user compared Windows `route print` with vRoute in Vestigium.Suite, which uses `NetworkHelper.GetRoutesAsync` and `NetworkRoute` from Helpers.Network 2.8.0. The user's rule is to fix the library, not the executable.

| Place | What 2.8.0 does | Cost | Fixed by |
|---|---|---|---|
| `NetworkWindowsTables.ReadRoutes2` | Sets `Metric` from `MIB_IPFORWARD_ROW2.Metric`, which is the route metric only. It does not read the interface metric. | vRoute shows 0 and 256. `route print` shows the effective metric, route metric plus interface metric: 0+30=30 and 256+30=286 on Wi-Fi, and 256+75=331 on loopback. | R-02 to R-05 |
| `GetRoutes` on every platform | Returns routes on interfaces that are down. | vRoute shows 23 routes and `route print` shows 13. The extra routes are on disconnected adapters, McAfee VPN index 10 and Ethernet index 16. | R-06 to R-08 |
| `NetworkRoute` | Has the interface name and index, but not the interface's own IP address. | vRoute cannot fill `route print`'s Interface column, such as `172.16.0.250`. | R-09 |
| `NetworkRoute.Gateway` | Returns `0.0.0.0` or `::` for a route with no next hop, and does not say that this means on-link. | Each app has to decide for itself when to show "On-link". | R-10 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 Current API

| Member | 2.8.0 |
|---|---|
| `NetworkRoute` | Positional record: `Family`, `Destination`, `PrefixLength`, `Mask`, `Gateway`, `InterfaceName`, `InterfaceIndex`, `Metric`, `IsPersistent`, `Protocol`. |
| `NetworkRouteQuery` | Positional record: `Family`, `Destination`, `InterfaceIndex`, `InterfaceName`, `Gateway`, `DefaultOnly`. |
| `NetworkHelper.GetRoutes` / `GetRoutesAsync` | Overloads for `RouteFamily` and for `NetworkRouteQuery`. |
| Windows reader | `GetIpForwardTable2`. `Metric` is the route metric. Interface names come from `NetworkInterface`. |
| Linux reader | rtnetlink `RTM_GETROUTE` dump of the main table, falling back to `/proc/net/route` and `/proc/net/ipv6_route`. `Metric` is the route metric (`RTA_PRIORITY`, or the Metric column). The `/proc` readers leave `InterfaceIndex` null and set `InterfaceName`. |
| macOS reader | `sysctl` `NET_RT_DUMP`. `Metric` is `rtm_rmx.rmx_hopcount`. |

`GetRoutes` is not an elevated operation. `NetworkOperation` has no route-list operation, and the elevated helper does not return routes.

### 3.2 Public Additions

| ID | Requirement |
|---|---|
| R-01 | Add only new members. Keep every existing public member, constructor, positional parameter and deconstruction of `NetworkRoute` and `NetworkRouteQuery`. Add the new `NetworkRoute` values as init-only properties, and add `ActiveOnly` as the last positional parameter of `NetworkRouteQuery`, with default `false`. Add the public enum `RouteInterfaceStatus` with `Unspecified = 0`, `Up = 1`, `Down = 2` and `Unknown = 3`. |

| New member | Type | Meaning |
|---|---|---|
| `NetworkRoute.RouteMetric` | `int` | The route's own metric. `GetRoutes` sets it to the same value as `Metric`. |
| `NetworkRoute.InterfaceMetric` | `int?` | The metric of the route's interface for the route's address family. `null` when the operating system has no separate interface metric, or when it cannot be read. |
| `NetworkRoute.EffectiveMetric` | `int?` | The metric that the operating system's route display uses. See R-03 and R-04. |
| `NetworkRoute.InterfaceStatus` | `RouteInterfaceStatus` | Whether the route's interface is up. `Unspecified` on a row the caller created and on rows saved by an older version. |
| `NetworkRoute.InterfaceAddress` | `string?` | The one interface address that `route print` shows in its Interface column, or the closest value the operating system provides. |
| `NetworkRoute.InterfaceAddresses` | `IReadOnlyList<string>` | The interface's unicast addresses of the route's address family, in system order. Empty when none are known. |
| `NetworkRoute.IsOnLink` | `bool` | True when the route has no next-hop gateway. |
| `NetworkRouteQuery.ActiveOnly` | `bool` | When true, keep only routes whose interface is up. Default `false`. |

### 3.3 Metrics

| ID | Requirement |
|---|---|
| R-02 | Keep `Metric` unchanged on every platform. Set `RouteMetric` to `Metric`. |
| R-03 | On Windows, read the interface metric with `GetIpInterfaceEntry` for the route's address family and interface. Set `InterfaceMetric` to `MIB_IPINTERFACE_ROW.Metric`. Set `EffectiveMetric` to `RouteMetric + InterfaceMetric`, which is the Metric column of `route print`. If the interface entry cannot be read, set `InterfaceMetric` and `EffectiveMetric` to `null`. Do not guess. Read each interface once per call and reuse the result. |
| R-04 | Linux and macOS have no separate interface metric that is added to the route metric. Set `InterfaceMetric` to `null`, and set `EffectiveMetric` to `RouteMetric`. Document this in the README and the living documents. |
| R-05 | `EffectiveMetric` is for display and comparison. Do not change route order, and do not use it to choose a route inside the library. |

### 3.4 Interface Status and Active Routes

| ID | Requirement |
|---|---|
| R-06 | Set `InterfaceStatus` for every route that `GetRoutes` returns. `Up` means the interface can carry traffic. `Down` means it cannot, including a disconnected adapter and an interface that is administratively down. `Unknown` means the status could not be read. Find the interface by `InterfaceIndex` when it is set, otherwise by `InterfaceName`. |
| R-07 | Windows: use the adapter's `OperationalStatus` from `NetworkInterface`. `Up` maps to `Up`. Any other status maps to `Down`. An interface that cannot be found is `Unknown`. Confirm on the user's Windows PC that this matches the Active Routes list of `route print`, including loopback, which is up. |
| R-08 | Add `ActiveOnly` to `NetworkRouteQuery`, default `false`. When it is true, return routes whose `InterfaceStatus` is `Up`, and also routes whose status is `Unknown`, so a route is not hidden only because its status could not be read. Exclude `Down`. When it is false, return the same routes as 2.8.0, including routes on down interfaces. Apply the filter after the platform reader, together with the other query filters. `GetRoutes(RouteFamily)` and the snapshot keep returning every route. |

Linux: an interface is `Up` when its flags include `IFF_UP` and `IFF_RUNNING`. Loopback reports operstate `unknown` while it is up, so do not use operstate alone. An interface with `IFF_UP` but without `IFF_RUNNING`, such as a bridge with no carrier, is `Down`. Read flags from `/sys/class/net/<name>/flags`, or from `NetworkInterface`. Linux can keep a route on a down interface and mark it `linkdown`; `ActiveOnly` removes that route.

macOS: an interface is `Up` when its flags include `IFF_UP` and `IFF_RUNNING`. Otherwise it is `Down`. If the flags cannot be read, the status is `Unknown`.

### 3.5 Interface Address

| ID | Requirement |
|---|---|
| R-09 | Fill `InterfaceAddresses` with the unicast addresses of the route's interface that have the same address family as the route. Set `InterfaceAddress` to the address that `route print` shows for that route when the operating system provides it, otherwise to the first address in `InterfaceAddresses`, otherwise `null`. Linux: use the route's preferred source (`RTA_PREFSRC`) when the netlink reader returns one. The `/proc` readers do not provide it. Windows and macOS: use the first unicast address of that family, and confirm against `route print` on Windows. Write addresses in the same form as the other address fields, including an IPv6 scope when .NET includes one. A down interface can still have addresses; return them. |

### 3.6 On-Link

| ID | Requirement |
|---|---|
| R-10 | Set `IsOnLink` to true when the route has no next-hop gateway, and false otherwise. Windows and Linux: the gateway is `0.0.0.0` for IPv4 or `::` for IPv6. macOS: the route flags do not include `RTF_GATEWAY`. The macOS reader already writes `0.0.0.0` or `::` when the gateway is not an IP address, so the gateway text agrees. Keep `Gateway` unchanged. The words "On-link" are display text and belong in Vestigium.Suite. |

### 3.7 Elevated Helper, Tests and Release

| ID | Requirement |
|---|---|
| R-11 | `GetRoutes` does not go through the elevated helper, so there is no route frame to extend. Rebuild `Vestigium.Helpers.Network.Elevated` and its host with 2.9.0, keep protocol version 1, and add no operation. The new `NetworkRoute` properties serialize with the record, so if a later operation returns routes, the fields travel with them. Add an Elevated test that a `NetworkRoute` with the new properties survives the existing JSON frame options, and that older JSON without them loads with the defaults. |
| R-12 | Add and run the tests in `PR22b -- TestSuite.md`. |
| R-13 | Publish `Vestigium.Helpers.Network` 2.9.0 and `Vestigium.Helpers.Network.Elevated` 1.7.0, and update documents as `PR22c -- Documentation.md` describes. The user publishes with vNugetPub. |

### 3.8 Suite Follow-up

These steps happen in `nwilkinsonlsnh/Vestigium.Suite` after both packages are published. They are not part of the library implementation. They are the vRoute changes of Route PR01, following the design the user agreed.

| ID | Requirement |
|---|---|
| S-01 | Update the Suite to `Vestigium.Helpers.Network` 2.9.0 and `Vestigium.Helpers.Network.Elevated` 1.7.0 on the Route PR01 branch. The library API in this slice stays as specified. |
| S-02 | The console default is a grouped view, with one group per adapter. Each adapter gets a header line with the adapter name, index, status and adapter metric, followed by an `Addresses:` line listing all of its addresses of both families. Beneath that, a table lists its routes with the columns Family, Destination, Gateway, Metric (effective) and Protocol. Gateway shows "On-link" for direct routes, when `IsOnLink` is true. |
| S-03 | By default, vRoute uses `ActiveOnly = true`, which includes adapters that are up and hides adapters that are down. Adapters whose status is unknown stay in the default view and show "Unknown". Add `--all` to include routes on adapters that are down, and group those routes at the bottom. |
| S-04 | Add an **Adapters** sheet to the workbook, with one row per adapter: name, index, status, adapter metric and all addresses. Build it as a shared component in `Cli/Vestigium.Suite.Cli.Core`, so vIpConfig can reuse it later. |
| S-05 | Keep the workbook **Routes** sheet flat, with one complete record per row. Include adapter name and index, Route metric, Adapter metric, Effective metric, Status, Interface address (the first entry in `InterfaceAddresses`, the addresses of the route's family), Mask and Persistent. |
| S-06 | CSV stays the flat Routes table. JSON nests routes under each adapter. |
| S-07 | Add workbook filter buttons. |
| S-08 | Set the Mask column width. |
| S-09 | Use the summary title "Summary". |

Both the grouped console view and the exports use the existing library data. `InterfaceAddresses` contains only the addresses of one route's family, and not every adapter has routes of both families. For the adapter's complete `Addresses:` line and the **Adapters** sheet, vRoute can use the existing `NetworkHelper.GetAdapters` and `NetworkAdapter.UnicastAddresses`, which already list both families, matching the adapter by index or name. On Windows, IPv4 and IPv6 can have different adapter metrics. If they differ for one adapter, show both in the adapter header and label each family. On Linux and macOS, where `InterfaceMetric` is null, leave the adapter metric blank or show a dash, and still show `EffectiveMetric`, which equals the route metric. No library API change is needed.

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2027-01-01 | Decided | User | Fix the library, not the executable. | vRoute should show what `route print` shows by using library data. |
| Q-02 | 2027-01-01 | Resolved | Design | Keep `Metric` and add `RouteMetric`, `InterfaceMetric` and `EffectiveMetric`. | Existing callers keep the route metric they already read. The effective metric is available without changing `Metric`. |
| Q-03 | 2027-01-01 | Resolved | Design | On Linux and macOS, `InterfaceMetric` is `null` and `EffectiveMetric` equals `RouteMetric`. | Those systems do not add an interface metric to the route metric. |
| Q-04 | 2027-01-01 | Resolved | Design | `ActiveOnly` defaults to `false`. | Existing callers keep receiving routes on down interfaces. vRoute can ask for active routes only. |
| Q-05 | 2027-01-01 | Resolved | Design | Use `InterfaceStatus` rather than a single `IsActive` flag. | A flag cannot tell "down" from "could not be read". |
| Q-06 | 2027-01-01 | Resolved | Design | Return both `InterfaceAddress` and `InterfaceAddresses`. | A caller can use one address or read the whole list. The Suite uses the first entry in `InterfaceAddresses` for its Interface address column. |
| Q-07 | 2027-01-01 | Resolved | Design | Versions 2.9.0 and 1.7.0. | Public API changes are additive. |
| Q-08 | 2027-01-01 | Decided | User | vRoute defaults to a grouped view, puts down adapters at the bottom with `--all`, and shares the Adapters workbook component through Cli.Core (section 3.8). | Agreed Suite design. The library API does not change. |

### 4.1 Compatibility

- No existing public member changes its name, type or position. Existing constructors, positional parameters and deconstruction of `NetworkRoute` and `NetworkRouteQuery` stay the same.
- `ActiveOnly` is added at the end of `NetworkRouteQuery` with default `false`. A caller that constructs the query by position still compiles. A caller that deconstructs `NetworkRouteQuery` into six variables must be checked; deconstruction of the new record has seven values.
- The default result of `GetRoutes` is unchanged, apart from the new properties.
- A `NetworkRoute` created by a caller, or saved by an older version, has `RouteMetric = 0`, `InterfaceMetric = null`, `EffectiveMetric = null`, `InterfaceStatus = Unspecified`, `InterfaceAddress = null`, an empty `InterfaceAddresses`, and `IsOnLink = false`, unless the caller sets them.
- `GetRoutes` is not elevated. Elevated 1.7.0 is rebuilt with 2.9.0 so the helper and the library beside it match.

## 5. Test Cases

See `PR22b -- TestSuite.md`.

## 6. Affected Documents

See `PR22c -- Documentation.md`.

## 7. Out of scope

- Changing `Metric`, route order, or route add, change and remove.
- Parsing `route print` output.
- Routes in tables other than the ones 2.8.0 already returns, such as the Linux local table.
- Changing neighbor, connection or statistics results.
- Suite changes themselves, which are the follow-ups in section 3.8.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR21, merged into `main` as `544bf84`. The numbering is per project: `_Network/PushRelease/Completed` ends at PR21, and neither `Active` nor `Completed` contains PR22. The Elevated changes are part of this slice and do not use an Elevated slice number.

The documentation is on `documentation/PR22-Route-Metrics-and-Interface-Status`, from `main` at `544bf84`. The implementation is on `feature/PR22-Route-Metrics-and-Interface-Status`, after this documentation is squash-merged into `main`.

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

## 9. Slices

- [x] `PR22a -- Implementation.md` — the change
- [x] `PR22b -- TestSuite.md` — what proves it
- [x] `PR22c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR22: Route Metrics and Interface Status. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Updated the Suite follow-up to the agreed vRoute design. The library API is unchanged. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR22 to Completed. PR22.09 (publishing both packages with vNugetPub) is done by the user. PR22.10–PR22.18 follow in Vestigium.Suite. |
