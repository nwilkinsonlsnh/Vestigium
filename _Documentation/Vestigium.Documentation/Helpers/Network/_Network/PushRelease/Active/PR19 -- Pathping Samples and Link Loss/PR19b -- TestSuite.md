# PR19b — Pathping Samples and Link Loss — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR19-TEST
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR19 -- Requirements.md`, `PR19a -- Implementation.md`, `PR19c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR19 changes. The cases map to section 3 of `PR19 -- Requirements.md`.

## 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR19PathpingSamplesLinkLossTests.cs`. Use `IcmpTransportFactory.UseForTests` and the `CrossPlatform.SharedNetworkState` collection, as PR18 does.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets `PR19PathpingSamplesElevationTests.cs`. Use `OperationDispatcher` and `ElevationFrame`, as PR18 does.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps its existing path ping tests, updated as section 2.1 describes. Build it on Linux with `-p:EnableWindowsTargeting=true`.
- Timing checks use the fake transport. Record progress synchronously through `PathpingEngine.RunAsync` when a test checks progress, because `NetworkJob.ProgressChanged` delivers events asynchronously.
- New test names start with `PR19_` and the case number. Fakes that derive the sample number from the sequence use `((sequence - 1) % 1000) + 1`, or compare the full sequence, so sample 1,000 is handled correctly.

## 2. Cases

| ID | Requirement | Case | Expected | Platform |
|---|---|---|---|---|
| U-01 | R-01 to R-06 | Two hops, 10 samples each. Replies to samples arrive out of order. Some samples time out and one returns `DestinationUnreachable`. | Every sent sample is present once, in ascending sequence order, with sequence `ttl * 1000 + i`. Sent offsets are non-negative and do not decrease within a hop. Each successful sample has its own round-trip time. Each lost sample has `RoundtripMs = null`, `Lost = true` and the matching status. Counts, `MinMs`, `MaxMs` and `AverageMs` match the samples. The list rejects modification, and changing the source list after construction does not change it. | All |
| U-02 | R-01 to R-05 | UDP and TCP samples with a loopback or fake responder, and mapping of `TtlExpired`, `Success`, `TimedOut` and `ProtocolForbidden` probe results through the internal sample-mapping code. | UDP and TCP `TtlExpired` and `Success` are stored as `Success` with a round-trip time. Other statuses are lost. If a protocol cannot run on the current platform, the mapping check still runs. | All |
| U-03 | R-03, R-05 | A route with a hop silent during discovery; cancel another run while samples are outstanding. | The silent hop has an empty list. After cancellation, only samples counted as sent are listed, and list counts equal `Samples`, `Received` and `Lost`. | All |
| U-04 | R-07, R-11 | Library: create path ping jobs with `SamplesPerHop` 1, 100, 101, 1,000, 0 and 1,001. Run two hops with 1,000 samples and interval 1 ms. | 1, 100, 101 and 1,000 are accepted. 0 and 1,001 throw `ArgumentOutOfRangeException`. The run returns 1,000 ordered samples per hop, and all 2,000 sequences are unique. | All |
| U-05 | R-07 | Helper: `RequestValidator.ValidatePathping` with the same sample counts. Run the dispatcher with 1,000 samples and interval 1 ms. | 1, 100, 101 and 1,000 pass validation. 0, −1 and 1,001 are rejected. The dispatcher returns 1,000 samples for the hop. | All |
| U-06 | R-08 to R-10 | Fake transport, one hop, 30 samples, interval `TimeSpan.FromSeconds(1) / 30`, timeout 300 ms. Run once with every sample answered, and once with every sample lost. | The interval is about 33.3333 ms and is not rounded. All 30 samples are sent. The first is sent immediately and the 30th no earlier than 29/30 s after the hop's sampling starts, allowing 5 ms for measurement. When samples are answered, sampling takes about 1 s (at least 0.95 s and less than 1.8 s). When samples are lost, sampling takes about 1 s plus the timeout (at least 1.25 s and less than 2.3 s), well below 30 sequential timeouts. | All |
| U-07 | R-08, R-35 | Library, two samples: intervals 1 ms, 1.5 ms, 33.3333 ms and −1 tick. | 1 ms, 1.5 ms and 33.3333 ms are accepted. The negative interval is rejected. | All |
| U-08 | R-12 to R-18 | Reproduce the reported example with a fake route: hop 1 `172.16.0.1` 0% loss; hop 2 `10.26.1.219` 100% loss; hops 3–5 silent during discovery; hop 6 0%; hop 7 `216.21.171.131` 100%; hops 8–10 0%. Use 10 samples per hop. Let hop 10 be the destination. | Final status, `LinkLossPercent` and `RateLimitSuspected` of every hop equal the table in section 3.3 of `PR19 -- Requirements.md`. Each hop keeps its own loss. `OnHop` callbacks have null link loss and `Unknown` status, and carry the samples. | All |
| U-09 | R-13 to R-17 | Apply link loss to hop losses 0%, 30%, 100%, 60%, 10%, 100%, where the middle hops with 100% received nothing; then to a single answering hop; then to hops where none answer. | Expected link loss: 30, 30, null, 0, null, null. Rate limiting is suspected only at the 60% hop, because the next answering hop has 10%. The single hop and the hops where none answer have null link loss. Applying the calculation again gives the same values. | All |
| U-10 | R-18 | Cancel a run, and expire `MaxDuration` in another run, after some hops have finished. | Partial results use the new link-loss rules and keep their samples. | All |
| U-11 | R-19 to R-21 | Elevated round trip: Linux refuses ICMP and forwards the path ping to a provider that uses the real dispatcher and serializes every request, progress frame and result through `ElevationFrame`. Send 150 samples per hop with interval `TimeSpan.FromMilliseconds(1)`, and in a second run send 3 samples with interval 33.3333 ms. Include successful and lost samples, a `NoDirectReply` hop and a hop with suspected rate limiting. | The caller receives every sample, in order, with the same sequence, sent offset, round-trip time and status. Final link loss, hop status and rate-limit flag match a local run. Progress frames also carry samples. The helper receives the exact 333,333 ticks. | Linux for the forwarding path; All for dispatcher and frame round trip |
| U-12 | R-19, R-20, R-35 | Helper validation with three samples and `SampleIntervalTicks` 10,000, 15,000, 333,333, 600,000,000, −1 and 600,000,001. A request without `SampleIntervalTicks`, as sent by an older caller. | The first four are accepted. The last two are rejected. The older-style request uses `SampleIntervalMs`. | All |
| U-13 | R-22 | Serialize a final result with 30 hops × 1,000 samples, and one progress hop with 1,000 samples, using `ElevationProtocol.JsonOptions` and `ElevationFrame`. Write and read both frames through a memory stream. | The final frame is at most 4 MiB. The progress frame is at most 150 KiB. Both deserialize to the same samples. Each sample has `sequence`, `sentOffsetMs`, `status`, and `roundtripMs` only when there was a reply. No derived `lost` field is written. | All |
| U-14 | R-23 | Deserialize JSON from an older helper, without the new fields, into `PathpingHop`. | `SampleDetails` is empty, `Status` is `Unknown` and `RateLimitSuspected` is null. | All |
| U-15 | R-25 | Project files and a local pack. | Network 2.6.0, Elevated 1.4.0, host 1.4.0, manifest 1.4.0.0, MIT, release notes naming the breaking change, Elevated depends on 2.6.0. | All |
| U-16 | R-24 | Existing PR15 to PR18 path ping tests. | They pass after the updates in section 2.1. | All |
| U-17 | R-28 to R-33 | Fake transport, one hop, 30 samples, interval 1 s / 30, timeout 300 ms. Run once with every sample answered after 20 ms, and once with every sample timed out. | In both runs, `SampleSpan` is about 0.967 s: at least 0.950 s and at most 1.167 s. `SampleSpan` equals the last sent offset minus the first. `SamplingElapsed` is at least `SampleSpan` and no more than `SampleSpan` + timeout + 300 ms scheduling tolerance. The lost run takes about 1.267 s. `TotalElapsed` is at least `DiscoveryElapsed` and at least `SamplingElapsed`. | All |
| U-18 | R-28, R-29, R-30, R-32 | Two hops: the first is discovered and starts sampling while discovery of the second is held; another run where all samples finish before discovery finishes; cancel and expire `MaxDuration` in further runs; a run where no sample is sent. | Discovery and sampling each measure only their own start and end. Sampling does not extend until a later discovery end. Discovery does not extend until a later sampling end. Cancelled and timed-out runs return all three timings. A run with no samples has `SamplingElapsed` zero. | All |
| U-19 | R-33, R-34 | Elevated round trip through the real dispatcher and `ElevationFrame`, with a fake transport and delayed discovery. | The JSON result contains `discoveryElapsed`, `samplingElapsed` and `totalElapsed`, all greater than zero. The deserialized result has exactly the same three values. On Linux, forwarding through the caller returns those same three values to the caller. Each hop's `SampleSpan` is recomputed from the returned samples and equals the helper's value. Older helper JSON without these fields deserializes with all three timings null. | All; the forwarding check on Linux only |
| U-20 | R-33 | Build hops with zero, one and three samples. | `SampleSpan` is null, zero, and the difference between the first and last sent offsets, respectively. | All |
| U-21 | R-08, R-35 | Library, fake transport: with `SamplesPerHop` 2 and 100, create a path ping with `SampleInterval` 0, 1 tick, 0.5 ms and 1 tick below 1 ms. Repeat with `SamplesPerHop` 2 and interval exactly 1 ms. Then run `SamplesPerHop = 1` with interval 0. | Every interval below 1 ms with more than one sample throws `ArgumentOutOfRangeException`, with `ParamName` `SampleInterval` and a message naming 1 ms and 1,000 samples per second. No probe is sent. Exactly 1 ms sends both samples. The single sample with interval 0 succeeds and sends one sample immediately. | All |
| U-22 | R-20, R-35 | Helper: the same sample counts and intervals through `RequestValidator.ValidatePathping`, once with `SampleIntervalTicks` and once with only the legacy `SampleIntervalMs` (0 and 1 ms). Also send a ticks value below 1 ms together with a legacy value of 1 ms. Dispatch one invalid request and one valid single-sample request with interval 0. | Helper validation throws `ArgumentOutOfRangeException` with `ParamName` `SampleInterval` and the same message for every invalid combination. The dispatcher returns an `InvalidInput` error with that message and sends no probe. Exactly 1 ms is accepted. One sample with interval 0 succeeds. | All |
| U-23 | R-36 | Create `PathpingOptions` without setting sampling options. | `SamplesPerHop` is 100, `SampleInterval` is 10 ms, `Timeout` is 4 s and `ParallelHops` is 10. | All |

For U-11, write the dispatcher and frame round trip on all platforms. The part that forces Linux ICMP refusal is a Linux-only test.

### 2.1 Existing Tests to Update

- `PathpingTests`: the invalid sample count 101 becomes 1,001. Last-hop link-loss assertions change from 0 to `null`.
- `PR17ParallelPathpingTests` and `PR18PipelinedPathpingTests`: callback link loss changes from 0 to `null`, and last-hop link loss changes from 0 to `null`. `List<double>` becomes `List<double?>`.
- Any other test that asserts 0 for a hop whose link loss cannot be computed is updated to `null`.
- Existing tests in `PR15TraceMtuPathpingTests`, `PR16PathMtuTests`, `PR17ParallelPathpingTests`, `PR18PipelinedPathpingTests`, `PathpingTests` and the Elevated tests that send several samples with a zero interval change to an interval of at least 1 ms. `PR17_U06` now expects `ArgumentOutOfRangeException` for several samples at interval 0, and keeps its check of a custom interval.
- Tests that rely on the previous defaults set `SamplesPerHop` and `SampleInterval` explicitly when they need the old values, or expect the new defaults.
- Version assertions move to 2.6.0 and 1.4.0.

## 3. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the Windows job also runs `Vestigium.Helpers.Network.Tests`. No new workflow is needed.

## 4. Manual Cases

| ID | Requirement | Steps | Expected | Result |
|---|---|---|---|---|
| T-01 | R-01 to R-18 | Run a path ping to the route in the reported example, or another route where a router ignores direct probes and later routers answer. | Samples are returned. The router that ignores direct probes has status `NoDirectReply`, and the hop before it no longer shows false link loss. | Pending. |
| T-02 | R-19 to R-23 | On Linux, run an elevated path ping with 150 samples per hop and a fractional interval. | The helper accepts the request and returns all samples. | Pending. |
| T-03 | S-01 to S-07 | After publishing, run the updated vPathPing with `--PING-RATE 100/1S --export <file>.xlsx`, then repeat while the workbook is open in another program. | Statistics table and sheet are produced, the duration is readable, and the second export prints the plain locked-file message. | Pending. |
| T-04 | R-26 | The user publishes the packages with vNugetPub. | 2.6.0 and 1.4.0 are on NuGet. | Pending. |
| T-05 | R-28 to R-34, S-09 to S-12 | Run the updated vPathPing with the default `--ping-rate 100/1s` and export a workbook. | Route discovery, Sampling, Expected sampling and Completed in are shown. Expected sampling is 0.99 s plus up to one timeout. Ping span is about 0.99 s for each hop. The workbook has Overview, Hops, Statistics and Samples tabs. | Pending. |
| T-06 | S-01, S-02, S-10, S-13 | In the Suite tests for vPathPing: parse the default, `1000/1s`, `100/50ms`, combined options, and upper-case commands and options. Check verdicts at 1.99% and 2% loss, at jitter of 20 ms and just above 20 ms, and at a 95th percentile exactly 50 ms and just over 50 ms above the median. | Default and `1000/1s` are accepted. Excess rate and combined options exit 2. Upper-case commands and options work. Verdicts change only at 2% loss, above 20 ms jitter, or above a 50 ms difference. | Pending. |

## 5. Not covered

- Exact send times at the 1 ms minimum interval. The operating system's timer can wake later than requested.
- vPathPing tests, which are added in vPathPing PR01.

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR19 test cases. |
| 2 | 31 Dec 2026 | Nathaniel Wilkinson | Added phase timings, per-hop sample span, and the vPathPing statistics layout, path summary and workbook tabs. |
| 3 | 31 Dec 2026 | Nathaniel Wilkinson | Added the per-hop limit of 1,000 samples per second, changed defaults to 100 samples over 1 s, and updated the vPathPing verdict thresholds. |
