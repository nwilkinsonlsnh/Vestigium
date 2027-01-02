# PR23 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Completed — 1 January 2027
**Release:** PR23 — Unknown Link Speed, Progress Race, CA1416 and Intermittent Failures
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR23 makes an unknown or unreadable network adapter link speed come back as `null` on Linux, Windows and macOS. It also fixes the NetworkJob progress race (backlog item BL-003) and the CA1416 compiler warning in `CounterSampleEngine.cs` (backlog item BL-004). Before publishing, it also fixes five intermittent failures found on the PR23 branch. This unblocks Nic PR01 (vIpConfig) in Vestigium.Suite.

Done means that every caller of Helpers.Network gets either the real link speed in bits per second or no value, each `ProgressChanged` callback receives the progress values that were reported for it, those callbacks finish before `RunAsync` returns, and a clean build of the library reports no CA1416 warning. The result is published as `Vestigium.Helpers.Network` 2.10.0. `Vestigium.Helpers.Network.Elevated` stays at 1.7.0. Both packages stay MIT.

## 2. Motivation

The library check before Nic PR01 found wrong speed data in Helpers.Network 2.9.0 on Linux. `/sys/class/net/enp0s3/speed` and `/sys/class/net/docker0/speed` are `-1`, which Linux uses for an unknown speed. `NetworkAdapter.SpeedBitsPerSecond` returned `4294967295000000` for both, which is 4,294,967,295 Mbps and displays as about 4,294,967 Gbps. Loopback returned `-1` from .NET and was already stored as `null`. vIpConfig `/all` shows speed. The user's rule is to fix the library, not the executable, and to fix wrong data now.

| Place | What 2.9.0 does | Audit finding |
|---|---|---|
| `NetworkInventoryEngine.ReadSpeed` | Returns `nic.Speed` when it is greater than 0, and `null` for zero, negative values and `NetworkInformationException`. | The Linux unsigned-wrap value is positive, so it is returned as a real speed. |
| Linux | .NET asks the driver through the ethtool ioctl and multiplies a positive result in Mbps by 1,000,000. | An unsigned 32-bit unknown speed (`0xFFFFFFFF`) becomes the huge value. When ethtool cannot read the speed, .NET returns `-1`. |
| Windows | .NET converts the unsigned 64-bit `ReceiveLinkSpeed` to a signed `long` without checking. | `0`, which disconnected or some virtual adapters report, already becomes `null`. `ulong.MaxValue`, the Windows unknown-speed value, becomes `-1` and already becomes `null`. Any unsigned value above `long.MaxValue` becomes negative and already becomes `null`. No Windows change is needed beyond keeping and testing this behavior. |
| macOS | .NET reads `ifi_baudrate`, which is already in bits per second. | An interface that reports no speed gives `0`. Both already become `null`. No macOS change is needed beyond keeping and testing this behavior. |
| `AdapterWatchEngine.Speed` | `NetworkHelper.WatchAdapter` reads `nic.Speed` directly and returns `0` only on `NetworkInformationException`. | On Linux it returns the same huge value. It can also return `-1`. This is the same wrong data, so this slice fixes it too. |
| `CounterSampleEngine.DiscardsOut` | Returns early on `OperatingSystem.IsMacOS()` and then calls a method supported only on Windows and Linux. | The analyzer does not recognize the early return as a platform guard, so the build reports CA1416 (BL-004). There is no runtime failure. |
| `NetworkJob<TResult>.RunAsync` | Uses `Progress<NetworkProgress>`, which posts each callback to the thread pool, copies the reported values into the shared `Progress` object, and raises `ProgressChanged` with that shared object. | Concurrent callbacks can overwrite the shared object before a handler reads it, so live progress can duplicate one hop and lose another. The callbacks can also run after `RunAsync` returns. Final results are unaffected. This made `PR17_U07_Silent_hop_is_not_sampled_and_reports_stay_ordered` fail on Windows and on macOS main CI after PR21 and PR22 (BL-003). |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 Link Speed

| ID | Requirement |
|---|---|
| R-01 | On Linux, `NetworkAdapter.SpeedBitsPerSecond` comes from `/sys/class/net/<interface>/speed`, for `NetworkHelper.GetAdapters`, `NetworkHelper.GetWorkstation` and DHCP adapter lookups that use the same inventory mapping. The file holds a decimal number in Mbps. A positive value is multiplied by 1,000,000 to give bits per second. |
| R-02 | On Linux, the result is `null` when the file contains `-1`, `0`, any other negative number, the unsigned 32-bit unknown value `4294967295`, an empty or non-numeric value, or a value whose conversion to bits per second overflows a signed 64-bit integer. The result is also `null` when the file is missing or cannot be read, including because of a permission error or the `EINVAL` error that Linux returns for interfaces without a speed. |
| R-03 | On Linux, do not fall back to `NetworkInterface.Speed`, because that is where the wrong value comes from. Independently, the library never returns `4294967295000000` as a Linux link speed. |
| R-04 | On Windows and macOS, keep using `NetworkInterface.Speed`. Return it when it is greater than `0`. Return `null` when it is `0`, negative (including the signed form of `ulong.MaxValue`) or `ulong.MaxValue`, or when reading it throws a network or unsupported-platform error. Do not apply the Linux Mbps conversion. |
| R-05 | On every platform, preserve a valid positive speed that the system reports, for connected, disconnected and virtual adapters and for loopback. Do not replace a reported valid speed based only on the adapter's status. |
| R-06 | `AdapterWatchSample.SpeedBitsPerSecond` from `NetworkHelper.WatchAdapter` uses the same reader. That field stays a non-nullable `long`: an unknown speed is `0`, the value the watch already uses when the speed cannot be read. |
| R-07 | Keep every existing public member, name, type and position. No privileged mode is needed to read the speed. Do not start any process. The reader is internal and accepts a sysfs root or a file reader and a runtime speed function, so tests can use fake values on every system without global state. |

### 3.2 Compiler Warning

| ID | Requirement |
|---|---|
| R-08 | Fix BL-004 in `CounterSampleEngine.DiscardsOut` by reading outgoing discards only inside `if (OperatingSystem.IsWindows() \|\| OperatingSystem.IsLinux())`, and returning `0` otherwise. Do not suppress the warning with `#pragma`, `NoWarn` or an analyzer suppression. macOS still gets `0`, and Windows and Linux still get the real outgoing discard count. |

### 3.3 Progress Race

| ID | Requirement |
|---|---|
| R-12 | Fix BL-003 in `NetworkJob<TResult>`. Each `ProgressChanged` callback receives its own `NetworkProgress` snapshot of the values reported for that callback. A later report must not change an earlier callback argument. |
| R-13 | Deliver progress callbacks on the reporting thread, one at a time, before `Report` returns. Callbacks reported during the job finish before `RunAsync` returns. Concurrent reports must not overlap in `ProgressChanged`, and none of those reports may be lost or duplicated. |
| R-14 | Keep `NetworkJob<TResult>.Progress` as the shared latest progress object. Keep the public members, names and types of `NetworkJob<TResult>` and `NetworkProgress`. Final job results stay unchanged. |
| R-15 | Keep elevated `PathpingHop` progress frames in the order they are enqueued, which is completion order. Do not reorder them into hop order. `PR17_U22` checks that walk hops stay in hop order and that sample frames are present, unique and within the requested hop range. A deterministic test holds the first progress write and checks that later frames still follow it. |
| R-16 | Keep `NetworkTestHooks.ProcRoot` local to the current asynchronous flow, so a parallel test cannot clear the fixture root used by `Branch90CrapLinuxTablesTests.Neighbors_routes_and_parsers`. |
| R-17 | Check the PR19 rate window from the limiter's slot timestamps, not from the later moment when a transport continuation starts. Keep the existing 990 ms allowance. Record every slot, and require 10,000 slot timestamps. |
| R-18 | In the logger tests that reject event 14515, ignore a 14515 line that does not contain the current test's own marker. A 14515 line written by the test itself still fails the assertion. |
| R-19 | If the caller cancels a path ping while the run is waiting for a blocked reverse-DNS lookup, the result status is `Cancelled`. Read the caller cancellation after that wait, not before it. `MaxDuration` expiry is not caller cancellation. |

### 3.4 Tests and Release


| ID | Requirement |
|---|---|
| R-09 | Add the tests in `PR23b -- TestSuite.md`. The fake sysfs tests run on every system. |
| R-10 | Publish `Vestigium.Helpers.Network` 2.10.0. Do not republish `Vestigium.Helpers.Network.Elevated`; it stays 1.7.0. |
| R-11 | Update BL-003 and BL-004 in the Vestigium.Suite central `_Documentation/Vestigium.Suite.Documentation/Backlog.md` before the library merge, in a separate Suite documentation pull request. |

### 3.5 Versions and Release Notes

| Package | Current | After PR23 | Reason |
|---|---|---|---|
| `Vestigium.Helpers.Network` | 2.9.0 | 2.10.0 | Minor bump requested for this slice. The public API stays the same. |
| `Vestigium.Helpers.Network.Elevated` | 1.7.0 | 1.7.0, unchanged | Elevated 1.7.0 depends on `Vestigium.Helpers.Network` 2.9.0 or later, with no upper limit, so NuGet resolves it with 2.10.0. No public API, internal member used by the helper, or message changes. The elevated helper does not return adapter or watch speeds; the application process reads them with its own copy of the library. Republishing is not needed for compatibility. |

`PackageReleaseNotes` for `Vestigium.Helpers.Network` 2.10.0:

> PR23 (2.10.0): Returns null for unknown or unreadable network adapter link speeds on Linux, Windows and macOS, gives each NetworkJob progress callback its own progress snapshot and delivers those callbacks before the job finishes, fixes the CA1416 compiler warning in CounterSampleEngine.cs, and fixes five intermittent failures: elevated pathping sample order, Linux route fixture isolation, the echo-series rate-window check, shared logger event 14515, and a path ping that returned Success when the caller cancelled while a reverse-DNS lookup was still blocked.

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2027-01-01 | Decided | User | Fix the unknown link speed in the library now, and include BL-004. | Wrong data is fixed now. Fix the library, not the executable. |
| Q-05 | 2027-01-01 | Decided | User | Add the BL-003 progress race fix to PR23 before publishing 2.10.0. | The user hit `PR17_U07` on Windows, and main CI failed on macOS after PR21 and PR22 with the same test. |
| Q-02 | 2027-01-01 | Resolved | Design | On Linux, use sysfs only and return `null` when it cannot be read. | The requested behavior is that an unreadable sysfs value becomes `null`, and the .NET value is the source of the wrong data. |
| Q-03 | 2027-01-01 | Resolved | Design | Include adapter watch samples, keeping the watch field type and using `0` for unknown. | The same wrong Linux value is exposed there. Changing the field to `long?` would break existing callers. |
| Q-04 | 2027-01-01 | Resolved | Design | Helpers.Network 2.10.0; Elevated remains 1.7.0. | Section 3.4. |

### 4.1 Compatibility

- No existing public member changes its name, type or position.
- Only the value of an unknown or unreadable speed changes. Valid speeds keep their values in bits per second.
- A `NetworkAdapter` created by a caller, or saved data loaded from storage, is not rewritten.

## 5. Test Cases

See `PR23b -- TestSuite.md`.

## 6. Affected Documents

See `PR23c -- Documentation.md`.

## 7. Out of scope

- Other backlog items. BL-003 and BL-004 are included. The five intermittent failures fixed before publishing are included.
- Other adapter fields, such as interface metric, DNS servers and DHCP details.
- The separate `Vestigium.Helpers.SystemInfo` package and other packages outside `Vestigium.Helpers.Network`.
- Vestigium.Suite changes, which follow in PR23.08.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR22, merged into `main` as `bba1016`. The numbering is per project: `_Network/PushRelease/Completed` ends at PR22, and neither `Active` nor `Completed` contains PR23.

The documentation is on `documentation/PR23-Unknown-Link-Speed-and-CA1416`, from `main` at `bba1016`. The implementation is on `feature/PR23-Unknown-Link-Speed-and-CA1416`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR23.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR23.02 | Vestigium.Helpers.Network | Read Linux link speed from `/sys/class/net/<interface>/speed` and return `null` for unknown values (R-01 to R-03). |
| PR23.03 | Vestigium.Helpers.Network | Normalize Windows and macOS link speeds and use the same reader for adapter watch samples (R-04 to R-07). |
| PR23.04 | Vestigium.Helpers.Network | Fix the CA1416 warning in `CounterSampleEngine.cs` (R-08, BL-004). |
| PR23.04a | Vestigium.Helpers.Network | Fix the NetworkJob progress race (R-12 to R-14, BL-003). |
| PR23.05 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR23 tests and run the relevant test projects on Windows, Linux and macOS (R-09). |
| PR23.06 | Vestigium.Helpers.Network | Set version 2.10.0 and update release notes, README and living documents (R-10). |
| PR23.07 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.10.0 with vNugetPub. Restore the `Active/Placeholder.md` when the slice is moved to `Completed`, and update BL-003 and BL-004 in the Vestigium.Suite central `Backlog.md` before the library merge (R-11). |
| PR23.08 | Vestigium.Suite | Update Vestigium.Suite to Helpers.Network 2.10.0, keeping Elevated 1.7.0, and then implement Nic PR01 (vIpConfig). |

## 9. Slices

- [x] `PR23a -- Implementation.md` — the change
- [x] `PR23b -- TestSuite.md` — what proves it
- [x] `PR23c -- Documentation.md` — requirements and design updates

## Close-out

- Completed on Jan 1, 2027.
- Windows Test Explorer: 2,594 tests, 2,580 passed, 0 failed, 14 skipped.
- CI was green 5 times in a row on all 3 operating systems: Windows, Linux and macOS.
- `Vestigium.Helpers.Network` 2.10.0 is to be published by the user.
- `Vestigium.Helpers.Network.Elevated` stays at 1.7.0.

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR23: Unknown Link Speed, Progress Race, CA1416 and Intermittent Failures. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Added the BL-003 NetworkJob progress race to PR23. |
| 3 | 1 Jan 2027 | Nathaniel Wilkinson | Added the four intermittent failures fixed before publishing. |
| 4 | 1 Jan 2027 | Nathaniel Wilkinson | Added the path ping cancellation race during a blocked reverse-DNS lookup. |
| 5 | 1 Jan 2027 | Nathaniel Wilkinson | Closed out PR23 and moved the slice to Completed. |
