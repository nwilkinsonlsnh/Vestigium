# PR17a — Parallel Pathping and Elevated Forwarding — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR17-IMP
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR17 -- Requirements.md`, `PR17b -- TestSuite.md`, `PR17c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Approach

This change is designed against `main` at `64af2b8`. It is implemented on `feature/PR17-Parallel-Pathping-and-Elevated-Forwarding`, with one commit for each part.

- `NetworkHelper` stays the only façade.
- `PathpingOptions.ParallelHops` is an `int` property, like `IcmpTraceOptions.ParallelHops`. The new field on `PathpingElevationRequest` is a nullable `init` property, as in PR16.
- The same scheduling code runs on Windows, Linux and macOS. No new native calls are needed.
- `PathpingEngine` reuses the ICMP, UDP and TCP probes that already exist.

---

## 1. Parts

The parts are the same as in section 8 of `PR17 -- Requirements.md`.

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

---

## 2. Parallel Discovery and Sampling (PR17.02)

- `PathpingTypes.cs` gets `public int ParallelHops { get; set; } = 10;` and constants for the minimum 1 and maximum 30, with XML documentation.
- `PathpingEngine.Guard` rejects values outside 1 to 30 with `ArgumentOutOfRangeException`.
- `PathpingEngine.ToTrace` sets `ParallelHops = o.ParallelHops`. `IcmpTraceEngine` already probes several hops at a time and releases discovery hops to `OnHop` in TTL order.
- `RunAsync` reads `ParallelHops` once at the start and uses that value for discovery and sampling.
- The sequential sampling `foreach` becomes a coordinator loop:
  1. Keep one slot per discovered hop, in the order of `walk.Hops`.
  2. While fewer than `ParallelHops` hops are running, neither cancellation token is cancelled, and `MaxDuration` has not expired, start `SampleHopAsync` for the next hop. Each hop keeps its own round-trip list and counters, so hops do not share mutable sample data.
  3. Await `Task.WhenAny` on the running hops and store the finished hop in its slot.
  4. Release consecutive finished hops, starting at the first hop not yet reported. For each, call `options.OnHop` and then report sampling progress, exactly as today. Only the coordinator loop calls these callbacks, so they never overlap.
  5. Repeat until no hop is running and no further hop can start.
  6. Apply `ApplyLinkLoss` once to the stored rows in order, then decide the status as before.
- `SampleHopAsync` keeps its loop, its per-hop `Task.Delay(options.SampleInterval, runToken)`, and its handling of cancellation. Unsampled hops still return their unsampled row at once.
- If a sample task or a callback throws, a linked cancellation source cancels the remaining hops, the coordinator awaits all of them, and the original error is rethrown (Q-06).
- The status is `Cancelled` when the caller token is cancelled before sampling ends.
- The walk still runs under the same linked `runToken`, so `MaxDuration` still bounds discovery.

Example with the defaults and 10 answering hops: 2.3.0 waits 9 × 200 ms for each of 10 hops, 18 s in all. PR17 runs the 10 hops together, so the waiting is 9 × 200 ms, about 2 s with short reply times. With 12 hops, the first 10 start together and hops 11 and 12 start as earlier hops finish.

---

## 3. Elevated Forwarding (PR17.03)

- `NetworkElevation.cs`: `PathpingElevationRequest` lives in `Vestigium.Helpers.Network`. It gets `public int? ParallelHops { get; init; }` with an XML comment saying that null means 10. Its positional constructor stays.
- `IcmpTraceOptions` gets an internal hand-off object, copied by `Clone`, which only `PathpingEngine.ToTrace` sets. In `IcmpTraceEngine`, after the initial Linux check returns `ProtocolForbidden`, a trace with this object calls `NetworkElevation.Route(NetworkOperation.Pathping)`:
  - `UseProvider`: mark the hand-off as required and return from the trace without sending probes or calling the provider.
  - Otherwise: mark the hand-off as not required and continue as UDP with `ElevationSuggested`.
  - A normal `Trace` has no hand-off object and keeps its current behavior.
- This reuses the trace's existing resolution and initial check, so no extra probe is sent.
- When the hand-off is required, `PathpingEngine` builds a `PathpingElevationRequest` from the options, sets `Protocol` to `ProbeProtocol.Icmp` and `ParallelHops` to the chosen value, and sets `MaxDurationMs` from the remaining time. It calls `NetworkElevation.Current.ExecuteAsync<PathpingElevationRequest, PathpingResult>` with `NetworkOperation.Pathping` and `runToken`.
- The caller records incoming `PathpingHop` and `IcmpTraceHop` frames under a lock, in the order received, and passes each to `options.OnHop` or `options.OnWalkHop`. The same lock keeps the callbacks from overlapping. Late progress after the call returns is ignored.
- If the elevated call throws `OperationCanceledException` because of the caller or `MaxDuration`, the caller builds a result from the buffered progress, as R-19 describes. If the helper returned its own partial result, that result is used.
- `RequestValidator.ValidatePathping` changes `ProbesPerHop` to 1–30, changes `SampleIntervalMs` to 0–60000, and validates `ParallelHops` when it is not null.
- `OperationDispatcher` sets `ParallelHops = req.ParallelHops ?? 10`. It queues each progress frame of one path ping behind the previous frame, so frames are written in callback order, and awaits the queue before returning the result. A failed progress write does not replace the result.
- The helper runs `NetworkHelper.Pathping` with the same engine. It already serializes the whole result. The helper process is elevated or has the needed capabilities, so it runs in-process.
- `ElevationProtocol.JsonOptions` keeps ignoring unknown members and leaving out nulls. `ProtocolVersion` stays 1.
- The version of `Vestigium.Helpers.Network.Elevated.Host` follows the Elevated package, including `assemblyIdentity` in its `app.manifest`, which becomes 1.2.0.0.

---

## 4. Elevation Check in Tests (PR17.04)

- `NetworkElevation` gets an internal `AsyncLocal<bool?>` and an internal method `UseElevationForTests(bool elevated)` that returns an `IDisposable`. `Route` uses the override when it is set; otherwise it calls `IsProcessElevated()`.
- Disposing restores the previous value. Disposing twice does nothing.
- The public `NetworkHelper.IsElevated` keeps reporting the actual process.
- PR16_U29, PR16_U32 and PR16_U33 add `using var _e = NetworkElevation.UseElevationForTests(false);` before attaching the fake provider. Their assertions do not change. The test class already belongs to the shared network state collection.
- Both test projects already have `InternalsVisibleTo`.

---

## 5. Tests

See `PR17b -- TestSuite.md`.

---

## 6. Out of scope

As section 7 of `PR17 -- Requirements.md`.

---

## 7. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR17 implementation. |
