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
- The same code runs on Windows, Linux and macOS. The Windows event-based ICMP path from PR18 stays as it is and is also used by the new echo series.

## 1. Parts

The parts are the same as in section 8 of `PR19 -- Requirements.md`.

| Part | Project | Description |
|---|---|---|
| PR19.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR19.02 | Vestigium.Helpers.Network | Record ordered per-sample data for ICMP, UDP and TCP, raise the sample limit to 1,000, keep fractional-millisecond scheduling, and record phase timings and sample spans, enforce the minimum interval of 1 ms, and set the new defaults (R-01 to R-11, R-28 to R-33, R-35, R-36). |
| PR19.03 | Vestigium.Helpers.Network | Compute link loss between consecutive answering hops and add the hop status and rate-limit flag (R-12 to R-18). |
| PR19.04 | Vestigium.Helpers.Network | Add `NetworkHelper.IcmpEchoSeries`: paced, non-blocking pings to one target, ordered results, live callbacks, timings, cancellation, `MaxDuration` and flood limits. Make the Linux `SendSampleAsync` wait non-blocking (R-37 to R-47). |
| PR19.05 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Forward the exact interval to the elevated helper, accept 1,000 samples and enforce the minimum interval in helper validation, and return samples and the new hop fields. Add the elevated `IcmpEchoSeries` operation with live results and the same flood limits (R-19 to R-23, R-35, R-48 to R-52). |
| PR19.06 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR19 tests, including the paced echo series tests and the Windows timing test, update existing tests for the new limits, link loss and versions, and run the tests from source on Windows, Linux and macOS (R-24). |
| PR19.07 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.6.0 and 1.4.0, document the breaking change, and update the package notes, READMEs and living documents. The slice folder stays in `Active` until the user moves it (R-25). |
| PR19.08 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.6.0, then `Vestigium.Helpers.Network.Elevated` 1.4.0, with vNugetPub (R-26). |
| PR19.09 | Vestigium.Suite | After 2.6.0 and 1.4.0 are published, update the open vPathPing PR01 (Suite PR #76) with ping rate, statistics, duration format, hop statuses and the export-locked message (R-27, S-01 to S-13). |
| PR19.10 | Vestigium.Suite | After 2.6.0 and 1.4.0 are published, and after the Console slice for required time units and case-insensitive options, Ping PR06 (Suite PR #77) adds vPing `--ping-rate` using `IcmpEchoSeries` (R-27, S-14 to S-16). This can be done independently of PR19.09. |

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

## 5. Elevated Helper (PR19.05)

1. Add `public long? SampleIntervalTicks { get; init; }` to `PathpingElevationRequest` in `NetworkElevation.cs`, with an XML comment.
2. In `PathpingEngine.RunElevatedAsync`, set `SampleIntervalTicks = options.SampleInterval.Ticks`.
3. In `RequestValidator.ValidatePathping`, reject `SampleIntervalTicks` below 0 or above `60_000 * TimeSpan.TicksPerMillisecond`. Leave the sample-count check using `PathpingOptions.MaxSamplesPerHop`.
4. In `OperationDispatcher`, set `SampleInterval = req.SampleIntervalTicks is { } ticks ? TimeSpan.FromTicks(ticks) : TimeSpan.FromMilliseconds(req.SampleIntervalMs)`.
5. Leave the serialization of `PathpingResult` and `PathpingHop` unchanged. Both use the full records, so the new public properties are included automatically.
6. When the caller is cancelled while waiting for the helper, `RunElevatedAsync` builds a partial result from the progress frames it received and calls `ApplyLinkLoss`. The progress frames carry samples, so this partial result gets the new link loss too.

No change to `ElevationFrame` limits or to the protocol version is needed.

## 6. Phase Timings (PR19.02, PR19.05)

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

## 8. Paced Echo Series (PR19.04)

1. Add the types in section 3.8 of `PR19 -- Requirements.md` to a new `IcmpEchoSeriesTypes.cs`. Copy `Echos` into a read-only array when the result is created or deserialized, as `PathpingHop.SampleDetails` does.
2. Add `NetworkHelper.IcmpEchoSeries` next to `IcmpEcho`, and a new internal `IcmpEchoSeriesEngine.cs`. Use job ID `icmp-series-` + `HelperLog.NewId()` and job kind `icmpEchoSeries`. Validate and copy the options when creating the job and again when starting it.
3. Start the total stopwatch at the beginning of the run. Link the caller's token with a `CancellationTokenSource` for `MaxDuration`. Resolve the target and perform the permission check in R-48 before starting a separate schedule stopwatch.
4. For echo i from 1 to `Count`, wait asynchronously until the schedule time reaches (i − 1) × `Interval`, using `TimeSpan.FromTicks`. Split long waits into waits of at most one day. Apply R-45 using a record of actual send times. Check cancellation and `MaxDuration` immediately before each send.
5. Record the send time and start `IcmpTransportFactory.Current.SendSampleAsync(new IcmpProbeRequest(...), runToken)` without awaiting it. Use i as the sequence. Pass a timeout in milliseconds rounded up to a whole millisecond, within 10 to 60,000 ms. Keep each task and save results by sequence.
6. Deliver callbacks through a `Channel<IcmpEchoSeriesEntry>` with one reader, so only one callback runs at a time and sending does not wait for it. Do not use `System.Progress<T>` for `OnEcho`, because it delivers asynchronously and could run after the job returns. If no callback is set, skip the queue.
7. After scheduling ends, wait for all started echoes and finish the callback queue. Build the result in sequence order and compute the counts and timings. If a callback failed, rethrow its exception after cleanup.
8. For `ResolveEach`, start each per-echo lookup when due as a separate task. Put actual sends from the scheduler and from completed lookups through one send gate, so the limit in R-45 applies to all of them. Allow tests to replace the lookup with an internal resolver override in `IcmpTransportFactory`.

### Transport (PR19.04)

1. In `LinuxIcmpTransport`, extract the common socket setup, binding, raw-socket gate and sending code. Keep the existing receive loop for `SendAsync`.
2. Implement `LinuxIcmpTransport.SendSampleAsync` with a socket set to non-blocking. In each receive iteration:
   - Read `TryReadErrorQueue` first, as today.
   - Await `socket.ReceiveFromAsync` with a linked cancellation token that expires after the remaining probe timeout. Linux marks a socket ready when a reply arrives and when an ICMP error is placed on its error queue.
   - If the receive throws `SocketException`, read the error queue and map `MessageSize` and ICMP errors as `SendAsync` does today.
   - Parse returned packets with `ParseLinuxPacket`, including datagram and raw sockets.
   - On timeout, return the existing `TimedOut` reply. On caller cancellation, throw `OperationCanceledException` for the engine to count as interrupted.
   - Ensure a pending receive has finished before disposing the socket or releasing the raw-socket gate.
3. macOS keeps its existing asynchronous `ReceiveFromAsync` loop through the default `SendSampleAsync`. Windows uses the existing `WindowsIcmpTransport.SendSampleAsync` unchanged, including its deferred cleanup after cancellation. Update XML or code comments that say `SendSampleAsync` is only for path ping.

## 9. Elevated Paced Echo Series (PR19.05)

1. Append `IcmpEchoSeries` to `NetworkOperation` and add this request to `NetworkElevation.cs`:

```csharp
public sealed record IcmpEchoSeriesElevationRequest(
    string Target,
    int Count,
    long IntervalTicks,
    long TimeoutTicks,
    int BufferSize,
    int Ttl,
    bool DontFragment,
    long? MaxDurationTicks,
    int InterfaceIndex,
    string? SourceAddress,
    RouteFamily Family,
    bool ResolveEach);

public sealed record IcmpEchoSeriesProgress(
    IReadOnlyList<IcmpEchoSeriesEntry> Echos);
```

2. Add an internal default method `CheckAccess` to `IIcmpTransport` that returns `null` by default, so existing fake transports continue to allow sending. Linux implements it with `OpenSocket` and closes the socket. macOS opens and closes the same datagram socket it uses for sending. Windows creates and closes the IPv4 or IPv6 ICMP handle; when the PR18 test hooks are in use, skip this Windows check. The engine also maps a refused access check to `NeedsElevation`.
3. Add the operation to both allow-lists in `RequestValidator` and add `ValidateIcmpEchoSeries`. The provider takes its supported operations from those lists, so no separate list is needed. Reuse the engine's validation where possible to keep messages identical.
4. Add a dispatcher case. The helper runs the internal engine with an internal flag that prevents forwarding again. Write progress frames through the same serialized queue pattern as `PathpingProgressQueue`; generalize that queue instead of creating an unbounded task per echo. Coalesce pending entries into one `IcmpEchoSeriesProgress` frame, send all queued frames before the final result, and return the serialized result.
5. Add the `IcmpEchoSeriesProgress` case to `ElevatedNetworkProvider.ForwardProgress`.
6. In the caller's elevated run, keep received entries by sequence under a lock. Ignore duplicate entries. On the final result, deliver entries not previously delivered, in sequence order. On cancellation or expiry, close the progress handler and build the partial result from received entries. For that partial result, set `Sent` to the number of received entries, because the caller does not know how many later echoes the helper sent, and set `Interrupted` to zero.
7. Catch `ElevationException` with code `UnknownOperation` and return the result in R-52. Other helper errors propagate as they do for existing operations.

## 10. Versions (PR19.07)

Set the versions and release notes listed in `PR19c -- Documentation.md`.
