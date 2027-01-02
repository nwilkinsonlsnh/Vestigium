# PR20 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Completed — 1 January 2027
**Follow-up:** PR20.08 is done by the user; PR20.09–PR20.11 follow in Vestigium.Suite.
**Release:** PR20 — Protocol Statistics and Pathping Sampling Start
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR20 fixes two problems in the shared library. First, it returns the TCP and UDP traffic counters that Linux and macOS can provide, even when one counter is not supported. Second, it starts measuring each hop of a path ping as soon as the first discovery probe finds that hop's address, while the remaining discovery probes and the search for the hop's name continue separately. It also records how long each phase took for each hop.

The result is published as `Vestigium.Helpers.Network` 2.7.0, a minor version because the public API only gains new members. `Vestigium.Helpers.Network.Elevated` moves to 1.5.0 because the elevated helper runs its own bundled copy of the library. Both packages stay MIT.

## 2. Motivation

| Place | What 2.6.0 does | Cost | Fixed by |
|---|---|---|---|
| `NetworkStackEngine.GetStatistics`, `MapTcp`, `MapUdp` | Reads every counter inside one `try` block. On Linux, .NET throws `PlatformNotSupportedException` for TCP `ConnectionsAccepted`, `ConnectionsInitiated` and `CumulativeConnections`, and for UDP `IncomingDatagramsDiscarded`. The whole snapshot becomes `null`. | Linux has these counters in `/proc/net/snmp` and `/proc/net/snmp6`, but callers receive no TCP or UDP statistics at all. This blocks Netstat PR01 (vNetstat) in Vestigium.Suite. | R-01 to R-09 |
| `MapTcp` on macOS | .NET for macOS does not support TCP `ResetConnections`. | The whole macOS TCP snapshot is lost, although eight of its nine counters are available. | R-03, R-07 |
| `IcmpTraceEngine.ProbeHopAsync` | Sends all discovery probes for a hop, then looks up the hop's name. Only then does `PathpingEngine` start sampling that hop. | Sampling starts late, especially when names are looked up. A lost discovery probe adds the full probe timeout or more. | R-10 to R-12 |
| `IcmpTraceEngine.ResolveHopNameAsync` | Cancels a token after 1,500 ms, but the operating system's name lookup can ignore that cancellation. | One slow lookup can hold up a hop and the whole run. | R-12 |
| `PathpingHop` | Has no per-hop timing for discovery, name lookup or sampling. Samples record only when they were sent. | Callers cannot see which phase delayed a hop. | R-13 to R-15 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 TCP and UDP Statistics

| ID | Requirement |
|---|---|
| R-01 | Keep every existing public member of `TcpStatisticsSnapshot` and `UdpStatisticsSnapshot`, including constructors, `long` properties and `Deconstruct`. Add an init-only `NullableCounters` property to each: `TcpStatisticsCounters` on `TcpStatisticsSnapshot` and `UdpStatisticsCounters` on `UdpStatisticsSnapshot`. The new records contain one `long?` property for each existing counter, with the same name. A `null` means that counter is unavailable. A real zero remains 0. |
| R-02 | On Linux and macOS, map each counter separately. An unsupported counter does not remove the other counters from `TcpIPv4`, `TcpIPv6`, `UdpIPv4` or `UdpIPv6`. Read a value from .NET first. On Linux, when reading a counter throws `PlatformNotSupportedException`, read that counter from the platform tables as R-04 and R-05 describe. If neither source has the counter, or another error occurs while reading that one counter, only that counter is `null`. The whole snapshot is `null` only when none of its counters is available. |
| R-03 | `NullableCounters` is the authoritative view for new callers. `GetStatistics` fills it on Windows, Linux and macOS. The existing `long` property holds the same value when the counter is available. When the counter is unavailable but the snapshot exists, the existing `long` property holds 0 only to keep its type; callers that need to tell missing from zero read `NullableCounters`. A snapshot created with an existing public constructor, or read from JSON that has no `NullableCounters`, returns a `NullableCounters` whose values are the existing counter values. JSON serialization preserves `null` entries in `NullableCounters`. |
| R-04 | Linux fallback reads `/proc/net/snmp` through `NetworkTestHooks.ProcPath`, matching columns by their header names, and reads `/proc/net/snmp6` for UDP over IPv6. Use the mapping table in section 3.2. Read each file at most once per `GetStatistics` call for this fallback, and only when a fallback is needed. A missing, unreadable or malformed file, row or value makes only the affected counters `null`. Do not throw to the caller. |
| R-05 | If the initial .NET call for a whole Linux TCP or UDP statistics object throws, try to fill that snapshot entirely from the same platform tables. Do not copy a UDP value between IPv4 and IPv6. |
| R-06 | Windows statistics mapping stays unchanged: the same .NET calls, the same values, and the same rule that a failed Windows read returns a `null` snapshot. Windows does not read platform tables for this fallback. The only Windows addition is `NullableCounters`, which mirrors the existing values. IP and ICMP statistics keep their current behavior on all systems. |
| R-07 | macOS uses the per-counter mapping of R-02 with no sysctl or command-line fallback, as section 3.3 describes. An unsupported macOS counter is `null` in `NullableCounters`. |
| R-08 | Keep the meaning of `NetworkStackStatistics.CombinedFamilies`: on Linux and macOS it is true when `TcpIPv6` is `null` and `TcpIPv4` is not. Document that Linux shares most TCP counters between IPv4 and IPv6, and that macOS reports one set of TCP and UDP counters for both families. |
| R-09 | Reading statistics needs no administrator or root rights and starts no external process. |

### 3.2 Linux Counter Mapping

| Snapshot counter | Linux IPv4 source in `/proc/net/snmp` | Linux IPv6 source |
|---|---|---|
| TCP `ConnectionsAccepted` | `Tcp` `PassiveOpens` | Same `Tcp` `PassiveOpens` |
| TCP `ConnectionsInitiated` | `Tcp` `ActiveOpens` | Same `Tcp` `ActiveOpens` |
| TCP `CumulativeConnections` | Sum of `PassiveOpens` and `ActiveOpens`; `null` if either is missing | Same sum |
| TCP `CurrentConnections` | `Tcp` `CurrEstab` | Same `Tcp` `CurrEstab` |
| TCP `FailedConnectionAttempts` | `Tcp` `AttemptFails` | Same |
| TCP `ResetConnections` | `Tcp` `EstabResets` | Same |
| TCP `SegmentsReceived` | `Tcp` `InSegs` | Same |
| TCP `SegmentsSent` | `Tcp` `OutSegs` | Same |
| TCP `ErrorsReceived` | `Tcp` `InErrs` | Same |
| UDP `DatagramsReceived` | `Udp` `InDatagrams` | `/proc/net/snmp6` `Udp6InDatagrams` |
| UDP `DatagramsSent` | `Udp` `OutDatagrams` | `Udp6OutDatagrams` |
| UDP `IncomingDatagramsDiscarded` | `Udp` `RcvbufErrors`: incoming UDP packets dropped because the receiving buffer was full | `Udp6RcvbufErrors` |
| UDP `IncomingDatagramsWithErrors` | `Udp` `InErrors` | `Udp6InErrors` |

Linux keeps one set of cumulative TCP counters for IPv4 and IPv6 together. This is also what .NET returns for the Linux TCP counters it supports, so the IPv4 and IPv6 TCP columns must not be added together. Only `CurrentConnections`, when read from .NET, is separate for each family. `CumulativeConnections` filled by this fallback is the number of incoming and outgoing connection openings, which is the closest value Linux provides.

Parse numbers with invariant culture. If the sum for `CumulativeConnections` would overflow a `long`, return `null`.

### 3.3 macOS Counter Support

Checked against the .NET 10 runtime source (`release/10.0`), `BsdTcpStatistics.cs`, `BsdUdpStatistics.cs` and `BsdIPGlobalProperties.cs`. This was a source review; the implementation tests confirm it on macOS.

| Counter | macOS .NET | PR20 result |
|---|---|---|
| TCP `ConnectionsAccepted`, `ConnectionsInitiated`, `CumulativeConnections`, `CurrentConnections`, `FailedConnectionAttempts`, `SegmentsReceived`, `SegmentsSent`, `ErrorsReceived` | Supported | .NET value |
| TCP `ResetConnections` | Throws `PlatformNotSupportedException` | `null` |
| UDP `DatagramsReceived`, `DatagramsSent`, `IncomingDatagramsDiscarded`, `IncomingDatagramsWithErrors` | Supported | .NET value |

.NET also marks TCP `MaximumConnections`, `MaximumTransmissionTimeout`, `MinimumTransmissionTimeout` and `ResetsSent` as unsupported on macOS, but the Vestigium snapshots do not read those counters. On macOS, .NET returns the same TCP and UDP statistics for IPv4 and IPv6. Because only one exposed counter is missing, adding a macOS sysctl structure or parsing the output of `netstat -s` is not worth the maintenance. That counter stays `null`. In 2.6.0 that single unsupported counter causes the whole macOS TCP snapshot to be discarded.

### 3.4 Pathping Sampling Start

| ID | Requirement |
|---|---|
| R-10 | For path ping, as soon as the first discovery probe of a hop returns an address, hand that hop to sampling once. The existing rule still decides what counts as an address: a non-empty address from a probe that did not time out. If the first probe gets no reply, hand the hop over when a later probe finds an address. If no probe finds an address, report the hop as silent when its discovery ends. Each hop is sampled only once. |
| R-11 | Continue the remaining discovery probes separately while sampling runs, with the same count and stop rules as before. Start the reverse-DNS lookup separately when the address is found and `ResolveNames` is true. Neither the remaining probes nor the lookup delays sampling. Apply this only when `IcmpTraceOptions.PathpingHandoff` is set, so standalone `IcmpTrace` keeps its current behavior. |
| R-12 | Enforce a real limit of 1,500 ms on each path ping reverse-DNS lookup with `WaitAsync(TimeSpan.FromMilliseconds(1500), ...)`, starting when the lookup starts. Launch the lookup without blocking the discovery or sampling loop. On timeout, failure, an empty name, or a name equal to the address, the name is `null`. Try to cancel the lookup, and observe any later fault, but do not wait for a lookup that ignores cancellation. Caller cancellation and `MaxDuration` end the wait promptly. A result that arrives after the run has collected the names does not change the returned result. |
| R-13 | Add four init-only `TimeSpan?` properties to `PathpingHop`: `DiscoveryElapsed`, `LookupElapsed`, `SamplingStarted` and `SamplingElapsed`. Use the definitions in section 3.5. All default to `null`, including when a result comes from an older elevated helper. |
| R-14 | Add an init-only `double? CompletedOffsetMs` property to `PathpingSample`. It is the time from the start of the path ping run until that sample received a reply, timed out or failed, rounded to 3 decimals, on the same clock as `SentOffsetMs`. Record it for ICMP, UDP and TCP samples. A sample dropped by cancellation is still omitted as before. |
| R-15 | Before returning the final result, attach the collected names to both `PathpingResult.Hops` and `PathpingResult.Walk.Hops`, and attach the complete per-hop timings. Preserve these fields when computing link loss. With `ResolveNames` false, start no reverse lookup and leave names and `LookupElapsed` `null`. For a normal completed run, waiting for names at the end is bounded by each lookup's own 1,500 ms limit. |
| R-16 | Live callbacks keep their existing order. `OnHop`, `OnHopCompleted`, `OnWalkHop` and progress reports must not be held back only for a name lookup. A live callback includes the name if it is already available; otherwise its name is `null`, and the final result carries the name. A live callback includes the timings known when it is sent. |
| R-17 | Keep `ParallelHops` as the limit on hops being sampled at the same time. If all sampling slots are busy, queue the hop and start it when a slot becomes free. Keep the existing sample interval, sample count and flood limits. When a discovery probe reaches the target, tell the coordinator immediately so that hops beyond the target are cancelled and not returned. Keep the existing handoff to the elevated helper when the normal process cannot send the probes. |

### 3.5 Per-Hop Timing Definitions

All values use the monotonic clock of the run.

| Field | Meaning |
|---|---|
| `PathpingHop.DiscoveryElapsed` | From the start of this hop's first discovery probe until this hop's last discovery probe finishes. Does not include the reverse-DNS lookup. Recorded for silent hops too. |
| `PathpingHop.LookupElapsed` | From the start of this hop's reverse-DNS lookup until it finds a name, fails, times out or is cancelled. `null` when no lookup was started. |
| `PathpingHop.SamplingStarted` | Offset from the start of the path ping run to the moment this hop's first sample is sent. Same origin as `PathpingSample.SentOffsetMs`. `null` when no sample was sent. |
| `PathpingHop.SamplingElapsed` | From this hop's first sample until its last sample completes or sampling stops. `null` when no sample was sent. |
| `PathpingSample.CompletedOffsetMs` | Offset from the start of the path ping run until this sample completes. |

The existing whole-run `PathpingResult.DiscoveryElapsed`, `SamplingElapsed` and `TotalElapsed` keep their fields and order. The whole-run discovery no longer includes the time spent waiting for hop names, because path ping discovery no longer waits for them.

### 3.6 Elevated Helper, Tests and Release

| ID | Requirement |
|---|---|
| R-18 | The elevated helper runs the updated library and returns the new names, timings and sample completion times through the existing JSON frames. No new operation or request field is needed. Keep protocol version 1. Omit new null fields in elevated JSON as before. An older helper returns none of the new fields, and the caller reads them as `null`. |
| R-19 | Add and run the tests in `PR20b -- TestSuite.md`. |
| R-20 | Publish `Vestigium.Helpers.Network` 2.7.0 and `Vestigium.Helpers.Network.Elevated` 1.5.0, and update documents as `PR20c -- Documentation.md` describes. The user publishes with vNugetPub. |

### 3.7 Suite Follow-up

These steps happen in `nwilkinsonlsnh/Vestigium.Suite` after both packages are published. They are not part of the library implementation.

| ID | Requirement |
|---|---|
| S-01 | In `Directory.Build.props`, set `VestigiumNetworkVersion` to 2.7.0 and `VestigiumNetworkElevatedVersion` to 1.5.0. |
| S-02 | Update vPathPing in the next slice of its own PathPing family, expected to be PathPing PR02 because PathPing PR01 is completed. Confirm the number before writing that slice. Use the new per-hop timing fields for "Sampling started", falling back to sample offsets when a timing is missing. With name lookup on, "Sampling started" becomes nearly as early as with `--no-resolve`: shortly after the first discovery reply, instead of after all discovery probes and the name lookup. Update the vPathPing help, exports and living documents in plain language. |
| S-03 | Resume the paused Netstat PR01 (vNetstat) on its local branch `feature/PR01-Connections-and-Protocol-Statistics`, which stays untouched until then. Bring that branch up to date with the Suite `main` and the new package versions. Show TCP and UDP counters by reading `NullableCounters`: a missing number is blank in exports, and a real zero is shown as 0. Mention in the verbose help that Linux shares most TCP counters between IPv4 and IPv6 and that macOS does the same for TCP and UDP. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-31 | Decided | User | One library slice, PR20, covers both the TCP/UDP statistics fix and the path ping start-time fix. Documentation comes first. | Both fixes belong in the library, and the Suite tools should use the library rather than work around it. |
| Q-02 | 2026-12-31 | Resolved | Design | Add `NullableCounters` and keep the existing `long` properties. | Changing the existing counters from `long` to `long?` would change properties, constructors and deconstruction. PR19 recorded that such a change is breaking. New members keep existing callers working. |
| Q-03 | 2026-12-31 | Resolved | Design | No macOS fallback. | macOS .NET supports every exposed TCP and UDP counter except `ResetConnections`. |
| Q-04 | 2026-12-31 | Resolved | Design | Versions 2.7.0 and 1.5.0. | The API changes are additive. Elevated bundles the helper process that runs path ping with administrator rights, so it must be rebuilt to include the new behavior. |
| Q-05 | 2026-12-31 | Resolved | Design | Leave pooling of ICMP handles and staggering of hop starts out of scope. | Pooling changes when Windows ICMP handles and native buffers are reused while the operating system may still write to them. Staggering would deliberately delay some hops. Neither is needed for this fix. |

### 4.1 Compatibility

- No existing public member changes its name, type or position. Existing callers compile and run without changes.
- `NullableCounters`, the four `PathpingHop` timings and `PathpingSample.CompletedOffsetMs` are additions.
- Behavior change: on Linux and macOS, a TCP or UDP snapshot is now returned when at least one of its counters is available. Previously the whole snapshot was `null` if any counter was unsupported.
- Behavior change: path ping sampling starts earlier, and live callbacks may not yet contain a hop's name. The final result contains the names.
- Adding a completion time adds a small amount to each serialized sample. The maximum of 1,000 samples and 30 hops, or 255 hops if the caller raises `MaxHops`, is checked against the existing 16 MiB elevated response frame limit.
- An older elevated helper (1.4.0) still works with 2.7.0, but its path ping uses the old start time and returns no new timing fields. Use Elevated 1.5.0 with 2.7.0.

## 5. Test Cases

See `PR20b -- TestSuite.md`.

## 6. Affected Documents

See `PR20c -- Documentation.md`.

## 7. Out of scope

- Pooling ICMP handles or sockets, and staggering the start of hops.
- A macOS fallback through sysctl or `netstat -s`.
- Changing Windows statistics values, or IP and ICMP statistics.
- Changing standalone `IcmpTrace`, `PathMtu`, `IcmpEcho` or `IcmpEchoSeries`.
- Changing library defaults.
- Suite changes themselves, which are the follow-ups in section 3.7.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR19, merged into `main` as `1431f11`. The numbering is per project: `_Network/PushRelease/Completed` ends at PR19, and neither `Active` nor `Completed` contains PR20. The Elevated changes are part of this slice and do not use an Elevated slice number.

The documentation is on `documentation/PR20-Protocol-Statistics-and-Pathping-Sampling-Start`, from `main` at `1431f11`. The implementation is on `feature/PR20-Protocol-Statistics-and-Pathping-Sampling-Start`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR20.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR20.02 | Vestigium.Helpers.Network | Add nullable TCP and UDP counters, map each counter separately, and read Linux TCP and UDP counters from the platform tables when .NET does not support them (R-01 to R-09). |
| PR20.03 | Vestigium.Helpers.Network | Start path ping sampling on the first discovered address, run remaining discovery probes and reverse-DNS lookups separately, and enforce the 1,500 ms lookup limit (R-10 to R-12, R-15 to R-17). |
| PR20.04 | Vestigium.Helpers.Network | Record per-hop timings and per-sample completion times (R-13 to R-15). |
| PR20.05 | Vestigium.Helpers.Network.Elevated | Carry the new fields through the elevated helper and rebuild it with the updated library (R-18). |
| PR20.06 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR20 tests and run the relevant test projects on Windows, Linux and macOS (R-19). |
| PR20.07 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set versions 2.7.0 and 1.5.0 and update release notes, READMEs and living documents (R-20). |
| PR20.08 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.7.0, then `Vestigium.Helpers.Network.Elevated` 1.5.0, with vNugetPub (R-20). |
| PR20.09 | Vestigium.Suite | Update `Directory.Build.props` to 2.7.0 and 1.5.0 in the vPathPing follow-up slice (S-01). |
| PR20.10 | Vestigium.Suite | Make vPathPing use the new timing fields, so "Sampling started" is near zero even without `--no-resolve` (S-02). |
| PR20.11 | Vestigium.Suite | Resume Netstat PR01 (vNetstat) with the new library and nullable counters (S-03). |

## 9. Slices

- [x] `PR20a -- Implementation.md` — the change
- [x] `PR20b -- TestSuite.md` — what proves it
- [x] `PR20c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR20: Protocol Statistics and Pathping Sampling Start. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR20 to Completed. PR20.08 (publishing both packages with vNugetPub) is done by the user. PR20.09–PR20.11 follow in Vestigium.Suite. |
