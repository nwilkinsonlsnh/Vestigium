# PR23a — Unknown Link Speed, Progress Race, CA1416 and Intermittent Failures — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR23-IMP
**Version:** 1
**Status:** Completed — 1 January 2027
**Date:** 1 January 2027
**Companions:** `PR23 -- Requirements.md`, `PR23b -- TestSuite.md`, `PR23c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## Change

The library returns no link speed when the operating system does not know it or it cannot be read. Linux reads the speed from sysfs. Windows and macOS keep the runtime value and normalize unknown values. The CA1416 warning is removed by writing the platform check in a form the analyzer recognizes. `NetworkJob<TResult>` copies each reported progress into its own snapshot, updates the shared `Progress` object, and raises `ProgressChanged` with that snapshot on the reporting thread, one callback at a time.

## 1. Parts

| Part | Project | Description |
|---|---|---|
| PR23.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR23.02 | Vestigium.Helpers.Network | Read Linux link speed from `/sys/class/net/<interface>/speed` and return `null` for unknown values (R-01 to R-03). |
| PR23.03 | Vestigium.Helpers.Network | Normalize Windows and macOS link speeds and use the same reader for adapter watch samples (R-04 to R-07). |
| PR23.04 | Vestigium.Helpers.Network | Fix the CA1416 warning in `CounterSampleEngine.cs` (R-08, BL-004). |
| PR23.04a | Vestigium.Helpers.Network | Fix the NetworkJob progress race (R-12 to R-14, BL-003). |
| PR23.05 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR23 tests and run the relevant test projects on Windows, Linux and macOS (R-09). |
| PR23.05a | Vestigium.Helpers.Network and its tests | Fix the five intermittent failures before publishing (R-15 to R-19). |
| PR23.06 | Vestigium.Helpers.Network | Set version 2.10.0 and update release notes, README and living documents (R-10). |
| PR23.07 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.10.0 with vNugetPub. Restore the `Active/Placeholder.md` when the slice is moved to `Completed`, and update BL-003 and BL-004 in the Vestigium.Suite central `Backlog.md` before the library merge (R-11). |
| PR23.08 | Vestigium.Suite | Update Vestigium.Suite to Helpers.Network 2.10.0, keeping Elevated 1.7.0, and then implement Nic PR01 (vIpConfig). |

## Technical detail

### 2. Shared Reader (PR23.02, PR23.03)

1. Add an internal class `LinkSpeedReader` in `Helpers/Network/Vestigium.Helpers.Network/LinkSpeedReader.cs`.
2. Its entry point takes the interface name and the `NetworkInterface`, or delegates that stand in for them:
   - Linux: read `Path.Combine(sysfsRoot, name, "speed")`, with the default root `/sys/class/net`.
   - Windows, macOS and other systems: read a supplied function that returns `nic.Speed`.
3. Tests pass the platform, a temporary sysfs root or a fake file reader, and a fake runtime speed function. Do not add global mutable state.
4. Replace the body of `NetworkInventoryEngine.ReadSpeed(NetworkInterface nic)` with a call to this reader.
5. Replace `AdapterWatchEngine.Speed(NetworkInterface nic)` with a call to the same reader, returning `0` when the reader returns `null`.

### 3. Linux (PR23.02)

1. Use `nic.Name`, the kernel interface name. Do not use the interface index.
2. Read the file with `File.ReadAllText`. No extra privileges.
3. Trim whitespace, including a trailing LF or CRLF, and parse with `CultureInfo.InvariantCulture`, accepting only an optional leading minus sign followed by decimal digits.
4. Return `null` for a parsed value less than or equal to `0`, for `4294967295`, and when the value is greater than `long.MaxValue / 1000000`. Otherwise return the value times `1000000`.
5. Catch `IOException` (including `FileNotFoundException` and `DirectoryNotFoundException`) and `UnauthorizedAccessException`. One unreadable interface must not fail the whole adapter list.
6. Do not fall back to `NetworkInterface.Speed`.

### 4. Windows and macOS (PR23.03)

1. Read `nic.Speed`. Windows gets `ReceiveLinkSpeed` as an unsigned 64-bit value and casts it unchecked to `long`, so `ulong.MaxValue` arrives as `-1`. macOS gets `ifi_baudrate` in bits per second.
2. Return the value when it is greater than `0`; otherwise return `null`. Also provide the unsigned-value normalization for tests, so `ulong.MaxValue` and any value above `long.MaxValue` are covered directly.
3. Catch `NetworkInformationException`, `PlatformNotSupportedException` and `NotSupportedException` and return `null`.
4. Do not read Linux sysfs on Windows or macOS.

### 5. CA1416 (PR23.04)

In `Helpers/Network/Vestigium.Helpers.Network/CounterSampleEngine.cs`, change `DiscardsOut` to:

```csharp
private static long DiscardsOut(IPInterfaceStatistics stats)
{
    if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        return DiscardsOutCore(stats);
    return 0;
}
```

Rebuild without incremental state so the compiler checks the file again.

### 6a. Progress Race (PR23.04a)

In `Helpers/Network/Vestigium.Helpers.Network/NetworkJob.cs`, replace `Progress<NetworkProgress>` with a synchronous progress reporter.

1. When `Report` is called, copy the reported `NetworkProgress` into a new snapshot. Use the job id when the reported job id is empty.
2. Under one lock, copy the snapshot into the shared `Progress` object and raise `ProgressChanged` with the snapshot.
3. Do not post the callback to the thread pool or to a synchronization context. The callback finishes before `Report` returns, so callbacks reported during the job finish before `RunAsync` returns.
4. The lock keeps concurrent reports from overlapping in `ProgressChanged` and from mixing fields in `job.Progress`.
5. `job.Progress` stays the same shared object and holds the latest values.

### 6. Elevated Helper

The elevated progress path is unchanged. `PathpingProgressQueue` sends frames in enqueue order, `StreamElevationChannel` serializes writes, and the provider reader loop forwards each progress frame before it reads the next one. Sampled-hop `PathpingHop` frames are enqueued from `OnHopCompleted`, so they stay in completion order. `PR17_U22` no longer requires those sample frames to be sorted by hop.

### 6b. Intermittent Failures (PR23.05a)

1. `PR17_U22`: keep the walk-hop order assertion. Replace the sorted sample assertion with checks that the sample list is not empty, has no duplicate TTL, and contains only TTLs 1 and 2. Add `PR23_U20`, which holds the first queue write and enqueues later frames, and `PR23_U22`, which delays hop 1 and holds the first `PathpingHop` write in the dispatcher.
2. `NetworkTestHooks.ProcRoot`: store the value in `AsyncLocal<string?>`. `Branch90CrapLinuxTablesTests.Neighbors_routes_and_parsers` also sets the fixture root at the start of the test method. Add `PR23_U21`, which checks that another flow does not see or clear that root.
3. `IcmpEchoSeriesEngine.AcquireSendSlotAsync`: after the slot timestamp is stored, call the internal `NetworkTestHooks.EchoSeriesSendSlot` callback when a test has set it. The callback is also `AsyncLocal`. `PR19_U28` records those slot timestamps. The rate limiter itself is unchanged.
4. `NetworkTraceAndRouteTests`: the three assertions that reject event 14515 also require the current test's marker (`trace-x` or `trace-y`, `trace-z`, and `echo-x` or `campaign=c1`).
5. `PathpingEngine.RunAsync`: read `token.IsCancellationRequested` after `WaitForHopLookupsAsync`, immediately before `DecideStatus`. The earlier read happened before that wait, so a caller cancel that ended the blocked lookup wait could still return `Success`.

### 7. Versions (PR23.06)

- `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`: 2.10.0, with the release notes in `PR23 -- Requirements.md`.
- `Helpers/Network/Vestigium.Helpers.Network.Elevated` and `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`: remain 1.7.0.
- Both packages keep MIT.

## Out of scope

The items listed in section 7 of `PR23 -- Requirements.md`.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Added the BL-003 NetworkJob progress race to PR23. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Added the four intermittent failures fixed before publishing. |
| 4 | 1 Jan 2027 | Nathaniel Wilkinson | Added the path ping cancellation race during a blocked reverse-DNS lookup. |
| 5 | 1 Jan 2027 | Nathaniel Wilkinson | Closed out PR23 and moved the slice to Completed. |
