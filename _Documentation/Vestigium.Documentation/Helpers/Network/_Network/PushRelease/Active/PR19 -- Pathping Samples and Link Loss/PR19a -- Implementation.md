# PR19a — Pathping Samples and Link Loss — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR19-IMP
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR19 -- Requirements.md`, `PR19b -- TestSuite.md`, `PR19c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Approach

This change is designed against `main` at `22152b3`, which contains Helpers.Network PR18. It is implemented on `feature/PR19-Pathping-Samples-and-Link-Loss`.

- `NetworkHelper` stays the only façade.
- The same code runs on Windows, Linux and macOS. The Windows event-based ICMP path from PR18 stays as it is.

## 1. Parts

The parts are the same as in section 8 of `PR19 -- Requirements.md`.

| Part | Project | Description |
|---|---|---|
| PR19.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR19.02 | Vestigium.Helpers.Network | Record ordered per-sample data for ICMP, UDP and TCP, raise the sample limit to 1,000, keep fractional-millisecond scheduling, and record phase timings and sample spans, enforce the minimum interval of 1 ms, and set the new defaults (R-01 to R-11, R-28 to R-33, R-35, R-36). |
| PR19.03 | Vestigium.Helpers.Network | Compute link loss between consecutive answering hops and add the hop status and rate-limit flag (R-12 to R-18). |
| PR19.04 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Forward the exact interval to the elevated helper, accept 1,000 samples and enforce the minimum interval in helper validation, and return samples and the new hop fields (R-19 to R-23, R-35). |
| PR19.05 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR19 tests, update existing tests for the new limits, link loss and versions, and run the tests from source on Windows, Linux and macOS (R-24). |
| PR19.06 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.6.0 and 1.4.0, document the breaking change, and update the package notes, READMEs and living documents. The slice folder stays in `Active` until the user moves it (R-25). |
| PR19.07 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.6.0, then `Vestigium.Helpers.Network.Elevated` 1.4.0, with vNugetPub (R-26). |
| PR19.08 | Vestigium.Suite | After 2.6.0 and 1.4.0 are published, update the open vPathPing PR01 (Suite PR #76) with ping rate, statistics, duration format, hop statuses and the export-locked message (R-27). |

## 2. Types (PR19.02, PR19.03)

In `PathpingTypes.cs`:

1. Change `MaxSamplesPerHop` to `1000`. `RequestValidator` uses this constant, so rebuilding the helper gives it the same limit.
2. Add `PathpingSample`, `PathpingSampleStatus` and `PathpingHopStatus` as defined in `PR19 -- Requirements.md`.
3. Change the positional parameter `LinkLossPercent` of `PathpingHop` to `double?`.
4. Add these init-only properties:

```csharp
public IReadOnlyList<PathpingSample> SampleDetails
{
    get => _sampleDetails;
    init => _sampleDetails = value is null ? Array.Empty<PathpingSample>() : Array.AsReadOnly(value.ToArray());
}
public PathpingHopStatus Status { get; init; } = PathpingHopStatus.Unknown;
public bool? RateLimitSuspected { get; init; }
```

Declare the private backing field `_sampleDetails` in the record body, initialized to `Array.Empty<PathpingSample>()`. Copying on assignment keeps the list read-only after JSON deserialization too. Record expressions created with `with` copy the properties.

5. Add XML comments that explain `null` link loss and each status.

## 3. Recording Samples and Scheduling (PR19.02)

In `PathpingEngine.SampleHopAsync`:

1. Before starting each probe, capture `started.Elapsed`, the run-wide stopwatch already passed into the method.
2. Change `SendIcmpSampleAsync` and `SendFallbackSampleAsync` to return the probe status and the fractional round-trip time along with the existing integer round-trip time.
3. Keep the existing integer values for `MinMs`, `MaxMs` and `AverageMs`. Store `IcmpProbeReply.RoundtripMs` or `IcmpTraceProbe.RoundtripMs` in the sample, rounded to 2 decimals.
4. For ICMP, only `Success` is a reply. For UDP and TCP, use `SampleHit`, which also accepts `TtlExpired`.
5. After `Task.WhenAll`, build the sample list in task order. `Task.WhenAll` returns results in the order of the input tasks, so the list is in sequence order. Skip the probes that were interrupted by cancellation, as the counters do today.

Keep the PR18 scheduling loop. It already computes `TimeSpan.FromTicks(interval.Ticks * (i - 1))` and loops while the hop clock is behind that time. Do not convert the interval to integer milliseconds anywhere in the local path.

If the interval is very large, check for overflow when computing the scheduled time, and split waits that are longer than the maximum `Task.Delay` (about 49 days) into smaller waits. The cancellation and `MaxDuration` checks stay as they are.

## 4. Link Loss (PR19.03)

Replace the body of `PathpingEngine.ApplyLinkLoss`:

1. Walk the hops from the last to the first, keeping the index of the nearest later answering hop, or none. Store the next answering hop for each position.
2. For each hop:
   - If `Received == 0`: status `NoDirectReply` if a later answering hop exists, otherwise `NoReply`; link loss `null`; `RateLimitSuspected = false`.
   - If `Received > 0` and no later answering hop exists: status `Responding`; link loss `null`; `RateLimitSuspected = false`.
   - If `Received > 0` and a later answering hop exists: status `Responding`; link loss is the existing `LinkLossPercent(this, next)`, which is `max(0, next − this)`; `RateLimitSuspected` is true only when this hop's loss is between 0 and 100, exclusive, and the next answering hop's loss is lower.
3. Return new rows with `with`. Applying the function twice gives the same result.

The final hop list is already in TTL order. Keep that invariant.

Set the link loss passed to new `PathpingHop` constructions in `PathpingEngine` to `null`, so callbacks and progress frames carry `null` before the final calculation.

## 5. Elevated Helper (PR19.04)

1. Add `public long? SampleIntervalTicks { get; init; }` to `PathpingElevationRequest` in `NetworkElevation.cs`, with an XML comment.
2. In `PathpingEngine.RunElevatedAsync`, set `SampleIntervalTicks = options.SampleInterval.Ticks`.
3. In `RequestValidator.ValidatePathping`, reject `SampleIntervalTicks` below 0 or above `60_000 * TimeSpan.TicksPerMillisecond`. Leave the sample-count check using `PathpingOptions.MaxSamplesPerHop`.
4. In `OperationDispatcher`, set `SampleInterval = req.SampleIntervalTicks is { } ticks ? TimeSpan.FromTicks(ticks) : TimeSpan.FromMilliseconds(req.SampleIntervalMs)`.
5. Leave the serialization of `PathpingResult` and `PathpingHop` unchanged. Both use the full records, so the new public properties are included automatically.
6. When the caller is cancelled while waiting for the helper, `RunElevatedAsync` builds a partial result from the progress frames it received and calls `ApplyLinkLoss`. The progress frames carry samples, so this partial result gets the new link loss too.

No change to `ElevationFrame` limits or to the protocol version is needed.

## 6. Phase Timings (PR19.02, PR19.04)

1. Create one internal, thread-safe timing record at the start of each local `PathpingEngine.RunAsync`, using the existing `started` stopwatch.
2. In `RunWalkAsync`, record discovery start immediately before `walkJob.RunAsync` and discovery end in a `finally` block, before writing `WalkFinishedEvent`.
3. Pass the timing record to `SampleHopAsync`. When a sample is sent, use the same captured run offset for its `SentOffsetMs` and to update the earliest sample start.
4. Update the latest sample finish in a `finally` block around each ICMP, UDP or TCP probe, including probes interrupted by cancellation. Use a lock or compare-and-swap so concurrent hops cannot lose an earlier start or a later finish.
5. Hops beyond a discovered destination are cancelled and removed from the result. Their started probes still consumed sampling time, so include the time until those probes stop.
6. After computing link loss, read `started.Elapsed` for `TotalElapsed` and attach all three values to `PathpingResult`.
7. Add `PathpingHop.SampleSpan` as a computed property with `[System.Text.Json.Serialization.JsonIgnore]`:

```csharp
[JsonIgnore]
public TimeSpan? SampleSpan => SampleDetails.Count == 0
    ? null
    : TimeSpan.FromMilliseconds(SampleDetails[^1].SentOffsetMs - SampleDetails[0].SentOffsetMs);
```

8. In `RunElevatedAsync`, return the helper's result without changing its timings. Set `TotalElapsed` on the early timeout result and on the partial result built after cancellation.

## 7. Flood Protection and Defaults (PR19.02, PR19.04)

1. In `PathpingTypes.cs`, set `DefaultSamplesPerHop` to 100 and the initial `SampleInterval` to 10 ms. Add `public static TimeSpan MinSampleInterval => TimeSpan.FromMilliseconds(1);` to `PathpingOptions`.
2. In `PathpingEngine.Guard`, keep the existing check for a negative `SampleInterval`. Then, if `o.SamplesPerHop > 1` and `o.SampleInterval < PathpingOptions.MinSampleInterval`, throw `new ArgumentOutOfRangeException(nameof(o.SampleInterval), "SampleInterval must be at least 1 ms when SamplesPerHop is greater than 1 (at most 1,000 samples per second per hop).")`. Make sure direct internal calls to `PathpingEngine.RunAsync` cannot skip this check.
3. In `RequestValidator.ValidatePathping`, keep the checks that reject negative intervals and intervals above 60,000 ms. Apply the minimum-interval check to the effective interval, throwing `ArgumentOutOfRangeException` with the same parameter name and message.
4. In `OperationDispatcher`, catch that `ArgumentOutOfRangeException` around `RequestValidator.ValidatePathping` and throw `ElevationException("InvalidInput", ...)` with the message, without the parameter-name suffix.
5. Keep the scheduler's handling of a single sample with interval zero.

## 8. Versions (PR19.06)

Set the versions and release notes listed in `PR19c -- Documentation.md`.
