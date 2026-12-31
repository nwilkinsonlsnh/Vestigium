# PR18b — Pipelined Pathping Sampling — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR18-TEST
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR18 -- Requirements.md`, `PR18a -- Implementation.md`, `PR18c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR18 changes. The cases map to section 3 of `PR18 -- Requirements.md`.

---

## 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR18PipelinedPathpingTests.cs`. ICMP replies come from `IcmpTransportFactory.UseForTests` with a thread-safe fake that can hold replies, delay discovery, and refuse to answer samples of chosen hops. The fake records when each sample is sent and which sequence it used.
- The tests join the `CrossPlatform.SharedNetworkState` collection.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets `PR18PathpingProgressTests.cs` for helper progress order and versions.
- Timing checks use the fake transport. They allow scheduling delay and do not use real network timing. Unprivileged ICMP is refused on some machines, so timing cases do not depend on it.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` gets `PR18WindowsAsyncPathpingTests.cs` for U-17 and U-18, because those tests use the Windows ICMP transport. U-18 replaces only the native start call, and uses the same event registration and completion code as production. Do not raise the thread pool's minimum thread count for this test.
- New test names start with `PR18_` and the case number.

---

## 2. Cases

| ID | Requirement | Case | Expected | Platform |
|---|---|---|---|---|
| U-01 | R-01, R-02 | One hop, 10 samples, 200 ms interval, timeout 300 ms. The fake never answers samples. | All 10 samples are sent before the first timeout ends. The hop finishes in about 9 × 200 ms + 300 ms, and well below 10 × 300 ms. | All |
| U-02 | R-01, R-04 | One hop whose samples answer after a delay, with replies arriving out of order. | Each reply counts for its own sample. `Samples`, `Received`, loss and round-trip values match the replies. | All |
| U-03 | R-05, R-06 | Samples of several hops at once, including hops whose 16-bit sequences repeat. | Logical sequence numbers are `hop.Ttl * 1000 + i` and unique before the 16-bit conversion. A reply is not counted twice. | All |
| U-04 | R-07 | UDP and TCP path ping with a short timeout, where the transport can run the samples. | Samples of one hop overlap. `Samples` counts only sent samples. Windows intermediate UDP and TCP hops still report `ProtocolForbidden`. | All |
| U-05 | R-08, R-09 | Discovery of later hops is held while an earlier hop is already known. | The known hop starts sampling before discovery finishes. At most `ParallelHops` hops sample at once. | All |
| U-06 | R-10 | A route with a hop that did not answer discovery, and hops past the destination. | The silent hop is not sampled. Hops past the destination are not sampled. | All |
| U-07 | R-11 | Ten hops, some sample replies never arrive, default interval and timeout shortened in proportion. | Sampling adds about one worst-hop time after the last hop is discovered, not the sum of the hop times. | All |
| U-08 | R-12, R-13 | Later hops finish sampling before earlier hops. | `NetworkProgress` reports hops in completion order, with finished count and known count. `OnHop` and the final `Hops` stay in hop order. | All |
| U-09 | R-14 | Hops with different loss, finishing out of order. | Final `LinkLossPercent` uses route order. `OnHop` still sees link loss 0. | All |
| U-10 | R-15 | Cancel while several samples of one hop are outstanding. | Outstanding samples stop. Started hops are returned in hop order. Status is `Cancelled`. | All |
| U-11 | R-16 | `MaxDuration` expires while samples are outstanding, and during discovery. | No new sample starts. Started hops are returned in hop order with link loss. | All |
| U-12 | R-17, R-18 | Linux refuses ICMP, with no provider, a disabled provider, and an enabled provider. | UDP fallback, or one whole elevated path ping, as in 2.4.0. | Linux |
| U-13 | R-19 | Helper path ping whose later hop finishes first. | `PathpingHop` frames arrive in completion order. The caller reports `NetworkProgress` as hops finish and calls `OnHop` in hop order. | All |
| U-14 | R-20 | Elevated run with `MaxDuration`, and with less than 100 ms remaining. | Remaining time is forwarded, rounded down. Less than 100 ms sends no request and returns `TimedOut`. | Linux |
| U-15 | R-23, R-25 | Project files and a local pack. | Network 2.5.0, Elevated 1.3.0, host 1.3.0, MIT, release notes, Elevated depends on 2.5.0. | All |
| U-16 | R-22 | Existing PR15, PR16 and PR17 path ping tests. | They pass, with version assertions updated. | All |
| U-17 | R-29 | Windows: run the asynchronous Windows path against loopback `127.0.0.1` and `::1`, then cancel a sample while it is waiting. | IPv4 and IPv6 replies are parsed as success. Cancellation returns promptly. Resources are released once, after the native completion. An immediate native failure is mapped as before. | Windows |
| U-18 | R-11, R-22, R-29 | Windows: 10 hops × 10 samples, with the default `SampleInterval` of 200 ms, `Timeout` of 4 s and `ParallelHops` of 10. Use the Windows asynchronous path through its internal test seam. Hops 1, 4 and 7 never answer their samples; the other hops answer within a few milliseconds. | All 100 samples are sent, unique, and counted once. The run finishes within about 6 s after the last hop is discovered: at least 5.8 s and less than 7 s. The silent hops show 100% loss. No sample starts a blocking `Task.Run` call. | Windows |

---

## 3. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the Windows job also runs `Vestigium.Helpers.Network.Tests`. No new workflow is needed.

---

## 4. Manual Cases

| ID | Requirement | Steps | Expected | Result |
|---|---|---|---|---|
| T-01 | R-02, R-11 | On Windows, run vPathPing or a small program that calls `Pathping` to a target about 10 hops away, where some routers do not answer samples sent to them. | The run finishes in roughly the discovery time plus about 6 s, not tens of seconds per silent hop. Rows stay in hop order. | Pending. |
| T-02 | R-12 | Watch the status while the run is sampling. | The sampled-hop count increases when any hop finishes, including a later hop that finishes before an earlier one. | Pending. |
| T-03 | R-15 | Stop a run during sampling. | The run stops promptly and shows the hops sampled so far, in order. | Pending. |
| T-04 | R-27 | The user publishes the packages with vNugetPub. | 2.5.0 and 1.3.0 are on NuGet. | Pending. |
| T-05 | R-11, R-29 | On Windows, run a benchmark with default options to a target about 10 hops away where some hops do not answer samples sent directly to them. Record the time from the discovery of the last hop to the end of the run, and the thread-pool thread count during sampling. | Sampling adds about 6 s or less after the last hop is discovered. Thread-pool threads do not accumulate or stay blocked while samples wait. | Pending. |

---

## 5. Not covered

- Routers that answer slowly but do answer. Their time is the reply time, which pipelining does not shorten below the schedule.
- Changing how Windows reports UDP and TCP intermediate hops.

---

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR18 test cases. |
| 2 | 31 Dec 2026 | Nathaniel Wilkinson | Added event-based asynchronous Windows ICMP samples and the Windows test with 10 hops × 10 samples. |
