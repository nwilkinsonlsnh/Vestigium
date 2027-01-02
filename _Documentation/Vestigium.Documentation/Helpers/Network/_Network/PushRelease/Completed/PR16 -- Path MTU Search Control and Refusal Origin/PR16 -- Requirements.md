# PR16 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR16 — Path MTU Search Control and Refusal Origin
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR16 lets `PathMtu` limit its search to the MTU of the outgoing adapter, try the largest size first, and report whether a too-big packet was refused by this computer or by a router on the path. All three work on Windows, Linux and macOS, in-process and through the elevated helper. The result is published to NuGet as `Vestigium.Helpers.Network` 2.3.0 and `Vestigium.Helpers.Network.Elevated` 1.1.0.

This is the library slice chosen after vTrace PR01 in `nwilkinsonlsnh/Vestigium.Suite` was merged. The vTrace changes are a separate consumer slice, Trace PR02.

| Part | Slice | Project | Description |
|---|---|---|---|
| 01 | Helpers.Network PR16 | `Vestigium.Helpers.Network` (Vestigium repo) | Path MTU Search Control and Refusal Origin. Adds the adapter MTU limit, the largest-size-first search and the refusal origin, and publishes 2.3.0 to NuGet. |
| 01 | Helpers.Network PR16 (PR16.05) | `Vestigium.Helpers.Network.Elevated` (Vestigium repo) | Forwards the new options to the elevated helper and returns the new fields, and publishes 1.1.0. Folded into this slice. |
| 02 | Trace PR02 | vTrace | Consumer follow-up. Moves the Suite to the two new packages and changes the vTrace MTU search and display. |

Done means:

- `PathMtu` can cap the search at the MTU of the adapter that carries the probe, for IPv4 and IPv6.
- With the new search option, a path that carries the largest size finishes in one try.
- Every too-big try says whether this computer refused it, a router on the path refused it, or the origin is unknown.
- Elevated runs give the same results, and messages from older helpers are still read.
- The cross-platform tests and the elevated helper tests pass on all three systems, built from source.
- `Vestigium.Helpers.Network` 2.3.0 and `Vestigium.Helpers.Network.Elevated` 1.1.0 are on NuGet.

## 2. Motivation

On Windows, vTrace PR01 run with `--mtu --max-payload 8972` found the correct path MTU of 1500: payload 1472 passed and 1473 failed. The table was still confusing. The adapter is set to 1500, and Windows refused larger packets on the spot, but those rows showed `TooBig` with 0 ms, the same outcome as a router refusing a packet. The rows also followed the bisection order, so the sizes jumped around. A normal path that carries 1500 needs about twelve tries before the search reaches the top.

The search is in `PathMtuEngine`, and the transports discard why a packet was refused. The fix belongs in the library, so every caller gets it and no tool copies the search.

| API | Platform | Gap in 2.2.0 | Fixed by |
|---|---|---|---|
| `PathMtu` | All | Does not read the adapter's MTU and sends sizes the adapter refuses. No public API returns the outgoing adapter for a destination. | R-01 to R-08 |
| `NetworkAdapter.Mtu` | All | Holds the IPv4 MTU when there is one, and uses the IPv6 MTU only when the IPv4 MTU is missing. | R-05 |
| `PathMtu` | All | Always probes `MinPayload` first and then bisects upward. | R-09 to R-14 |
| `PathMtuTry` | All | A `TooBig` try does not say where the packet was refused, which address answered, or the transport's detail. | R-15 to R-23 |
| `WindowsIcmpTransport` | Windows | A missing reply address and a failed call are both filled in with the destination address, so the recorded address does not show who answered. | R-19 to R-21 |
| `PathMtuElevationRequest` | All | Carries only the options of 2.2.0. The forwarded limits do not subtract the first attempt made by the caller. | R-24 to R-28 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4. New fields on existing records are `init` properties, so existing constructors and deconstructions keep working.

### 3.1 Adapter MTU

| ID | Requirement |
|---|---|
| R-01 | `PathMtuOptions.LimitToAdapterMtu` is a `bool`, `false` by default. When it is `true`, the search does not exceed the MTU of the outgoing adapter. When it is `false`, the limits are those of 2.2.0 (Q-03). |
| R-02 | `NetworkHelper.GetEgressAsync(string target, NetworkEgressQuery? query = null, CancellationToken cancellation = default)` is a public lookup that returns a `Task<NetworkEgress?>`. `NetworkEgressQuery` has `InterfaceIndex` (0 by default), `SourceAddress` and `Family` (`RouteFamily`, `All` by default). `NetworkEgress` is a record with `ResolvedAddress`, `Family`, `AdapterId`, `AdapterName`, `InterfaceIndex`, `SourceAddress`, `int? Mtu` and `int? MaxPayload`. `MaxPayload` is the MTU less the headers of that family. The lookup sends no ICMP probe and needs no administrator or root rights. |
| R-03 | The lookup resolves the target with the same rules as `PathMtu` (`IcmpTransportFactory.ResolveTargetAsync`): an explicit `Family` wins, otherwise a `SourceAddress` chooses the family. Invalid pins keep the errors of `EgressBind.Validate`. A source address of the other family is an `ArgumentException`. |
| R-04 | The adapter is chosen in this order. An `InterfaceIndex` of 1 or more selects that adapter. Otherwise a `SourceAddress` selects the adapter that owns it. Otherwise a loopback destination selects the loopback adapter, and an IPv6 link-local destination with a scope selects the adapter of that scope. Otherwise the operating system's choice of local address, read from a UDP socket that is connected to the destination without sending data, selects the adapter that owns that address. When that gives no single adapter, `GetRoutes` for the family decides: the longest matching prefix wins, then the lowest metric, matching the route to the adapter by interface index or interface name. Input that is valid but matches no adapter returns null. |
| R-05 | The MTU is read for the family of the resolved destination. IPv4 reads `GetIPv4Properties().Mtu`; IPv6 reads `GetIPv6Properties().Mtu`, even when the same adapter also has an IPv4 MTU. If that value is missing or not greater than the headers, the lookup tries the system's fallback for that family (section 3.5). An MTU that is still missing is unknown. `NetworkAdapter.Mtu` keeps its meaning. On Windows, the loopback interface reports an MTU of 4,294,967,295 (`0xFFFFFFFF`), which .NET reads as `-1`. `GetEgressAsync` returns `null` for `Mtu` and `MaxPayload`, and `PathMtu` keeps the previous limits, as it does for any unknown adapter MTU. Linux and macOS return their reported loopback MTUs. Windows adapters that report a usable MTU still return it. |
| R-06 | For a known adapter MTU, the adapter's largest payload is the MTU less 28 for IPv4 and less 48 for IPv6. With `LimitToAdapterMtu`, the effective maximum is the smaller of this value and the maximum that 2.2.0 would use. The option only lowers the maximum: an adapter with jumbo frames does not raise the default of 1472 (IPv4) or 1452 (IPv6), and a smaller explicit `MaxPayload` stays as given. The cap applies to explicit and default maximums. |
| R-07 | If the adapter or its MTU is unknown, or reading it fails, the search keeps the limits of 2.2.0. If the adapter's largest payload is below `MinPayload` and `LimitToAdapterMtu` is `true`, no probe in the caller's range can be sent within the adapter limit: the job ends as `Failed` without sending a probe (Q-05). |
| R-08 | `PathMtuResult` gains three optional `int?` fields: `AdapterMtu`, `RequestedMaxPayload` and `EffectiveMaxPayload`. `AdapterMtu` is the MTU found, or null when unknown. `RequestedMaxPayload` is the maximum that 2.2.0 would use for the same options and family, before the adapter cap. `EffectiveMaxPayload` is the maximum the search uses. The adapter is looked up once per job after the target is resolved, whether or not `LimitToAdapterMtu` is set, so the MTU is reported and can be used to classify refusals. The lookup does not change the caller's options. `HitCeiling` stays true when `LargestPayload` reaches the effective maximum; a caller sees that the adapter capped the search because `EffectiveMaxPayload` is less than `RequestedMaxPayload`. |

### 3.2 Largest Size First

| ID | Requirement |
|---|---|
| R-09 | `PathMtuOptions.StartWithMaxPayload` is a `bool`, `false` by default. When it is `false`, the search order of 2.2.0 stays: `MinPayload` first, then bisection. When it is `true`, the first probe is the effective maximum. |
| R-10 | If the first probe passes, the search stops. `LargestPayload` is the effective maximum and `HitCeiling` is `true`. With an adapter limit, one try is enough on a path that carries the adapter's MTU. |
| R-11 | If the first probe is `TooBig`, the search probes `MinPayload`. If the minimum does not pass, the search ends as it does today. If it passes, the search bisects between `MinPayload` and the sizes below the effective maximum, with the existing rules: `TooBig` lowers the upper bound, `Passed` raises the lower bound, and `Unknown` does not lower the ceiling. |
| R-12 | If the first probe times out or is otherwise `Unknown`, the search falls back to `MinPayload`. If the minimum does not pass, the search ends. If it passes, the maximum stays recorded as unknown and is not probed again, and the search bisects below it. The result is not marked as having reached the ceiling. |
| R-13 | If the effective maximum equals `MinPayload`, the largest-size-first search sends only one probe. A payload-restricted reply is never `Passed`. `Tries` stays in the order the probes were sent. Cancellation returns the tries made so far. |
| R-14 | Every probe counts against `MaxDuration` (60 seconds by default) and `MaxProbes` (64 by default), including the first maximum probe and the fallback to the minimum. The lookup time after target resolution counts toward `MaxDuration`. `LimitReached` names the limit that stopped the search. |

### 3.3 Refusal Origin

| ID | Requirement |
|---|---|
| R-15 | A new public enum `PathMtuTooBigOrigin` has `Unknown`, `Local` and `Path`. `PathMtuTry` gains three optional fields: `PathMtuTooBigOrigin? TooBigOrigin`, `string? ReplyAddress` and `string? Detail`. `PathMtuOutcome` keeps `Passed`, `TooBig` and `Unknown` with their current meaning. |
| R-16 | `TooBigOrigin` is set only when `Outcome` is `TooBig`, and is `Unknown` when the transport gives no origin. For other outcomes it is null. `ReplyAddress` is the address that actually answered the probe, for a passed probe or a received ICMP message, and null when nothing answered or this computer refused the packet. `Detail` copies the transport's detail and, for an origin decided by the Windows heuristic, adds which rule decided it. |
| R-17 | `Local` is a socket error `SocketError.MessageSize` (`MessageTooLong`) on sending, on Linux and macOS; a Linux error-queue entry with `SO_EE_ORIGIN_LOCAL` and `EMSGSIZE`; and a Windows no-reply error 10040 (`WSAEMSGSIZE`) or 11009 (`IP_PACKET_TOO_BIG`) through `MapWindowsError`. For a Windows no-reply 11009, R-21 records the basis in `Detail`. |
| R-18 | `Path` is a received ICMPv4 destination unreachable message, type 3 code 4 (fragmentation needed), or a received ICMPv6 packet too big message, type 2. `ReplyAddress` is the sender. On Linux this includes an error-queue entry with origin ICMP or ICMPv6. The origin comes from structured data, never from matching words in `Detail`. |
| R-19 | Windows keeps the responder address of a reply whose status is 11009, for `IcmpSendEcho2Ex` and `Icmp6SendEcho2`, and passes it to `MapWindowsStatus`. The transport also records whether Windows returned an address at all, separately from the destination that `IcmpProbeReply.Address` substitutes today. The existing `Address` values seen by `IcmpEcho`, `IcmpTrace`, `Pathping` and their aliases do not change. |
| R-20 | A Windows 11009 reply status is ambiguous, because the same status can come from this computer or from a router. A returned address is a distinct reply when it is not empty, not `0.0.0.0` or `::`, not the destination, and not an address of this computer. |
| R-21 | Windows 11009 heuristic, in order. A distinct reply from `MapWindowsStatus` is `Path`, with that address. Otherwise, if the adapter MTU is known and the packet `Size` is greater than it, the origin is `Local`. Otherwise, if there is no distinct reply and the measured elapsed time of the call is less than 1 ms, the origin is `Local`. Otherwise a no-reply 11009 through `MapWindowsError` is `Local`, as R-17 says, and a reply status 11009 through `MapWindowsStatus` is `Unknown`. The elapsed time is the stopwatch time around the call, not the whole-millisecond round trip time Windows returns. A missing reply address alone never decides the origin. This heuristic does not change a definite Linux or macOS origin. |
| R-22 | On Linux, when sending or receiving throws `MessageSize`, the transport first reads the error queue, if one is pending, and uses that entry's origin and reported MTU. A send error with no entry is `Local`. A receive error with no entry is `Unknown`, because the receive error alone does not show who refused the packet. |
| R-23 | `IcmpEchoEngine`, `IcmpTraceEngine` and `PathpingEngine` share the transport. Their public results, outcomes and search behavior stay as in 2.2.0. |

### 3.4 Elevated Forwarding

| ID | Requirement |
|---|---|
| R-24 | `PathMtuElevationRequest` gains two optional `bool?` fields, `LimitToAdapterMtu` and `StartWithMaxPayload`. `PathMtuEngine` forwards both. `OperationDispatcher` in `Vestigium.Helpers.Network.Elevated` copies them into the `PathMtuOptions` it runs. The elevated helper does its own adapter lookup and returns the whole `PathMtuResult`, including the new result and try fields. |
| R-25 | All new fields are optional and nullable. Null fields are left out of the JSON, as `ElevationProtocol.JsonOptions` already does. A missing request field means `false`. A result from an older helper without the new fields is read with those fields null. `ElevationProtocol.ProtocolVersion` stays 1. |
| R-26 | A new caller with an old helper still gets a readable result, produced by the old search, because the old helper ignores fields it does not know. A null `EffectiveMaxPayload` tells the caller that the helper did not report the new behavior. The recommended pairing is 2.3.0 with 1.1.0, published together in dependency order. |
| R-27 | An elevated run shares one budget with the caller. The caller forwards the remaining probes and the remaining time: `MaxProbes` and `MaxDuration` less the first attempt and the time already used. If no probe remains, or less than 100 ms remains (the smallest duration `RequestValidator.ValidatePathMtu` accepts), the caller does not start the elevated run and returns the result with `LimitReached` set to `MaxProbes` or `MaxDuration`. Other validation limits stay. Elevation still happens only when the first probe is `ProtocolForbidden`. |
| R-28 | `Vestigium.Helpers.Network` still does not reference `Vestigium.Helpers.Network.Elevated`. No operation is added to the allow-list, and the helper's privileges do not change. |

### 3.5 Platforms

| Behavior | Windows | Linux | macOS |
|---|---|---|---|
| Adapter MTU | `GetIPv4Properties()` or `GetIPv6Properties()` of the chosen adapter. Interface indexes and routes from IP Helper. Windows route ties use the route metric; the local address of a connected UDP socket is checked first. The loopback interface reports `0xFFFFFFFF` (-1 in .NET), which is unknown (`null`); the search keeps its previous limits. | The same .NET properties. Fallback: `/proc/sys/net/ipv6/conf/<name>/mtu` for IPv6 and `/sys/class/net/<name>/mtu` for IPv4, through `NetworkTestHooks.ProcPath`. Route fallback matches `InterfaceName` too, because routes read from `/proc` can have no index. | The same .NET properties. Routes from sysctl in `NetworkMacTables`, and the interface index from `if_nametoindex` when needed. IPv4 and IPv6 share the interface MTU. |
| Largest size first | The same search in `PathMtuEngine`, with don't-fragment set as in PR15. | The same search, over the datagram ICMP socket or the raw socket. | The same search, over the datagram ICMP socket. |
| Local refusal | No-reply 10040 and 11009, and ambiguous 11009 by R-21. | `MessageSize` on sending, or a local error-queue entry. | `MessageSize` on sending. |
| Path refusal | A 11009 reply status with a distinct responder address, which is kept. | Error-queue entries from ICMP type 3 code 4 and ICMPv6 type 2, and the same messages read by the raw socket. | Received ICMP type 3 code 4 and ICMPv6 type 2 that match the probe. |
| Elevated | The Windows helper uses the same `OperationDispatcher`. | The Linux helper uses the same dispatcher, with sudo or with capabilities, since `PathMtu` is a socket operation. | The macOS helper uses the same dispatcher. |

| ID | Requirement |
|---|---|
| R-36 | Windows, Linux and macOS implement the table above with the same public API and the same results for the same network conditions. The only difference allowed is that Windows can return `Unknown` for an ambiguous 11009, as R-21 describes. `Vestigium.Helpers.Network` still starts no processes. |

### 3.6 Tests and Release

| ID | Requirement |
|---|---|
| R-29 | `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gains tests for the adapter lookup, the cap, both search orders and the refusal origins, using `IcmpTransportFactory.UseForTests`, a new internal egress test seam and the existing parsers. `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gains forwarding and compatibility tests. |
| R-30 | Existing tests keep passing. The version assertions in `PR15_U46_Project_file_is_2_2_0_and_MIT` and in `PR01ProtocolAndValidationTests` and `PR01PlatformAndSessionTests` are updated to the new versions. `Vestigium.Helpers.Network.Tests` keeps its tests. |
| R-31 | Before anything is published, the change is tested from source: both libraries and their tests are built from the feature branch, locally and in `.github/workflows/network-tests.yml` on `windows-latest`, `ubuntu-latest` and `macos-latest`. A consumer can be checked against locally packed packages. Testing does not need a NuGet publish. |
| R-32 | On the feature branch, `Vestigium.Helpers.Network.csproj` is set to 2.3.0, and `Vestigium.Helpers.Network.Elevated.csproj` and `Vestigium.Helpers.Network.Elevated.Host.csproj` are set to 1.1.0. Both packages set `PackageReleaseNotes` and keep `PackageLicenseExpression` as `MIT`. The Elevated package depends on `Vestigium.Helpers.Network` 2.3.0. |
| R-33 | At close-out, the living requirements and design documents of both packages and both package READMEs are audited against the code and updated. |
| R-34 | After the feature is squash-merged into `main`, the user publishes both packages with vNugetPub through the `publish-nuget.yml` workflow and Trusted Publishing: `Vestigium.Helpers.Network` 2.3.0 first, then `Vestigium.Helpers.Network.Elevated` 1.1.0. |
| R-35 | The consumer follow-up is a separate `nwilkinsonlsnh/Vestigium.Suite` slice, Trace PR02 for vTrace. It sets `VestigiumNetworkVersion` to 2.3.0 and `VestigiumNetworkElevatedVersion` to 1.1.0 in `Directory.Build.props`, turns on both new options by default for vTrace, and adds an `Adapter MTU` summary row, a note when `--max-payload` exceeds the adapter MTU, the outcome `Too big (this PC)` with time `-`, the outcome `Too big (path)`, and `Passed (largest)` on the winning row. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-30 | Decided | User | After merging vTrace PR01, add the four MTU improvements to Helpers.Network first, then follow with a vTrace slice. | The search and the transports live in this library. |
| Q-02 | 2026-12-30 | Decided | User | Windows, Linux and macOS are all supported. | The release is to be truly cross-platform. |
| Q-03 | 2026-12-30 | Resolved | Design | `LimitToAdapterMtu` and `StartWithMaxPayload` default to `false` in the library. Trace PR02 turns both on in vTrace. | Existing callers keep the search of 2.2.0, as with the opt-in options of PR15. |
| Q-04 | 2026-12-30 | Resolved | Design | The adapter MTU is looked up for every job and reported even when `LimitToAdapterMtu` is `false`. | Consumers can show it, and the Windows heuristic can use it for callers that turn the cap off. |
| Q-05 | 2026-12-30 | Resolved | Design | If the adapter cannot carry `MinPayload` and the cap is on, the job fails without sending. | Sending would break the cap, and no size in the caller's range fits. |
| Q-06 | 2026-12-30 | Resolved | Design | The Elevated changes are PR16.05 of this slice. | The two packages change one message together. Helpers.Network.Elevated keeps its own numbering, and its next separate slice is still Elevated PR02. |
| Q-07 | 2026-12-30 | Resolved | Design | About 0 ms means a stopwatch time below 1 ms. | Windows reports round trip times in whole milliseconds, which can be 0 for a nearby router too. |
| Q-08 | 2026-12-30 | Resolved | Design | The refusal origin is reported for every too-big try, without an option. | It is additional information and does not change the outcome. |

### 4.1 Compatibility

2.3.0 and 1.1.0 are minor releases. New members are additive. Existing enum values, constructors and defaults stay.

- With both new options off, the search order and the limits are those of 2.2.0. Each job also does one local adapter lookup.
- Every elevated `PathMtu` run receives the remaining budget (R-27), so the total across the caller and the helper stays within the caller's limits.
- The public fields of `IcmpEcho`, `IcmpTrace` and `Pathping` do not change.

## 5. Test Cases

The cases are proved by the tests in `PR16b -- TestSuite.md`.

| ID | Requirement | Case | Expected |
|---|---|---|---|
| TC-01 | R-01 to R-08 | An adapter MTU of 1500 and `MaxPayload` 8972, for IPv4, and the same adapter for IPv6. | Effective maximum 1472 or 1452; the requested maximum is kept in the result. |
| TC-02 | R-04 | Pinned interface, pinned source, IPv6 destination and unpinned destination. | The matching adapter. |
| TC-03 | R-09 to R-13 | Largest size first on a path that carries 1500, and on a path that carries less. | One try; or the maximum, the minimum and a bisection. |
| TC-04 | R-14, R-27 | Time and probe limits, in-process and elevated. | The total stays within the limits. |
| TC-05 | R-15 to R-22 | Local, path and ambiguous refusals from each transport. | `Local`, `Path` or `Unknown`, with the responder when there is one. |
| TC-06 | R-24 to R-26 | Elevated round trip, and messages without the new fields. | New fields forwarded; old messages read. |

## 6. Affected Documents

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | New decisions, roadmap and version. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Egress lookup, path MTU search, ICMP transport and version. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Forwarded options and compatible messages. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Forwarding and versions. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.3.0 and the new APIs. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.1.0 and the dependency on 2.3.0. |
| `nwilkinsonlsnh/Vestigium.Web`: `index.html` | Both package versions, after publishing. |

## 7. Out of scope

- vTrace, TraceIQ and every other change in `nwilkinsonlsnh/Vestigium.Suite`, which is Trace PR02.
- Raising the default maximum above 1472 (IPv4) or 1452 (IPv6) on adapters with jumbo frames.
- Changing `NetworkAdapter.Mtu`, and changing the public results of echo, trace and pathping.
- New `PathMtuOutcome` values.
- `Vestigium.Helpers.Network.RawSocket`, which stays at 1.1.1 and keeps working because the new members are additive.
- Changing the route table or the adapter configuration.

## 8. Path

The documentation is on `documentation/PR16-Helpers-Network-path-mtu-search-control-and-refusal-origin`, from `main` at `47e3e93`. The implementation is on `feature/PR16-Helpers-Network-path-mtu-search-control-and-refusal-origin`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR16.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR16.02 | Vestigium.Helpers.Network | Add the public egress interface lookup and the adapter MTU limit (R-01 to R-08). |
| PR16.03 | Vestigium.Helpers.Network | Add the largest-size-first search (R-09 to R-14). |
| PR16.04 | Vestigium.Helpers.Network | Record the origin, responder and detail of each too-big refusal on Windows, Linux and macOS (R-15 to R-23). |
| PR16.05 | Vestigium.Helpers.Network.Elevated | Forward the new options and return the new result fields through the elevated helper, within one shared search budget (R-24 to R-28). |
| PR16.06 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the tests and run them from source on Windows, Linux and macOS (R-29 to R-31). |
| PR16.07 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.3.0 and 1.1.0, update the package notes, READMEs and living documents, pack locally, move this folder to `Completed`, and squash-merge the feature into `main` (R-32, R-33). |
| PR16.08 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.3.0, then `Vestigium.Helpers.Network.Elevated` 1.1.0, through Trusted Publishing (R-34). |
| PR16.09 | Vestigium.Suite | Separate consumer slice, Trace PR02, moves to both packages and updates vTrace (R-35). |

## 9. Slices

- [x] `PR16a -- Implementation.md` — the change
- [x] `PR16b -- TestSuite.md` — what proves it
- [x] `PR16c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 30 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR16: Path MTU Search Control and Refusal Origin. |
