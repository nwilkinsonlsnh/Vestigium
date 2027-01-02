# PR20b — Protocol Statistics and Pathping Sampling Start — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR20-TEST
**Version:** 2
**Status:** Completed — 1 January 2027
**Follow-up:** PR20.08 is done by the user; PR20.09–PR20.11 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR20 -- Requirements.md`, `PR20a -- Implementation.md`, `PR20c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR20 changes. The cases map to section 3 of `PR20 -- Requirements.md`.

## Coverage

### 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR20ProtocolStatisticsTests.cs` and `PR20PathpingSamplingStartTests.cs`. Use `IcmpTransportFactory.UseForTests`, `NetworkTestHooks` and the `CrossPlatform.SharedNetworkState` collection.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets `PR20PathpingStartElevationTests.cs`. Use `OperationDispatcher` and `ElevationFrame`.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps the Windows regression tests. Build on Linux with `-p:EnableWindowsTargeting=true`.
- Run each test project on its own, never the whole solution.
- New test names start with `PR20_` and the case number. Use gates and fake resolvers to prove ordering instead of relying on short sleeps.

## 2. Cases

| ID | Requirement | Case | Expected |
|---|---|---|---|
| U-01 | R-01, R-03 | Reflect on the public API and compile a caller that uses the existing `TcpStatisticsSnapshot` and `UdpStatisticsSnapshot` constructors and `Deconstruct`. | Existing signatures are unchanged. The new properties exist and are init-only. A caller-created snapshot exposes its values through `NullableCounters`. |
| U-02 | R-02, R-04, R-05 | Linux mapping with fake TCP statistics that throw `PlatformNotSupportedException` for accepted, initiated and cumulative connections, and a fixture `/proc/net/snmp`. | Both TCP snapshots exist. Accepted connections are `PassiveOpens`, initiated connections are `ActiveOpens`, and cumulative connections are their sum. Other counters keep the .NET values. |
| U-03 | R-02, R-04 | Linux mapping with fake UDP statistics whose `IncomingDatagramsDiscarded` throws, with different IPv4 and IPv6 fixture values. | UDP IPv4 uses `RcvbufErrors`; UDP IPv6 uses `Udp6RcvbufErrors`. Received, sent and error counters come from .NET. |
| U-04 | R-02, R-04 | One counter is unsupported and its fallback value is missing. Another counter is 0. | The unsupported counter is `null` in `NullableCounters`. The zero counter is 0. The snapshot and its other counters remain. |
| U-05 | R-02, R-04 | Missing files, unreadable files, mismatched or short rows, non-numeric values, and reordered columns. | No exception. Values are read by column name. Unavailable counters are `null`. A snapshot with no available counter is `null`. |
| U-06 | R-05 | The initial Linux .NET statistics call throws, but the fixture tables contain counters. | The snapshot is built entirely from the platform tables. |
| U-07 | R-07 | macOS mapping with a fake TCP statistic whose `ResetConnections` throws. | TCP snapshot exists. Only `ResetConnections` is `null` in `NullableCounters`. No Linux file is read. |
| U-08 | R-06 | Windows mapping with supported values, and with one unsupported value. | Windows returns the previous values. An unsupported value still makes that Windows snapshot `null`. A returned snapshot mirrors its values in `NullableCounters`. |
| U-09 | R-02, R-06, R-07, R-08 | Call `NetworkHelper.GetStatistics` on the current system. | Linux: TCP and UDP snapshots exist for IPv4, and for IPv6 when IPv6 is enabled. macOS: TCP and UDP snapshots exist and `ResetConnections` is `null`. Windows: existing behavior. IP and ICMP snapshots are unchanged. `CombinedFamilies` follows the existing rule. |
| U-10 | R-03 | Serialize and deserialize snapshots with available, zero and null counters, and deserialize older JSON without `NullableCounters`. | Nulls and zeros round-trip. Older JSON gives the existing values through `NullableCounters`. |
| U-11 | R-10, R-11 | Path ping with ICMP, UDP and TCP. Hold the second discovery probe open after the first probe finds an address. | Sampling of that hop starts before the second probe is released. The remaining discovery probes still appear in the final walk. |
| U-12 | R-10 | The first discovery probe times out and the second finds an address. Another hop never answers. | The first hop starts sampling after its second probe. The silent hop is reported once and is not sampled. |
| U-13 | R-11, R-12, R-15 | Hold reverse DNS open and ignore its cancellation token. | Sampling starts and can finish while the lookup is open. The lookup stops being waited on after about 1.5 seconds. The final hop has no name. |
| U-14 | R-12, R-15 | Reverse DNS returns a name after sampling has finished; another lookup fails. | The final `PathpingResult.Hops` and `Walk.Hops` contain the successful name. The failed lookup gives no name and no exception. |
| U-15 | R-12, R-15 | Cancel the run during a blocked lookup. Repeat with a short `MaxDuration`. | The run ends promptly without waiting for the blocked lookup. A late fault from that lookup does not become an unobserved task exception. |
| U-16 | R-12, R-15 | `ResolveNames` is false. | No reverse lookup starts. Names and `LookupElapsed` are `null`. Sampling still starts on the first discovered address. |
| U-17 | R-13, R-14 | Run a path ping with known sample replies and timeouts for ICMP, UDP and TCP. | Each hop has discovery, lookup and sampling timings. `SamplingStarted` matches the first sample's sent offset. Every sample has `CompletedOffsetMs` greater than or equal to its `SentOffsetMs`. Silent hops have discovery time and no sampling times. |
| U-18 | R-16, R-17 | Parallel discovery finds the target early. Another run uses `ParallelHops` 1. | Hops beyond the target are not returned and their sampling stops. No more than `ParallelHops` hops are sampled at once. Each hop is sampled once. Ordered callbacks keep their order. |
| U-19 | R-11 | Run standalone `IcmpTrace` with name lookup. | Its existing discovery and name-lookup behavior is unchanged. |
| U-20 | R-13, R-18 | Run an elevated path ping through the dispatcher and serialize the final result and progress. | The new hop timings, names and sample completion times reach the caller. |
| U-21 | R-18 | Deserialize an older elevated result without the new fields. | The result is read successfully and the new fields are `null`. |
| U-22 | R-14, R-18 | Serialize the maximum normal path ping result, 30 hops with 1,000 samples each, including completion times. | The result stays within the 16 MiB frame limit. |
| U-23 | R-20 | Read package project files. | Versions are 2.7.0 and 1.5.0, and both packages are MIT. |

### 2.1 Existing Tests to Update

- `PR15ConnectionsAndStatsTests` and the coverage tests under `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests/Coverage`: update any assertion that TCP or UDP statistics are absent on Linux or macOS.
- `PR17ParallelPathpingTests`, `PR18PipelinedPathpingTests` and `PR19PathpingSamplesLinkLossTests`: timing and ordering tests that expect sampling to start only after a hop's last discovery probe now expect it after the first discovered address.
- Tests that expect every live callback to contain a hop name now check the name on the final result.
- Version assertions move to 2.7.0 and 1.5.0.

## 3. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the Windows job also runs `Vestigium.Helpers.Network.Tests`. No new workflow is needed.

## 4. Manual Cases

| ID | Requirement | Steps | Expected | Result |
|---|---|---|---|---|
| T-01 | R-01 to R-06 | On Linux, read the statistics and compare them with `/proc/net/snmp` and `/proc/net/snmp6`. | TCP and UDP counters are present and close to the operating system's values. | Pending. |
| T-02 | R-07 | On macOS, read the statistics through the CI test or a local run. | TCP and UDP counters match section 3.3 of the requirements; `ResetConnections` is empty. | Pending. |
| T-03 | R-06 | On Windows, read the statistics. | The same statistics as 2.6.0. | Pending. |
| T-04 | R-10 to R-17 | Run a path ping with name lookup, then with name lookup off. Repeat through the elevated helper. | Both start sampling shortly after each hop is found. The final result of the first run contains the names that were found. | Pending. |
| T-05 | R-20 | The user publishes the packages with vNugetPub. | 2.7.0 and 1.5.0 are on NuGet. | Pending. |
| T-06 | S-01 to S-03 | After publishing, run the updated vPathPing without `--no-resolve`, then run vNetstat `stats`. | "Sampling started" is close to the start of the run. vNetstat shows TCP and UDP counters. | Pending. |

## 5. Not covered

- Mac or Windows execution from the Linux development machine. CI covers the other systems.
- Suite command output, which the Suite follow-up slices test.

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR20 test cases. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR20 to Completed. PR20.08 (publishing both packages with vNugetPub) is done by the user. PR20.09–PR20.11 follow in Vestigium.Suite. |
