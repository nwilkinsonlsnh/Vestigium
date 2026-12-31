# PR18 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR18 — Pipelined Pathping Sampling
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR18 makes `Pathping` faster when some routers do not answer the samples sent straight to them. In 2.4.0, hops are sampled at the same time, but the samples of one hop are sent one after another. Each sample waits for its reply, or for the full `Timeout` (4 s by default), before the `SampleInterval` wait starts. A hop whose router ignores these samples therefore takes about 10 × 4.2 s = 42 s with the defaults. Results and `OnHop` are delivered in hop order, so one slow early hop holds up every later hop, and the run looks as if it were sequential. Sampling also starts only after the whole route discovery has finished.

PR18 sends the samples of one hop on a schedule, without waiting for earlier replies, and starts sampling a hop as soon as that hop is discovered. It reports each finished hop through `NetworkProgress` as soon as that hop finishes, so a live status line can show how many hops have been sampled.

The result is published to NuGet as `Vestigium.Helpers.Network` 2.5.0. `Vestigium.Helpers.Network.Elevated` moves to 1.3.0, because the helper must send each sampled hop as soon as that hop finishes. The request and result records do not change. Both packages stay MIT.

Done means:

- A hop whose samples never answer takes about (SamplesPerHop − 1) × SampleInterval + Timeout, about 6 s with the defaults, instead of about 42 s.
- Sampling of a hop starts as soon as route discovery knows that hop's address, still limited by `ParallelHops`.
- With the defaults, on a 10-hop path that contains hops that do not answer, sampling adds at most about 6 s after the last hop is discovered.
- `NetworkProgress` reports each hop when that hop finishes sampling. The final `Hops` list and `OnHop` stay in hop order, and `LinkLossPercent` is still computed after all sampling.
- Cancellation, `MaxDuration`, the Linux UDP fallback, `NeedsElevation` and whole path ping forwarding to the elevated helper keep working.
- The cross-platform tests and the elevated helper tests pass on Windows, Linux and macOS, built from source.

## 2. Motivation

The user ran vPathPing on Windows, built on `Vestigium.Helpers.Network` 2.4.0, and it was still very slow. PR17 made different hops sample at the same time, but it kept the samples inside one hop sequential, as PR17 requirement R-05 said. Waiting for each reply means a silent router costs the full timeout on every sample.

| Place | What 2.4.0 does | Cost | Fixed by |
|---|---|---|---|
| `PathpingEngine.SampleHopAsync` | Sends sample i + 1 only after sample i has answered or timed out, then waits `SampleInterval`. | About 42 s for one hop that never answers, with the defaults. | R-01 to R-06 |
| `WindowsIcmpTransport.SendAsync` | Runs each synchronous `IcmpSendEcho2Ex` or `Icmp6SendEcho2` call on a thread-pool thread. | With pipelined samples, up to 100 thread-pool threads could wait at once. | R-29 |
| `PathpingEngine.RunAsync` | Waits for the whole route discovery before any sampling starts. | Discovery time and sampling time add up. | R-07 to R-10 |
| Sampling progress | `OnHop` and the sampling `NetworkProgress` are released in hop order. | A slow early hop hides later hops that have already finished. | R-11 to R-13 |
| Elevated `Pathping` progress | The helper sends `PathpingHop` frames from `OnHop`, in hop order. | The caller cannot count finished hops until earlier hops finish. | R-14 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 Pipelined Samples Within a Hop

| ID | Requirement |
|---|---|
| R-01 | Within one hop, sample i is sent at the hop's start plus (i − 1) × `SampleInterval`, without waiting for the reply of an earlier sample. The replies and timeouts of the samples of one hop overlap. |
| R-02 | A sample that is not answered counts as lost when its own `Timeout` ends. The worst-case time of one hop is about (SamplesPerHop − 1) × `SampleInterval` + `Timeout`, plus scheduling delay. With the defaults (10 samples, 200 ms interval, 4 s timeout) that is about 1.8 s + 4 s, about 6 s, instead of about 42 s. |
| R-03 | A hop ends when every sample it sent has answered or timed out, or when cancellation or `MaxDuration` stops it. A hop does not end before its last scheduled sample has been sent, unless it is stopped. |
| R-04 | `Samples`, `Received`, `Lost`, `HopLossPercent`, `MinMs`, `MaxMs` and `AverageMs` keep the meaning they have in 2.4.0. `Samples` counts only samples actually sent. A reply is counted only for the sample that caused it. |
| R-05 | Each ICMP sample keeps the logical sequence number `hop.Ttl * 1000 + i`. Samples of different hops, and samples of the same hop, stay distinguishable. See R-06 for the 16-bit limit of the packet. |
| R-06 | The ICMP sequence number in a packet is 16 bits. `hop.Ttl * 1000 + i` is larger than 65535 from hop 66 on, and after the 16-bit conversion some values repeat: hop 1 sample 1 and hop 132 sample 73 both become 1001. Linux datagram sockets and the Windows ICMP call keep each probe's replies separate, because each probe has its own socket or handle. A Linux raw socket receives copies of ICMP replies and matches an echo reply by the 16-bit identifier and sequence. When two outstanding raw-socket samples would have the same 16-bit sequence and identifier, the later sample waits until the earlier one has finished, so one reply is not counted for two samples. Other raw-socket samples still overlap. |
| R-07 | UDP and TCP samples are also pipelined within a hop where the transport allows it. Each UDP or TCP sample uses its own socket, so overlapping samples of one hop do not share replies. On Windows, UDP and TCP samples of intermediate hops still report that they need administrator rights, as in 2.4.0, and pipelining does not change that result. The Linux UDP fallback uses the same pipelined schedule. |
| R-29 | On Windows, pipelined ICMP samples, for both IPv4 and IPv6, never wait for a reply on a thread-pool thread. With the defaults, up to 100 samples can be waiting at once, and the Windows thread pool adds threads slowly, so blocking those threads would make the run slow again. Each sample starts an event-based asynchronous call and returns at once. It never falls back to a blocking call while waiting. Cancellation and `MaxDuration` return to the caller promptly, and buffers that Windows is still using are released only after Windows finishes with them. Path ping route discovery on Windows uses the same asynchronous method, because discovery overlaps sampling. Other Windows ICMP operations keep their current behavior. |

### 3.2 Sampling While the Route Is Discovered

| ID | Requirement |
|---|---|
| R-08 | Sampling of a hop starts as soon as route discovery has finished probing that hop and the hop has an address. It does not wait for the whole route discovery to finish, and it does not wait for an earlier discovery hop that is still being probed. The ordered `OnWalkHop` callback is not the trigger, because it waits for earlier hops. |
| R-09 | At most `ParallelHops` hops are sampled at the same time, counting hops started during discovery. A discovered hop waits until a sampling place is free. `ParallelHops` 1 still samples one hop at a time, but that hop's own samples are still pipelined. |
| R-10 | A hop that did not answer route discovery is not sampled and still returns an unsampled `PathpingHop`. Hops beyond the hop that reached the target are not sampled, as in 2.4.0. The protocol used for sampling is the protocol route discovery settled on. If discovery falls back to UDP, sampling uses UDP. |
| R-11 | Speed target: with the defaults, on a 10-hop path that contains hops that do not answer their samples, sampling adds at most about 6 s after the last hop is discovered. The total time is roughly the route discovery time plus the time of the slowest hop, instead of discovery plus the sum of the hop times. |

### 3.3 Progress and Order

| ID | Requirement |
|---|---|
| R-12 | When a hop finishes sampling, the job reports `NetworkProgress` for that hop at once, in the order hops finish, without waiting for earlier hops. `Phase` is `Sample`. `Sent` is the number of hops that have finished sampling. `Received` is the number of hops known so far that will be sampled, so a status line can show "N of M hops sampled". `Sequence` is the hop's TTL. `LastStatus` is `received/samples` for that hop, as in 2.4.0. No new public member is added. |
| R-13 | `OnHop` is still called once for each started hop, in hop order, never by two threads at once. A hop that finishes before an earlier hop is held until every earlier hop has been reported to `OnHop`. The final `PathpingResult.Hops` is in hop order. |
| R-14 | `LinkLossPercent` is computed once, after every started hop has finished and the rows are in hop order. `OnHop` still reports the hop before link loss is applied. |

### 3.4 Cancellation, Time Limit, Fallback and Elevation

| ID | Requirement |
|---|---|
| R-15 | Caller cancellation stops samples that are waiting to be sent, samples that are waiting for a reply, and route discovery. No new hop starts. The started hops are returned, including the samples each one sent, in hop order, with status `Cancelled`. Hops that never started are left out. |
| R-16 | `MaxDuration` still bounds the whole run, including route discovery and sampling. When it expires, no new sample or hop starts, outstanding samples stop, and the started hops are returned in hop order with link loss computed. The status rules of 2.4.0 for a timed-out run do not change. |
| R-17 | On Linux, a default path ping whose ICMP is refused still falls back to UDP when no provider is attached or the provider is disabled, and sets `Walk.ElevationSuggested`. When the helper is enabled and the process is not elevated, the whole path ping is still forwarded as one `Pathping` request with `ProbeProtocol.Icmp`. An already elevated process still runs in-process. `NeedsElevation` keeps its 2.4.0 meaning. |
| R-18 | The helper runs the same `PathpingEngine`, so an elevated path ping gets the pipelined samples and the overlap of discovery and sampling. |
| R-19 | The helper sends each `PathpingHop` progress frame when that hop finishes sampling, not when `OnHop` releases it in hop order. The caller counts the `PathpingHop` frames it receives and reports `NetworkProgress` as in R-12. The caller still calls `OnHop` once per hop, in hop order, and still ignores progress that arrives after the elevated call ends. `IcmpTraceHop` frames stay in hop order. The request and result records, including `ParallelHops`, do not change, and `ElevationProtocol.ProtocolVersion` stays 1. |
| R-20 | The remaining-`MaxDuration` rule of PR17 stays: the forwarded time is the remaining time, rounded down, and if less than 100 ms remains the elevated run is not started and the result is `TimedOut` with no hops. If the helper call is cancelled, the caller returns the hops received through progress, in hop order, with link loss applied. |

### 3.5 Platforms

| Behavior | Windows | Linux | macOS |
|---|---|---|---|
| ICMP samples | Each sample starts `IcmpSendEcho2Ex` or `Icmp6SendEcho2` with its own handle, reply buffer and event, and awaits the event without blocking a thread-pool thread (R-29). | Each probe has its own socket. Datagram sockets receive only their own replies. Raw sockets match by 16-bit identifier and sequence (R-06). | Each probe has its own datagram ICMP socket and matches identifier and sequence. |
| UDP and TCP samples | Intermediate hops still need administrator rights. | Own socket and error queue per sample. | Own UDP socket, and a bound ICMP socket for the error reply, per sample. |
| Elevated | The helper runs the same engine. | The helper runs the same engine, with sudo or with capabilities. | The helper runs the same engine. |

| ID | Requirement |
|---|---|
| R-21 | Windows, Linux and macOS use the same public API. `Vestigium.Helpers.Network` still starts no processes and still does not reference `Vestigium.Helpers.Network.Elevated`. |

### 3.6 Tests and Release

| ID | Requirement |
|---|---|
| R-22 | A Windows test sends 10 hops × 10 samples with the default interval and timeout, with some hops never answering, and shows that sampling finishes within about 6 seconds after the last hop is discovered (R-29). New tests use a fake ICMP transport and gates or counters. They prove that a hop that never answers takes about (N − 1) × interval + timeout, not N × timeout; that the total time is roughly the walk time plus the worst hop; that order is preserved; that sequence numbers are unique; and that cancellation and `MaxDuration` still stop the run. They do not depend on real network timing. |
| R-23 | Existing tests keep passing. Version assertions that name 2.4.0 or Elevated 1.2.0 are updated to 2.5.0 and 1.3.0. |
| R-24 | Before anything is published, the change is built and tested from source on Windows, Linux and macOS, locally and in `.github/workflows/network-tests.yml`. |
| R-25 | `Vestigium.Helpers.Network.csproj` is set to 2.5.0. `Vestigium.Helpers.Network.Elevated.csproj`, `Vestigium.Helpers.Network.Elevated.Host.csproj` and the host `app.manifest` are set to 1.3.0. Both packages keep MIT and get release notes. The Elevated package depends on `Vestigium.Helpers.Network` 2.5.0. |
| R-26 | At close-out, the living requirements and design documents of both packages and both package READMEs are checked against the code and updated, including the roadmap. The slice folder stays in `Active` until the user moves it. |
| R-27 | After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network` 2.5.0, then `Vestigium.Helpers.Network.Elevated` 1.3.0, with vNugetPub. |
| R-28 | Follow-up in `nwilkinsonlsnh/Vestigium.Suite`: once 2.5.0 is published, the open vPathPing PR01 (Suite PR #76) moves to `Vestigium.Helpers.Network` 2.5.0 and `Vestigium.Helpers.Network.Elevated` 1.3.0. Its spinner counts sampled hops from `NetworkProgress` (`Phase` `Sample`, `Sent` of `Received`) instead of from `OnHop`, so it can show "N of M hops sampled" while an earlier hop is still running. That change is not part of this library slice. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-31 | Decided | User | Pipeline the samples of one hop, overlap discovery and sampling, and report finished hops through `NetworkProgress` as they finish. | vPathPing on Windows was still very slow with 2.4.0, because silent hops waited for every timeout in turn. |
| Q-02 | 2026-12-31 | Resolved | Design | `OnHop` and the final hop list stay in hop order. Only `NetworkProgress` follows completion order. | Callers that print hops as they arrive keep hop order. A status line can still move as soon as any hop finishes. |
| Q-03 | 2026-12-31 | Resolved | Design | Elevated moves to 1.3.0. The helper sends each `PathpingHop` frame when that hop finishes. | Otherwise an elevated caller, such as privileged mode on Linux, could not show finished hops until earlier hops finished. The request contract does not change. |
| Q-04 | 2026-12-31 | Resolved | Design | A raw-socket sample whose 16-bit sequence and identifier match an outstanding sample waits for that sample. | Pipelining must not count one reply for two samples. |
| Q-05 | 2026-12-31 | Resolved | Design | Sampling starts when discovery finishes a hop, not from the ordered `OnWalkHop` callback. | The ordered callback waits for earlier discovery hops. |
| Q-06 | 2026-12-31 | Resolved | Design | Windows path ping probes use the event-based asynchronous mode of `IcmpSendEcho2Ex` and `Icmp6SendEcho2`, with `ThreadPool.RegisterWaitForSingleObject`, `IcmpParseReplies` and `Icmp6ParseReplies`. | Both Windows functions already expose this mode. It avoids blocking thread-pool threads, and it does not need a separate set of threads or a cap that would queue samples. |

### 4.1 Compatibility

2.5.0 and 1.3.0 are minor releases. No public member is added or removed.

- Results, hop order and link loss stay the same. Only the time spent sampling changes.
- An older caller that reads elevated `PathpingHop` progress in arrival order can see hops out of hop order from helper 1.3.0. The final result stays in hop order. vPathPing builds its partial report from `OnHop`, which the library still calls in hop order.
- An older helper used with 2.5.0 still samples one sample at a time inside each hop, and sends sampled hops in hop order.

## 5. Test Cases

The cases are proved by the tests in `PR18b -- TestSuite.md`.

| ID | Requirement | Case | Expected |
|---|---|---|---|
| TC-01 | R-01 to R-03 | One hop whose samples never answer, default interval and a short timeout. | Samples are sent on the interval schedule; the hop takes about (N − 1) × interval + timeout. |
| TC-02 | R-08 to R-11 | Ten hops, some of which never answer samples, with discovery delay. | Sampling starts before discovery ends; total time is roughly the walk plus the worst hop. |
| TC-03 | R-04 to R-07 | Concurrent samples, including repeated 16-bit sequences. | Each reply counts for its own sample; statistics match the replies. |
| TC-04 | R-12 to R-14 | Later hops finish before earlier hops. | `NetworkProgress` follows completion; `OnHop` and the result stay in hop order; link loss is final. |
| TC-05 | R-15, R-16 | Cancel, or let `MaxDuration` expire, during discovery and during sampling. | Outstanding samples stop; started hops returned in order. |
| TC-06 | R-17 to R-20 | Linux refusal, fallback and elevated forwarding. | Same routing as 2.4.0; elevated progress counts finished hops. |
| TC-07 | R-11, R-29 | Windows: 10 hops × 10 samples, default interval and timeout, some hops never answering. | All 100 samples start on schedule; sampling finishes within about 6 s after the last hop is discovered; round trips and timeouts are parsed correctly for IPv4 and IPv6. |

## 6. Affected Documents

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | Pipelined samples, overlap with discovery, completion progress, roadmap and version 2.5.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Sampling schedule, discovery hand-off, progress and version 2.5.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.3.0, dependency on 2.5.0, and sampled-hop progress sent on completion. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Dispatcher progress order and version 1.3.0. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.5.0 and pipelined path ping sampling. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.3.0 and the dependency on 2.5.0. |

## 7. Out of scope

- vPathPing itself, including the spinner change, which is the Suite follow-up in R-28.
- Changing the defaults of `SamplesPerHop`, `SampleInterval`, `Timeout` or `ParallelHops`.
- Changing `IcmpTrace` or `PathMtu`.
- New request or result fields, and new elevated operations.
- Publishing. The user publishes with vNugetPub.

## 8. Path

The documentation is on `documentation/PR18-Pipelined-Pathping-Sampling`, from `main` at `f031b0d`. The implementation is on `feature/PR18-Pipelined-Pathping-Sampling`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR18.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR18.02 | Vestigium.Helpers.Network | Pipeline the samples of each hop for ICMP, UDP and TCP, and keep reply matching accurate, including the Linux raw-socket 16-bit sequence limit. On Windows, send path ping ICMP probes with event-based asynchronous calls that do not block thread-pool threads (R-01 to R-07, R-29). |
| PR18.03 | Vestigium.Helpers.Network | Start sampling a hop as soon as route discovery knows its address, limited by `ParallelHops`, and keep cancellation, `MaxDuration`, the UDP fallback and elevation routing (R-08 to R-11, R-15 to R-17). |
| PR18.04 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Report `NetworkProgress` when each hop finishes, keep `OnHop` in hop order, and send elevated `PathpingHop` frames when each hop finishes (R-12 to R-14, R-18 to R-20). |
| PR18.05 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR18 tests, update version assertions, and run the tests from source on Windows, Linux and macOS (R-22 to R-24). |
| PR18.06 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.5.0 and 1.3.0, update the package notes, READMEs and living documents, and pack locally. The slice folder stays in `Active` until the user moves it (R-25, R-26). |
| PR18.07 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.5.0, then `Vestigium.Helpers.Network.Elevated` 1.3.0, with vNugetPub (R-27). |
| PR18.08 | Vestigium.Suite | After 2.5.0 is published, the open vPathPing PR01 (Suite PR #76) moves to 2.5.0 and 1.3.0, and its spinner shows sampled-hop progress from `NetworkProgress` (R-28). |

## 9. Slices

- [x] `PR18a -- Implementation.md` — the change
- [x] `PR18b -- TestSuite.md` — what proves it
- [x] `PR18c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR18: Pipelined Pathping Sampling. |
| 2 | 31 Dec 2026 | Nathaniel Wilkinson | Added event-based asynchronous Windows ICMP samples and the Windows test with 10 hops × 10 samples. |
