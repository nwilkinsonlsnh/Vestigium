# Vestigium.Helpers.Network — Design

**Application:** _Network
**Document ID:** VEST-HLP-NETWORK-DSN-000  
**Version:** 1a  
**Status:** Staging — monorepo release  
**Date:** 30 December 2026  
**Binding:** `Requirements-Rev1a.md` wins on conflict  

This page records *why* the library is shaped this way. It does not add requirements.

---

## 1. Intent

Hosts need workstation facts and protocol jobs without shelling out. One `net10.0` DLL serves Windows and Linux. The façade is `NetworkHelper`. Engines behind it stay internal.

```
host
  → NetworkHelper
       ├ Probe / inventory / snapshot / NetBIOS
       ├ IcmpEcho / Ping / IcmpTrace / Pathping
       ├ TcpConnect / UdpProbe / ProbeDns / ProbeTls / WatchAdapter
       ├ ScanPorts / PortSet / HostsFromPrefix / PortScanCsv / PortScanJson
       ├ PathMtu / SampleCounters / ProbeNeighbor
       ├ InferDevice / SummarizeTtl / ProbeSnmpSysDescr
       ├ LookupAsync (OS or wire)
       ├ tables: connections, stats, routes, neighbors
       ├ Add/Change/RemoveRoute          Option C
       ├ CreateEchoCampaign / OpenEchoCampaign
       ├ PlanShareProbe / CreateShareCampaign / OpenShareCampaign
       ├ prefix math                     SubnetEngine
       ├ MAC / OUI                       MacEngine + OuiLookupGuard + OuiPacked
       ├ bandwidth / P95                 BandwidthEngine + Analytics
       └ FileIo probes                   FileIoHelper.WriteProbe / AnalyzeDirectory
```

This library does not plot and will not grow a plot API.

---

## 2. Locked decisions

| Decision | Why |
|---|---|
| One façade, internal engines | Hosts cannot reach hooks, wire codecs, or IP Helper structs. |
| No process spawn | Output of `ping`/`ip`/`netsh`/`pathping` is not an API. |
| Bound ICMP when bind is set | BCL `Ping` cannot pin the NIC. Unbound jobs may keep Ping. |
| PMTU timeout is unknown | A dead host is not MTU 1. |
| ProbeNeighbor is one address | The table dump is a different job. |
| Pathping samples the settled protocol | ICMP samples of a TCP walk measure a different path. |
| Recipe persists bind | Open must send on the same NIC Create chose. |
| UdpProbe / ProbeDns / WatchAdapter | One datagram, one DNS ask, one NIC watch. Not a sweep. Not HTTP. Not a plot. |
| Default route is not offered | `0.0.0.0/0` and `::/0` must not come from this DLL. |
| No plot API | Never this library. |
| TcpConnect / UdpProbe are one port | Decision 41 stands on those doors. `ScanPorts` is the only list or range. |
| Sweep does not expand a CIDR | The calculator already answers that. `HostsFromPrefix` returns the list. The scanner does not expand. |
| No SYN | Connect scan only. Half-open is `Vestigium.Helpers.Network.RawSocket`. |
| Inference is pure | The scorer consumes evidence the caller already has. It does not probe, resolve a MAC, or walk hops. |
| TTL summary is an estimate | Conventional initials 64 / 128 / 255. Not a trace. |
| Banner is a short read | Optional, capped, off by default. No protocol conversation. |
| Confirm is a short HTTP probe | Known clear-text ports only. No TLS. Off by default. |
| Known UDP is one datagram | DNS and NTP only. Empty stays the default. |
| SNMP is one Get | `sysDescr` only. Community is never logged. |
| Local MTU vs path MTU | `NetworkAdapter.Mtu` is the NIC. `PathMtu` is the path. |
| Progress has a total | A host can show percent. `Sent` is expected probes after discovery. |
| OpenOnly is off | Closed and timed-out hits stay unless the caller asks for open only. |
| ReadBanner is separate from Confirm | Speak-first services need a read. HTTP confirm is a different ask. |
| Lab sets are names | `windows`, `printers`, `databases`. Still under the cap. |
| CSV is text | Lab notes need a table. No file write in the library. |
| Rows is the grid door | A host binds `PortScanOpenRow`. It does not parse CSV. |
| Write uses Rows | One source. Paste and grid stay the same open ports. |
| Nested rows stay | `PortScanHostRow` answers what is open on this box. Optional `Mac` when asked. |
| ResolveMac is off | A scan does not ask ARP unless the host sets the flag. Miss is null. |
| Host list is both families | `HostsFromPrefix` lists IPv4 usable hosts and IPv6 hosts. Cap 1024. No scan. |
| ProbeTls is a certificate | One handshake. Subject, issuer, expiry, protocol. No HTTP. Not on the scan. |
| JSON uses Rows | `PortScanJson.Write` is the same open ports as CSV. No file. |
| Banner is not logged | The result carries it. The audit log says `set` or `null`. |

---

## 5. Files

| File | Role |
|---|---|
| `NetworkHelper.cs` / `NetworkHelper.Hosts.cs` / `NetworkHelper.Tls.cs` | Public façade. Host list and TLS probe. |
| `EgressBind.cs` / `BoundIcmpEcho.cs` | Bind pin + bound echo |
| `EgressTypes.cs` / `EgressLookup.cs` | Public `GetEgressAsync`, family-specific interface MTU lookup, UDP-connect + route fallback, Linux proc/sys fallback, and `UseForTests` seam On Windows, the loopback interface reports an MTU of 4,294,967,295 (`0xFFFFFFFF`), which .NET reads as `-1`. `GetEgressAsync` returns `null` for `Mtu` and `MaxPayload`, and `PathMtu` keeps the previous limits, as it does for any unknown adapter MTU. Linux and macOS return their reported loopback MTUs. |
| `PathMtuTypes.cs` / `PathMtuEngine.cs` | Adapter MTU cap, largest-size-first and classic search, `PathMtuTooBigOrigin`, Windows 11009 heuristic, and shared elevated budget |
| `NeighborResolve.cs` | One-address resolve |
| `UdpProbeEngine.cs` / `DnsProbeEngine.cs` / `AdapterWatchEngine.cs` | PR10 jobs |
| `DeviceInference.cs` / `TtlSummary.cs` / `TcpMss.cs` / `TcpBanner.cs` / `SnmpSysDescrEngine.cs` | PR11 doors |
| `PortSet.cs` / `PortScanEngine.cs` / `PortScanRollup.cs` / `ServiceConfirm.cs` / `UdpPayloads.cs` / `PortScanCsv.cs` / `PortScanJson.cs` | PR12, PR13, PR13a, and PR14 doors |
| `TlsProbeEngine.cs` | Certificate probe. No HTTP. |
| `NetworkPlatform.cs` / `IcmpTransport.cs` | Central 3-OS dispatch and native ICMP transports (Windows iphlpapi, Linux `SOCK_DGRAM` + `MSG_ERRQUEUE`, macOS `SOCK_DGRAM`) |
| `NetworkLinuxNetlink.cs` / `NetworkMacTables.cs` | Linux rtnetlink routes/neighbors and macOS sysctl/libproc connections, stats, routes, and neighbors |
| `NetworkActionTypes.cs` / `NetworkHelper.Actions.cs` / `WindowsNetworkActions.cs` / `LinuxNetworkActions.cs` / `MacNetworkActions.cs` / `LinuxDBus.cs` / `MacSystemConfiguration.cs` | Cross-platform DHCP release/renew and DNS cache flush/list/register actions + D-Bus/Varlink/SystemConfiguration readers |
| `NetworkElevation.cs` | `INetworkElevationProvider`, `NetworkOperation`, `NetworkElevation.Attach`, and typed elevation request records |
| `Vestigium.Helpers.Network.csproj` | Version **2.6.0**, MIT license, `System.Management` (Windows WMI) and `Tmds.DBus.Protocol` (Linux D-Bus). No plot package. |

---

## 6. What closed

| Pass | Outcome |
|---|---|
| PR09 | Package 1.1.0. |
| PR10 | Bound ICMP, PMTU status, neighbor resolve, pathping sample protocol, recipe bind, UdpProbe, ProbeDns, WatchAdapter. Package 1.2.0. |
| PR11 | Inference, TTL summary, TCP MSS, optional banner, SNMP sysDescr, local MTU documented. Package 1.7.0. |
| PR12 | `ScanPorts`, `PortSet`, rollup, optional discovery, confirm, known UDP. No SYN. No CIDR. Package 2.0.0. |
| PR13 | Progress total, `OpenOnly`, `ReadBanner` on the scan, lab sets, `HostsFromPrefix`, CSV. SYN stays out. |
| PR13a | `PortScanOpenRow`. `Rows` is the grid door. `Write` uses those rows. Package 2.1.0. |
| PR14 | Opt-in MAC, IPv6 host list, `ProbeTls`, JSON, banner never logged. Package 2.1.1. |
| PR15 | 3-OS diagnostics gaps, streaming trace, PMTU `Mtu`/limits, subnet paging/VLSM/PTR, DNS egress/concurrency, 3-OS connections/stats/routes/neighbors, full `ProbeTls` chain/cipher/name-match, async `ProbeNeighbor`, DHCP/DNS cache actions, `INetworkElevationProvider`, 3-OS CI. Package 2.2.0. |
| PR16 | `GetEgressAsync`, optional `LimitToAdapterMtu` & `StartWithMaxPayload`, `PathMtuTooBigOrigin` (`Local`/`Path`/`Unknown`), responder address & detail, Windows 11009 heuristic, elevated forwarding & shared budget. Package 2.3.0. |
| PR17 | `PathpingOptions.ParallelHops` (default 10) discovers and samples several hops at once, reports hops in order, computes link loss after sampling, and forwards the whole path ping when Linux refuses ICMP and the helper is enabled. Internal elevation test override. Package 2.4.0. |
| PR19 | `PathpingSample` & `SampleDetails`, `PathpingHopStatus` (`NoDirectReply`), nullable `LinkLossPercent`, `RateLimitSuspected`, tick-based scheduling, `DiscoveryElapsed`/`SamplingElapsed`/`TotalElapsed`/`SampleSpan`, 1 ms minimum interval for >1 samples (replaces PR17 zero allowance), 100/10 ms defaults, `IcmpEchoSeriesEngine` & types with Windows event-based path, non-blocking Linux `SendSampleAsync`, macOS async receive, live queued `OnEcho`, and timings. Package 2.6.0. |
| PR18 | Pipelined pathping sampling: sends each hop's samples on `SampleInterval` without awaiting earlier replies, starts sampling each hop as soon as discovery finds it via a single-reader coordinator (`Channel`), reports completion-order `NetworkProgress` while keeping `OnHop`/`Hops` in hop order, serializes colliding 16-bit `(id, seq)` pairs on Linux raw ICMP sockets, and uses event-based non-blocking Windows ICMP (`IcmpSendEcho2Ex` / `Icmp6SendEcho2` + `ThreadPool.RegisterWaitForSingleObject`) through `IIcmpTransport.SendSampleAsync`. Package 2.5.0. |

---

## 7. Still out of this DLL

Scheduler package. HTTP reachability beyond the short confirm probe. Demo gallery. Plot API. Packing the IEEE OUI registry. CIDR expansion inside the scanner. SYN or half-open scan. Default-route write. Actual hop walk from the inference path. Neighbor or MAC resolution from the inference path. SNMP walk or set. OS fingerprinting.

---

## 8. Document control

| Version | Date | Change |
|---|---|---|
| 1.6 + PR09-11 | 24 Sep 2026 | PR09 doors. Package 1.1.0. |
| 1.6 + PR10-09 | 24 Sep 2026 | PR10 doors. Package 1.2.0. |
| 1.6 + PR11-07 | 28 Oct 2026 | PR11 doors. Package 1.7.0. |
| 1.6 + PR12-07 | 31 Oct 2026 | PR12 doors. Decision 41 amended only for `ScanPorts`. No SYN. Package 2.0.0. |
| 1.6 + PR13-07 | 31 Oct 2026 | PR13 doors. Decisions 76–83. |
| 1.6 + PR13A-03 | 31 Oct 2026 | PR13a doors. Decisions 84–88. Flat open row. |
| 1.6 + PR14-01 | 31 Oct 2026 | Stamp package 2.1.0. |
| 1.6 + PR14-08 | 31 Oct 2026 | Decisions 89–95. Opt-in MAC. IPv6 hosts. `ProbeTls`. JSON. Banner never logged. |
| 1.6 + PR14-09 | 31 Oct 2026 | Stamp package 2.1.1. |
| 1.6 + PR15-01 | 30 Dec 2026 | PR15 3-OS transports, tables, actions, elevation provider, and 3-OS CI. Stamp package 2.2.0. |
| 1.6 + PR16-01 | 30 Dec 2026 | PR16 egress lookup, PMTU search control, refusal origin, and elevated forwarding. Stamp package 2.3.0. |
| 1.6 + PR17-01 | 31 Dec 2026 | PR17 parallel pathping discovery and sampling, ordered reporting, and whole path ping forwarding. Stamp package 2.4.0. |
| 1.6 + PR18-01 | 31 Dec 2026 | PR18 pipelined pathping sampling, discovery/sampling overlap, completion-order progress, raw-socket sequence gate, and event-based non-blocking Windows ICMP. Stamp package 2.5.0. |

---

## PR20 — Protocol Statistics and Pathping Sampling Start

Package 2.7.0. `NetworkStackEngine` maps Linux and macOS TCP and UDP counters one at a time. Linux falls back to the platform tables when a counter throws `PlatformNotSupportedException`. Windows keeps the previous mapping and mirrors values into `NullableCounters`.

For path ping only, `IcmpTraceEngine.ProbeHopAsync` reports a hop when its first discovery probe finds an address. Reverse DNS starts separately and is bounded by `WaitAsync` of 1,500 ms. The final result attaches names and per-hop timings. Standalone trace is unchanged.

Linux reads TCP connection counters from the `Tcp` table in `/proc/net/snmp` (`PassiveOpens` for accepted connections, `ActiveOpens` for initiated connections, and their sum for cumulative connections) and UDP discarded datagrams from `RcvbufErrors`; UDP over IPv6 reads `Udp6RcvbufErrors` from `/proc/net/snmp6`. If the initial Linux .NET call fails, the whole snapshot is built from these tables. On macOS, TCP `ResetConnections` is `null` and there is no fallback. A missing counter leaves only its `NullableCounters` entry `null`, and the existing `long` property holds 0.

`PathpingHop.DiscoveryElapsed` runs from the hop's first discovery probe to the end of its last one, excluding name lookup. `LookupElapsed` is the time spent on the hop's name lookup, or `null` when none started. `SamplingStarted` is the offset from the start of the run to the hop's first sample. `SamplingElapsed` runs from that hop's first sample to the end of its last one. `PathpingSample.CompletedOffsetMs` is the offset from the start of the run until the sample replied, timed out or failed.


---

## PR21 — Connection Owners and UDP States

Package 2.8.0. `NetworkStackEngine.GetConnections` dispatches directly to platform row readers:

- **Windows (`NetworkWindowsTables`):** reads `GetExtendedTcpTable` (`TCP_TABLE_OWNER_PID_ALL`) and `GetExtendedUdpTable` (`UDP_TABLE_OWNER_PID`) with retry on `ERROR_INSUFFICIENT_BUFFER` (up to 5 attempts), frees native memory on every attempt, validates row counts against buffer length, formats nonzero IPv6 scope IDs to match .NET, maps PID 0 to `NoOwner`, and leaves UDP remote endpoints `null` (documented Windows limitation).
- **Linux (`NetworkLinuxTables`):** parses `/proc/net/{tcp,tcp6,udp,udp6}` directly, scans `/proc/<pid>/fd` once per call keeping the lowest PID per shared inode, maps inode 0 to `NoOwner` and unreadable nonzero inodes to `Hidden`, maps all Linux TCP state codes including `0x0C` (`SynReceived`), and populates connected UDP remote endpoints. Missing IPv6 tables are skipped; missing IPv4 tables or malformed lines fail.
- **macOS (`NetworkMacTables`):** parses `net.inet.{tcp,udp}.pcblist_n` into row lists, reads `XSO_TCPCB` (`t_state` at offset 36) for TCP states and UDP remote endpoints, marks TimeWait/Closed without a PID as `NoOwner`, uses `libproc` only for unambiguous single-row single-PID enrichment when sysctl succeeds, and falls back to `libproc` deduplicated by `soi_so` if sysctl fails.

`NetworkConnection` adds `OwnerStatus` and the `[JsonIgnore]` computed `TcpConnectionState`. Process names are resolved per distinct positive PID after row collection. Rows are ordered: TCP non-listening, TCP listening, then UDP, with IPv4 before IPv6 in each group and native table order preserved. `FilterConnections` applies `ListeningOnly` to TCP listening rows and UDP rows with no remote endpoint, and is also reapplied to rows returned by the elevated helper.

## PR22 — Route Metrics and Interface Status

Package 2.9.0. `RouteInterfaceCatalog` in `NetworkRouteInterfaceHelper.cs` collects adapter indexes, names, operational status / Unix `getifaddrs` flags (`IFF_UP | IFF_RUNNING`), and per-family unicast addresses once per `GetRoutes` call and enriches each row:

- **Windows (`NetworkWindowsTables`):** calls `GetIpInterfaceEntry` (`MIB_IPINTERFACE_ROW`, 168 bytes, `Family` at 0, `InterfaceIndex` at 16, `Metric` at 148) cached per `(family, interfaceIndex)`. Sets `EffectiveMetric = RouteMetric + InterfaceMetric` (or `null` for both on failure), `InterfaceStatus` from `OperationalStatus`, and `IsOnLink` for `0.0.0.0`/`::`.
- **Linux (`NetworkLinuxNetlink` & `NetworkLinuxTables`):** sets `InterfaceMetric = null` and `EffectiveMetric = RouteMetric`, reads `RTA_PREFSRC` (7) for `InterfaceAddress` and `RTNH_F_LINKDOWN` (0x10) for `Down` in rtnetlink, and enriches `/proc/net/route` and `/proc/net/ipv6_route` by interface name.
- **macOS (`NetworkMacTables`):** sets `InterfaceMetric = null`, `EffectiveMetric = RouteMetric`, `InterfaceStatus` from `getifaddrs` flags, and `IsOnLink` from `(rtm_flags & RTF_GATEWAY) == 0`.

`NetworkStackEngine.FilterRoutes` applies `ActiveOnly` by excluding `RouteInterfaceStatus.Down` while keeping `Up` and `Unknown`.

## PR23 — Unknown Link Speed, Progress Race, CA1416 and Intermittent Failures

Package 2.10.0. The internal LinkSpeedReader in LinkSpeedReader.cs is shared by NetworkInventoryEngine.ReadSpeed and AdapterWatchEngine.Speed. It has no global mutable state; tests pass the platform, sysfs root, file reader and runtime speed function.

- On Linux, the library reads /sys/class/net/<interface>/speed, which is in Mbps, and multiplies it by 1,000,000 to get bits per second. It does not fall back to NetworkInterface.Speed.
- The Linux result is null for -1, zero or other negative values, 4294967295, empty or invalid text, values that overflow when converted to bits per second, and missing or unreadable files, including permission errors.
- On Windows and macOS, the library keeps NetworkInterface.Speed, which is already in bits per second, when it is positive. Zero, negative values and read errors give null.
- A valid positive speed is preserved whether the adapter is connected, disconnected or virtual, including loopback. One unreadable interface does not fail the whole adapter list.
- NetworkHelper.GetAdapters, NetworkHelper.GetWorkstation and DHCP adapter lookups return NetworkAdapter.SpeedBitsPerSecond as long?, with null for an unknown speed. NetworkHelper.WatchAdapter uses the same reader and returns AdapterWatchSample.SpeedBitsPerSecond as long, with 0 for an unknown speed.
- Counter samples read outgoing discards only when OperatingSystem.IsWindows() or OperatingSystem.IsLinux(), and return 0 on macOS and other systems. This removes the CA1416 compiler warning without suppressing it.
- NetworkJob replaces Progress<NetworkProgress> with a synchronous reporter. Report copies the reported values into a new snapshot, then under one lock updates the shared Progress object and raises ProgressChanged with that snapshot. Callbacks therefore keep their own values, do not overlap, and finish before RunAsync returns.
- Linux text is trimmed and parsed with CultureInfo.InvariantCulture, accepting decimal digits with an optional leading minus sign. A value greater than long.MaxValue / 1000000 is unknown.
- Linux returns null for IOException (including FileNotFoundException and DirectoryNotFoundException) and UnauthorizedAccessException. Windows and macOS return null for NetworkInformationException, PlatformNotSupportedException and NotSupportedException.
- Windows casts the unsigned ReceiveLinkSpeed to long, so ulong.MaxValue arrives as -1. Unsigned values above long.MaxValue are also normalized to unknown.
- `PathpingProgressQueue` chains each progress send after the previous send, so elevated progress frames leave in enqueue order. `PathpingHop` frames are enqueued when each hop finishes sampling.
- `NetworkTestHooks.ProcRoot` and `NetworkTestHooks.EchoSeriesSendSlot` use `AsyncLocal`, so one test flow does not change another. `EchoSeriesSendSlot` is called with the limiter slot timestamp and does not change when a slot is granted.
- `PathpingEngine` reads caller cancellation after it finishes waiting for reverse-DNS lookups, so a cancel during that wait returns `Cancelled`.


## PR24 — Accurate Action Support and Adapter Inventory

Package 2.11.0. `NetworkActionsEngine.GetActionSupport` returns `Current.GetSupport()` only. Linux support uses `IActionSupportProbe`, which asks D-Bus `NameHasOwner` for NetworkManager, systemd-networkd and systemd-resolved, and checks the resolved monitor socket. macOS release support is a file probe for `/usr/sbin/ipconfig`. Each action checks platform support before `NetworkElevation.Route`.

- Windows adapter inventory falls back to `NetworkWindowsTables.ReadWindowsInterfaceMetric` when the registry metric is absent.
- Windows lease times stay in the registry. `LeaseObtainedTime` is copied to both `DhcpInfo.LeaseObtained` and `DhcpInfo.LeaseRenewed`. `LeaseTerminatesTime` remains `DhcpInfo.LeaseExpires`. Linux and macOS copy their existing lease-start value to `LeaseRenewed`.
- `NetworkInventoryEngine.Capture` applies `NetworkInventoryWindows.IsHiddenFromIpConfig` only when `NetworkAdapterQuery.IpConfigView` is true.
- The three WMI scopes in `WindowsNetworkActions.cs` and the persistent-route scope in `NetworkWindowsTables.cs` are `\\.\root\StandardCimv2`.
- `ReadNodeType`, `ReadWinsProxyEnabled` and `ReadAdapterSearchList` read the registry. New members are init properties, so existing constructors stay compatible.

## PR25 — IpConfig Adapter List, DHCP Server and NetBIOS

Package 2.12.0. `NetworkInventoryEngine.Capture` and `CaptureOne` create one `NetworkInventoryWindowsSnapshot` per call on Windows. The snapshot lazily reads `GetIfTable2`, the default and all-interfaces `GetAdaptersAddresses` lists, and the adapter class registry, and does not cache them between calls.

- `IpConfigView` uses `NetworkInventoryWindowsSnapshot.IsHiddenFromIpConfig`. Loopback is hidden. Filter interfaces are hidden from `MIB_IF_ROW2` flags bit 1. The PR24 registry exclusions stay. An interface missing from the default `GetAdaptersAddresses` list is hidden. An inactive transition tunnel is hidden when its type is 131, its tunnel type is 6to4, ISATAP, Teredo or IP-HTTPS, and its operational status is not up. `GetAdaptersAddresses` retries `ERROR_BUFFER_OVERFLOW` and treats `ERROR_NO_DATA` as an empty list. The default query does not apply this filter.
- `ReadDhcp` chooses `DhcpInfo.Server` with `ChooseDhcpServer`: .NET, then native `Dhcpv4Server`, then registry `DhcpServer` under the current-address check.
- `ReadNetbios` uses the native flag `0x0040` first and the registry NetBIOS rule only when that flag is unavailable.

## Revision History

Initial monorepo release. Add a row when this document changes. Do not bump the revision until the change is accepted.

| Revision | Date | Author | Description |
|---|---|---|---|
| 1a | 11 Nov 2026 | Nathaniel Wilkinson | Initial monorepo release. Carried forward from the prior library contract. |
| 1b | 30 Dec 2026 | Nathaniel Wilkinson | Updated for PR15 (2.2.0): added 3-OS transports, rtnetlink/sysctl tables, DHCP/DNS actions, and `INetworkElevationProvider`. |
| 1c | 30 Dec 2026 | Nathaniel Wilkinson | Updated for PR16 (2.3.0): added `EgressLookup`, adapter MTU cap, largest-size-first search, and too-big refusal origin in `IcmpTransport` and `PathMtuEngine`. |
| 1d | 31 Dec 2026 | Nathaniel Wilkinson | Updated for PR17 (2.4.0): parallel pathping, ordered hop reporting, whole path ping forwarding, and the internal elevation test override. |
| 1e | 31 Dec 2026 | Nathaniel Wilkinson | Updated for PR18 (2.5.0): pipelined pathping sampling schedule, discovery hand-off coordinator, completion progress, raw-socket sequence gate, and event-based Windows ICMP. |
| 1f | 31 Dec 2026 | Nathaniel Wilkinson | Updated for PR19 (2.6.0): pathping samples, nullable link loss, phase timings, 1 ms flood cap, defaults, and `IcmpEchoSeriesEngine`. |
| 1h | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR21 (2.8.0): direct Windows, Linux and macOS connection row readers, state mapping, owner rules, ordering, filtering and compatibility. |
| 1i | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR22 (2.9.0): `RouteInterfaceCatalog`, Windows `GetIpInterfaceEntry` effective metric, Linux/macOS `getifaddrs` status, `RTA_PREFSRC`, `IsOnLink`, and `ActiveOnly`. |
| 1j | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR23 (2.10.0): unknown or unreadable adapter link speeds, adapter watch speeds, the NetworkJob progress snapshot, the CA1416 fix in CounterSampleEngine, and five intermittent failures fixed before publishing. |
| 1k | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR24 (2.11.0): platform support probes, the pre-routing unsupported check, the Windows metric fallback, registry lease times, IpConfigView, StandardCimv2, and the new inventory members. |
| 1l | 2 Jan 2027 | Nathaniel Wilkinson | Updated for PR25 (2.12.0): native Windows snapshot, adapter-list rules, DHCP server fallbacks and effective NetBIOS state. |
