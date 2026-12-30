# PR15b — Network Diagnostics Gaps and Cross-Platform Support — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR15-TEST
**Version:** 4
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR15 -- Requirements.md`, `PR15a -- Implementation.md`, `PR15c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR15 changes. The cases map to section 3 of `PR15 -- Requirements.md`.

---

## 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` is new, targets `net10.0`, uses xUnit, and is listed under `/Tests/Helpers/Network/` in `Vestigium.slnx`. `Vestigium.Helpers.Network` grants it `InternalsVisibleTo`.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps its tests. Tests that expect the old behavior of section 4.1 of the requirements are updated.
- Existing tests updated for PR15 behavior: `NetworkPrintAsyncTests.Cancelled_token_throws_before_the_hop` names the `(RouteFamily, CancellationToken)` overload of `GetRoutesAsync` (R-42); `PathpingBindTests` checks the egress bind in the rewritten UDP probe and the bind passed by the pathping sample (R-03, R-34); `NetworkHotspotTests.Subnet_more_guards_and_kinds` expects `PtrHint` for a `/16` (R-12); `NetworkSubnetTests.Describe_ipv6_slash32` expects the IPv6 `SubnetMask` (R-14); `Branch90CrapLinuxTablesTests` and `NetworkCoverageBoostTests.Linux_tables_parse_proc_fixtures` expect `Unreachable` for NUD_FAILED and upper-case MAC addresses (R-54, R-57).
- Regressions found by the existing tests were fixed in the library: the `icmpTrace` job kind, the `pathping-` job id prefix, the family-pin check of an IP literal at job creation, and the `unresolved` probe detail.
- The name of each new test method starts with `PR15_` and the number of its case.

---

## 2. Cases

A case marked with a platform runs only there and is skipped elsewhere. Fixture cases run everywhere.

| ID | Requirement | Case | Expected | Platform |
|---|---|---|---|---|
| U-01 | R-01, R-02 | Platform switch; a scan of the source for `Process.Start`. | The right reader; no process is started. | All |
| U-02 | R-03 | Pin a UDP socket to the loopback interface for IPv4 and IPv6. | The pin holds. | All |
| U-03 | R-04 | Bound and unbound echo to `127.0.0.1` and `::1`. | Success without elevation. | Windows |
| U-04 | R-05 | Echo to loopback; a time-exceeded fixture from the error queue. | Success; the hop address is read. | Linux |
| U-05 | R-06 | Echo to loopback; a time-exceeded fixture. | Success; the hop address is read. | macOS |
| U-06 | R-07 | A transport that cannot open a socket. | `ProtocolForbidden` with the missing right. | All |
| U-07 | R-08 | `Family` Pv4 and Pv6 on `localhost`. | The matching address. | All |
| U-08 | R-09 | `PlanByNetworks(10.0.0.0/24, 3)` limited; `PlanByHosts` with `NetworkCount` 2. | Three `/26` and one unused `/26`; two networks and the rest unused. | All |
| U-09 | R-10 | In-order `PackVlsm` with a gap. | The gap is in `Unused`. | All |
| U-10 | R-11 | Host pages of `10.0.0.0/16` and `2001:db8::/64`; the old overload above 1024. | The pages; the old overload still throws. | All |
| U-11 | R-12 | `10.0.0.0/8`, `10.1.0.0/20`, `2001:db8::/32`, `2001:db8::/33`. | The expected zones. | All |
| U-12 | R-13 | `255.0.255.0`. | `ArgumentException`. | All |
| U-13 | R-14, R-15 | `2001:db8::/48`; a plan with a count above `int.MaxValue`. | IPv6 fields filled; the plan succeeds. | All |
| U-14 | R-16 | A local DNS server and a pinned source. | The server sees the pinned source. | All |
| U-15 | R-17 | Resolver file fixtures. | The expected servers. | All |
| U-16 | R-18 | A TCP server that stalls and one that closes. | `Timeout` and `Failed`. | All |
| U-17 | R-19, R-20 | An SOA fixture; parallel lookups. | All SOA fields; results in order. | All |
| U-18 | R-21 | Each response code. | The mapped status. | All |
| U-19 | R-22 | `OnHop` and `TraceStream` to loopback. | Hops in order before the job ends. | All |
| U-20 | R-23 | `ResolveNames` false. | No lookup and no name. | All |
| U-21 | R-24, R-25 | A pinned trace; a host name; reused options. | The pin is used; `ResolvedAddress` is set; options unchanged. | All |
| U-22 | R-26 | UDP and TCP probes with error fixtures. | The hop address. | Linux, macOS |
| U-23 | R-26 | UDP trace without elevation. | `ProtocolForbidden` for intermediate hops. | Windows |
| U-24 | R-27, R-28 | Path MTU to `127.0.0.1` and `::1`. | MTU is payload plus 28 or 48. | All |
| U-25 | R-29 | A transport that never answers; cancellation. | Stops at the limit; cancelled with tries so far. | All |
| U-26 | R-30, R-31 | Unreachable, too-big and restricted fixtures; IPv6 socket option. | Only too-big shrinks; `IPV6_DONTFRAG` is set. | All |
| U-27 | R-32 to R-35 | Pathping to loopback with callbacks, `Protocol`, 30 probes and `MaxDuration`. | Callbacks in order; options applied; bounded. | All |
| U-28 | R-36 | IPv4 and IPv6 listeners of the test process. | The test process ID. | Windows |
| U-29 | R-37 | IPv4 and IPv6 listeners of the test process. | The test process ID. | Linux |
| U-30 | R-38 | IPv4 and IPv6 listeners of the test process. | The test process ID. | macOS |
| U-31 | R-39 | Each new filter. | Only matching rows. | All |
| U-32 | R-40, R-41 | Statistics. | IP and ICMP snapshots present. | All |
| U-33 | R-42 | Each route filter. | Only matching routes. | All |
| U-34 | R-43 | A persistent-store fixture. | Only stored routes are persistent. | Windows |
| U-35 | R-44 | Routes on the host and a netlink fixture. | Interface index and protocol set. | Linux |
| U-36 | R-45 | Routes on the host and a sysctl fixture. | Routes present with interface indexes. | macOS |
| U-37 | R-46, R-47 | Routes as a normal user. | Consistent `Mask` and `Protocol`. | All |
| U-38 | R-48 to R-52 | A local TLS server with a valid, a mismatched and an expired certificate. | The fields and flags match. | All |
| U-39 | R-53 | Default options; an unresolvable name. | Revocation off; `Unresolved`. | All |
| U-40 | R-54 | Each Windows neighbor state. | The correct name. | Windows |
| U-41 | R-55 | Neighbors on the host and a netlink fixture. | IPv4 and IPv6 rows with indexes. | Linux |
| U-42 | R-56 | Neighbors on the host and a sysctl fixture. | IPv4 and IPv6 rows with indexes. | macOS |
| U-43 | R-57 | Each neighbor filter. | Only matching rows. | All |
| U-44 | R-58, R-59 | Probe the default gateway; cancel a probe. | Found when a gateway exists; cancellation throws. | All |
| U-45 | R-60 | Adapters. | Every adapter with an address has an index. | All |
| U-46 | R-64 | The project file. | 2.2.0 and MIT. | All |
| U-47 | R-68 | NetworkManager, networkd and macOS DHCP fixtures. | DHCP server and lease times filled. | All |
| U-48 | R-69, R-70 | Release and renew against a fake platform; an adapter without DHCP. | The right call; `NotApplicable`. | All |
| U-49 | R-71 to R-73 | DNS cache fixtures and the support of each system. | Rows parsed; unsupported actions are `NotSupported` with a reason. | All |
| U-54 | R-72, R-80 | `GetDnsCache` with a provider attached and disabled, on Windows and with a refused Linux read. | Windows returns the rows; the refused Linux read is `NeedsElevation`. | All |
| U-50 | R-74 | `GetActionSupport`. | Matches the running system. | All |
| U-51 | R-75 to R-79 | A fake provider, disabled and enabled; no provider. | `NeedsElevation`; the provider is called; old behavior without a provider. | All |
| U-52 | R-80 | Hidden owners and a refused default trace with elevation off. | `OwnerHidden`; UDP fallback with `ElevationSuggested`. | All |
| U-53 | R-76 | The project file. | No reference to `Vestigium.Helpers.Network.Elevated`. | All |

---

## 3. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the `windows-latest` job also runs the existing `Vestigium.Helpers.Network.Tests` for changes under `Helpers/Network/` and `Tests/Helpers/Network/`. The Linux job allows datagram ICMP for the runner's group. A separate Linux step with ICMP refused checks R-07.

---

## 4. Manual Cases

| ID | Requirement | Steps | Expected | Result |
|---|---|---|---|---|
| T-01 | R-22, R-27 | Trace and path MTU to `1.1.1.1` on each system. | Hops stream; an MTU is found. | Pending. |
| T-02 | R-48 to R-52 | `ProbeTls` to `example.com:443` on each system. | A valid chain and cipher. | Pending. |
| T-03 | R-66 | Publish with vNugetPub. | 2.2.0 is on NuGet. | Pending. |
| T-04 | R-69 to R-73 | Run each supported action as administrator or root on a test machine. | The action succeeds. | Pending. |

---

## 5. Not covered

- Networks that block ICMP entirely.
- Route writing.
- Real DHCP release in CI, because it would cut the runner's network.

---

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR15 test cases. |
| 2 | 29 Dec 2026 | Nathaniel Wilkinson | Renumbered to PR15 and added action and elevation cases. |
| 3 | 29 Dec 2026 | Nathaniel Wilkinson | Added the DNS cache listing privilege case. |
| 4 | 30 Dec 2026 | Nathaniel Wilkinson | Recorded the existing tests updated for PR15 and the Windows CI run of the existing test project. |
