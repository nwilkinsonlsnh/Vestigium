# PR17b — Parallel Pathping and Elevated Forwarding — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR17-TEST
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR17 -- Requirements.md`, `PR17a -- Implementation.md`, `PR17c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR17 changes. The cases map to section 3 of `PR17 -- Requirements.md`.

---

## 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets a new `PR17ParallelPathpingTests.cs`, using xUnit. ICMP replies come from `IcmpTransportFactory.UseForTests` with a thread-safe fake transport. The fake describes a route of a chosen length and counts the probes that are running at the same time. It can hold, delay or release discovery and sampling probes separately. Path ping samples go directly to the hop with TTL 128, and their sequence numbers are `hop.Ttl * 1000 + i`.
- Elevation comes from a fake `INetworkElevationProvider` attached with `NetworkElevation.Attach`, as in `PR16PathMtuTests`. Forwarding tests use `NetworkElevation.UseElevationForTests`.
- `PR17ParallelPathpingTests` joins the `CrossPlatform.SharedNetworkState` collection, which disables parallelization with every other collection because `NetworkElevation` and `NetworkTestHooks.ProcRoot` are process-wide. Each test restores the previous state.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets a new `PR17PathpingForwardingTests.cs`, using `OperationDispatcher`, `ElevationFrame`, `RequestValidator` and the `SameUserHostLauncher` and `InMemoryChannelPair` helpers.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps its tests, including `PathpingTests`, `PathpingSampleTests` and `PathpingBindTests`.
- Concurrency cases use gates and counters rather than only timing. Timing cases measure only the sampling phase, from the first sampling probe to the last sampling callback, and allow some scheduling delay: the default 10-hop case must take at least 1.8 s and less than 6 s.
- Existing tests changed for PR17: PR16_U29, PR16_U32 and PR16_U33 set the elevation override. The version assertions named in R-27 expect 2.4.0 and 1.2.0.
- The name of each new test method starts with `PR17_` and the number of its case.

---

## 2. Cases

A case marked with a platform runs only there and is skipped elsewhere. Fixture cases run everywhere.

| ID | Requirement | Case | Expected | Platform |
|---|---|---|---|---|
| U-01 | R-01, R-03 | Default options; `ParallelHops` 1, 10 and 30; `ParallelHops` 0, -1 and 31. | Default is 10; 1, 10 and 30 are accepted; 0, -1 and 31 throw `ArgumentOutOfRangeException` and send nothing. `IcmpTraceOptions.ParallelHops` still defaults to 1. | All |
| U-02 | R-02 | Route discovery of 12 hops with default `ParallelHops`, with 3 and with 1. | Up to 10, 3 and 1 discovery probes run at once respectively; `OnWalkHop` reports TTL order. | All |
| U-03 | R-04, R-05 | Sampling 12 hops with default `ParallelHops`. | Ten hops are sampling at the same time, never more; the next hop starts when one finishes; each hop sends 10 samples, one at a time. | All |
| U-04 | R-03, R-05 | Sampling with `ParallelHops` 1. | Discovery and sampling handle one hop at a time; results match 2.3.0. | All |
| U-05 | R-05, R-10 | Ten answering hops, 10 samples, default 200 ms interval. | Each hop waits about 200 ms between the end of one sample and the start of its next; there is no wait after the last sample; the sampling phase takes about 2 s. | All |
| U-06 | R-05 | `SampleInterval` 0, and a custom interval of 50 ms. | No interval wait for 0; each hop keeps 50 ms for the custom interval. | All |
| U-07 | R-06, R-07 | A route with one hop that did not answer; later hops finish sampling before earlier hops. | The silent hop is not sampled; every hop is reported once to `OnHop` in hop order; callbacks never overlap; progress and the final rows are in the same order. | All |
| U-08 | R-08 | Hops with different loss, finishing in reverse order. | Each final `LinkLossPercent` equals the extra loss of the next hop in route order; the last hop's is 0; rows reported to `OnHop` have link loss 0, as before. | All |
| U-09 | R-09 | ICMP samples of concurrent hops; UDP and TCP path ping to loopback. | ICMP sequence numbers are unique per hop and sample; UDP and TCP keep their existing sampling and count only sent samples. | All |
| U-10 | R-11 | Cancel during sampling while 10 of 20 hops are running. | Running samples stop; no further hop starts; the started hops are returned once each, in hop order, with partial samples; status is `Cancelled`. | All |
| U-11 | R-11 | Cancel during the interval wait, and during route discovery. | The wait ends promptly; status is `Cancelled`. | All |
| U-12 | R-12 | `MaxDuration` expires during sampling, and during route discovery. | Sampling stops and returns started hops with link loss computed; a discovery timeout returns no hops, as in 2.3.0. | All |
| U-13 | R-13, R-15 | Linux refuses ICMP, with no provider, then with a disabled provider, then with an enabled provider that does not support `Pathping`. | Each run discovers and samples with UDP; `Walk.ElevationSuggested` is true; no elevated `Pathping` or `Trace` request is sent. | Linux |
| U-14 | R-13 | An explicit protocol, or a route whose probes report `ProtocolForbidden`. | The chosen protocol is kept; `PathpingResult.NeedsElevation` equals `Walk.NeedsElevation`. | All |
| U-15 | R-14, R-16 | Linux refuses ICMP; an enabled provider serves `Pathping`; the process is treated as not elevated. | Exactly one `Pathping` request and no `Trace` request; the request carries all options, including `ParallelHops`, and uses ICMP; the returned result is the helper's. | Linux |
| U-16 | R-15 | Process treated as elevated; also ICMP allowed with an enabled provider. | The whole path ping runs in-process; no request is sent to the provider. | All |
| U-17 | R-19 | Elevated run with `MaxDuration`; run with less than 100 ms remaining. | The forwarded time is the remaining time, rounded down; with less than 100 ms no request is sent and the result is `TimedOut`. | Linux |
| U-18 | R-11, R-18, R-19 | The fake provider sends progress, then the caller cancels; repeat with `MaxDuration` expiring. | Progress reaches `OnWalkHop` and `OnHop` in order; cancellation reaches the provider; the caller returns the progress received so far. | Linux |
| U-19 | R-16, R-17, R-22 | Serialize a request with `ParallelHops` 4 and with null; deserialize a 1.1.0-format request; deserialize a request with an unknown field. | Null is omitted; the old request reads with null and the dispatcher uses 10; 4 reaches `PathpingOptions`; protocol version stays 1. | All |
| U-20 | R-20 | `ValidatePathping` with `ProbesPerHop` 0, 1, 20, 21, 30 and 31; with `SampleIntervalMs` -1, 0, 1, 9, 10, 60000 and 60001. | Probes 1, 20, 21 and 30 and intervals 0, 1, 9, 10 and 60000 are accepted; the others are rejected. `ValidateTrace` is unchanged. | All |
| U-21 | R-21 | `ValidatePathping` with `ParallelHops` null, 1, 30, 0, -1 and 31. | Null, 1 and 30 are accepted; 0, -1 and 31 are rejected by the helper before it sends anything. | All |
| U-22 | R-16, R-17, R-18 | Round trip of a loopback path ping through `OperationDispatcher` and through the separate helper host. | The whole result returns; discovery and sampling progress arrive in hop order before the final result. | All |
| U-23 | R-24 | Override set to not elevated, then elevated, then disposed; nested overrides. | `Route` uses each override and then the real process; disposing restores the previous value. | All |
| U-24 | R-25 | PR16_U29, PR16_U32 and PR16_U33 on every system, including an administrator or root process. | All three run without being skipped and pass with their original assertions; the override is cleared afterwards. | All |
| U-25 | R-24, R-25 | `PathMtu` with the first probe forbidden, an enabled fake provider, and the override set to elevated. | The request runs in-process and the provider is not called. | All |
| U-26 | R-02 to R-12 | An `OnHop` callback throws during parallel sampling. | The error reaches the caller; remaining samples stop before the call returns. | All |
| U-27 | R-22, R-29 | Read the project files and pack locally. | 2.4.0 and 1.2.0; the host is 1.2.0; both packages are MIT with release notes; Elevated depends on 2.4.0; `Vestigium.Helpers.Network` does not reference Elevated. | All |
| U-28 | R-16 | Construct and deconstruct `PathpingElevationRequest` with its 2.3.0 constructor. | Existing code still compiles and `ParallelHops` is null. | All |
| U-29 | R-23 | Loopback path ping to `127.0.0.1` and `::1` with default options. | One hop; all samples counted; the target is reached. | All |

---

## 3. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the `windows-latest` job also runs the existing `Vestigium.Helpers.Network.Tests` for changes under `Helpers/Network/` and `Tests/Helpers/Network/`. No new workflow is needed. All of these build from source before publishing.

---

## 4. Manual Cases

Run T-01 to T-05 from source on the feature branch, with a small console program that references both library projects, before publishing.

| ID | Requirement | Steps | Expected | Result |
|---|---|---|---|---|
| T-01 | R-01 to R-10 | From a normal user process, run `Pathping` to a target about 10 hops away with default options, and again with `ParallelHops` 1, on each system. | The rows and addresses match and are in hop order; with 10 answering hops the default run spends about 2 s sampling, and `ParallelHops` 1 about 18 s or more. Longer reply times add to both. | Pending. |
| T-02 | R-11 | Stop a run during sampling. | The run stops promptly and prints the hops sampled so far, in order. | Pending. |
| T-03 | R-13 | On Linux, refuse unprivileged ICMP with `net.ipv4.ping_group_range` and run a normal path ping. | UDP fallback; `Walk.ElevationSuggested` is true. | Pending. |
| T-04 | R-14 to R-21 | On the same Linux system, run through the enabled elevated helper, once with defaults and once with `ProbesPerHop` 30 and `SampleInterval` 0; the caller stays unprivileged. | Discovery and sampling use ICMP inside the helper; samples are received; both option sets are accepted. | Pending. |
| T-05 | R-25 | Run the cross-platform tests from an administrator PowerShell on Windows. | PR16_U29, PR16_U32 and PR16_U33 pass. | Pending. |
| T-06 | R-31 | The user publishes both packages with vNugetPub. | 2.4.0 and 1.2.0 are on NuGet. | Pending. |

---

## 5. Not covered

- Networks that block both ICMP and UDP.
- Every combination of hop counts and parallel limits.
- Very large numbers of simultaneous path ping jobs.

---

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR17 test cases. |
