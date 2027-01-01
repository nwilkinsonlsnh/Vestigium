# PR23b — Unknown Link Speed and CA1416 — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR23-TEST
**Version:** 1
**Status:** Draft
**Date:** 1 January 2027
**Companions:** `PR23 -- Requirements.md`, `PR23a -- Implementation.md`, `PR23c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

Verification of the PR23 changes. The cases map to section 3 of `PR23 -- Requirements.md`.

## Coverage

### 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR23LinkSpeedTests.cs`. Use fake sysfs files in a temporary directory and fake runtime speed functions so the rules run on every system, and live adapters on the system running the test.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps the Windows regression tests for inventory, adapter watch and counters. Build on Linux with `-p:EnableWindowsTargeting=true`.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` runs its existing tests to confirm compatibility with Elevated 1.7.0.
- Run each test project on its own, never the whole solution.
- New test names start with `PR23_` and the case number.
- Delete temporary directories after each test. Write line endings explicitly so the tests behave the same on Windows. Simulate a permission or I/O error with a fake file reader, because a test running as root can still read a file whose permissions were removed.

### 2. Cases

| ID | Requirement | Case | Expected |
|---|---|---|---|
| U-01 | R-01 | Fake sysfs directories in a temporary root with `speed` files containing `10`, `100`, `1000`, `2500`, `10000` and `400000`, with LF and CRLF endings. | The result is that value times 1,000,000 bits per second. |
| U-02 | R-02 | Fake sysfs `speed` files containing `-1`, `0`, `-100` and `4294967295`, with LF and CRLF endings. | Each result is `null`. |
| U-03 | R-02 | Fake sysfs `speed` files containing an empty string, whitespace, `unknown`, `1.5`, `100 Mbps`, a number too large for `long`, and `9223372036854775807`. Also test the largest value whose multiplication fits in `long`. | Invalid and overflowing values are `null`. The largest fitting value converts correctly. |
| U-04 | R-02, R-03 | The interface directory is missing; the directory exists without a `speed` file; a fake file reader throws `IOException` (as Linux does for EINVAL), `FileNotFoundException` or `UnauthorizedAccessException`. The fake runtime speed is `4294967295000000`. | Each result is `null`, and the runtime speed function is not called. |
| U-05 | R-02, R-03 | The fake sysfs file says `1000` while the fake runtime speed is the unsigned-wrap value. Then the fake sysfs file says `-1` while the runtime speed is that same value. | The first result is 1,000,000,000. The second is `null`. Neither is `4294967295000000`. |
| U-06 | R-04 | Windows: fake runtime speeds `0`, `-1` and `long.MinValue`; unsigned Windows values `0`, `ulong.MaxValue` and `(ulong)long.MaxValue + 1`. | Each result is `null`. |
| U-07 | R-04, R-05 | Windows: fake runtime speeds for a connected adapter (1 Gbps), Wi-Fi (866 Mbps), a disconnected adapter reporting `0`, and a virtual adapter reporting 10 Gbps. | Positive reported speeds are unchanged and are not multiplied. The disconnected adapter reporting `0` is `null`. |
| U-08 | R-04, R-05 | macOS: fake runtime speeds `0`, `-1`, 100 Mbps, 1 Gbps and 10 Gbps, and a runtime speed function that throws. | Zero, negative and thrown values are `null`. Positive speeds are unchanged. |
| U-09 | R-04, R-07 | Windows and macOS: the runtime speed function throws `NetworkInformationException`, `PlatformNotSupportedException` or `NotSupportedException`. A valid speed is reported for a down adapter. | The errors give `null` without an exception leaving the reader. The valid speed is preserved. |
| U-10 | R-01, R-03, R-07 | Live `NetworkHelper.GetAdapters` and `NetworkHelper.GetWorkstation` on the system running the test. | Both return the same speed for each adapter when the link does not change between reads. Every speed is `null` or positive. On Linux, each matches that interface's sysfs `speed` under R-01 and R-02. No Linux adapter has `4294967295000000`. Loopback with an unknown speed is `null`. |
| U-11 | R-06 | Adapter watch reader with fake Linux, Windows and macOS values: unknown, unreadable and valid speeds. Then a short live `WatchAdapter` on loopback. | Unknown and unreadable values give `0` in the watch sample. Valid speeds are unchanged. The live sample has a non-negative speed. |
| U-12 | R-07 | JSON round trip of a `NetworkAdapter` with a `null` speed and with a valid speed. | `null` stays `null` and the valid speed stays the same. The property type remains `long?`. |
| U-13 | R-08 | Short live counter sample on loopback on Windows, Linux and macOS. | The sample completes. On macOS, outgoing discards read `0`. On Windows and Linux, outgoing discards are non-negative. |
| U-14 | R-10 | Pack `Vestigium.Helpers.Network` locally and run the existing Elevated tests against the library built from source. | The package is version 2.10.0, MIT, with the release notes. The Elevated package and host remain 1.7.0, and the Elevated tests pass. |

## 3. Existing Tests to Update

- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests/Inventory/NetworkInventoryTests.cs`
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests/Adapter/AdapterWatchTests.cs`
- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests/PR15AdaptersActionsElevationTests.cs`
- Existing counter sampling tests, if any asserts the previous behavior.

No existing test of the Linux wrong value was found. Update an existing test only if it expects `nic.Speed` directly on Linux or a negative watch speed.

## 4. Build Check

Rebuild `Helpers/Network/Vestigium.Helpers.Network` with `--no-incremental`. There is no CA1416 warning in `CounterSampleEngine.cs`, and no new suppression.

## 5. Manual Checks

| ID | Check | Expected |
|---|---|---|
| M-01 | On Linux, compare each adapter with `cat /sys/class/net/<interface>/speed`, including loopback and a virtual or down interface. | `-1` and unreadable files give `null`. Positive values are converted from Mbps to bits per second. |
| M-02 | On Windows, compare with `Get-NetAdapter` and its `LinkSpeed`, including a disconnected adapter, a virtual adapter and loopback. | Connected adapters match. A disconnected adapter reporting 0 gives `null`. No huge unknown value appears. |
| M-03 | On macOS, read the adapters, including Wi-Fi, loopback and a tunnel such as `utun`. | Each speed is the system's reported speed or `null`. |
| M-04 | In the Suite follow-up, run vIpConfig `/all`. | An unknown speed shows `-`. |

## 6. Not covered

Forcing every real driver to return a sentinel value; the fake tests cover those values. Suite display is checked in the Suite follow-up.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
