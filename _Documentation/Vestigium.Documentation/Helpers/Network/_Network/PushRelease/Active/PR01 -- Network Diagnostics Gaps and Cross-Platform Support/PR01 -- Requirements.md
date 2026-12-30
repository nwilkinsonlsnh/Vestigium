# PR01 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Draft
**Release:** PR01 — Network Diagnostics Gaps and Cross-Platform Support
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR01 fills the gaps that the network tools of Vestigium-CLI 1.4.0 need, and makes every API those tools call work on Windows, Linux and macOS. The tools call this library and do not work around it. The result is published to NuGet as `Vestigium.Helpers.Network` 2.2.0.

This is part 01 of the ten slices of the Vestigium-CLI 1.4.0 release. The other nine are in `nwilkinsonlsnh/Vestigium.Suite`.

| Part | Slice | Project | Description |
|---|---|---|---|
| 01 | Helpers.Network PR01 | `Vestigium.Helpers.Network` (Vestigium repo) | Network Diagnostics Gaps and Cross-Platform Support. Fixes every library gap the tools need on Windows, Linux and macOS, and publishes 2.2.0 to NuGet. |
| 02 | Console PR06 | Vestigium console | Tool Modules, Prompt Modes, and Shared Export. Moves the Suite to `Vestigium.Helpers.Network` 2.2.0 and adds tool modules, the `vestigium#` prompt, direct mode switching, aliases and the shared `--export`. |
| 03 | IpCalc PR01 | vIpCalc | Subnet Calculator and Planner. |
| 04 | Dns PR01 | vDns | DNS Lookup and Server Probe. |
| 05 | Trace PR01 | vTrace | Traceroute and Path MTU. |
| 06 | PathPing PR01 | vPathPing | Per-Hop Loss and Latency. |
| 07 | Netstat PR01 | vNetstat | Connections and Protocol Statistics. |
| 08 | Route PR01 | vRoute | Read-Only Route Table. |
| 09 | Tls PR01 | vTls | TLS Certificate and Connection Check. |
| 10 | Arp PR01 | vArp | Neighbor Table and Vestigium-CLI Release. Releases Vestigium-CLI 1.4.0. |

Done means:

- Every gap in section 2 is fixed in `Vestigium.Helpers.Network`.
- The APIs used by vPing, vIpCalc, vDns, vTrace, vPathPing, vNetstat, vRoute, vTls and vArp behave the same on Windows, Linux and macOS.
- The cross-platform tests pass on all three systems.
- `Vestigium.Helpers.Network` 2.2.0 is on NuGet.

## 2. Motivation

The Vestigium-CLI network tools need fields and platform support that 2.1.1 does not have. The library is where the network protocol handlers live, so the fixes belong here and serve every later caller.

| API | Platform | Gap in 2.1.1 | Fixed by |
|---|---|---|---|
| `EgressBind` (`InterfaceIndex`, `SourceAddress`) | All | macOS is given the Linux `SO_BINDTODEVICE` option. Windows sends `IPV6_UNICAST_IF` in network byte order. Older Linux kernels need `CAP_NET_RAW` for `SO_BINDTODEVICE`. | R-03 |
| `IcmpEcho` / `Ping` | Windows | A bound echo falls back to a raw socket, which needs administrator rights. | R-04 |
| `IcmpEcho` / `Ping` | Linux, macOS | Without raw-socket rights, .NET `Ping` can fall back to the system `ping` and drop the payload. The bound Linux datagram path rejects replies because the kernel rewrites the ICMP identifier, and it does not read ICMP errors. | R-05, R-06 |
| `IcmpEcho` / `Ping` | All | No address-family option. | R-08 |
| `PlanByHosts`, `PlanByNetworks` | All | `Unused` is always empty. | R-09 |
| `PackVlsm` | All | Alignment gaps left by in-order packing are not in `Unused`. | R-10 |
| `HostsFromPrefix` | All | Throws above 1024 hosts. | R-11 |
| `DescribePrefix` | All | `PtrHint` only for an IPv4 `/24`. Non-contiguous masks are cut silently. IPv6 mask fields are null. | R-12 to R-15 |
| `LookupAsync` | All | `InterfaceIndex` and `SourceAddress` are ignored. A TCP timeout escapes as a cancellation. SOA returns only the primary server. | R-16, R-18, R-19 |
| `GetOsDnsServers` | Linux, macOS | Loopback resolvers such as `127.0.0.53` are dropped, and the resolver configuration is not read when adapters report none. | R-17 |
| `LookupManyAsync` | All | Names are looked up one after another. | R-20 |
| `ProbeDns` | All | `ServFail`, `Failed`, `FormErr` and `NotImp` are reported as `Answered`. | R-21 |
| `Trace` | All | Hops arrive only at the end. Reverse lookups cannot be turned off. ICMP probes ignore `SourceAddress` and `InterfaceIndex`. `ResolvedAddress` is null for a host name. The caller's `Protocol` is overwritten. | R-22 to R-25 |
| `Trace` (UDP, TCP) | All | Intermediate hops are not seen, because ICMP errors are not read. | R-26 |
| `PathMtu` | All | Returns only the payload. No family, time limit or probe limit. Any unreachable reply counts as too big, and a payload-restricted reply counts as passed. IPv6 does not prevent fragmentation. | R-27 to R-31 |
| `Pathping` | All | Results only at the end. No `Protocol` or reverse-lookup option. 10 probes per hop at most. UDP and TCP sampling probes the hop directly and counts unsent samples after cancellation. | R-32 to R-35 |
| `GetConnections` | Windows | Owners only from the IPv4 tables, matched by ports alone. | R-36 |
| `GetConnections` | Linux, macOS | No process owners. | R-37, R-38 |
| `GetConnections` | All | Filters only by protocol and state. UDP endpoints are reported as `Listen`. | R-39 |
| `GetStatistics` | All | Only TCP and UDP. On Linux and macOS the IPv6 counters are often missing or shared. | R-40, R-41 |
| `GetRoutes` | All | Filters only by family. | R-42 |
| `GetRoutes` | Windows | `IsPersistent` is true for every `netmgmt` route. | R-43 |
| `GetRoutes` | Linux | No `InterfaceIndex`, `Protocol` is always `kernel`, `IsPersistent` is always false. | R-44 |
| `GetRoutes` | macOS | No routes. | R-45 |
| `ProbeTls` | All | No `NotBefore`, chain, name match, cipher, validation status or resolved address. An unresolved name is reported as `TimedOut`. | R-48 to R-53 |
| `GetNeighbors` | Windows | IPv6 states are mapped one off. IPv4 uses the older table. | R-54 |
| `GetNeighbors` | Linux | Only IPv4, with no interface index and a coarse state. | R-55 |
| `GetNeighbors` | macOS | No neighbors. | R-56 |
| `ProbeNeighbor` | All | Synchronous, cannot be cancelled, and reads the table again at once after the nudge. | R-58, R-59 |
| `ProbeNeighbor` | Windows | The `MIB_IPNET_ROW2` layout in `NeighborResolve` is wrong. | R-58 |
| `ProbeNeighbor` | Linux, macOS | Only IPv4 on Linux, nothing on macOS. | R-58 |
| `GetAdapters` | Linux, macOS | IPv6-only adapters have no index. DHCP and metric fields are Windows-only. | R-60 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4. New fields on existing records are `init` properties, so existing constructors and deconstructions keep working.

### 3.1 Platforms, Egress and ICMP

| ID | Requirement |
|---|---|
| R-01 | Windows, Linux and macOS are first-class for every API in this slice. This amends locked decision 1b. One internal platform switch chooses the Windows, Linux or macOS reader. An unknown system returns an empty table. |
| R-02 | The library still starts no processes. It reads operating-system tables through native calls and kernel files, as locked decision 2 requires (Q-03). |
| R-03 | `EgressBind` pins an interface on every system: `IP_UNICAST_IF` in network byte order and `IPV6_UNICAST_IF` in host byte order on Windows; `SO_BINDTODEVICE` on Linux, falling back to binding the adapter's address of the same family when that is refused; `IP_BOUND_IF` and `IPV6_BOUND_IF` on macOS. |
| R-04 | On Windows, bound and unbound ICMP echo uses `IcmpSendEcho2Ex` and `Icmp6SendEcho2`, which need no administrator rights. This amends locked decision 46. |
| R-05 | On Linux, ICMP echo uses an unprivileged datagram ICMP socket with `IP_RECVERR` or `IPV6_RECVERR`. Replies are matched by sequence number, and time-exceeded, unreachable and too-big errors are read from the error queue with the address of the sender. A raw socket is used only when the datagram socket is refused and the process has the right to open one. |
| R-06 | On macOS, ICMP echo uses an unprivileged datagram ICMP socket, which also receives time-exceeded and unreachable messages. Replies are matched to the request by identifier and sequence. |
| R-07 | When no ICMP socket can be opened, the reply is `ProtocolForbidden` with a `Detail` that names the missing right. The library does not run the system `ping`. `PayloadRestricted` remains only for a platform that refuses a custom payload. |
| R-08 | `IcmpEchoOptions.Family` (`RouteFamily`, `All` by default) chooses the address family. The target is resolved once per job, and `ResolvedAddress` is that address. |

### 3.2 Subnets

| ID | Requirement |
|---|---|
| R-09 | `SubnetQuery.LimitToRequested` (false by default) makes `PlanByNetworks` allocate exactly the requested number of networks and list the rest of the parent in `Unused`. `SubnetQuery.NetworkCount` makes `PlanByHosts` allocate that many networks and list the rest in `Unused`. `TotalNetworks` is then the number allocated. A count that does not fit throws `InvalidOperationException` (Q-04). |
| R-10 | `PackVlsm` includes the gaps left by alignment in `Unused`. |
| R-11 | A new overload `HostsFromPrefix(string cidr, BigInteger offset, int count)` returns a `HostPage` with the hosts, the offset, the total number of hosts and whether more follow. `count` is 1 to 65536. The existing `HostsFromPrefix(string)` keeps its cap of 1024 (Q-05). |
| R-12 | `PtrHint` is filled for every prefix. For IPv4 it is the `in-addr.arpa` zone of the prefix, or the enclosing octet-boundary zone when the prefix is not on an octet boundary. For IPv6 it is the `ip6.arpa` nibble zone, or the enclosing nibble zone. A new `PtrZones` list holds the exact zones that cover the prefix when it is not on a boundary, up to 128. |
| R-13 | `DescribePrefix(address, dottedMask)` throws `ArgumentException` for a mask whose bits are not contiguous. The lenient reading of masks reported by the operating system is unchanged. |
| R-14 | For IPv6, `SubnetMask` and `WildcardMask` are filled in IPv6 notation, `Broadcast` stays null, `TraditionalClass` stays `None`, and `FirstUsable`, `LastUsable` and `UsableHosts` cover the whole prefix. A new `LastAddress` gives the last address of the prefix for both families. |
| R-15 | `PlanByHosts`, `PlanByNetworks` and `PackVlsm` accept `BigInteger` counts through new overloads, so IPv6 plans are not limited to `int`. |

### 3.3 DNS

| ID | Requirement |
|---|---|
| R-16 | `LookupAsync` applies `InterfaceIndex` and `SourceAddress` to its UDP and TCP sockets. When a pin is set, the lookup uses the wire path and chooses an OS DNS server of the pinned adapter and family. A source address of another family than the server is an `ArgumentException`. |
| R-17 | `GetOsDnsServers` also reads `/etc/resolv.conf` on Linux and macOS when adapters report no servers. A loopback resolver such as `127.0.0.53` is kept when it is the only one. On Linux with systemd-resolved, the upstream servers in `/run/systemd/resolve/resolv.conf` are listed first. |
| R-18 | A TCP timeout in a lookup returns `Timeout`, and a closed connection returns `Failed`. Only the caller's cancellation throws `OperationCanceledException`. The OS resolver fallback honors `Timeout`. |
| R-19 | An SOA answer holds the primary server, the mailbox, serial, refresh, retry, expire and minimum. |
| R-20 | `DnsLookupOptions.MaxConcurrency` (1 by default, up to 16) lets `LookupManyAsync` run lookups in parallel. Results keep the order of the names. |
| R-21 | `DnsProbeStatus` gains `ServFail` and `Failed`. `ServFail` maps to `ServFail`; `Failed`, `FormErr`, `NotImp` and other codes map to `Failed`. Only `NoError` and `NxDomain` are `Answered`. This amends locked decision 52. |

### 3.4 Trace

| ID | Requirement |
|---|---|
| R-22 | `IcmpTraceOptions.OnHop`, an `Action<IcmpTraceHop>`, is called once for each hop in hop order as soon as the hop and its name are known. `NetworkHelper.TraceStream` returns the same hops as an `IAsyncEnumerable<IcmpTraceHop>`. A callback is used on the job because `NetworkJob.ProgressChanged` is delivered later and out of order (Q-06). |
| R-23 | `IcmpTraceOptions.ResolveNames` (true by default) turns off reverse lookups. When on, each hop's name is looked up as the hop finishes. |
| R-24 | ICMP probes honor `InterfaceIndex` and `SourceAddress`, and both are validated when the job is created. |
| R-25 | The target is resolved once, and `ResolvedAddress` is that address. The caller's `IcmpTraceOptions` is not changed. `IcmpTraceOptions.AllProbes` (false by default) sends every probe of a hop even after a silent one. |
| R-26 | UDP and TCP probes report intermediate hops from the ICMP time-exceeded messages: the error queue on Linux, and a datagram ICMP listener on macOS. On Windows this needs a raw socket and administrator rights; without them the probe reports `ProtocolForbidden` for the intermediate hop. The default protocol stays ICMP on every system. |

### 3.5 Path MTU

| ID | Requirement |
|---|---|
| R-27 | `PathMtuResult.Mtu` is the path MTU: `LargestPayload` plus 28 for IPv4 and plus 48 for IPv6. `LargestPayload` stays. `PathMtuTry.Size` gives the packet size of each try. |
| R-28 | `PathMtuOptions.Family` chooses the address family. The target is resolved once. `MaxPayload` defaults to 1472 for IPv4 and 1452 for IPv6 when the caller does not set it. |
| R-29 | `PathMtuOptions.MaxDuration` (60 seconds by default) and `MaxProbes` (64 by default) bound the search. `PathMtuResult.LimitReached` says which limit stopped it. The job's cancellation token stops the search at once and returns the tries made so far. |
| R-30 | Only a fragmentation-needed or packet-too-big reply, or a local message-too-long error, is `TooBig`. Other unreachable replies are `Unknown`. A payload-restricted reply is never `Passed`. When the smallest payload does not pass, the search ends. |
| R-31 | IPv6 probes set `IPV6_DONTFRAG` on Windows, Linux and macOS. IPv4 probes set the don't-fragment flag on every system. |

### 3.6 Pathping

| ID | Requirement |
|---|---|
| R-32 | `PathpingOptions.OnHop` is called for each sampled hop in order, and `OnWalkHop` for each hop of the trace. |
| R-33 | `PathpingOptions.Protocol` and `ResolveNames` are passed to the trace. `ProbesPerHop` allows 1 to 30, as the trace does. `SamplesPerHop` stays 1 to 100, 10 by default. |
| R-34 | UDP and TCP samples are sent to the target with the TTL of the hop, so they measure the same path. `Samples` counts the samples actually sent. |
| R-35 | `PathpingOptions.MaxDuration` (none by default) bounds the whole run and returns the hops sampled so far. |

### 3.7 Connections and Statistics

| ID | Requirement |
|---|---|
| R-36 | On Windows, owners come from the IPv4 and IPv6 `GetExtendedTcpTable` and `GetExtendedUdpTable` owner tables, matched by protocol, family, addresses and ports. |
| R-37 | On Linux, owners come from the socket inodes in `/proc/net/tcp`, `tcp6`, `udp` and `udp6`, mapped through `/proc/<pid>/fd`. A socket whose owner cannot be seen has `OwnerHidden` true. |
| R-38 | On macOS, owners come from the `net.inet.tcp.pcblist_n` and `net.inet.udp.pcblist_n` sysctls, which carry the owning process ID. `libproc` is the fallback. |
| R-39 | `NetworkConnectionQuery` gains `Family`, `Port`, `ProcessId` and `ProcessName`. A UDP endpoint is reported with the state `Listen` as before, and a connected UDP socket shows its remote address where the system gives it. |
| R-40 | `NetworkStackStatistics` gains `IpIPv4`, `IpIPv6`, `IcmpIPv4` and `IcmpIPv6`. `IpStatisticsSnapshot` holds packets received, sent, forwarded, discarded and in error. `IcmpStatisticsSnapshot` holds messages received, sent and in error, and the echo request, echo reply, destination unreachable and time exceeded counts. |
| R-41 | Linux reads `/proc/net/snmp` and `/proc/net/snmp6`. macOS reads the `net.inet` statistics sysctls. Where a system keeps one counter for both families, `NetworkStackStatistics.CombinedFamilies` is true and the IPv6 snapshot is null. |

### 3.8 Routes

| ID | Requirement |
|---|---|
| R-42 | New overloads `GetRoutes(NetworkRouteQuery)` and `GetRoutesAsync(NetworkRouteQuery, CancellationToken)` filter by `Family`, `Destination` (an address contained by the route, or a CIDR block overlapping it), `InterfaceIndex`, `InterfaceName`, `Gateway` and `DefaultOnly`. |
| R-43 | On Windows, `IsPersistent` is true only for routes in the persistent route store, read from the system's persistent route configuration (`MSFT_NetRoute` with `Store` set to `PersistentStore`, queried without starting a process). IPv4 routes are read with `GetIpForwardTable2`. |
| R-44 | On Linux, routes come from an rtnetlink `RTM_GETROUTE` dump of the main table, with the interface index, the metric and the route protocol. `IsPersistent` is true for static routes. `/proc/net/route` and `/proc/net/ipv6_route` remain the fallback. |
| R-45 | On macOS, routes come from the `sysctl` `NET_RT_DUMP` routing table for IPv4 and IPv6, with the interface index and name, the gateway and the route flags. `IsPersistent` is true for static routes (Q-03). |
| R-46 | `Mask` is the dotted mask for IPv4 and the IPv6 mask in IPv6 notation for IPv6 on every system. `Protocol` uses one set of names: `local`, `static`, `kernel`, `dhcp`, `ra`, `icmp`, `rip`, `ospf`, `bgp` or the system's number. |
| R-47 | Reading routes needs no administrator or root rights on any system. |

### 3.9 TLS

| ID | Requirement |
|---|---|
| R-48 | `TlsProbeResult` gains `NotBefore`, `SubjectAlternativeNames`, `Sha256Thumbprint`, `ResolvedAddress` and `ServerName`. |
| R-49 | `TlsProbeResult.Chain` lists every certificate of the built chain, leaf first, as `TlsChainCertificate` with position, subject, issuer, `NotBefore`, `NotAfter`, thumbprint and status. |
| R-50 | `TlsProbeResult.NameMatches` says whether the host or `ServerName` matches the subject alternative names, or the common name when there are none, including wildcards and IP addresses. |
| R-51 | `TlsProbeResult.CipherSuite` is the negotiated cipher suite. `Protocol` stays the negotiated protocol. |
| R-52 | `TlsProbeResult.ChainValid`, `ChainStatus` and `IsTimeValid` report chain validation. The handshake still completes for an invalid certificate so that it can be reported. This amends locked decision 93. |
| R-53 | `TlsProbeOptions.CheckRevocation` is false by default. When true, revocation is checked online within the timeout. `TlsProbeStatus` gains `Unresolved` for a name that does not resolve. |

### 3.10 Neighbors

| ID | Requirement |
|---|---|
| R-54 | On Windows, both families are read with `GetIpNetTable2`, and states follow `NL_NEIGHBOR_STATE`: Unreachable 0, Incomplete 1, Probe 2, Delay 3, Stale 4, Reachable 5, Permanent 6. |
| R-55 | On Linux, both families come from an rtnetlink `RTM_GETNEIGH` dump, with interface index, state, `IsRouter`, `IsUnreachable` and `LastReachable`. `/proc/net/arp` remains the IPv4 fallback. |
| R-56 | On macOS, both families come from the `sysctl` `NET_RT_FLAGS` table with `RTF_LLINFO`, with interface index and state. |
| R-57 | New overloads `GetNeighbors(NetworkNeighborQuery)` and `GetNeighborsAsync(NetworkNeighborQuery, CancellationToken)` filter by `Family`, `InterfaceIndex`, `InterfaceName` and `State`. States and MAC addresses use one format on every system. |
| R-58 | `ProbeNeighbor` works for IPv4 and IPv6 on every system. On Windows the `MIB_IPNET_ROW2` layout is corrected. On Linux and macOS the probe sends a datagram to start resolution and polls the neighbor table until the entry resolves or the timeout ends. |
| R-59 | `NetworkHelper.ProbeNeighborAsync(address, NeighborProbeOptions?, CancellationToken)` is cancellable. `NeighborProbeOptions.Timeout` is 2 seconds by default. `NeighborProbeResult` gains `InterfaceIndex`, `InterfaceName` and `ElapsedMs`. The synchronous `ProbeNeighbor` stays. |

### 3.11 Adapters

| ID | Requirement |
|---|---|
| R-60 | `GetAdapters` fills `InterfaceIndex` and `Mtu` for IPv6-only adapters, and fills gateways and DNS servers from the route table and resolver configuration when the system reports none. On Linux and macOS, DHCP state and the IPv4 metric are filled where the system exposes them without root. NetBIOS and WINS stay Windows-only. |

### 3.12 Tests and Release

| ID | Requirement |
|---|---|
| R-61 | A new `net10.0` test project, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, references only `Vestigium.Helpers.Network` and runs on Windows, Linux and macOS. The existing `Vestigium.Helpers.Network.Tests` targets `net10.0-windows` and stays. |
| R-62 | Platform-specific tests run only on their platform and are skipped elsewhere. Parsers for Linux and macOS data are tested on every system with recorded fixtures. |
| R-63 | A workflow `.github/workflows/network-tests.yml` runs the cross-platform tests on `windows-latest`, `ubuntu-latest` and `macos-latest`. |
| R-64 | The version in `Vestigium.Helpers.Network.csproj` is set to 2.2.0 on the feature branch. `PackageLicenseExpression` is set to `MIT`. |
| R-65 | At close-out, `Application/Requirements-Rev1a.md`, `Application/DesignSpec-Rev-1a.md` and the package `README.md` are audited against the code and updated. |
| R-66 | After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network` 2.2.0 with vNugetPub through the `publish-nuget.yml` workflow and Trusted Publishing. |
| R-67 | After 2.2.0 is on NuGet, Console PR06 in `nwilkinsonlsnh/Vestigium.Suite` sets `VestigiumNetworkVersion` in `Directory.Build.props` to 2.2.0 and points the two direct 2.1.1 references at `$(VestigiumNetworkVersion)`. |

### 3.13 Privileges

| Case | Without administrator or root rights | Handling |
|---|---|---|
| ICMP on Linux | Works when `net.ipv4.ping_group_range` includes the user's group. | Otherwise `ProtocolForbidden` with a message naming that setting or `CAP_NET_RAW`. Trace falls back to UDP. |
| ICMP on macOS | Works through the datagram ICMP socket. | `ProtocolForbidden` if refused. |
| UDP and TCP trace hops on Windows | Intermediate hops need a raw socket. | ICMP is the default. An explicit UDP or TCP trace reports that administrator rights are needed. |
| Process owners on Linux | Only the caller's own processes are visible. | Other rows have no owner, and `NetworkConnection.OwnerHidden` is true. |
| Process owners on macOS | The process ID is available; the name of another user's process may not be. | The ID is shown and the name is left empty. |
| Interface pinning on Linux before 5.7 | `SO_BINDTODEVICE` needs `CAP_NET_RAW`. | The socket binds the adapter's address instead. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-29 | Decided | User | One Helpers.Network slice fixes every gap, is published, and is then called by the tools. | The network protocol handlers live in this library. |
| Q-02 | 2026-12-29 | Decided | User | Windows, Linux and macOS are all supported. | The release is to be truly cross-platform. |
| Q-03 | 2026-12-29 | Resolved | Design | macOS routes and neighbors are read with `sysctl`, and Linux tables with rtnetlink, instead of parsing `netstat -rn` or `ip -6 neigh`. | The library starts no processes, and native data does not depend on command output. |
| Q-04 | 2026-12-29 | Resolved | Design | Unused space in `PlanByHosts` and `PlanByNetworks` is opt-in in the library and turned on by vIpCalc. | Existing callers keep their current plans. |
| Q-05 | 2026-12-29 | Resolved | Design | Paging is a new `HostsFromPrefix` overload. | Existing callers keep the cap. |
| Q-06 | 2026-12-29 | Resolved | Design | Hops are streamed through a callback on the job and an `IAsyncEnumerable`. | The callback keeps the final result and is in order. |

### 4.1 Compatibility

2.2.0 is a minor release. New members are additive. These behavior changes correct wrong results:

- A non-contiguous dotted mask is refused (R-13).
- `ProbeDns` no longer reports failures as `Answered` (R-21).
- `PathMtu` no longer treats every unreachable reply as too big and is bounded by default (R-29, R-30).
- `IsPersistent`, `Mask` and `Protocol` on routes report consistent values (R-43, R-46).
- Windows IPv6 neighbor states are corrected (R-54).
- An unresolved TLS host is `Unresolved` instead of `TimedOut` (R-53).

## 5. Test Cases

The cases are proved by the tests in `PR01b -- TestSuite.md`.

| ID | Requirement | Case | Expected |
|---|---|---|---|
| TC-01 | R-04 to R-06 | Echo and trace to `127.0.0.1` and `::1` on each system. | Replies without elevation. |
| TC-02 | R-09, R-11, R-12 | A limited plan, a host page and an IPv6 PTR zone. | Unused space, the page and the zone. |
| TC-03 | R-21 | A local DNS server answering `ServFail`. | `DnsProbeStatus.ServFail`. |
| TC-04 | R-22, R-27 | A streamed trace and a path MTU to loopback. | Hops in order; MTU equals payload plus headers. |
| TC-05 | R-36 to R-38 | A listener opened by the test process. | The row has the test process ID. |
| TC-06 | R-43 to R-45 | Read the routes. | At least one route with an interface index. |
| TC-07 | R-48 to R-52 | A local TLS server. | Chain, name match and cipher. |
| TC-08 | R-54 to R-59 | Read neighbors and probe one. | Rows with interface indexes; the probe can be cancelled. |

## 6. Affected Documents

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | Amended decisions, new decisions, roadmap and version. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Platform readers, new files and version. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.2.0 and the new APIs. |
| `nwilkinsonlsnh/Vestigium.Web`: `index.html` | The package version, with the website update of Arp PR01. |

## 7. Out of scope

- Route changes on macOS, and any change to route writing.
- NetBIOS, LMHOSTS, port scanning, SNMP, share campaigns and counters.
- `Vestigium.Helpers.Network.RawSocket`.
- Vendor lookup for neighbors.
- The Vestigium-CLI tools themselves.

## 8. Path

The documentation is on `documentation/PR01-Helpers-Network-network-diagnostics-gaps-and-cross-platform-support`, from `main` at `720ec5f`. The implementation is on `feature/PR01-Helpers-Network-network-diagnostics-gaps-and-cross-platform-support`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR01.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR01.02 | Vestigium.Helpers.Network | Add the platform dispatch, fix egress binding and add the shared ICMP transport (R-01 to R-08). |
| PR01.03 | Vestigium.Helpers.Network | Extend the subnet calculator (R-09 to R-15). |
| PR01.04 | Vestigium.Helpers.Network | Fix DNS lookups, the OS DNS servers and `ProbeDns` (R-16 to R-21). |
| PR01.05 | Vestigium.Helpers.Network | Extend `Trace`, `PathMtu` and `Pathping` (R-22 to R-35). |
| PR01.06 | Vestigium.Helpers.Network | Fix connections and statistics on every platform (R-36 to R-41). |
| PR01.07 | Vestigium.Helpers.Network | Fix routes on every platform (R-42 to R-47). |
| PR01.08 | Vestigium.Helpers.Network | Extend `ProbeTls` (R-48 to R-53). |
| PR01.09 | Vestigium.Helpers.Network | Fix neighbors and `ProbeNeighbor` on every platform (R-54 to R-59). |
| PR01.10 | Vestigium.Helpers.Network | Fill the adapter fields the console uses on every platform (R-60). |
| PR01.11 | Vestigium.Helpers.Network tests | Add the cross-platform test project, the tests and the CI matrix (R-61 to R-63). |
| PR01.12 | Vestigium.Helpers.Network | Set 2.2.0, update the living documents and README, move this folder to `Completed`, and squash-merge the feature into `main` (R-64, R-65). |
| PR01.13 | vNugetPub | The user publishes `Vestigium.Helpers.Network` 2.2.0 (R-66). |
| PR01.14 | Vestigium.Suite | Console PR06 moves the Suite to 2.2.0 (R-67). |

## 9. Slices

- [x] `PR01a -- Implementation.md` — the change
- [x] `PR01b -- TestSuite.md` — what proves it
- [x] `PR01c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR01: Network Diagnostics Gaps and Cross-Platform Support. |
