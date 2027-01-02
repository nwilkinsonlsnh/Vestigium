# Vestigium.Helpers.Network — Requirements Specification

**Application:** _Network
**Document ID:** VEST-HLP-NETWORK-SRS-000  
**Version:** 1a  
**Status:** Staging — monorepo release  
**Date:** 30 December 2026  
**Package:** `Vestigium.Helpers.Network` **2.2.0**  
**TFM:** `net10.0` (.NET 10 LTS) — **Windows, Linux, and macOS are first-class**. Not `net10.0-windows`.  
**Companions:** `DesignSpec-Rev-1a.md`  

If implementation and this file disagree, this file wins **except** where a later PR plan in this folder explicitly amends a lock and lands the amendment here in the same change.

This package is a **library of resources**, not a tool. Hosts subscribe. It does not spawn `ping`, `tracert`, `pathping`, `ip`, `route`, `arp`, or `nslookup`.

This library does not plot and will not grow a plot API.

---

## 2. Decisions locked in this version

| # | Decision | Locked as |
|---|---|---|
| 1 | Library | `net10.0` / .NET 10 LTS. Tools subscribe. No CLI host in this project. |
| 1b | Platforms | **Windows, Linux, and macOS are first-class (PR15).** Same public API, with 3-OS CI (`windows-latest`, `ubuntu-latest`, `macos-latest`). |
| 2 | Protocols, not shells | ICMP / DNS / ARP-ND / stack tables / routing APIs / prefix math / MAC / bandwidth math. No process spawn on either OS. |
| 3 | Name Ping | Alias of IcmpEcho for PingIQ. JSONL kind is `icmpEcho`. |
| 4 | Default echo count | **4**. Override `>= 1`, or `0` continuous. |
| 5 | Continuous | Count = 0 until Cancel / token / MaxDuration. See §2.4. |
| 6 | Campaign scheduler | Clock windows + date range + append-only JSONL. In-process. Host stays alive. |
| 7 | Who keeps time | In-process runner. No schtasks, no cron install. |
| 8–10 | Json stats | Recipe `.json`, stats `.jsonl` via Vestigium.Helpers.Json. Append one compact line. |
| 11 | route write | **Print both OS, both families.** Write is Option C. Missing admin / `CAP_NET_ADMIN` → `NetworkRouteDenied`. Never spawn `route` / `ip` / `netsh`. |
| 11b | IPv6 routes | Print required both OS. Write allowed under 11. Default `::/0` is not offered (§34). |
| 12 | Snapshot | Read-only interface snapshot across Windows, Linux, and macOS, with Linux `/sys/class/net` + D-Bus and macOS `SystemConfiguration` enrichment (PR15). |
| 13 | Windows-only | NetBIOS. Not emulated with Samba/`nmblookup`. |
| 14 | Logging | HelperLog audit. APPID Network. |
| 15 | Two JSONL channels | Audit under Vestigium.Logging data dir. Stats under Network campaign dir. |
| 16 | IPv4 and IPv6 | First-class both OS. |
| 17 | Probe | On-box only. |
| 18 | Cross-platform ICMP | Windows `IcmpSendEcho2Ex`/`Icmp6SendEcho2`; Linux `SOCK_DGRAM` ICMP with `IP_RECVERR`/`IPV6_RECVERR` (`MSG_ERRQUEUE`) and raw fallback; macOS `SOCK_DGRAM` ICMP. No `ping(8)` (PR15). |
| 19 | Linux/macOS payload & elevation | Custom Echo buffer or socket refusal reports `PayloadRestricted` or `NeedsElevation` and routes through `INetworkElevationProvider` when attached (PR15). |
| 20 | Subnet calculator | IPv4 **and** IPv6. Shipped. |
| 21 | Classful | A/B/C/D/E is a label from the first IPv4 octet. It never selects the mask. |
| 22 | IPv6 class | `TraditionalClass = None`. |
| 23 | Usable hosts | IPv4 excludes network+broadcast except `/31` (2) and `/32` (1). IPv6 usable = prefix size. |
| 24 | Fit or throw | Parent too small → Reject + throw. List cap `MaxList` default 1024. |
| 25 | OUI live lookup | HTTPS only. Allowlist. No auto-redirect. Body cap 4 KiB. |
| 26 | Test hooks | `NetworkTestHooks` is **internal**. |
| 27 | ICMP duration / interval | See §2.4. |
| 28 | DNS wire peer | UDP accepted only from the queried server IP + port. |
| 29 | Route interface | No guessed IfIndex `1`. Omit or `0` leaves the stack to choose. Never rewrite `0` to `1`. |
| 30 | Campaign paths | Recipe and results must resolve under the campaign root. |
| 31 | HTTP | Never this library except the constrained OUI GET, the short `Confirm` probe, and `ProbeTls` (certificate only, no HTTP). |
| 32 | Share campaigns | Shipped. No password field. |
| 33 | Plotting | Never this library. |
| 34 | Default route | `0.0.0.0/0` and `::/0` write → `NetworkRouteDenied`. |
| 35 | OUI | IEEE registry is not packed. Completeness is `LookupOuiAsync`. |
| 36 | Egress bind | Optional `InterfaceIndex` and `SourceAddress` on echo, trace, DNS, pathping, TcpConnect, UdpProbe, and PMTU. |
| 37 | Trace family | Optional `RouteFamily` on trace and pathping. |
| 38 | Pathping | Discovery and sampling overlap as each hop is discovered; samples within a hop are pipelined on `SampleInterval`; `NetworkProgress` reports each answering hop on completion; `OnHop` and `Hops` stay in hop order; link loss is never a negative gain. |
| 39 | PTR | Optional name on each hop. Miss stays empty. |
| 40 | TCP probe | Third trace probe. Refused connect names the hop. |
| 41 | TcpConnect | One host, one port. No port loop on this door. `ScanPorts` is the only list or range job (decision 75). |
| 42 | Counter sample | One adapter, one duration. Does not bill. Does not plot. |
| 43 | Window duration | `EchoWindow` may carry `Duration`. First limit wins. |
| 44 | PMTU | Largest don't-fragment echo that passed. Timeout is unknown, not smaller. |
| 45 | Neighbor probe | `ProbeNeighbor(address)` is one ARP/ND ask. `GetNeighbors` stays the table. |
| 46 | Bound ICMP | Bind set → bound ICMP path. Bind omitted → BCL `Ping` may stay. Local endpoint must match the pin. |
| 47 | PMTU status | Too-big shrinks. Timeout does not lower the ceiling. |
| 48 | Neighbor resolve | Typed IP Helper row / one ARP line. Not a table filter as the primary path. |
| 49 | Pathping sample protocol | Phase 2 uses the walk protocol and the same bind. |
| 50 | Recipe bind | Recipe writes bind when set. Old recipes open unset. |
| 51 | UdpProbe | One host, one port. Replied, unreachable, or timed out. |
| 52 | ProbeDns | One name, optional server. Answered, refused, or timed out. Not HTTP. |
| 53 | WatchAdapter | One adapter, one duration. Oper-status and speed. No bill. No plot. |
| 54 | Inference only | Results are `Inferred*`. Never a definitive OS or device claim. Always return the evidence list. |
| 55 | Device class enum | `InferredDeviceClass`: `Unknown`, `WindowsHost`, `UnixLikeHost`, `NetworkDevice`, `MobileOrEmbedded`, `PrinterOrAppliance`. |
| 56 | Vendor enum | `InferredVendor`: `Unknown`, `Cisco`, `Juniper`, `Arista`, `PaloAlto`, `Fortinet`, `Other`. |
| 57 | Scoring is pure | A function that consumes evidence and returns class, vendor, confidence, and the evidence used. No I/O inside the scorer. |
| 58 | No CIDR sweep | `ScanPorts` is the only sweep. It does not expand a CIDR. The calculator stays a separate door. |
| 59 | Banner read | Optional short read after a successful TCP connect. Cap the length. Cap the time. Do not speak a protocol conversation. Off by default. The library never logs the text (decision 95). |
| 60 | TCP MSS | On a successful `TcpConnect`, capture MSS when the stack exposes it. Miss stays null. Status unchanged. |
| 61 | TTL summary | Thin helper over existing ICMP replies: min/max/mode observed TTL and an **estimated** hop count. Does not probe. Does not call `IcmpTrace` / `Trace`. |
| 62 | SNMP sysDescr | Optional one-shot UDP Get of `1.3.6.1.2.1.1.1.0`. Community is a caller parameter and is never logged. No walk. No set. No other OIDs. |
| 63 | OUI reuse | Scoring may consume an existing OUI lookup result when the caller already has a MAC. This path does not call `ProbeNeighbor` or `GetNeighbors` and does not obtain a MAC. |
| 64 | Local adapter MTU | `NetworkAdapter.Mtu` is the local interface MTU. Remote frame size is `PathMtu`. `GetEgressAsync` reports the family-specific adapter MTU. On Windows, the loopback interface reports an MTU of 4,294,967,295 (`0xFFFFFFFF`), which .NET reads as `-1`. `GetEgressAsync` returns `null` for `Mtu` and `MaxPayload`, and `PathMtu` keeps the previous limits, as it does for any unknown adapter MTU. Linux and macOS return their reported loopback MTUs. |
| 65 | Sweep is a job | `NetworkHelper.ScanPorts` takes hosts and a `PortSet` and returns `NetworkJob<PortScanResult>`. Progress is `IProgress<NetworkProgress>`. |
| 66 | Hosts are supplied | One host, or a small explicit list. No CIDR. No subnet expansion inside the job. |
| 67 | Ports are supplied | Explicit list, begin–end range, or a named well-known set. Cap is 1024. Over the cap throws. |
| 68 | Concurrency | Caller sets a parallelism cap. Default is 16. Max is 64. |
| 69 | Rate and timing | Per-host delay and an overall timeout. Defaults are polite. |
| 70 | Host discovery | Optional. ICMP, or a TCP probe when `DiscoverPort` is set. Off by default. Misses are skipped and recorded. |
| 71 | Rollup | One result: per host, open TCP, open UDP, catalog name, MSS, banner, optional inference, optional MAC. |
| 72 | Service confirmation | Optional short HTTP probe on known clear-text ports. Off by default. No TLS conversation. |
| 73 | UDP payloads | Optional known payload for DNS (53) and NTP (123). Empty remains the default. One datagram. |
| 74 | SYN scan | Out. No raw sockets. No half-open. Connect scan only. Half-open lives in `Vestigium.Helpers.Network.RawSocket`. |
| 75 | Decision 41 amended | Single-port `TcpConnect` / `UdpProbe` stay. `ScanPorts` is the only place a list or range is allowed. |
| 76 | Progress has a total | `NetworkProgress.Sent` is the expected probe count after discovery. `Received` is finished. |
| 77 | Open-only hits | `PortScanOptions.OpenOnly` drops closed, timed-out, and error hits. Default false. |
| 78 | Banner on the scan | `PortScanOptions.ReadBanner` passes through to `TcpConnect`. Off by default. `Confirm` stays a separate flag. |
| 79 | Lab port sets | `WellKnown` gains `windows`, `printers`, and `databases`. Cap 1024. |
| 80 | Host list is a separate door | `NetworkHelper.HostsFromPrefix` returns a capped host list. IPv4 usable hosts. IPv6 hosts. Cap 1024. It does not scan. `ScanPorts` still does not expand a CIDR. |
| 81 | Rollup text | `PortScanCsv.Write` turns a `PortScanResult` into CSV text. No file write. |
| 82 | SYN still out | Decision 74 stands. |
| 83 | Decision 41 stands | `TcpConnect` and `UdpProbe` stay one host, one port. |
| 84 | Flat open row | `PortScanOpenRow` is host, port, transport, service, MSS, banner, elapsed. |
| 85 | Rows is the door | `PortScanCsv.Rows` returns `IReadOnlyList<PortScanOpenRow>`. Pure. No I/O. |
| 86 | CSV stays | `PortScanCsv.Write` writes the same rows. Banner stays quoted. No file write. |
| 87 | Nested rows stay | `PortScanHostRow` answers what is open on this box. Optional `Mac` when `ResolveMac` is set. |
| 88 | Open ports only | Rows come from open TCP and open UDP. Closed and timed-out are not in the list. |
| 89 | Stamp 2.1.1 | README, Guide, and Design say **2.1.1**. `2.1.0` is the PR13a line. |
| 90 | Platform attributes | Windows-only Registry and macOS-unsupported calls are marked. |
| 91 | Opt-in MAC | `PortScanOptions.ResolveMac` asks `ProbeNeighbor` per live host. Default false. Miss stays null. Inference still does not obtain a MAC. |
| 92 | IPv6 host list | Decision 80 is both families. Same cap. Over the cap throws. No scan. |
| 93 | TLS certificate probe | `ProbeTls` returns subject, issuer, expiry, and protocol. One handshake. No HTTP. Not on the scan by default. |
| 94 | JSON of a scan | `PortScanJson.Write` returns text. Pure. No file. Banner is a field, not a log line. |
| 95 | Banner is not logged | The library never writes a banner to the audit log. The result still carries it. The host may show or save it. |

---

## 2.4 ICMP duration and interval

| Job | Duration | Interval | `AllowBurst` |
|---|---|---|---|
| `Count >= 1` | Ends on count | `0` allowed | Not required |
| `Count == 0`, duration ≤ 1 min | Required or default 60 s | ≥ 200 ms | May go faster |
| `Count == 0`, duration > 1 min up to 24 h | Required | ≥ 1 s | Rejected |

---

## 12. Non-goals

Spawn CLI tools. Install cron/schtasks/systemd. HTTP reachability client beyond the short confirm probe. Packet capture. Default-route write. Plotting. CIDR expansion inside the scanner. SYN or half-open scan in this package. Actual hop walk from the inference path. Neighbor or MAC resolution from the inference path. SNMP walk or set. OS fingerprinting. Hard OS or vendor detection.

---

## 13. Roadmap

| Version | Item |
|---|---|
| PR09 | Package 1.1.0 — **shipped** |
| PR10 / PR10b | Package 1.2.0 — **shipped** |
| PR11 | Package 1.7.0 — **shipped** |
| PR12 | Package 2.0.0 — **shipped**. Sweep, rollup, discovery, confirm, known UDP. |
| PR13 | Lab doors on 2.0.0. Progress total, `OpenOnly`, `ReadBanner`, lab sets, `HostsFromPrefix`, CSV. |
| PR13a | Flat open row. `Rows` is the grid door. `Write` uses those rows. Package 2.1.0. |
| PR14 | Opt-in MAC, IPv6 host list, `ProbeTls`, JSON, banner never logged. Package 2.1.1 — **shipped**. |
| PR15 | Cross-platform diagnostics gaps (Windows, Linux, macOS), streaming trace, PMTU `Mtu` & bounds, subnet VLSM/paging/PTR, DNS concurrency/egress, 3-OS connections/stats/routes/neighbors, full `ProbeTls` chain/cipher/name-match, async `ProbeNeighbor`, DHCP/DNS cache actions, `INetworkElevationProvider`, 3-OS CI. Package 2.2.0 — **shipped**. |
| PR16 | Path MTU search control and refusal origin: public `GetEgressAsync`, optional `LimitToAdapterMtu` and `StartWithMaxPayload`, `PathMtuTooBigOrigin` (`Local`/`Path`/`Unknown`), responder address & detail, Windows 11009 heuristic, Elevated forwarding & shared budget. Package 2.3.0 (with `Vestigium.Helpers.Network.Elevated` 1.1.0). |
| PR17 | Parallel pathping and elevated forwarding: `PathpingOptions.ParallelHops` (1-30, default 10) for discovery and sampling, ordered hop reports, and whole path ping forwarding to the elevated helper. Package 2.4.0 (with `Vestigium.Helpers.Network.Elevated` 1.2.0). |
| PR18 | Pipelined pathping sampling: samples within a hop sent on `SampleInterval` without waiting for earlier replies, sampling starts during discovery, completion-order `NetworkProgress`, raw-socket `(id, seq)` collision serialization, and event-based non-blocking Windows ICMP (`IcmpSendEcho2Ex` / `Icmp6SendEcho2`). Package 2.5.0 (with `Vestigium.Helpers.Network.Elevated` 1.3.0). |
| PR19 | Pathping per-sample data (`SampleDetails`), 1,000 samples/hop with fractional intervals, answering-hop link loss (`LinkLossPercent` breaking change to `double?`, `NoDirectReply`, `RateLimitSuspected`), phase timings (`DiscoveryElapsed`, `SamplingElapsed`, `TotalElapsed`, `SampleSpan`), minimum 1 ms interval for multiple samples (replaces PR17 zero allowance), defaults 100 samples every 10 ms, and `NetworkHelper.IcmpEchoSeries` (paced non-blocking pings to one target, up to 10,000 echoes, >= 1 ms interval, live callbacks, timings, cancellation, `MaxDuration`). `Vestigium.Helpers.Network` 2.6.0 with `Vestigium.Helpers.Network.Elevated` 1.4.0. |
| PR20 | TCP and UDP statistics per counter (`NullableCounters`), Linux fallback to `/proc/net/snmp` and `/proc/net/snmp6`, and macOS per-counter handling; pathping sampling starts when the first discovery probe finds an address, reverse DNS runs separately with a 1,500 ms limit, and per-hop and per-sample timings are recorded. `Vestigium.Helpers.Network` 2.7.0 with `Vestigium.Helpers.Network.Elevated` 1.5.0 — **completed** on 1 January 2027. PR20.08 (publishing both packages with vNugetPub) is done by the user. PR20.09–PR20.11 follow in Vestigium.Suite. |
| PR21 | Connection rows read directly with their own owners on Windows, Linux and macOS; duplicate system rows preserved; UDP state empty; `TcpConnectionState` and `OwnerStatus`; listening filter returns TCP listening ports and UDP ports with no remote endpoint; connected UDP remote endpoints on macOS. `Vestigium.Helpers.Network` 2.8.0 with `Vestigium.Helpers.Network.Elevated` 1.6.0 — **completed** on 1 January 2027. PR21.09 (publishing both packages with vNugetPub) is done by the user. PR21.10–PR21.11 follow in Vestigium.Suite. |
| PR22 | Route effective metric, interface metric, interface status, interface addresses and on-link flag; `ActiveOnly` keeps routes whose interface is up and defaults to false. `Vestigium.Helpers.Network` 2.9.0 with `Vestigium.Helpers.Network.Elevated` 1.7.0 — **completed** on 1 January 2027. PR22.09 (publishing both packages with vNugetPub) is done by the user. PR22.10–PR22.18 follow in Vestigium.Suite. |
| PR23 | Unknown or unreadable adapter link speeds return `null` on Linux, Windows and macOS; adapter watch samples use `0` for an unknown speed; fixes the NetworkJob progress race (BL-003) and the CA1416 warning in `CounterSampleEngine.cs` (BL-004), and fixes five intermittent failures before publishing. `Vestigium.Helpers.Network` 2.10.0; `Vestigium.Helpers.Network.Elevated` stays 1.7.0 — **completed** on 1 January 2027. PR23.07 (publishing `Vestigium.Helpers.Network` 2.10.0 with vNugetPub) is done by the user. PR23.08 follows in Vestigium.Suite. |
| PR24 | Accurate Action Support and Adapter Inventory: `GetActionSupport` returns the DHCP and DNS actions the operating system and its running services actually support, whether or not an elevation provider is attached; unsupported actions return `NotSupported` before privilege routing; fixes Windows adapter inventory and DNS cache listing, adds `DhcpInfo.LeaseRenewed` from the Windows registry `LeaseObtainedTime`, keeps `DhcpInfo.LeaseExpires` from `LeaseTerminatesTime`, and adds the remaining `ipconfig /all` fields except the original lease acquisition; the ipconfig-equivalent Lease obtained (BL-027) and Last reboot (BL-028) are in the central backlog. Proposed `Vestigium.Helpers.Network` 2.11.0; `Vestigium.Helpers.Network.Elevated` stays 1.7.0 — **active** (documentation). |
| PR25 | IpConfig Adapter List, DHCP Server and NetBIOS: on Windows, `IpConfigView` excludes loopback, NDIS filter interfaces, interfaces not bound to IP and inactive transition tunnels, and keeps disconnected adapters; `DhcpInfo.Server` falls back to `GetAdaptersAddresses` and the registry; `NetbiosOverTcp` reports the effective Enabled or Disabled state. Proposed `Vestigium.Helpers.Network` 2.12.0; `Vestigium.Helpers.Network.Elevated` stays 1.7.0 — **active** (documentation). |
| later | Scheduler package |

---

## 15. Acceptance

PR01–PR14 stand. PR15 amends decisions 1b, 12, 18, 19, 44, 46, 47, 48, 52, 80, 89, 92, and 93 and adds decisions 96–105 (3-OS support, streaming trace, PMTU `Mtu` & limits, subnet paging/`LimitToRequested`/`NetworkCount`/`PtrZones`, DNS concurrency/egress/ServFail, 3-OS connection owners/stats/routes/neighbors, full `ProbeTls` inspection, cancellable `ProbeNeighborAsync`, DHCP/DNS cache actions, and `INetworkElevationProvider`). PR16 adds decisions 106–109 (`GetEgressAsync` family-specific adapter MTU lookup, opt-in `LimitToAdapterMtu` and `StartWithMaxPayload`, `PathMtuTooBigOrigin` with Windows 11009 heuristic, and shared caller/helper budget on elevated `PathMtu`). PR17 adds decisions 110-112 (`PathpingOptions.ParallelHops` defaults to 10 and samples different hops concurrently, the whole path ping is forwarded as one `Pathping` operation when Linux refuses ICMP and the helper is enabled, and an internal elevation test override treats the process as not elevated). PR18 adds pipelined per-hop sampling on `SampleInterval`, discovery/sampling overlap, completion-order `NetworkProgress` (`Sent` = finished answering hops, `Received` = known answering hops), raw-socket `(id, seq)` collision serialization, and event-based non-blocking Windows ICMP (`IcmpSendEcho2Ex` / `Icmp6SendEcho2`) via `IIcmpTransport.SendSampleAsync`. Decision 74 (no SYN) and Decision 58 (no CIDR inside the scan) stay.

## Document control

| Version | Date | Change |
|---|---|---|
| 1.6 + PR09-11 | 24 Sep 2026 | PR09 doors. Package 1.1.0. |
| 1.6 + PR10-09 | 24 Sep 2026 | PR10 doors. Package 1.2.0. |
| 1.6 + PR10b-04 | 24 Sep 2026 | Restored decisions 1–45. Kept 46–53. |
| 1.6 + PR11-07 | 28 Oct 2026 | PR11 doors. Decisions 54–64. Decision 41 locked. Package 1.7.0. |
| 1.6 + PR12-07 | 31 Oct 2026 | PR12 doors. Decisions 65–75. Decision 41 amended only for `ScanPorts`. No SYN. Package 2.0.0. |
| 1.6 + PR13-07 | 31 Oct 2026 | PR13 doors. Decisions 76–83. |
| 1.6 + PR13A-03 | 31 Oct 2026 | PR13a doors. Decisions 84–88. Flat open row. |
| 1.6 + PR14-08 | 31 Oct 2026 | PR14 doors. Decisions 89–95. Stamp 2.1.0. Opt-in MAC. IPv6 hosts. `ProbeTls`. JSON. Banner never logged. |
| 1.6 + PR14-09 | 31 Oct 2026 | Stamp package 2.1.1. PR14 shipped. |
| 1.6 + PR15-01 | 30 Dec 2026 | PR15 cross-platform diagnostics gaps, elevation provider, DHCP/DNS actions, 3-OS CI. Stamp package 2.2.0. |
| 1.6 + PR16-01 | 30 Dec 2026 | PR16 egress lookup, adapter MTU cap, largest-size-first PMTU, refusal origin, Windows 11009 heuristic, elevated forwarding. Stamp package 2.3.0. |
| 1.6 + PR17-01 | 31 Dec 2026 | PR17 parallel pathping, whole path ping forwarding, and internal elevation test override. Stamp package 2.4.0. |
| 1.6 + PR18-01 | 31 Dec 2026 | PR18 pipelined per-hop pathping sampling, discovery/sampling overlap, completion-order progress, raw-socket sequence collision gate, and event-based non-blocking Windows ICMP. Stamp package 2.5.0. |

---

## PR20 — Protocol Statistics and Pathping Sampling Start

`Vestigium.Helpers.Network` 2.7.0, with `Vestigium.Helpers.Network.Elevated` 1.5.0.

- TCP and UDP snapshots add `NullableCounters`. A `null` counter was not provided. The existing `long` counters stay, and a missing counter is 0 there.
- On Linux, unsupported TCP and UDP counters are read from `/proc/net/snmp` and `/proc/net/snmp6`. One unsupported counter does not remove the snapshot.
- On macOS, .NET provides the exposed TCP and UDP counters except TCP `ResetConnections`, which is `null`. No sysctl or `netstat -s` fallback.
- Windows statistics values are unchanged.
- Path ping starts sampling a hop when the first discovery probe finds its address. Remaining discovery probes and reverse DNS run separately. A reverse lookup is limited to 1,500 ms with `WaitAsync`.
- `PathpingHop` adds `DiscoveryElapsed`, `LookupElapsed`, `SamplingStarted` and `SamplingElapsed`. `PathpingSample` adds `CompletedOffsetMs`.


---

## PR21 — Connection Owners and UDP States

`Vestigium.Helpers.Network` 2.8.0, with `Vestigium.Helpers.Network.Elevated` 1.6.0.

- `GetConnections` reads each row directly from Windows (`GetExtendedTcpTable` / `GetExtendedUdpTable`), Linux (`/proc/net/{tcp,tcp6,udp,udp6}` with per-socket inode lookup), and macOS (`sysctl net.inet.{tcp,udp}.pcblist_n` with narrow `libproc` enrichment/fallback), preserving repeated system rows and each row's own owner.
- UDP rows return `State = null` and `TcpConnectionState = null`. TCP rows keep .NET state names in `State` and expose the computed `TcpConnectionState`.
- `OwnerStatus` (`ConnectionOwnerStatus`) distinguishes `Identified`, `NoOwner` (Windows PID 0, Linux inode 0, macOS TimeWait/Closed with no PID), `Hidden`, and `Unknown`. No-owner rows never set `OwnerHidden` or trigger elevation.
- `ListeningOnly` returns TCP listening rows and UDP rows with no remote endpoint; combine with `Protocol = TransportProtocol.Tcp` for TCP only.
- Connected UDP remote endpoints are populated on Linux and macOS; Windows leaves them `null` because its documented tables do not expose them.

## PR22 — Route Metrics and Interface Status

`Vestigium.Helpers.Network` 2.9.0, with `Vestigium.Helpers.Network.Elevated` 1.7.0.

- `NetworkRoute` adds init-only `RouteMetric`, `InterfaceMetric`, `EffectiveMetric`, `InterfaceStatus` (`RouteInterfaceStatus`), `InterfaceAddress`, `InterfaceAddresses`, and `IsOnLink`. `Metric` stays unchanged and default `GetRoutes` results stay unchanged.
- `NetworkRouteQuery` adds `ActiveOnly = false` as its last positional parameter. When true, it keeps `Up` and `Unknown` routes and excludes `Down`.
- Windows reads `MIB_IPINTERFACE_ROW.Metric` via `GetIpInterfaceEntry` per family and interface (cached per call) and computes `EffectiveMetric = RouteMetric + InterfaceMetric`, or `null` for both if unreadable. Status comes from adapter `OperationalStatus`.
- Linux and macOS have no separate interface metric, so `InterfaceMetric` is `null` and `EffectiveMetric` equals `RouteMetric`. Status comes from interface flags (`IFF_UP` and `IFF_RUNNING`) via `getifaddrs`; Linux netlink also honors `RTA_PREFSRC` for `InterfaceAddress` and `RTNH_F_LINKDOWN` for `Down`. macOS sets `IsOnLink` from `(rtm_flags & RTF_GATEWAY) == 0`.

## PR23 — Unknown Link Speed, Progress Race, CA1416 and Intermittent Failures

Package 2.10.0, with Vestigium.Helpers.Network.Elevated 1.7.0.

- On Linux, the library reads /sys/class/net/<interface>/speed, which is in Mbps, and multiplies it by 1,000,000 to get bits per second. It does not fall back to NetworkInterface.Speed.
- The Linux result is null for -1, zero or other negative values, 4294967295, empty or invalid text, values that overflow when converted to bits per second, and missing or unreadable files, including permission errors.
- On Windows and macOS, the library keeps NetworkInterface.Speed, which is already in bits per second, when it is positive. Zero, negative values and read errors give null.
- A valid positive speed is preserved whether the adapter is connected, disconnected or virtual, including loopback. One unreadable interface does not fail the whole adapter list.
- NetworkHelper.GetAdapters, NetworkHelper.GetWorkstation and DHCP adapter lookups return NetworkAdapter.SpeedBitsPerSecond as long?, with null for an unknown speed. NetworkHelper.WatchAdapter uses the same reader and returns AdapterWatchSample.SpeedBitsPerSecond as long, with 0 for an unknown speed.
- Counter samples read outgoing discards only when OperatingSystem.IsWindows() or OperatingSystem.IsLinux(), and return 0 on macOS and other systems. This removes the CA1416 compiler warning without suppressing it.
- Each NetworkJob ProgressChanged callback receives its own NetworkProgress snapshot. A later report does not change an earlier callback argument. Callbacks are delivered on the reporting thread, one at a time, and finish before RunAsync returns. NetworkJob.Progress remains the shared latest progress object.
- Reading link speed needs no administrator rights and starts no process. Existing public members keep their names, types and positions.
- Elevated pathping sample progress stays in completion order. The helper does not reorder `PathpingHop` frames into hop order.
- The internal test hook `NetworkTestHooks.ProcRoot` is local to the current asynchronous flow, so parallel tests do not replace each other's Linux table fixtures.
- The echo-series limiter still allows at most 1,000 sends in any period shorter than 1 second. The internal slot hook is for tests and does not change the limit.
- If the caller cancels a path ping while it is waiting for a blocked reverse-DNS lookup, the result status is Cancelled.


## PR24 — Accurate Action Support and Adapter Inventory

Package 2.11.0, with Vestigium.Helpers.Network.Elevated 1.7.0.

- `NetworkHelper.GetActionSupport()` returns the DHCP and DNS actions that the operating system and its running services support. Attaching, enabling or disabling an elevation provider does not change the result, because elevation only supplies rights.
- On Windows, all five actions are supported. On Linux, release and renew are supported when NetworkManager or systemd-networkd owns its D-Bus name; flush is supported when systemd-resolved owns its name; DNS cache listing is supported when systemd-resolved is present and `/run/systemd/resolve/io.systemd.Resolve.Monitor` exists; register DNS is not supported. On macOS, release is supported when `/usr/sbin/ipconfig` exists; renew and flush are supported; cache listing and register DNS are not supported.
- An unsupported action returns `NotSupported` with the same reason as `GetActionSupport()`, before privilege routing.
- On Windows, when the adapter registry has no `InterfaceMetric`, `Ipv4Metric` is the effective metric from `MIB_IPINTERFACE_ROW.Metric` via `GetIpInterfaceEntry`.
- `DhcpInfo.LeaseRenewed` is the start of the current DHCP lease period. On Windows it is the registry `LeaseObtainedTime`. `DhcpInfo.LeaseExpires` stays the registry `LeaseTerminatesTime`. The existing `DhcpInfo.LeaseObtained` is retained for compatibility and, on Windows, has the same value as `LeaseRenewed`. It is not the first-acquisition time that `ipconfig /all` shows as Lease Obtained. That time is not exposed (BL-027). Last reboot is BL-028. PR24 does not call `GetAdaptersInfo`.
- `NetworkAdapterQuery.IpConfigView` defaults to `false`. When `true`, Windows hides NDIS filter interfaces, WAN Miniports, the kernel debug adapter and other hidden interfaces, and keeps loopback and disconnected adapters. Linux and macOS lists are unchanged.
- Windows DNS cache listing and persistent routes use the WMI namespace `\\.\root\StandardCimv2`.
- `WorkstationNetwork.NodeType` and `WorkstationNetwork.WinsProxyEnabled`, and `NetworkAdapter.DnsSuffixSearchList`, are read from the Windows registry. Node type and WINS proxy are `null` outside Windows.

## PR25 — IpConfig Adapter List, DHCP Server and NetBIOS

Package 2.12.0, with Vestigium.Helpers.Network.Elevated 1.7.0.

- `NetworkAdapterQuery.IpConfigView` defaults to `false`. When `true` on Windows, an adapter is hidden when any of these is true: it is loopback (`IF_TYPE_SOFTWARE_LOOPBACK`, or `NetworkInterfaceType.Loopback` when the native row is unavailable); `MIB_IF_ROW2` marks it as a filter interface; the existing PR24 registry exclusions apply (`NCF_HIDDEN`, `NCF_FILTER`, `kdnic`, or a WAN Miniport component); it is absent from the default `GetAdaptersAddresses` list; or it is an inactive transition tunnel (type 131, tunnel type 6to4, ISATAP, Teredo or IP-HTTPS, and not operationally up). Disconnected physical and virtual adapters stay. If one native call fails, the remaining rules still apply. The default query is unchanged and still returns loopback, so callers such as vRoute still see it. Linux and macOS lists are unchanged. This supersedes the PR24 sentence that `IpConfigView` keeps loopback.
- On Windows, `DhcpInfo.Server` uses the first usable IPv4 address from .NET, then `GetAdaptersAddresses` `Dhcpv4Server`, then the registry `DhcpServer`. The fallbacks run only when DHCP is not disabled. The registry value is used only when the interface is up, `EnableDHCP` is 1, and `DhcpIPAddress` equals a current IPv4 unicast address and is not in 169.254.0.0/16. The gateway and DNS servers are never substituted.
- On Windows, `NetbiosOverTcp` is the effective state. The native flag `IP_ADAPTER_NETBIOS_OVER_TCPIP_ENABLED` is used first, preferring the all-interfaces `GetAdaptersAddresses` entry and otherwise the default list. A clear flag is Disabled. The registry rule is the fallback when the flag is unavailable. `NetbiosOverTcp.Default` remains for compatibility and is no longer returned by the Windows reader.

## Revision History

Initial monorepo release. Add a row when this document changes. Do not bump the revision until the change is accepted.

| Revision | Date | Author | Description |
|---|---|---|---|
| 1a | 11 Nov 2026 | Nathaniel Wilkinson | Initial monorepo release. Carried forward from the prior library contract. |
| 1b | 30 Dec 2026 | Nathaniel Wilkinson | Updated for PR15 (2.2.0): Windows, Linux, and macOS first-class support, new diagnostics APIs, DHCP/DNS actions, and `INetworkElevationProvider`. |
| 1c | 30 Dec 2026 | Nathaniel Wilkinson | Updated for PR16 (2.3.0): `GetEgressAsync`, adapter MTU limit, largest-size-first path MTU search, refusal origin, and elevated forwarding. |
| 1d | 31 Dec 2026 | Nathaniel Wilkinson | Updated for PR17 (2.4.0): parallel pathping hops, whole path ping forwarding, and the internal elevation test override. |
| 1e | 31 Dec 2026 | Nathaniel Wilkinson | Updated for PR18 (2.5.0): pipelined per-hop pathping sampling, discovery/sampling overlap, completion-order progress, raw-socket sequence gate, and event-based non-blocking Windows ICMP. |
| 1f | 31 Dec 2026 | Nathaniel Wilkinson | Updated for PR19 (2.6.0): pathping samples, nullable link loss, hop statuses, phase timings, 1 ms minimum interval, 100/10 ms defaults, and `NetworkHelper.IcmpEchoSeries`. |
| 1g | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR20 (2.7.0): nullable TCP and UDP counters, Linux and macOS statistics, early pathping sampling, bounded reverse DNS, and per-hop and per-sample timings. |
| 1h | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR21 (2.8.0): direct per-row connection readers on Windows, Linux and macOS, duplicate preservation, empty UDP states, `TcpConnectionState`, `OwnerStatus`, and updated `ListeningOnly` filtering. |
| 1i | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR22 (2.9.0): `RouteMetric`, `InterfaceMetric`, `EffectiveMetric`, `RouteInterfaceStatus`, `InterfaceAddress`, `InterfaceAddresses`, `IsOnLink`, and `NetworkRouteQuery.ActiveOnly`. |
| 1j | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR23 (2.10.0): unknown or unreadable adapter link speeds, adapter watch speeds, the NetworkJob progress race, the CA1416 fix in CounterSampleEngine, and five intermittent failures fixed before publishing. |
| 1k | 1 Jan 2027 | Nathaniel Wilkinson | Updated for PR24 (2.11.0): platform action support independent of elevation, the Windows adapter metric, registry lease renewal and expiration, the ipconfig adapter view, the StandardCimv2 WMI namespace, and the node type, WINS proxy and DNS suffix search list. |
| 1l | 2 Jan 2027 | Nathaniel Wilkinson | Updated for PR25 (2.12.0): the Windows IpConfigView exclusions, including loopback, the DHCP server fallbacks, and the effective NetBIOS state. |
