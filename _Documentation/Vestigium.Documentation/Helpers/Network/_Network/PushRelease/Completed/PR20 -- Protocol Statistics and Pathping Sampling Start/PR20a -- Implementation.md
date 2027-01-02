# PR20a — Protocol Statistics and Pathping Sampling Start — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR20-IMP
**Version:** 2
**Status:** Completed — 1 January 2027
**Follow-up:** PR20.08 is done by the user; PR20.09–PR20.11 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR20 -- Requirements.md`, `PR20b -- TestSuite.md`, `PR20c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## Change

Fix missing TCP and UDP statistics on Linux and macOS, and start path ping sampling as soon as a hop's address is known. Both changes stay in the library.

## 1. Parts

| Part | Project | Description |
|---|---|---|
| PR20.01 | Vestigium.Helpers.Network | Review and squash-merge the documentation into `main`. |
| PR20.02 | Vestigium.Helpers.Network | Nullable statistics and Linux fallback (section 2). |
| PR20.03 | Vestigium.Helpers.Network | Early path ping sampling and separate name lookup (section 3). |
| PR20.04 | Vestigium.Helpers.Network | Per-hop and per-sample timings (section 4). |
| PR20.05 | Vestigium.Helpers.Network.Elevated | Carry the new fields through the elevated helper (section 5). |
| PR20.06 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add and run the tests. |
| PR20.07 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set versions and update documents (section 6). |
| PR20.08 | Vestigium | The user publishes both packages. |
| PR20.09 | Vestigium.Suite | Update `Directory.Build.props`. |
| PR20.10 | Vestigium.Suite | Update vPathPing to use the new timings. |
| PR20.11 | Vestigium.Suite | Resume Netstat PR01 (vNetstat). |

## Technical detail

### 2. Statistics (PR20.02)

Files: `Helpers/Network/Vestigium.Helpers.Network/NetworkStackTypes.cs`, `NetworkStackEngine.cs`, `NetworkLinuxTables.cs`.

1. Add public sealed records `TcpStatisticsCounters` and `UdpStatisticsCounters`, each with one `long?` property per counter of the matching snapshot. Use an object with a parameterless constructor and init properties, or a positional record. Add the XML documentation.
2. Add `NullableCounters` to `TcpStatisticsSnapshot` and `UdpStatisticsSnapshot`. Store an explicitly assigned value in a private field. If none was assigned, the getter builds the view from the existing `long` values. This keeps caller-created snapshots and older JSON consistent.
3. Keep the existing Windows path in `GetStatistics`, including `MapTcp`, `MapUdp` and the outer `try`/`catch`. Attach a `NullableCounters` copy of the Windows values to each Windows snapshot that is returned.
4. For Linux and macOS, use a per-counter reader. For each counter:
   - Try to read the .NET property when .NET returned a statistics object.
   - If it succeeds, keep that value, including 0.
   - If it throws `PlatformNotSupportedException` and the system is Linux, look up the counter in the platform tables using section 3.2 of the requirements.
   - If it throws another exception, or no fallback value exists, store `null` for that counter only.
   - If .NET throws while creating the statistics object, Linux tries the platform tables for every counter; macOS leaves that snapshot `null`.
5. Build the existing snapshot from the available values, using 0 in the legacy `long` field for an unavailable counter, and attach `NullableCounters` with the real `null` values. Return `null` for the snapshot if every counter is unavailable.
6. Add internal Linux parsing helpers to `NetworkLinuxTables`. Leave `ParseLinuxSnmp` and `ParseLinuxSnmp6` behavior for IP and ICMP unchanged. The new parser distinguishes a missing value from 0.
7. Cache the parsed TCP/UDP tables lazily inside one `GetStatistics` call. Use `NetworkTestHooks.ProcPath` so tests can supply fixture files. Catch `IOException` and `UnauthorizedAccessException`.
8. Compute `CombinedFamilies` after the new mapping, using the existing condition.
9. Keep an internal test seam so the mapping can be tested on every operating system with fake `TcpStatistics` and `UdpStatistics` objects. Both .NET classes are abstract and can be derived in tests.

### 3. Pathping Start and Name Lookup (PR20.03)

Files: `Helpers/Network/Vestigium.Helpers.Network/IcmpTraceEngine.cs`, `IcmpTraceTypes.cs`, `PathpingEngine.cs`.

1. Add an internal early-discovery callback to `PathpingElevationHandoff`. It carries the TTL, the address, whether that probe reached the target, and the internal timing state of the hop.
2. In `ProbeHopAsync`, when `PathpingHandoff` is set and a probe is the first to find an address:
   - Record the discovery progress and send the early callback immediately.
   - Then, if `ResolveNames` is true, start the reverse lookup as a separate task and continue with the remaining probes.
   - Do not await the lookup in `ProbeHopAsync`. Return the hop without waiting for its name.
   - Without `PathpingHandoff`, keep the existing loop and `ResolveHopNameAsync`.
3. Start the reverse lookup with `Task.Run`, so even a resolver that blocks before returning its task cannot delay sampling. Use an internal resolver seam for tests; the default calls `Dns.GetHostEntryAsync`.
4. Await the lookup with `WaitAsync(TimeSpan.FromMilliseconds(1500), runToken)`. On timeout or cancellation, request cancellation of the underlying lookup and attach a continuation that observes any later exception. Do not await that underlying task. Do not dispose a cancellation source in a way that throws if the abandoned lookup still uses it; let the continuation clean it up.
5. `PathpingEngine.RunAsync` receives the early event and queues the hop through the existing `HopDiscoveredEvent` handling. If the probe reached the target, apply the existing cancellation of hops beyond that TTL. Ignore an early event for a hop already known to be beyond the target.
6. When the hop's discovery finishes, the existing `OnHopDiscovered` still fires. The existing duplicate check prevents a second sampling run. Silent hops are still reported at that point.
7. Keep one lookup task per hop in the run.
8. When discovery and sampling have finished, wait for the bounded lookup tasks. Then copy names into `PathpingResult.Hops` and `PathpingResult.Walk.Hops`, and apply link loss with `with`, which preserves the new init properties.
9. If the caller cancels or `MaxDuration` expires, stop waiting for unfinished lookups and keep the names already available. If the run switches to the elevated helper, do not wait for local lookups; the helper performs its own run.
10. Live callbacks read a lookup only if it has already completed successfully. If a live callback already sent a hop without a name, do not send that hop again.
11. Preserve existing discovery-window scheduling: the remaining probes still determine when a discovery slot becomes free, but the name lookup no longer occupies that slot.

### 4. Timings (PR20.04)

Files: `Helpers/Network/Vestigium.Helpers.Network/PathpingTypes.cs`, `PathpingEngine.cs`, `IcmpTraceEngine.cs`.

1. Add to `PathpingHop`:

   - `public TimeSpan? DiscoveryElapsed { get; init; }`
   - `public TimeSpan? LookupElapsed { get; init; }`
   - `public TimeSpan? SamplingStarted { get; init; }`
   - `public TimeSpan? SamplingElapsed { get; init; }`

2. Add to `PathpingSample`: `public double? CompletedOffsetMs { get; init; }`.
3. Pass the run's `Stopwatch` through the internal handoff so every value uses the same origin. Keep a thread-safe timing record per TTL, because discovery, lookup, sampling and coordinator tasks run at the same time.
4. Record discovery start before the first probe and discovery end after the last probe, including when discovery is cancelled after it started.
5. Record lookup start and end around the bounded lookup.
6. In `SampleHopAsync`, record `SamplingStarted` when the first sample is sent. After `Task.WhenAll` and collecting the results, set `SamplingElapsed` to the elapsed run time minus `SamplingStarted`.
7. In `SendIcmpSampleAsync` and `SendFallbackSampleAsync`, read `started.Elapsed` as soon as the transport returns, before building the sample, and store it in `CompletedOffsetMs`. This adds one clock read per sample.
8. Attach sampling timings and any completed discovery and lookup timings to the hop sent by sampling. At finalization, fill in any discovery or lookup timing that finished later, including for silent hops.

### 5. Elevated Helper (PR20.05)

1. The helper's final result and progress frames already serialize `PathpingResult`, `PathpingHop` and `PathpingSample`. The new properties travel with those objects. No request, validator or operation change is needed.
2. Keep elevated offsets on the helper's clock, as PR19 does for the other timings.
3. Rebuild the helper host with the updated library. Set the Elevated package and host versions as section 6 describes.

### 6. Versions (PR20.07)

- `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`: 2.7.0.
- `Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj` and `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host/Vestigium.Helpers.Network.Elevated.Host.csproj`: 1.5.0. Set the host `app.manifest` to 1.5.0.0.
- Both packages keep MIT.

## Out of scope

The items listed in section 7 of `PR20 -- Requirements.md`.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR20 to Completed. PR20.08 (publishing both packages with vNugetPub) is done by the user. PR20.09–PR20.11 follow in Vestigium.Suite. |
