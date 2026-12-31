# PR17 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR17 — Parallel Pathping and Elevated Forwarding
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR17 makes `Pathping` find the route and sample several hops at the same time, as vTrace does when it finds a route. It also sends the whole path ping to the elevated helper when Linux refuses ICMP to a normal user and the helper is enabled. It fixes three PR16 tests that fail when the tests run as an administrator. The result is published to NuGet as `Vestigium.Helpers.Network` 2.4.0 and `Vestigium.Helpers.Network.Elevated` 1.2.0, both under MIT.

This is the library slice chosen after Trace PR02 in `nwilkinsonlsnh/Vestigium.Suite` was merged. The Elevated changes are part of this slice, in the same four files. vPathPing is a separate consumer slice, PathPing PR01.

Done means:

- `Pathping` discovers and samples up to 10 hops at a time by default, and a caller can choose 1 to 30.
- With the defaults, a 10-hop path ping spends about 2 s sampling instead of about 18 s or more.
- Results and `OnHop` reports stay in hop order, and cancellation, `MaxDuration`, the UDP fallback and `NeedsElevation` keep working.
- In privileged mode on Linux, both route discovery and sampling use ICMP when the elevated helper is enabled.
- PR16_U29, PR16_U32 and PR16_U33 run and pass whether or not the test process is an administrator.
- The cross-platform tests and the elevated helper tests pass on all three systems, built from source.
- `Vestigium.Helpers.Network` 2.4.0 and `Vestigium.Helpers.Network.Elevated` 1.2.0 are on NuGet.

## 2. Motivation

The user wants Vestigium's tools to be fast, like TraceIQ, rather than slow like Microsoft's `tracert`. vTrace became fast by setting `ParallelHops` to 10. In 2.3.0, `PathpingEngine.ToTrace` does not set `ParallelHops`, so route discovery uses the `IcmpTraceOptions` default of 1. `PathpingEngine` then samples one hop after another. Each hop gets 10 samples by default, with a 200 ms `SampleInterval` between them. For 10 hops that is at least 9 × 200 ms × 10 = 18 s of waiting, before counting reply times and the time spent finding the route.

On Linux, when ICMP is refused and the helper is enabled, only the route discovery step of `Pathping` goes to the helper, as a `Trace` request. The sampling step still runs in the caller's process, where its ICMP probes are refused and count as lost. The helper already accepts a `Pathping` request, but the library never sends one.

| API | Platform | Gap in 2.3.0 and Elevated 1.1.0 | Fixed by |
|---|---|---|---|
| `PathpingOptions` | All | No `ParallelHops`. Route discovery probes one hop at a time. | R-01 to R-03 |
| `PathpingEngine` | All | Samples hops one after another. | R-04 to R-13 |
| `PathpingElevationRequest` | All | No `ParallelHops`. `NetworkHelper.Pathping` never sends this request. | R-14 to R-19 |
| `RequestValidator.ValidatePathping` | All | Rejects `ProbesPerHop` above 20 and `SampleIntervalMs` below 10, although the library and the vPathPing docs allow 1 to 30 probes and an interval of 0 or more. | R-20, R-21 |
| PR16_U29, PR16_U32, PR16_U33 | Windows CI | Assume the test process is not an administrator. GitHub's Windows runner is one, so the library runs the request directly, as designed, and the tests fail. | R-24, R-25 |

The other remaining Vestigium-CLI 1.4.0 tools, vNetstat, vRoute, vTls, vIpConfig and vArp, already have the library APIs they need.

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4. New fields on existing records are `init` properties, so existing constructors and deconstructions keep working.

### 3.1 Parallel Option and Route Discovery

| ID | Requirement |
|---|---|
| R-01 | `PathpingOptions` gains `public int ParallelHops { get; set; }` with a default of 10. The allowed range is 1 to 30. A value outside that range throws `ArgumentOutOfRangeException` when the job is created, before anything is sent. |
| R-02 | `PathpingEngine.ToTrace` passes `PathpingOptions.ParallelHops` to `IcmpTraceOptions.ParallelHops`, so route discovery probes up to that many hops at a time. `OnWalkHop` still reports discovery hops in order. `IcmpTraceOptions.ParallelHops` keeps its own default of 1. |
| R-03 | The same `ParallelHops` value limits the number of hops sampled at the same time. `ParallelHops` 1 restores the one-hop-at-a-time behavior of 2.3.0. |

### 3.2 Concurrent Sampling

| ID | Requirement |
|---|---|
| R-04 | After route discovery, different hops are sampled concurrently, up to `ParallelHops` at once. Hops are started in the order of the discovered route. When one hop finishes, the next hop starts. |
| R-05 | Within one hop, samples stay sequential. Each hop waits `SampleInterval` (200 ms by default) between its own samples and does not wait after its last sample. The interval is per hop and is not shortened or skipped because other hops run at the same time. An interval of 0 sends the next sample at once. |
| R-06 | A hop that did not answer the route discovery is still not sampled and still returns an unsampled `PathpingHop`. |
| R-07 | `OnHop` is called once for each started hop, in hop order, never by two threads at once. A hop that finishes before an earlier hop is held until every earlier hop has been reported. The sampling progress reports follow the same order. The final `PathpingResult.Hops` is in hop order. |
| R-08 | `LinkLossPercent` is computed by `ApplyLinkLoss` once, after every started hop has finished and the rows are in hop order. It remains the extra loss of the next hop compared with this hop. As in 2.3.0, `OnHop` reports the hop before link loss is applied. |
| R-09 | Each ICMP sample keeps its sequence number `hop.Ttl * 1000 + i`, so concurrent samples of different hops are told apart. UDP and TCP samples still go to the target with the hop's TTL, and `Samples` still counts only the samples actually sent. |
| R-10 | Speed target: with the defaults (10 samples per hop, 200 ms interval, 10 parallel hops), a 10-hop path ping whose hops answer quickly spends about 2 s sampling instead of about 18 s or more. Route discovery is measured separately and is also expected to be shorter. |

### 3.3 Cancellation, Time Limit and Fallback

| ID | Requirement |
|---|---|
| R-11 | Caller cancellation stops all running samples and their interval waits. No new hop starts after cancellation. The library waits for the started hops to stop and returns them, including the samples each one sent, in hop order, with status `Cancelled`. Hops that never started are left out. |
| R-12 | `MaxDuration` still bounds the whole run, including route discovery and sampling. When it expires, no new hop starts, running samples stop, and the started hops are returned in hop order. The status rules of 2.3.0 for a timed-out run do not change. |
| R-13 | On Linux, a default path ping whose ICMP is refused falls back to UDP for both discovery and sampling when no provider is attached or the provider is disabled, and sets `Walk.ElevationSuggested`. `PathpingResult.NeedsElevation` is still copied from the route discovery, and the result returned by the elevated helper keeps its own `NeedsElevation`. An explicit `Protocol` or `PreferUdp` is still honored. |

### 3.4 Elevated Forwarding

| ID | Requirement |
|---|---|
| R-14 | On Linux, when a default path ping finds ICMP refused at the initial check, `PathpingEngine` asks `NetworkElevation.Route(NetworkOperation.Pathping)`. If the answer is `UseProvider`, the caller sends one `PathpingElevationRequest` to the existing `NetworkOperation.Pathping`, and the helper runs the whole path ping with ICMP: route discovery and sampling. The caller does not also forward the discovery as a `Trace` request. |
| R-15 | Least privilege stays. A path ping whose ICMP is allowed runs in the caller's process. A process that is already elevated runs in-process. The library never starts the helper itself. When no provider is attached, the provider is disabled, or the provider does not support `Pathping`, the path ping falls back to UDP and sets `Walk.ElevationSuggested`. |
| R-16 | `PathpingElevationRequest` gains `public int? ParallelHops { get; init; }`. The caller always sets it. The request also carries every other `PathpingOptions` value the record already has. The forwarded request uses `ProbeProtocol.Icmp`, so the helper runs ICMP and does not forward the request again. |
| R-17 | `OperationDispatcher` copies `ParallelHops` into `PathpingOptions`. Null fields are left out of the JSON, as `ElevationProtocol.JsonOptions` already does. A missing or null `ParallelHops` means the default, 10. `ElevationProtocol.ProtocolVersion` stays 1. |
| R-18 | The helper returns the whole `PathpingResult`. Its `IcmpTraceHop` and `PathpingHop` progress frames reach the caller's `OnWalkHop` and `OnHop` in hop order, one hop at a time, and all progress is delivered before the run completes. Progress frames for one elevated path ping are written in the order the helper reports them. |
| R-19 | An elevated run shares the caller's time limit. When `MaxDuration` is set, the caller forwards the remaining time, rounded down to whole milliseconds, after the initial check. If less than 100 ms remains (the smallest duration `RequestValidator.ValidatePathping` accepts), the caller does not start the elevated run and returns a `TimedOut` result with no hops. Caller cancellation and `MaxDuration` cancel the helper. If the helper then throws `OperationCanceledException`, the caller returns the hops already received through progress, in hop order, with link loss applied, as `Cancelled` or as the existing timed-out status. Other helper errors reach the caller as they do today. |
| R-20 | `RequestValidator.ValidatePathping` accepts `ProbesPerHop` from 1 to 30 and rejects other values. It accepts `SampleIntervalMs` from 0 to 60000 and rejects negative values and values above 60000. |
| R-21 | `RequestValidator.ValidatePathping` accepts a null `ParallelHops` or a value from 1 to 30 and rejects any other value. The validation of `Trace` and the other operations does not change. |
| R-22 | `Vestigium.Helpers.Network` still does not reference `Vestigium.Helpers.Network.Elevated`. No operation is added to the allow-list, and the helper's privileges do not change. `Pathping` stays in the socket-only operations of the Linux capabilities helper. |

### 3.5 Platforms

| Behavior | Windows | Linux | macOS |
|---|---|---|---|
| Route discovery and sampling | The same `PathpingEngine`, over the Windows ICMP transport. | The same engine, over the datagram ICMP socket or the raw socket. UDP fallback as in R-13. | The same engine, over the datagram ICMP socket. |
| Forwarding | A normal path ping runs in-process. The helper accepts the same request. | Whole path ping forwarded only under R-14. | A normal path ping runs in-process. The helper accepts the same request. |
| Elevated | The Windows helper uses the same `OperationDispatcher`. | The Linux helper uses the same dispatcher, with sudo or with capabilities, since `Pathping` is a socket operation. | The macOS helper uses the same dispatcher. |

| ID | Requirement |
|---|---|
| R-23 | Windows, Linux and macOS implement the table above with the same public API. `Vestigium.Helpers.Network` still starts no processes. |

### 3.6 Tests and Release

| ID | Requirement |
|---|---|
| R-24 | `NetworkElevation` gains an internal, disposable test override that makes `NetworkElevation.Route` treat the process as elevated or not elevated. Without the override, the real process check is used. The override is not public and does not change production behavior. It follows the async flow of the test that sets it. |
| R-25 | `PR16_U29_Forbidden_first_probe_forwards_all_four_option_combinations`, `PR16_U32_Elevated_forwarding_subtracts_used_probes_and_elapsed_time` and `PR16_U33_Caller_and_elevated_search_share_one_MaxProbes_budget` set the override to not elevated and restore the previous value when they end, also when an assertion fails. Their assertions stay as they are. They run and pass on an administrator or root process and on a normal user process; they are not skipped. |
| R-26 | `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gains tests for parallel discovery and sampling, hop order, cancellation, `MaxDuration`, the UDP fallback, forwarding and the elevation override. `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gains forwarding, validation and compatibility tests. |
| R-27 | Existing tests keep passing. The version assertions in `PR15AdaptersActionsElevationTests.PR15_U46_Project_file_is_2_2_0_and_MIT`, `PR16PathMtuTests.PR16_U35_Project_files_have_2_3_0_1_1_0_MIT_and_release_notes`, `PR01ProtocolAndValidationTests` and `PR01PlatformAndSessionTests` are updated to the new versions. `Vestigium.Helpers.Network.Tests` keeps its path ping tests. |
| R-28 | Before anything is published, the change is tested from source: both libraries and their tests are built from the feature branch, locally and in `.github/workflows/network-tests.yml` on `windows-latest`, `ubuntu-latest` and `macos-latest`. A consumer can be checked against locally packed packages. Testing does not need a NuGet publish. |
| R-29 | On the feature branch, `Vestigium.Helpers.Network.csproj` is set to 2.4.0, and `Vestigium.Helpers.Network.Elevated.csproj` and `Vestigium.Helpers.Network.Elevated.Host.csproj` are set to 1.2.0. Both packages set `PackageReleaseNotes` and keep `PackageLicenseExpression` as `MIT`. The Elevated package depends on `Vestigium.Helpers.Network` 2.4.0. |
| R-30 | At close-out, the living requirements and design documents of both packages and both package READMEs are audited against the code and updated, including the roadmap. |
| R-31 | After the feature is squash-merged into `main`, the user publishes both packages themselves with vNugetPub through the `publish-nuget.yml` workflow and Trusted Publishing: `Vestigium.Helpers.Network` 2.4.0 first, then `Vestigium.Helpers.Network.Elevated` 1.2.0. |
| R-32 | The consumer follow-up is a separate `nwilkinsonlsnh/Vestigium.Suite` slice, PathPing PR01 for vPathPing. It sets `VestigiumNetworkVersion` to 2.4.0 and `VestigiumNetworkElevatedVersion` to 1.2.0 in `Directory.Build.props`. vPathPing gets the default of 10 parallel hops without a new switch. Its documentation is updated to name the new versions, to read `ElevationSuggested` from `PathpingResult.Walk`, and to depend on Helpers.Network PR17. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-31 | Decided | User | Helpers.Network PR17 covers all ten approved items: the new option, concurrent sampling, hop order, final link loss, preserved cancellation and fallback, whole path ping forwarding, the forwarded field, the two validation fixes, the PR16 test fix, and new tests. | One library release covers what the remaining Vestigium-CLI 1.4.0 tools need. |
| Q-02 | 2026-12-31 | Decided | User | `PathpingOptions.ParallelHops` is 1 to 30 and defaults to 10. | This matches vTrace, which uses 10, and makes every caller fast without a change. |
| Q-03 | 2026-12-31 | Decided | User | The PR16 tests fake the elevation check instead of being skipped. | The forwarding is still tested on GitHub's Windows runner. |
| Q-04 | 2026-12-31 | Resolved | Design | The Elevated changes are PR17.03 of this slice, and Elevated is published as 1.2.0. | The request contract changes. Helpers.Network.Elevated keeps its own numbering, and its next separate slice is still Elevated PR02. |
| Q-05 | 2026-12-31 | Resolved | Design | A stopped run keeps every hop that started, including partial hops, and leaves out hops that never started. | This matches what 2.3.0 returns for a stopped run, and link loss is still computed between neighboring hops. |
| Q-06 | 2026-12-31 | Resolved | Design | If a hop throws an unexpected error or an `OnHop` callback throws, the other running hops are cancelled and awaited, and the original error is rethrown. | No sampling continues after the caller has received the error. |
| Q-07 | 2026-12-31 | Resolved | Design | The trace validation of the helper keeps its current limits. | Only path ping is in this slice. |

### 4.1 Compatibility

2.4.0 and 1.2.0 are minor releases. New members are additive. Existing constructors and enum values stay.

- The default behavior of `Pathping` changes from one hop at a time to 10 hops at a time. A caller that needs the previous behavior sets `ParallelHops` to 1.
- `IcmpTrace`, `PathMtu` and the other operations keep their defaults.
- A new caller with an older helper: the older helper ignores the unknown `ParallelHops` field. An older helper that runs the request uses its own 2.3.0 behavior. The recommended pairing is 2.4.0 with 1.2.0, published together in dependency order.
- An older caller does not send `Pathping` requests itself. Any older `PathpingElevationRequest` without the field runs with 10 in the new helper.
- `PathpingHop` and `PathpingResult` do not change.

## 5. Test Cases

The cases are proved by the tests in `PR17b -- TestSuite.md`.

| ID | Requirement | Case | Expected |
|---|---|---|---|
| TC-01 | R-01 to R-03 | Default, 1, 10, 30, 0 and 31 parallel hops. | Defaults and bounds accepted; out-of-range values rejected; discovery receives the chosen value. |
| TC-02 | R-04 to R-10 | Ten hops, ten samples, default interval, with later hops finishing first. | At most 10 hops at once; each hop keeps its interval; about 2 s of sampling; ordered reports and results; link loss from the final rows. |
| TC-03 | R-11, R-12 | Cancel, or let `MaxDuration` expire, during discovery and during sampling. | All sampling stops; started hops returned in order. |
| TC-04 | R-13 to R-19 | Linux refuses ICMP, with no provider, a disabled provider and an enabled provider. | UDP fallback and a suggestion to elevate; or one whole elevated ICMP path ping. |
| TC-05 | R-16, R-17, R-20, R-21 | Helper requests with and without `ParallelHops`, and the boundary values of probes and interval. | New and old messages read; boundaries accepted or rejected as specified. |
| TC-06 | R-24, R-25 | PR16_U29, PR16_U32 and PR16_U33 on the GitHub Windows runner. | All three run and pass. |

## 6. Affected Documents

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | New decisions, roadmap and version. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Parallel path ping, elevated forwarding, test override and version. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Whole path ping forwarding, `ParallelHops` and validation limits. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Dispatcher, validation and versions. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.4.0 and `PathpingOptions.ParallelHops`. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.2.0 and the dependency on 2.4.0. |
| `nwilkinsonlsnh/Vestigium.Web`: `index.html` | Both package versions, after publishing. |

## 7. Out of scope

- vPathPing and every other change in `nwilkinsonlsnh/Vestigium.Suite`, which are separate Suite slices.
- Changing the default parallelism of `IcmpTrace`, and changing the helper's validation of operations other than `Pathping`.
- New elevated operations or changes to the helper's privileges.
- Library changes for vNetstat, vRoute, vTls, vIpConfig and vArp. Their APIs already exist. On macOS, the vArp `Router`, `Unreachable` and `Last Reachable` values stay empty, and vArp shows `-`.
- Continuous path monitoring.
- `Vestigium.Helpers.Network.RawSocket`, which stays at 1.1.1 and keeps working.

## 8. Path

The documentation is on `documentation/PR17-Parallel-Pathping-and-Elevated-Forwarding`, from `main` at `64af2b8`. The implementation is on `feature/PR17-Parallel-Pathping-and-Elevated-Forwarding`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR17.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR17.02 | Vestigium.Helpers.Network | Add `PathpingOptions.ParallelHops` and use it for route discovery and concurrent sampling, keeping order, link loss, cancellation, `MaxDuration` and the UDP fallback (R-01 to R-13). |
| PR17.03 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Forward the whole path ping to the elevated helper when needed, carry `ParallelHops` in the request, and align the helper's path ping validation with the library (R-14 to R-22). |
| PR17.04 | Vestigium.Helpers.Network tests | Make PR16_U29, PR16_U32 and PR16_U33 independent of whether the test process is an administrator (R-24, R-25). |
| PR17.05 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR17 tests and run them from source on Windows, Linux and macOS (R-26 to R-28). |
| PR17.06 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.4.0 and 1.2.0, update the package notes, READMEs and living documents, pack locally, restore `Active/Placeholder.md`, move this folder to `Completed`, and squash-merge the feature into `main` (R-29, R-30). |
| PR17.07 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.4.0, then `Vestigium.Helpers.Network.Elevated` 1.2.0, with vNugetPub through Trusted Publishing (R-31). |
| PR17.08 | Vestigium.Suite | Separate consumer slice, PathPing PR01, moves to both packages and builds vPathPing (R-32). |

## 9. Slices

- [x] `PR17a -- Implementation.md` — the change
- [x] `PR17b -- TestSuite.md` — what proves it
- [x] `PR17c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR17: Parallel Pathping and Elevated Forwarding. |
