# Vestigium.Helpers.Network

Workstation inventory and protocol jobs for diagnostic hosts. Not a CLI. Not `ping.exe`. Not a plot package. This library will not grow a plot API.

## Identity

| Field | Value |
|---|---|
| Package | `Vestigium.Helpers.Network` 2.12.0 |
| Version rule | 2.12.0 (PR25) changes the Windows `IpConfigView` list so it matches `ipconfig /all`: loopback, NDIS filter interfaces, interfaces that are not bound to IP, and inactive transition tunnels are hidden, while disconnected adapters stay. The default adapter query is unchanged and still returns loopback. On Windows, `DhcpInfo.Server` uses the .NET DHCP server, then the `GetAdaptersAddresses` `Dhcpv4Server`, then the registry `DhcpServer` when that lease address is a current IPv4 address. `NetbiosOverTcp` reports the effective Enabled or Disabled state, primarily from the native NetBIOS flag and otherwise from the registry. 2.11.0 (PR24) reports the DHCP and DNS actions the operating system and its running services support. `GetActionSupport()` does not change when an elevation provider is attached or enabled, because elevation only supplies rights. Unsupported actions return `NotSupported` before any privilege check. On Windows, `DhcpInfo.LeaseRenewed` is the start of the current DHCP lease period from the registry `LeaseObtainedTime`, and `DhcpInfo.LeaseExpires` stays the registry `LeaseTerminatesTime`. `DhcpInfo.LeaseObtained` is kept for compatibility and, on Windows, has the same value as `LeaseRenewed`; it is not the first-acquisition time that `ipconfig /all` shows. `NetworkAdapterQuery.IpConfigView` returns the adapters that `ipconfig /all` lists. The adapter metric, when not set manually, comes from `MIB_IPINTERFACE_ROW.Metric`. `WorkstationNetwork.NodeType`, `WorkstationNetwork.WinsProxyEnabled` and `NetworkAdapter.DnsSuffixSearchList` come from the registry. 2.10.0 (PR23) reports an adapter link speed in bits per second, or null when the speed is unknown or cannot be read. Linux reads each interface from `/sys/class/net/<interface>/speed`. Adapter watch samples use 0 for an unknown speed. Each progress callback receives its own copy of the progress values, and those callbacks finish before the job returns. `2.9.0` (PR22) adds `RouteMetric`, `InterfaceMetric`, `EffectiveMetric`, `InterfaceStatus` (`RouteInterfaceStatus`), `InterfaceAddress`, `InterfaceAddresses`, and `IsOnLink` to `NetworkRoute`, plus `NetworkRouteQuery.ActiveOnly` (default `false`). `Metric` is unchanged and default route results keep routes on down interfaces. On Windows, `InterfaceMetric` comes from `GetIpInterfaceEntry` and `EffectiveMetric` is `RouteMetric + InterfaceMetric` (matching `route print`). On Linux and macOS, there is no separate interface metric, so `InterfaceMetric` is `null` and `EffectiveMetric` equals `RouteMetric`. `ActiveOnly` keeps `Up` and `Unknown` routes and excludes `Down`. `2.8.0` (PR21) reads each network connection directly from Windows, Linux or macOS together with its own owning program, so programs sharing a port keep their own owners, and repeated system rows are preserved. UDP rows now have a `null` `State` (changed from `Listen`) and a `null` `TcpConnectionState`; TCP rows keep .NET state names in `State` and expose the structured `TcpConnectionState`. `OwnerStatus` distinguishes an identified owner, a connection with no owner (such as Windows PID 0 or Linux inode 0), a hidden owner that needs administrator rights, and an unknown owner. `ListeningOnly` returns TCP listening ports and UDP ports with no remote endpoint; combine it with `Protocol = TransportProtocol.Tcp` for TCP only. Connected UDP remote endpoints are returned on Linux and macOS; Windows does not expose them through its documented tables. On Linux and macOS, other users' process owners can still be hidden without administrator rights. `2.7.0` (PR20) returns the TCP and UDP counters that Linux and macOS can provide. Read `NullableCounters` on each TCP or UDP snapshot: a missing counter is `null`, and 0 is a real zero. The older counter properties stay `long` and show 0 when a counter is missing. On Linux, counters that .NET does not support are read from `/proc/net/snmp` and `/proc/net/snmp6`. On macOS, TCP reset connections stay empty. Linux shares most TCP counters between IPv4 and IPv6, and macOS reports one set of TCP and UDP counters for both families. Path ping starts sampling a hop as soon as the first discovery probe finds its address. The remaining discovery probes and the name lookup continue separately, and a name lookup is waited on for at most 1.5 seconds. Each hop reports `DiscoveryElapsed`, `LookupElapsed`, `SamplingStarted` and `SamplingElapsed`, and each sample reports `CompletedOffsetMs`. `2.6.0` (PR19) returns ordered per-sample `PathpingHop.SampleDetails` (pass successful round-trip times to `Vestigium.Helpers.Analytics`), reports `DiscoveryElapsed`, `SamplingElapsed`, `TotalElapsed` (discovery and sampling overlap) and `PathpingHop.SampleSpan`, raises `MaxSamplesPerHop` to 1,000 with fractional-millisecond tick scheduling, computes link loss only between answering hops with `PathpingHopStatus` (`NoDirectReply`/`NoReply`/`Responding`) and `RateLimitSuspected`, requires `SampleInterval >= 1 ms` when `SamplesPerHop > 1` (at most 1,000 samples/s per hop, replacing the PR17 allowance of 0), defaults to 100 samples every 10 ms, and adds `NetworkHelper.IcmpEchoSeries` for paced, non-blocking pings to one target (up to 10,000 echoes, at most 1,000/s, leaving existing `IcmpEcho` unchanged). **Breaking change:** `PathpingHop.LinkLossPercent` is now `double?` (`null` when link loss cannot be computed). `2.5.0` (PR18) sends the samples of each path ping hop on the `SampleInterval` schedule without waiting for earlier replies, starts sampling each hop as soon as discovery finds it, reports finished hops through `NetworkProgress` as they finish (while keeping `OnHop` and `Hops` in hop order), and uses event-based non-blocking Windows ICMP (`IcmpSendEcho2Ex` / `Icmp6SendEcho2`). `2.4.0` (PR17) discovers and samples several path ping hops at the same time with `PathpingOptions.ParallelHops` (default 10), and forwards the whole path ping to the elevated helper when needed. `2.3.0` (PR16) adds the public egress interface lookup (`GetEgressAsync`), optional adapter MTU capping (`LimitToAdapterMtu`) and largest-size-first probing (`StartWithMaxPayload`) for `PathMtu`, and too-big refusal origin (`Local`/`Path`/`Unknown`), responder address, and detail across Windows, Linux, and macOS. |
| TFM | `net10.0` (Windows, Linux, macOS) |
| APPID | `Network` (`NetworkCatalog.AppId`) |
| EVENTID | Reserved 14500–14999 (used through 14560) |
| Depends on | `Vestigium.Helpers.Json` 1.0.1, `Vestigium.Helpers.Analytics` 1.0.1, `Vestigium.Helpers.FileIo` 1.1.2, `Vestigium.Logging` |
| License | MIT |
| Contract | [002 -- Requirements Document](https://github.com/nwilkinsonlsnh/Vestigium.Helpers/tree/main/Vestigium.Documentation/Vestigium/Helpers/Network/002%20--%20Requirements%20Document) |

Does not plot. OUI completeness is a URL fetched on request. The embedded snapshot is a stub and is not the IEEE registry.

## Consume

```xml
<PackageReference Include="Vestigium.Helpers.Network" Version="2.3.0" />
```

```csharp
using Vestigium.Helpers.Network;

var box = NetworkHelper.GetWorkstation();
var echo = await NetworkHelper.IcmpEcho("192.0.2.1").RunAsync();
var ttl  = NetworkHelper.SummarizeTtl(echo.Replies);
var dns  = await NetworkHelper.LookupAsync("example.com");
var path = await NetworkHelper.Pathping("192.0.2.1").RunAsync();
var parallel = await NetworkHelper.Pathping("192.0.2.1", new PathpingOptions { ParallelHops = 10 }).RunAsync();
var sequential = await NetworkHelper.Pathping("192.0.2.1", new PathpingOptions { ParallelHops = 1 }).RunAsync();
var tcp  = await NetworkHelper.TcpConnect("192.0.2.1", 443).RunAsync();
var udp  = await NetworkHelper.UdpProbe("192.0.2.1", 53).RunAsync();
var ask  = await NetworkHelper.ProbeDns("example.com").RunAsync();
var egress = await NetworkHelper.GetEgressAsync("1.1.1.1");
var pmtu = await NetworkHelper.PathMtu("1.1.1.1", new PathMtuOptions { LimitToAdapterMtu = true, StartWithMaxPayload = true }).RunAsync();
var hosts = NetworkHelper.HostsFromPrefix("192.0.2.0/30");
var scan = await NetworkHelper.ScanPorts(hosts, NetworkHelper.PortsWellKnown("windows"), new PortScanOptions { OpenOnly = true, ReadBanner = true }).RunAsync();
var rows = PortScanCsv.Rows(scan);
var csv = PortScanCsv.Write(scan);
```

`Ping` / `Trace` are aliases for `IcmpEcho` / `IcmpTrace`.

`GetEgressAsync` returns `null` for the MTU and maximum payload when the operating system does not report a usable MTU. On Windows, the loopback interface reports an MTU of 4,294,967,295 (0xFFFFFFFF), which .NET reads as -1. In that case Mtu and MaxPayload are null, and PathMtu keeps the same limits as when any adapter MTU is unknown. With `LimitToAdapterMtu`, an unknown MTU does not reduce the search.

## Surface

| Call | Returns | Notes |
|---|---|---|
| `GetWorkstation` / `GetAdapters` / `GetSnapshot` | inventory | Local stack. `NetworkAdapter.Mtu` is the interface MTU. |
| `IcmpEcho` / `IcmpTrace` / `TraceStream` / `Pathping` | `NetworkJob<T>` / `IAsyncEnumerable<IcmpTraceHop>` | Native 3-OS ICMP transport, live hop streaming, and egress binding. |
| `SummarizeTtl` | `TtlSummaryResult` | Estimated hops from existing replies. Not a trace. |
| `TcpConnect` / `UdpProbe` | `NetworkJob<T>` | One host, one port. `Mss` and optional `Banner` on connect. |
| `ScanPorts` | `NetworkJob<PortScanResult>` | Hosts you supply. List, range, or well-known set. Cap 1024. `Sent` is the expected probe count. |
| `PortsFromList` / `PortsFromRange` / `PortsWellKnown` | `PortSet` | Pure. `common`, `catalog`, `windows`, `printers`, `databases`. |
| `HostsFromPrefix` | host list | Usable IPv4 and IPv6 hosts. Cap 1024. Does not scan. |
| `PortScanCsv.Rows` | `IReadOnlyList<PortScanOpenRow>` | Flat open ports. Bind a grid. Pure. |
| `PortScanCsv.Write` | text | Same rows as `Rows`. Banner quoted. No file write. |
| `PortScanJson.Write` | text | Same rows as `Rows`. Banner is a field. No file write. |
| `ProbeTls` | `NetworkJob<TlsProbeResult>` | One handshake. Subject, issuer, validity, SANs, SHA-256 thumbprint, protocol, cipher suite, name match, and certificate chain. No HTTP. |
| `ProbeDns` | `NetworkJob<DnsProbeResult>` | Answered / refused / timed out. |
| `ProbeSnmpSysDescr` | `NetworkJob<SnmpSysDescrResult>` | One Get of `sysDescr`. Community never logged. |
| `InferDevice` | `InferenceResult` | Pure. Evidence in, class / vendor / confidence out. |
| `WatchAdapter` | `NetworkJob<AdapterWatchResult>` | Oper-status samples. No bill. |
| `SampleCounters` | `NetworkJob<CounterSampleResult>` | One adapter. No bill. |
| `GetEgressAsync` | `Task<NetworkEgress?>` | Resolves outgoing adapter and family-specific interface MTU without sending ICMP probes. |
| `PathMtu` | `NetworkJob<PathMtuResult>` | Remote frame size. Optional adapter MTU cap, largest-size-first probe, and too-big refusal origin (`Local`/`Path`/`Unknown`). |
| `LookupAsync` | DNS result | |
| `GetConnections` / `GetRoutes` / `GetNeighbors` | lists | `GetNeighbors(RouteFamily)` reads one family. Parameterless is `All`. |
| `GetRoutesAsync` / `GetNeighborsAsync` / `GetConnectionsAsync` | task of the same list | Token cancels the wait. It does not abort `iphlpapi`. Not a `NetworkJob`. |
| `GetLmHostsAsync` / `GetNetBiosNamesAsync` / `GetNetBiosStatsAsync` | task of the sync result | Same hop. No second log line. |
| `TryService` | bool, name | Blank protocol is TCP. Miss is false. No log. |
| `ProbeNeighbor` / `ProbeNeighborAsync` | `NeighborProbeResult` | One-address resolve (sync and cancellable async). Not called by inference. |
| `AddRoute` / `ChangeRoute` / `RemoveRoute` | void | Defaults throw `NetworkRouteDenied`. |
| `CreateEchoCampaign` / `CreateShareCampaign` | campaign | Recipe persists bind when set. |
| `ClassifyAddress` / `DescribePrefix` / `PlanByHosts` | prefix math | Scanner does not call these. `HostsFromPrefix` does. |
| `ParseMac` / `LookupOuiAsync` / `LookupOuiPacked` | MAC / OUI | Live lookup is the URL. Packed is a stub. |
| `Bandwidth` / `BillP95` / `BillPercentile` | amounts | No plot. |
| `ReleaseDhcpAsync` / `RenewDhcpAsync` | `NetworkActionResult` | Cross-platform DHCP lease release and renew (Windows iphlpapi, Linux D-Bus/netlink, macOS SystemConfiguration). |
| `FlushDnsCacheAsync` / `GetDnsCacheAsync` / `RegisterDnsAsync` | `NetworkActionResult` / `DnsCacheResult` | DNS client cache flush, enumeration, and dynamic registration with `GetActionSupport()`. |
| `NetworkElevation.Attach(provider)` / `IsElevated` | `INetworkElevationProvider` | Optional elevation seam for `Vestigium.Helpers.Network.Elevated`. |
| `NetworkCatalog.Register(cfg)` | void | Host-only. |

## Rules that do not move

- Not `ping.exe` / `tracert.exe` / `pathping.exe`.
- Route writes need admin / `CAP_NET_ADMIN`. Defaults are denied.
- NetBIOS is Windows-only.
- OUI completeness is `LookupOuiAsync` against the caller URL.
- Never log credentials. SNMP community is never logged.
- The library never logs a banner. The result still carries it. The host may show or save it. The audit log says `banner=set` or `banner=null`.
- The library never calls `VestigiumLogger.Initialize`.
- `InterfaceIndex` 0 is not rewritten to 1.
- `TcpConnect` and `UdpProbe` stay one host, one port. `ScanPorts` is the only list or range.
- No CIDR expansion inside the scanner. `HostsFromPrefix` is a separate door and does not scan.
- No SYN. Half-open lives in `Vestigium.Helpers.Network.RawSocket`.
- Inference does not obtain a MAC and does not walk hops.
- `GetNeighbors` index 0 is not rewritten to 1. A name miss stays null.
- Async print doors do not abort a P/Invoke already inside `iphlpapi`.
- `Rows` is the grid door. `Write` is the paste door. Neither writes a file.

## Paced Echo Series (2.6.0)

```csharp
var job = NetworkHelper.IcmpEchoSeries("8.8.8.8", new IcmpEchoSeriesOptions
{
    Count = 300,
    Interval = TimeSpan.FromSeconds(5) / 300,
    OnEcho = entry => Console.WriteLine($"#{entry.Sequence}: {entry.Status} {entry.RoundtripMs} ms")
});
var result = await job.RunAsync();
```

Sends up to 10,000 pings to one target at up to 1,000 pings per second (`Interval >= 1 ms` when `Count > 1`), using non-blocking transports on Windows, Linux, and macOS. Existing `IcmpEcho` and `Ping` calls keep their behavior.
