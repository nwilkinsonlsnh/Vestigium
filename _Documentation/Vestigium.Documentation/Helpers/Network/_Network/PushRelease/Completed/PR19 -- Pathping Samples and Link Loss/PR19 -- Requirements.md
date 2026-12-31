# PR19 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR19 — Pathping Samples and Link Loss
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR19 returns every path ping sample to the caller, reports how long route discovery, sampling and the whole run took, allows up to 1,000 samples per hop with fractional-millisecond intervals, and fixes false link loss next to routers that do not answer probes sent directly to them. It also adds `NetworkHelper.IcmpEchoSeries`, which sends a paced series of pings to one target without waiting for each reply and without tying up a thread for each ping.

The user ran vPathPing on Windows with `Vestigium.Helpers.Network` 2.5.0, and the run took about 10.2 s. The result still contains only totals and minimum, maximum and average round-trip times. Callers cannot compute a median, percentiles, jitter or confidence from those totals. The current link-loss calculation also blames the hop before a router that ignores direct probes. vPing sends its pings through `NetworkHelper.IcmpEcho`, which still uses the older waiting code. PR18 fixed this only for path ping. This slice fixes it in the library, so every tool can use the faster call.

The result is published to NuGet as `Vestigium.Helpers.Network` 2.6.0. `Vestigium.Helpers.Network.Elevated` moves to 1.4.0, because the helper must accept 1,000 samples, receive fractional intervals, produce the new samples and link-loss values, and run the new paced ping series when the normal process is not allowed to send pings. Both packages stay MIT.

**Breaking change in 2.6.0:** `PathpingHop.LinkLossPercent` changes from `double` to `double?`. See section 4.1.

**Behavior change in 2.6.0:** PR17 allowed `SampleInterval` of 0. In 2.6.0, sending more than one sample per hop requires an interval of at least 1 ms, which limits each hop to 1,000 samples per second. The library defaults also change to 100 samples per hop at 10 ms intervals.

## 2. Motivation

| Place | What 2.5.0 does | Cost | Fixed by |
|---|---|---|---|
| `PathpingEngine.SampleHopAsync` | Reduces each hop's replies to counts and `MinMs`, `MaxMs` and `AverageMs`. | Callers cannot analyze individual samples with `Vestigium.Helpers.Analytics`. | R-01 to R-06 |
| `PathpingOptions.MaxSamplesPerHop` | Allows at most 100 samples per hop. | Callers cannot send a longer series of samples. | R-07 |
| `PathpingElevationRequest.SampleIntervalMs` | Carries the interval as an `int`. The caller casts the interval to whole milliseconds. | 33.333 ms becomes 33 ms in an elevated run, and an interval below 1 ms becomes 0. | R-08 to R-11, R-19 |
| `IcmpEchoEngine.RunAsync` | Waits for each reply or timeout before waiting `Interval` and sending the next ping. It calls `SendAsync`. On Windows, each waiting ping occupies a thread-pool thread. On Linux, `Socket.Poll` can block for up to 25 ms at a time. | Many overlapping pings to one target stall, even though PR18 already made path ping samples non-blocking. vPing would otherwise need its own timing code. | R-37 to R-52 |
| `PathpingEngine.ApplyLinkLoss` | Subtracts each hop's loss from the loss of the immediately following hop, including silent hops. | A hop before a router that ignores direct probes shows a false 100% link loss. | R-12 to R-18 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 Per-Sample Data

| ID | Requirement |
|---|---|
| R-01 | Add a read-only list `SampleDetails` to `PathpingHop`. `PathpingHop.Samples` is already the `int` count of sent samples and keeps its name and meaning. |
| R-02 | Each `PathpingSample` has `Sequence` (the logical sequence `hop.Ttl * 1000 + i`, for sample i starting at 1, for ICMP, UDP and TCP), `SentOffsetMs` (milliseconds from the start of the run to the moment the sample was actually sent), `RoundtripMs`, and `Status`. `RoundtripMs` is the fractional round-trip time for a reply and `null` for a lost sample. `Lost` is a derived property, true when `Status` is not `Success`, and is not written to JSON. |
| R-03 | The list is in ascending `Sequence` order, even when replies arrive out of order. It is wrapped in a read-only collection and is never `null`. A hop that was silent during discovery has an empty list. |
| R-04 | ICMP counts `Success` as a reply. UDP and TCP count `Success` and `TtlExpired` as replies, as today, and store both as sample status `Success`. Lost samples keep `TimedOut`, `DestinationUnreachable`, `ProtocolForbidden` or `Failed`; any other unsuccessful result is stored as `Failed`. |
| R-05 | The list contains the samples counted in `Samples`. As today, a probe interrupted by cancellation is not counted as sent, and it is not added to the list. Samples never started because of cancellation or `MaxDuration` are not added. The number of lost entries equals `Lost`, and the number of successful entries equals `Received`. |
| R-06 | `MinMs`, `MaxMs`, `AverageMs`, the counts and `HopLossPercent` keep their current calculations. Both callbacks (`OnHop` and elevated progress) and the final result carry the samples. `Vestigium.Helpers.Network` does not take a dependency on `Vestigium.Helpers.Analytics`; callers pass the round-trip times of successful samples to Analytics themselves. |

```csharp
public enum PathpingSampleStatus
{
    Success,
    TimedOut,
    DestinationUnreachable,
    ProtocolForbidden,
    Failed
}

public sealed record PathpingSample(
    int Sequence,
    double SentOffsetMs,
    double? RoundtripMs,
    PathpingSampleStatus Status)
{
    [JsonIgnore]
    public bool Lost => Status != PathpingSampleStatus.Success;
}
```

`SentOffsetMs` uses the run's monotonic `Stopwatch`, which starts before discovery. For an elevated run it is measured from the start of the path ping inside the helper. `SentOffsetMs` is rounded to 3 decimal places and `RoundtripMs` to 2 decimal places.

### 3.2 Sample Limit and Fractional Intervals

| ID | Requirement |
|---|---|
| R-07 | `PathpingOptions.MaxSamplesPerHop` changes from 100 to 1,000. The library and `RequestValidator` in the elevated helper both accept 1 to 1,000 and reject 0, negative values and 1,001. The default changes from 10 to 100 (R-36). |
| R-08 | `PathpingOptions.SampleInterval` stays a `TimeSpan`. When `SamplesPerHop > 1`, it must be at least 1 ms. Values of 1 ms and above are accepted, including fractional milliseconds such as 1.5 ms or 33.3333 ms. When `SamplesPerHop` is 1, zero is also accepted, because the single sample is sent immediately. Negative values are always rejected. The default changes from 200 ms to 10 ms (R-36). |
| R-09 | For each hop, sample i (1-based) is sent at **hop start + (i − 1) × `SampleInterval`**. The time is computed in `TimeSpan` ticks, without rounding the interval to whole milliseconds. The probe starts without waiting for earlier replies. |
| R-10 | The scheduler waits asynchronously for the remaining time and checks the clock again after waking. It never sends early on purpose. A late wake does not move later samples, because each sample is scheduled from the hop start. A single sample starts immediately, without waiting. The actual send time can be slightly later than scheduled because of the operating system's timer resolution. |
| R-11 | The logical sequence stays `hop.Ttl * 1000 + i`. With i from 1 to 1,000, hop 1 uses 1001–2000 and hop 2 uses 2001–3000, so sequences remain unique across hops. The Linux raw-socket 16-bit collision rule from PR18 stays. |
| R-35 | **Flood protection.** Each hop sends at most 1,000 samples per second. If `SamplesPerHop > 1` and `SampleInterval` is less than 1 ms, `NetworkHelper.Pathping` and `PathpingEngine.Guard` reject the options before any probe is sent, with an `ArgumentOutOfRangeException` for `SampleInterval`. Message: `SampleInterval must be at least 1 ms when SamplesPerHop is greater than 1 (at most 1,000 samples per second per hop).` The library does not silently change the interval. The limit applies to ICMP, UDP and TCP. This reverses PR17, which allowed an interval of 0 for any number of samples. Callers that sent several samples at interval 0 must change to 1 ms or more.
| R-36 | **Defaults.** `PathpingOptions` defaults to `SamplesPerHop = 100` and `SampleInterval = 10 ms`, matching vPathPing's default of 100 samples over 1 s. Update `DefaultSamplesPerHop` to 100. `Timeout` stays 4 s and `ParallelHops` stays 10. The elevated helper uses the values sent in the request, so a caller that relies on the new defaults sends 100 samples and 10 ms. |

Example: 30 samples over 1 s means `SamplesPerHop = 30` and `SampleInterval = TimeSpan.FromSeconds(1) / 30`, which is 333,333 ticks, about 33.3333 ms. Sample 1 is sent at 0, sample 2 at about 33.333 ms, and sample 30 at about 966.667 ms. The hop finishes about 1 s after its sampling starts, plus up to one `Timeout` if the last samples are lost. Dividing by N keeps the rate at N samples per unit of time; the next sample, if there were one, would start at 1 s.

### 3.3 Link Loss and Hop Status

| ID | Requirement |
|---|---|
| R-12 | Change `PathpingHop.LinkLossPercent` from `double` to `double?`. This is a breaking change in 2.6.0. Do not add a second link-loss property. |
| R-13 | A hop is **answering** when `Received > 0`. Its final status is `Responding`. Walk the final hop list in TTL order. |
| R-14 | When a hop has 100% loss and any later hop is answering, set its status to `NoDirectReply` and its link loss to `null`. This includes a hop that was silent during discovery and a hop that answered discovery but ignored every sample. `HopLossPercent` stays 100. |
| R-15 | When a hop has no received samples and no later hop is answering, set its status to `NoReply` and its link loss to `null`. |
| R-16 | For each answering hop, find the next answering hop, skipping non-answering hops between them. Set the earlier hop's `LinkLossPercent` to `max(0, next.HopLossPercent − this.HopLossPercent)`. If there is no later answering hop, set it to `null`. Link loss is never negative. |
| R-17 | Add `RateLimitSuspected`, a `bool?`. In the final result it is `true` when an answering hop has partial loss (greater than 0% and less than 100%) and the next answering hop has less loss than it does. It is `false` for every other hop in the final result. The link loss in the suspected case is 0. |
| R-18 | Compute these fields once, after sampling, including for partial results after cancellation or `MaxDuration`. `OnHop` and elevated `PathpingHop` progress frames are still delivered when the hop finishes, before later hops are known. They carry the samples, with `LinkLossPercent = null`, `Status = Unknown` and `RateLimitSuspected = null`. Callers read final link loss and status from `PathpingResult.Hops`. |

```csharp
public enum PathpingHopStatus
{
    Unknown,
    Responding,
    NoDirectReply,
    NoReply
}
```

Add `Status` (`PathpingHopStatus`, default `Unknown`) and `RateLimitSuspected` (`bool?`) as init-only properties on `PathpingHop`, like `SampleDetails`.

#### Reported example

The user's route was: hop 1 `172.16.0.1` with 0% loss, hop 2 `10.26.1.219` with 100%, hops 3–5 silent, hop 6 with 0%, hop 7 `216.21.171.131` with 100%, and hops 8–10 with 0%. Hop 1 showed Link Loss 100, and hop 6 showed Link Loss 100. The new output is:

| Hop | Address | Hop loss | Status | LinkLossPercent | RateLimitSuspected |
|---|---|---|---|---|---|
| 1 | `172.16.0.1` | 0% | `Responding` | 0 | false |
| 2 | `10.26.1.219` | 100% | `NoDirectReply` | null | false |
| 3 | silent | 100% | `NoDirectReply` | null | false |
| 4 | silent | 100% | `NoDirectReply` | null | false |
| 5 | silent | 100% | `NoDirectReply` | null | false |
| 6 | answering address | 0% | `Responding` | 0 | false |
| 7 | `216.21.171.131` | 100% | `NoDirectReply` | null | false |
| 8 | answering address | 0% | `Responding` | 0 | false |
| 9 | answering address | 0% | `Responding` | 0 | false |
| 10 | answering address | 0% | `Responding` | null | false |

### 3.4 Elevated Helper

| ID | Requirement |
|---|---|
| R-19 | Add an optional init-only field `long? SampleIntervalTicks` to `PathpingElevationRequest`. The 2.6.0 caller always sends the exact `SampleInterval.Ticks`. It still sends `SampleIntervalMs`, set to the interval truncated to whole milliseconds, for compatibility. When `SampleIntervalTicks` is present, helper 1.4.0 uses it; when it is absent, the helper uses `SampleIntervalMs`. |
| R-20 | Helper validation accepts the interval's effective value from 0 through 60,000 ms (600,000,000 ticks) and rejects negative or larger values. The effective value is `SampleIntervalTicks` when present, otherwise `SampleIntervalMs`. When `SamplesPerHop > 1` and the effective interval is less than 1 ms (10,000 ticks), `RequestValidator.ValidatePathping` throws `ArgumentOutOfRangeException` with the message in R-35, for both the ticks field and the legacy `SampleIntervalMs` field. Check the effective value so that a valid fractional interval cannot hide an invalid one, and an invalid ticks value cannot be hidden by a valid legacy value. A request with `SamplesPerHop = 1` and interval 0 is accepted. `OperationDispatcher` catches this exception and returns an `InvalidInput` error with the same message, without starting probes. Negative values and values above 60,000 ms remain invalid in either interval field. |
| R-21 | The helper serializes the whole `PathpingResult` and each progress `PathpingHop` with `ElevationProtocol.JsonOptions`. After the helper is rebuilt against 2.6.0, both already carry `SampleDetails`, `Status`, `RateLimitSuspected` and the nullable link loss. No separate result mapping is needed. The caller returns these fields unchanged to its caller. The result also carries `DiscoveryElapsed`, `SamplingElapsed` and `TotalElapsed` (R-34). |
| R-22 | JSON size: use compact JSON objects with the existing camel-case names and omit null fields. Do not add addresses, payloads or diagnostic text to each sample. A typical result of 1,000 samples × 30 hops is about 2.5 MB of sample data (about 82 bytes per sample). The test requires the final serialized result at 1,000 × 30 to be at most 4 MiB, well below the existing 16 MiB response frame limit. A single progress frame carries at most one hop, about 85 KB. No field is dropped and no frame limit changes. |
| R-23 | Release `Vestigium.Helpers.Network.Elevated` 1.4.0, including the host and `app.manifest`. Protocol version stays 1. Pair 2.6.0 with 1.4.0. |

### 3.5 Tests and Release

| ID | Requirement |
|---|---|
| R-24 | Add the tests in `PR19b -- TestSuite.md`. The existing test projects pass on Windows, Linux and macOS. |
| R-25 | Set versions, release notes, READMEs, living documents and roadmap as `PR19c -- Documentation.md` describes. Leave the PR19 folder in `Active`. |
| R-26 | After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network` 2.6.0, then `Vestigium.Helpers.Network.Elevated` 1.4.0, with vNugetPub. |
| R-27 | Follow-up in `nwilkinsonlsnh/Vestigium.Suite`: once both packages are published, the open vPathPing PR01 (Suite PR #76) moves to 2.6.0 and 1.4.0 and adds the behavior in section 3.6. Ping PR06 (vPing, Suite PR #77) moves to the same versions and uses `IcmpEchoSeries` as described in S-14 to S-16. Those changes are not part of this library slice. |

### 3.6 Suite Follow-up

Both Suite consumers move to `Vestigium.Helpers.Network` 2.6.0 and `Vestigium.Helpers.Network.Elevated` 1.4.0 after those packages are published.

| Suite consumer | Library feature used |
|---|---|
| vPathPing PR01 (Suite PR #76) | Path ping samples, link loss, hop statuses and phase timings. |
| Ping PR06 (Suite PR #77) | `NetworkHelper.IcmpEchoSeries` for vPing `--ping-rate`. |

#### vPathPing PR01 (Suite PR #76)

This follow-up stays in vPathPing PR01. It does not create a new Suite slice.

| ID | Requirement |
|---|---|
| S-01 | Add `--ping-rate N/time`, default **`100/1s`**: 100 samples per hop over 1 s, an interval of 10 ms, the same as `--samples 100 --interval 10`. N is the number of samples per hop, from 1 to 1,000. The time is a positive number followed by the unit **`ms`**, **`s`** or **`m`**. Examples: `--ping-rate 100/1s`, `--ping-rate 100/1000ms`, `--ping-rate 30/1s`, `--ping-rate 300/5s`, `--ping-rate 60/1m`. Set `SamplesPerHop = N` and `SampleInterval = time / N`, using exact ticks. The rate must not exceed **1,000 samples per second per hop**: `1000/1s` is accepted, and `100/50ms` is rejected as a usage error (exit 2) that states the limit. Do not clamp the rate. |
| S-02 | Reject an invalid or zero N, N above 1,000, a zero or negative time, a missing time, or an unknown unit with a usage error (exit 2). **Combining `--ping-rate` with `--samples` or `--interval` is a usage error** (exit 2) that says to use one or the other. The existing `--samples` and `--interval` options remain and override the corresponding default value when used without `--ping-rate`. `--samples` accepts up to 1,000. `--interval 0` with more than one sample is a usage error; a single sample with `--interval 0` is accepted and sent immediately. vPathPing takes its defaults from `PathpingOptions`. |
| S-03 | Add a separate **Statistics** table to the console output and a **Statistics** sheet to the Excel export, with one row per hop. Compute the values with `Vestigium.Helpers.Analytics` from the successful samples of that hop. The columns, in order, are: **Hop**, **Address**, **Pings**, **Loss %**, **Min**, **Median**, **Avg**, **95th pct**, **Max**, **Jitter**, **Avg 95% range**, **Ping span**, **Verdict**. **Pings** is the number of samples sent. **Jitter** is the mean of the absolute differences between consecutive successful round-trip times, in sequence order. **Avg 95% range** is the 95% confidence interval of the average round-trip time. **Ping span** is `PathpingHop.SampleSpan`. Lost samples are excluded from latency statistics. Show `-` when there is not enough data. JSON export includes the samples, the phase timings, the sample spans and the statistics. The JSON export writes `SampleSpan` explicitly, because the library omits that derived property from its own JSON. |
| S-04 | Add highlights to the Excel **Overview** sheet: destination median and 95th percentile, the hop with the highest jitter, the hop with the highest link loss, and the number of hops with `NoDirectReply` and with suspected rate limiting. |
| S-05 | Show **Completed in** in a readable format: `850 ms`, `10.2 s`, `2 min 5.3 s`, `1 h 2 min 5 s`, `1 d 3 h 2 min`. Use whole milliseconds below 1 second; seconds with one decimal below 1 minute; minutes and seconds with one decimal below 1 hour; hours, minutes and whole seconds below 1 day; and days, hours and minutes from 1 day. If rounding reaches the next unit, show the next format (for example, 999.6 ms becomes `1.0 s`). Use the same value in the console and the Overview sheet. |
| S-06 | Add a **Status** column to the hop table and exports. Show `Responding`, `No direct reply` and `No reply` for the final statuses, and add `Rate limiting suspected` when `RateLimitSuspected` is true. Show `-` for a null link loss. The existing loss column still shows each hop's own loss. |
| S-07 | If the export file is open or locked by another program, print a plain message without a stack trace: `Cannot export to "<path>" because the file is open in another program or locked. Close the file and try again.` Keep the results already shown on the console and exit with code 3. |
| S-08 | Update vPathPing PR01's documentation, help text and tests for S-01 to S-14, together with the progress change already recorded by Helpers.Network PR18 if it is still outstanding. |
| S-09 | Show these rows, in this order, in both the console summary and the Excel **Overview** sheet: **Route discovery** (`DiscoveryElapsed`), **Sampling** (`SamplingElapsed`), **Expected sampling**, and **Completed in**. **Expected sampling** shows (N − 1) × interval plus up to one timeout, for example, with the default `--ping-rate 100/1s`, (100 − 1) × 10 ms = 0.99 s plus up to one timeout, shown as `0.99 s + up to 4.0 s timeout`, using the effective N, interval and timeout of that run. Add a short note that route discovery and sampling overlap, so their times should not be added together. Use the duration format in S-05, except that the first part of **Expected sampling** shows values from 0.1 s up to, but not including, 1 s in seconds with up to two decimals, such as `0.99 s`. If a timing is missing because an older helper returned the result, show `-`. **Completed in** shows `TotalElapsed`, and falls back to the time measured by the command only when `TotalElapsed` is missing. For an elevated run, add a note that the timings were measured by the elevated helper. |
| S-10 | Set each Statistics row's **Verdict** using the verdict rules below this table. |
| S-11 | After the Statistics table, show a path summary on the console and in the **Overview** sheet: end-to-end median, end-to-end 95th percentile, end-to-end jitter, overall loss, worst hop and its reason, and a one-line verdict. End-to-end values and overall loss come from the destination hop when the destination was reached. If it was not reached, use the last answering hop and label the values with that hop. Do not add the losses of all hops together, because that counts the same loss more than once. The worst hop is the **Losing packets** hop with the highest loss; if there is none, it is the **Some jitter** hop with the highest jitter. Show the hop number, address and reason, for example `Hop 4 (192.0.2.4): 20% packet loss`, or `None` if there is no such hop. The one-line verdict follows the destination, for example `Path is good.`, `Path has some jitter.`, `Path is losing 20% of packets.` or `Destination was not reached.` If the destination has less than 2% loss but some routers ignore or limit direct replies, add `Some routers did not answer every direct ping; the destination shows less than 2% packet loss.` |
| S-12 | The Excel workbook has exactly these tabs, in this order: **Overview**, **Hops**, **Statistics**, **Samples**. **Samples** has one row per sent ping, ordered by hop and then sequence, with columns **Hop**, **Address**, **Sequence**, **Sent offset ms**, **Round-trip ms**, **Lost**, and **Status**. A lost ping has an empty round-trip cell. A hop that was not sampled adds no rows. |
| S-13 | **Every command and option name is case-insensitive**, including aliases, both at the `vestigium` prompt and on the direct command line. Time units also ignore case (`100/1S`, `100/1000MS`, `60/1M`). Fix this in the shared Vestigium command parser if any command or option still depends on case, and add shared parser tests. Do not change the case of file paths or other values that the caller enters, except when interpreting time units. |

#### Statistics Verdict Rules

| Order | Condition | Verdict |
|---|---|---|
| 1 | `Status` is `NoDirectReply`. | No reply (passes traffic) |
| 2 | `RateLimitSuspected` is true. | Rate-limited (not a real problem) |
| 3 | The hop's loss is **2% or more**, or its `Status` is `NoReply`. | Losing packets |
| 4 | Jitter is **more than 20 ms**, or the 95th percentile is **more than 50 ms above the median**. | Some jitter |
| 5 | Otherwise. | Good |

Use the first matching rule. Keep both jitter thresholds, 20 ms and 50 ms, as named constants together in one vPathPing class, and keep the 2% loss threshold in the same class. If there are too few replies to compute jitter or a percentile, that check does not trigger **Some jitter**. Loss below 2% does not by itself change the verdict, but the **Loss %** column still shows the actual loss. These are vPathPing display defaults. The library does not compute verdicts.

#### Ping PR06: vPing (Suite PR #77)

| ID | Requirement |
|---|---|
| S-14 | In the same Suite sprint, add `--ping-rate N/time` to **vPing** in **Ping PR06** (Suite PR #77), with the same syntax, units, case-insensitive names and maximum rate of 1,000 per second. That slice defines the command rules: `--ping-rate` cannot be combined with `--count`, `--interval`, `--continuous` or `--probe`. |
| S-15 | After both packages are published, **Ping PR06** moves to `Vestigium.Helpers.Network` 2.6.0 and `Vestigium.Helpers.Network.Elevated` 1.4.0, keeping any Suite package version at or above the version already on `main`. vPing sends `--ping-rate N/time` as one `NetworkHelper.IcmpEchoSeries` call, with `Count = N` and `Interval = time / N`, and passes its packet, adapter and `--resolve-each` settings. It shows live replies from `OnEcho`, keeps the partial result after cancellation, and shows `SendSpan` and the run time. It does not schedule overlapping `IcmpEcho` calls itself. Normal ping, continuous ping and `--probe` keep their current behavior. |
| S-16 | Ping PR06 updates its proposed library name `IcmpPingRate` to `IcmpEchoSeries` and uses the types in section 3.8. It still enforces its own command limit of 1 to 10,000 pings over at most 10 minutes, and uses the shared parser for required time units and case-insensitive options. Ping PR06 aligns its description of catching up with R-45: the library caps the number of echoes in any one-second period. The library returns at most 10,000 entries; vPing can write entries from `OnEcho` to its existing disk cache while the run continues. |

### 3.7 Phase Timings and Sample Span

The user wants the run split into route discovery and sampling, to verify the sampling rate.

| ID | Requirement |
|---|---|
| R-28 | Add three init-only properties to `PathpingResult`: `TimeSpan? DiscoveryElapsed`, `TimeSpan? SamplingElapsed` and `TimeSpan? TotalElapsed`. They use the run's monotonic `Stopwatch`. Every result produced by 2.6.0 sets all three, except for the caller-built partial elevated results described in R-34. They are `null` when the result comes from an older helper. In JSON they are `discoveryElapsed`, `samplingElapsed` and `totalElapsed`, in the standard System.Text.Json `TimeSpan` format. |
| R-29 | **DiscoveryElapsed** starts immediately before the route walk (the `IcmpTraceEngine` job) starts and ends when that walk finishes, whether it completes, is cancelled or times out. It includes target resolution and any protocol fallback inside that walk. Capture the end inside `RunWalkAsync`, when the walk itself finishes, not later when the coordinator reads the event. |
| R-30 | **SamplingElapsed** starts immediately before the first sample is sent to any hop and ends when the last sample, across all hops, finishes with a reply, an error, a timeout or cancellation. It covers ICMP, UDP and TCP. It excludes discovery probes, the time before the first sample, any discovery that continues after the last sample finished, and the final link-loss calculation. Capture each finish inside the sample task, as soon as its probe returns. If no sample is sent, it is zero. |
| R-31 | **TotalElapsed** starts at the beginning of `PathpingEngine.RunAsync` and ends after discovery and sampling have finished, callbacks have returned and link loss has been computed, immediately before the result is built. It does not include rendering or exporting a report. |
| R-32 | Discovery and sampling overlap, since PR18. Do not add `DiscoveryElapsed` and `SamplingElapsed` to compute the total. Total elapsed is at least as long as each of the other two. When cancellation or `MaxDuration` ends the run, each phase that started ends when it actually stops. If discovery did not start, or no sample was sent, that phase is zero. |
| R-33 | Add a computed read-only property `TimeSpan? SampleSpan` to `PathpingHop`. It is the last sample's `SentOffsetMs` minus the first sample's `SentOffsetMs` in `SampleDetails`, converted from milliseconds to `TimeSpan`. With one sample it is zero; with no samples it is `null`. Mark it `[JsonIgnore]`, because it is derived again after deserialization. It measures only the time between sending the first and last samples and does not include waiting for the last reply. When N samples are sent, it is about (N − 1) × `SampleInterval`: for 30 samples at 1 s / 30, 29 × 33.3333 ms = about 0.967 s. |
| R-34 | The elevated helper measures all three timings for the path ping it runs and writes them into its `PathpingResult`. The caller deserializes that result and returns all three unchanged, together with the samples from which each hop's `SampleSpan` is derived. All three describe the helper's run; they do not include the caller's initial refused attempt or the time to start the helper. If the caller builds a partial result itself because it was cancelled while waiting, or because too little time remained to send a request, it sets `TotalElapsed` from its own clock and leaves `DiscoveryElapsed` and `SamplingElapsed` null, because the helper did not return those measurements. |

`SamplingElapsed` covers all hops. When all hops can sample at the same time, it is about one hop's sample span plus the time for the last reply or timeout. When `ParallelHops` is smaller than the number of discovered hops, later hops wait for a free place, and `SamplingElapsed` can be longer.

### 3.8 Paced Echo Series to One Target

The user wants the library fixed rather than the executable. This is a new public call for Ping PR06 (vPing, Suite PR #77). `NetworkHelper.IcmpEcho` and `NetworkHelper.Ping` keep their current behavior.

Add to `NetworkHelper`:

```csharp
public static NetworkJob<IcmpEchoSeriesResult> IcmpEchoSeries(
    string target,
    IcmpEchoSeriesOptions? options = null)
```

| ID | Requirement |
|---|---|
| R-37 | **API.** `IcmpEchoSeries` returns a `NetworkJob<IcmpEchoSeriesResult>`, started with `RunAsync(cancellationToken)` and stopped with that token or `job.Cancel()`, like the other `NetworkHelper` calls. Its options are separate from `IcmpEchoOptions`. The target is resolved once with `IcmpTransportFactory.ResolveTargetAsync` before sending starts. IPv4 and IPv6 are both supported. The call passes `BufferSize`, `Ttl`, `DontFragment`, `InterfaceIndex` and `SourceAddress` to every echo. See Q-12 for why this is a separate method. |
| R-38 | **Schedule.** The sending schedule starts after the initial name lookup and permission check. Echo i (1-based) is sent at **start + (i − 1) × `Interval`**, calculated from the start in `TimeSpan` ticks. The first echo is sent immediately. Each echo starts without waiting for an earlier echo's reply or timeout. The scheduler waits asynchronously and never sends early. A late wake does not move later due times. The run ends when every sent echo has a reply, an error or a timeout, or when the run is stopped. It does not wait for the end of the requested time after the last echo finishes. With a silent target, the sending part takes about (Count − 1) × `Interval` + `Timeout`. |
| R-39 | **Non-blocking transport.** Every echo uses `IIcmpTransport.SendSampleAsync`. On Windows, this is the PR18 event-based path for IPv4 and IPv6. Add a non-blocking `SendSampleAsync` to `LinuxIcmpTransport`: check the Linux error queue without waiting and await `ReceiveFromAsync`, instead of calling `Socket.Poll` with a wait. macOS already waits asynchronously in `MacIcmpTransport.SendAsync`; its default `SendSampleAsync` remains that call. On all three systems, waiting for a reply does not occupy a thread-pool thread. Replies, errors, raw-socket sequence matching and the refusal result keep their current mapping. Path ping samples also use `SendSampleAsync`, so they get the non-blocking Linux wait too. Existing `SendAsync` callers do not change. |
| R-40 | **Results.** `IcmpEchoSeriesResult.Echos` is a read-only list, never `null`, in ascending `Sequence` order, which is send order unless `ResolveEach` makes lookups finish out of order, even when replies arrive out of order. `Sequence` starts at 1 and is also the ICMP sequence sent to the transport; 1 to 10,000 fit in the 16-bit ICMP sequence. Each `IcmpEchoSeriesEntry` has `Sequence`, `SentOffsetMs`, `RoundtripMs` and `Status`. `SentOffsetMs` is the time from the start of the sending schedule until the echo was handed to the transport, recorded immediately before `SendSampleAsync`, rounded to 3 decimals. `RoundtripMs` is the fractional round-trip time rounded to 2 decimals for `Success`, and `null` otherwise. `Status` keeps the existing `IcmpEchoStatus`: `Success`, `TimedOut`, `DestinationUnreachable`, `TtlExpired`, `ProtocolForbidden` or `Failed`. Only `Success` is a received echo. The optional `Address` and `Ttl` carry the answering address and reply TTL so vPing can show them. A transport exception other than cancellation becomes a `Failed` entry; its message is stored in the result's `Error` if no earlier error was stored. It does not stop the other echoes. |
| R-41 | **Counts.** `Sent` is the number of echoes handed to the transport. `Received` is the number of successful entries. `Lost` is the number of completed entries that are not successful. An echo that was handed to the transport but stopped before it finished, because of cancellation, `MaxDuration` or a later refusal, is not added to `Echos` and is not counted as lost; it is counted in `Interrupted`. Thus `Sent = Received + Lost + Interrupted`. Echoes that never started are not listed. Each sequence appears at most once. |
| R-42 | **Live callbacks.** Optional `IcmpEchoSeriesOptions.OnEcho` (`Action<IcmpEchoSeriesEntry>`) is called once for each completed echo as soon as that echo finishes, in completion order, including lost echoes. Callbacks never run at the same time for one run. They run from a queue, so a slow callback does not delay sending. All callbacks finish before the job returns, and no callback occurs after it returns. If the callback throws, the run stops sending, cancels outstanding echoes, and the job rethrows that exception. Callbacks are optional; the final result is the same without one. |
| R-43 | **Timing.** `SendSpan` is the difference between the first and the last echo sent, including echoes that were later interrupted. It does not include waiting for replies. With one sent echo it is zero; with none it is `null`. `EchoElapsed` runs from the first sent echo until the last sent echo finishes with a reply, error, timeout or cancellation; it is zero if no echo was sent. `TotalElapsed` runs from the beginning of the engine call, including the initial name lookup, until all echoes and callbacks have finished and the result is about to be built. All use monotonic clocks. |
| R-44 | **Flood protection and defaults.** `Count` is 1 to 10,000. Zero, which means continuous pinging in `IcmpEcho`, is rejected, because this call is always a finite series. When `Count > 1`, `Interval` must be at least 1 ms, so one run sends at most 1,000 echoes per second. Fractional milliseconds are kept. When `Count = 1`, an interval of zero is also accepted. A negative interval is always rejected. The last echo's due time, (Count − 1) × `Interval`, must be at most 24 hours; check this without overflowing. Invalid values throw `ArgumentOutOfRangeException` before any name lookup, permission prompt or echo, and the library does not change the value itself. The message for a too-short interval is `Interval must be at least 1 ms when Count is greater than 1 (at most 1,000 echoes per second).` Validate again when the job starts, because the caller can change the options object after creating the job, and use a copy of the validated options. Defaults: `Count = 100`, `Interval = 10 ms` (100 echoes over 1 s), `Timeout = 4 s`. This does not change the existing `IcmpEcho` defaults or vPing's normal defaults. |
| R-45 | **Catching up.** If the computer is busy and the scheduler wakes late, the run still sends at most 1,000 echoes in any period shorter than 1 s. An echo whose actual send number is k + 1,000 waits asynchronously until at least 1 s after actual send k. The scheduler does not busy-wait. The run sends every echo unless stopped, and reports the actual send times. |
| R-46 | **Cancellation and MaxDuration.** Cancelling the token or the job stops the sending schedule and every echo waiting for a reply, promptly. The job returns the completed entries in send order with status `Cancelled`. If already cancelled before starting, it sends nothing. `MaxDuration` is optional; when set, it is greater than zero and at most 24 hours, and covers the whole call, including name lookup and an elevated run. When it expires, sending stops, outstanding echoes are cancelled, and the partial result has status `TimedOut`. Caller cancellation takes precedence if both happen. Otherwise the status is `Failed` if the initial name lookup failed or sending was refused, `Success` if at least one echo was received, and `TimedOut` if echoes were sent and none was received. An initial name lookup failure returns `Failed`, no entries, and the message in `Error`. |
| R-47 | **Resolve each echo.** `ResolveEach` defaults to `false`. When `true`, the library still resolves the target once at the beginning, then looks up the name again for each echo when that echo is due. These lookups run without holding up the schedule of later echoes. Each echo is sent when its lookup finishes, within the limit in R-45. `Echos` still has ascending `Sequence` order. A failed lookup stops the run with status `Failed`, sets `Error`, and does not add an entry for the echo that was not sent. This option supports vPing's `--resolve-each`. |

#### Rate example

vPing `--ping-rate 300/5s` sets `Count = 300` and `Interval = TimeSpan.FromSeconds(5) / 300`. For 1,000 echoes over 1 s, `Count = 1,000` and `Interval = 1 ms`. The first echo is sent at 0 and the last at 999 ms. If the target never answers and `Timeout` is 1 s, the run finishes in about 2 s, instead of 1,000 separate waits. The library receives `TimeSpan` values. The shared Suite command parser requires units such as `10ms` or `1s` and rejects a bare number; the library does not parse command text.

```csharp
public sealed class IcmpEchoSeriesOptions
{
    public const int DefaultCount = 100;
    public const int MaxCount = 10_000;
    public static TimeSpan MinInterval => TimeSpan.FromMilliseconds(1);

    public int Count { get; set; } = DefaultCount;
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(10);
    public TimeSpan Timeout { get; set; } = IcmpEchoOptions.DefaultTimeout;
    public int BufferSize { get; set; } = IcmpEchoOptions.DefaultBufferSize;
    public int Ttl { get; set; } = 128;
    public bool DontFragment { get; set; }
    public TimeSpan? MaxDuration { get; set; }
    public int InterfaceIndex { get; set; }
    public string? SourceAddress { get; set; }
    public RouteFamily Family { get; set; } = RouteFamily.All;
    public bool ResolveEach { get; set; }
    public Action<IcmpEchoSeriesEntry>? OnEcho { get; set; }
}

public sealed record IcmpEchoSeriesEntry(
    int Sequence,
    double SentOffsetMs,
    double? RoundtripMs,
    IcmpEchoStatus Status)
{
    public string? Address { get; init; }
    public int? Ttl { get; init; }

    [JsonIgnore]
    public bool Lost => Status != IcmpEchoStatus.Success;
}

public sealed record IcmpEchoSeriesResult(
    string JobId,
    string Target,
    string? ResolvedAddress,
    NetworkJobStatus Status,
    int Sent,
    int Received,
    int Lost,
    IReadOnlyList<IcmpEchoSeriesEntry> Echos)
{
    public int Interrupted { get; init; }
    public TimeSpan? SendSpan { get; init; }
    public TimeSpan? EchoElapsed { get; init; }
    public TimeSpan TotalElapsed { get; init; }
    public bool PayloadRestricted { get; init; }
    public bool NeedsElevation { get; init; }
    public string? Error { get; init; }
}
```

`Timeout`, `BufferSize`, `Ttl`, `InterfaceIndex`, `SourceAddress` and `Family` use the same validation ranges as `IcmpEchoOptions`. `PayloadRestricted` is true when any echo reported a restricted payload.

### 3.9 Elevated Paced Echo Series

| ID | Requirement |
|---|---|
| R-48 | **New helper operation.** Add `NetworkOperation.IcmpEchoSeries` at the end of the enum, after `RegisterDns`, so existing numeric values do not change. Use it in the same Elevated 1.4.0 release. Before sending, check whether the current process can open the ICMP handle or socket, without sending a ping. If it cannot, and `NetworkElevation.Route(NetworkOperation.IcmpEchoSeries, supportedInProcess: true)` is `UseProvider`, forward the whole series once. If the helper is disabled, missing or does not support the operation, return `Failed` with `NeedsElevation = true` and do not start the helper. If the helper itself is already running with administrator rights, or the current process is already elevated, run in-process. If the helper is refused, it returns `NeedsElevation` and does not forward again. If an echo is refused after sending started, stop the run and return the completed entries with `Failed` and `NeedsElevation = true`, without resending. |
| R-49 | **Request.** Add `IcmpEchoSeriesElevationRequest` to `NetworkElevation.cs`. It carries target, `Count`, exact interval as `IntervalTicks`, exact timeout as `TimeoutTicks`, buffer size, TTL, don't fragment, optional remaining `MaxDurationTicks`, interface index, source address, address family and `ResolveEach`. It does not carry a callback. The remaining time is the caller's `MaxDuration` minus the time already used. If less than 100 ms remains, do not send a request; return `TimedOut` with no echoes, as path ping does. |
| R-50 | **Helper validation and execution.** Add the operation to `RequestValidator.AllowedOperations` and `SocketOnlyOperations`, so it works with the same sudo or Linux capability rights as `IcmpEcho`. `RequestValidator.ValidateIcmpEchoSeries` checks the target, source and all option ranges, and applies the same limits as R-44: 1 to 10,000 echoes and at least 1 ms between echoes when sending more than one. An invalid request returns `InvalidInput` and sends nothing. `OperationDispatcher` runs the same `IcmpEchoSeriesEngine`, with forwarding disabled inside the helper. |
| R-51 | **Live results and final result.** The helper sends completed entries through `IcmpEchoSeriesProgress` frames as they finish, using the existing ordered progress-queue pattern. It can put several entries in one frame when entries have accumulated while the previous frame was being written, but it sends the first available entry without waiting for a batch to fill. `ElevatedNetworkProvider.ForwardProgress` decodes these frames. The caller delivers each entry to `OnEcho` once. The final frame carries the whole `IcmpEchoSeriesResult`, with entries in send order. The caller returns the helper's `SendSpan`, `EchoElapsed` and `TotalElapsed` unchanged, sets `JobId` to the caller's job ID, and delivers any final entries that did not arrive as progress. The helper's timings exclude starting the helper. Use compact JSON with the existing options and omit `null` fields. 10,000 entries fit in the existing 16 MiB response frame limit; the test requires at most 4 MiB for ordinary replies. |
| R-52 | **Stopping an elevated series and older helpers.** If the caller cancels or `MaxDuration` expires while waiting, cancel the helper request, return the entries already received in send order with `Cancelled` or `TimedOut`, and ignore late progress. Such a caller-built partial result sets `TotalElapsed` from the caller's clock, derives `SendSpan` from the received entries if there are any, and leaves `EchoElapsed` `null`. If the installed helper is older than 1.4.0 and answers `UnknownOperation`, return `Failed` with `NeedsElevation = true` and an `Error` that says to update the helper to 1.4.0. Do not fall back to the older sequential `IcmpEcho` operation. Protocol version stays 1. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-31 | Decided | User | Add per-sample data, raise the limit to 1,000 samples per hop, support fractional intervals, and fix link loss. | vPathPing needs to show statistics for rates such as 30 samples over 1 s, and the current link loss is wrong next to routers that ignore direct probes. |
| Q-02 | 2026-12-31 | Resolved | Design | Change `LinkLossPercent` to `double?` and document the breaking change. | One field holds one value. A second nullable field would leave the old field reporting a misleading 0, and existing callers would keep reading it. |
| Q-03 | 2026-12-31 | Resolved | Design | Use the hop status name `NoDirectReply`. | It says exactly what was measured: the hop did not answer probes sent to it, while later hops answered. |
| Q-04 | 2026-12-31 | Resolved | Design | Elevated moves to 1.4.0 and gets the optional request field `SampleIntervalTicks`. | The existing request truncates the interval to whole milliseconds. The published 1.3.0 helper also has the old limit of 100 compiled in, because `MaxSamplesPerHop` is a `const`, and it does not produce the new result fields. |
| Q-05 | 2026-12-31 | Resolved | Design | Store sent time as an offset from the run start and serialize ordinary JSON objects. | An offset comes from the monotonic clock and takes less space than a UTC timestamp. Ordinary objects at the maximum size stay well within the frame limit, so a custom array format is not needed. |
| Q-06 | 2026-12-31 | Decided | User | vPathPing adds case-insensitive `--ping-rate N/time`, initially default 30 per second; changed to 100 per second by Q-10. | The caller gives a rate and the system calculates the interval. |
| Q-07 | 2026-12-31 | Decided | User | Split the run into route discovery and sampling times, and return the total. | The user wants to verify that the sampling rate calculation is correct. |
| Q-08 | 2026-12-31 | Resolved | Design | An elevated result keeps all three timings measured by the helper. | All three values then come from the same clock and are consistent with the helper's sample offsets. |
| Q-09 | 2026-12-31 | Decided | User | Limit each hop to at most 1,000 samples per second by requiring at least 1 ms between samples when sending more than one. | Prevents the tool from flooding a hop. 1,000 samples per second is enough for analytics. |
| Q-10 | 2026-12-31 | Decided | User | Both vPathPing and `PathpingOptions` default to 100 samples over 1 s. | The user chose matching defaults so the library and vPathPing return the same representative set of data. |
| Q-11 | 2026-12-31 | Decided | User | Verdicts: losing packets at 2% loss or more; some jitter when jitter is above 20 ms or the 95th percentile is more than 50 ms above the median. | Replaces the earlier design defaults for vPathPing. |

| Q-12 | 2026-12-31 | Resolved | Design | Add a separate method, `NetworkHelper.IcmpEchoSeries`, with its own options and result. | `IcmpEcho` sends one ping, waits for its reply and then waits the interval. Its `Count = 0` means continuous pinging, and its result stores whole-millisecond round-trip times. Adding a mode to it would give one call two different meanings for interval, count and results. A separate method gives vPing and other tools a clear call and leaves existing callers unchanged. Ping PR06 proposed the name `IcmpPingRate`; `IcmpEchoSeries` uses the existing `IcmpEcho` name. |
| Q-13 | 2026-12-31 | Resolved | Design | Echo callbacks arrive as each echo finishes. The final list is in sequence order. | vPing can show each reply live. One earlier ping that never answers does not hold back later replies. |
| Q-14 | 2026-12-31 | Resolved | Design | Add the elevated operation `IcmpEchoSeries` in Elevated 1.4.0. | The existing elevated `IcmpEcho` operation sends whole-millisecond intervals, returns `IcmpEchoResult`, and sends no live progress. An older helper would ignore extra fields added to that operation and run the old sequential ping. A new operation makes an older helper reject the request clearly. |

### 4.1 Compatibility

**Breaking change in `Vestigium.Helpers.Network` 2.6.0:** the seventh positional parameter and property of `PathpingHop`, `LinkLossPercent`, changes from `double` to `double?`. This changes the property, the constructor and `Deconstruct`. Applications compiled against earlier versions must be recompiled, and code that reads the value must handle `null`, for example by showing no value. JSON for the last hop and for hops where link loss cannot be computed no longer contains a numeric link loss; the elevated JSON omits null fields.

**Behavior change in `Vestigium.Helpers.Network` 2.6.0 and `Vestigium.Helpers.Network.Elevated` 1.4.0:** since PR17, `SampleInterval` could be 0, which sent all samples of a hop immediately. In 2.6.0, `SamplesPerHop > 1` with an interval below 1 ms throws `ArgumentOutOfRangeException`. To send several samples as fast as allowed, set the interval to 1 ms. `SamplesPerHop = 1` with an interval of 0 is still valid.

**Default change in 2.6.0:** a `PathpingOptions` instance with no sampling settings now sends 100 samples per hop every 10 ms, instead of 10 samples every 200 ms. Set `SamplesPerHop = 10` and `SampleInterval = TimeSpan.FromMilliseconds(200)` to keep the previous sampling.

- The new properties are init-only additions. Existing positional arguments keep their positions.
- `SampleDetails`, `Status` and `RateLimitSuspected` default to an empty list, `Unknown` and `null`.
- The three timing properties on `PathpingResult` are init-only additions and are optional in JSON.
- An older helper (1.3.0) used with 2.6.0 rejects more than 100 samples, uses the whole-millisecond `SampleIntervalMs`, and returns no samples and the old link-loss values. Use Elevated 1.4.0 with 2.6.0.
- An older caller used with helper 1.4.0 sends no `SampleIntervalTicks`; the helper uses `SampleIntervalMs`. An older caller that reads the helper's JSON directly can see a null or missing link loss.
- `NetworkHelper.IcmpEchoSeries` and its types are additions. Existing `IcmpEcho` and `Ping` calls, their results and their elevated operation do not change.
- Elevated 1.3.0 cannot run `IcmpEchoSeries`. The caller gets a clear error asking for Elevated 1.4.0.
- Helper pairing remains recommended as 2.6.0 with 1.4.0.

## 5. Test Cases

See `PR19b -- TestSuite.md`.

## 6. Affected Documents

See `PR19c -- Documentation.md`.

## 7. Out of scope

- Changes to vPathPing and vPing themselves, which are the Suite follow-ups in section 3.6: vPathPing PR01 (Suite PR #76) and Ping PR06 (Suite PR #77).
- Changing the existing `IcmpEcho` and `Ping` calls, or adding continuous pinging to `IcmpEchoSeries`.
- Changing the library defaults of `Timeout` or `ParallelHops`.
- Adding statistics to `Vestigium.Helpers.Network`, or a dependency on `Vestigium.Helpers.Analytics`.
- Changing `IcmpTrace` or `PathMtu`.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR18. The `Completed` folder of `_Network` holds PR15, PR16, PR17 and PR18, so this slice is PR19. The Elevated changes are part of this slice and do not use an Elevated slice number.

The documentation is on `documentation/PR19-Pathping-Samples-and-Link-Loss`, from `main` at `22152b3`. The implementation is on `feature/PR19-Pathping-Samples-and-Link-Loss`, after this documentation is squash-merged into `main`.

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

## 9. Slices

- [x] `PR19a -- Implementation.md` — the change
- [x] `PR19b -- TestSuite.md` — what proves it
- [x] `PR19c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR19: Pathping Samples and Link Loss. |
| 2 | 31 Dec 2026 | Nathaniel Wilkinson | Added phase timings, per-hop sample span, and the vPathPing statistics layout, path summary and workbook tabs. |
| 3 | 31 Dec 2026 | Nathaniel Wilkinson | Added the per-hop limit of 1,000 samples per second, changed defaults to 100 samples over 1 s, and updated the vPathPing verdict thresholds. |
| 4 | 31 Dec 2026 | Nathaniel Wilkinson | Added the paced, non-blocking echo series to one target, its elevated operation, and the Ping PR06 follow-up. |
