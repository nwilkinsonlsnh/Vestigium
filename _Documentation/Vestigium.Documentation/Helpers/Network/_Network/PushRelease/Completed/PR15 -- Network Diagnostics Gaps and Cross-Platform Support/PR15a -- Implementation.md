# PR15a — Network Diagnostics Gaps and Cross-Platform Support — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR15-IMP
**Version:** 3
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR15 -- Requirements.md`, `PR15b -- TestSuite.md`, `PR15c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Approach

This change is designed against `main` at `720ec5f`. It is implemented on `feature/PR15-Helpers-Network-network-diagnostics-gaps-and-cross-platform-support`, with one commit for each part.

- `NetworkHelper` stays the only façade. New readers are internal.
- New fields are `init` properties on existing records.
- Native calls are declared with `LibraryImport` or `DllImport` and guarded by `OperatingSystem` checks.
- Parsers take byte spans or text, so they can be tested with fixtures.

---

## 1. Parts

The parts are the same as in section 8 of `PR15 -- Requirements.md`.

| Part | Project | Description |
|---|---|---|
| PR15.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR15.02 | Vestigium.Helpers.Network | Add the platform dispatch, fix egress binding and add the shared ICMP transport (R-01 to R-08). |
| PR15.03 | Vestigium.Helpers.Network | Extend the subnet calculator (R-09 to R-15). |
| PR15.04 | Vestigium.Helpers.Network | Fix DNS lookups, the OS DNS servers and `ProbeDns` (R-16 to R-21). |
| PR15.05 | Vestigium.Helpers.Network | Extend `Trace`, `PathMtu` and `Pathping` (R-22 to R-35). |
| PR15.06 | Vestigium.Helpers.Network | Fix connections and statistics on every platform (R-36 to R-41). |
| PR15.07 | Vestigium.Helpers.Network | Fix routes on every platform (R-42 to R-47). |
| PR15.08 | Vestigium.Helpers.Network | Extend `ProbeTls` (R-48 to R-53). |
| PR15.09 | Vestigium.Helpers.Network | Fix neighbors and `ProbeNeighbor` on every platform (R-54 to R-59). |
| PR15.10 | Vestigium.Helpers.Network | Fill the adapter fields on every platform and add the DHCP and DNS cache actions (R-60, R-68 to R-74). |
| PR15.11 | Vestigium.Helpers.Network | Add the elevation interface and routing (R-75 to R-81). |
| PR15.12 | Vestigium.Helpers.Network tests | Add the cross-platform test project, the tests and the CI matrix (R-61 to R-63). |
| PR15.13 | Vestigium.Helpers.Network | Set 2.2.0, update the living documents and README, move this folder to `Completed`, and squash-merge the feature into `main` (R-64, R-65). |
| PR15.14 | vNugetPub | The user publishes `Vestigium.Helpers.Network` 2.2.0 (R-66). |
| PR15.15 | Vestigium.Helpers.Network.Elevated and Vestigium.Suite | Helpers.Network.Elevated PR01 builds on 2.2.0, and Console PR06 moves the Suite to it (R-67). |

---

## 2. Platforms, Egress and ICMP (PR15.02)

- `NetworkPlatform` chooses the reader. `NetworkStackEngine` uses it instead of the Windows-or-Linux choice.
- `EgressBind.Apply` gets a branch for each system.
- `IcmpTransport` has `WindowsIcmpTransport`, `LinuxIcmpTransport` and `MacIcmpTransport`. `IcmpEchoEngine`, `IcmpTraceEngine` and `PathMtuEngine` use it. `BoundIcmpEcho` is folded into it.
- Linux reads errors with `recvmsg` and `MSG_ERRQUEUE`.

---

## 3. Subnets (PR15.03)

- `SubnetEngine.Split` takes an optional limit and fills `Unused` with `GreedyRemainders`.
- `PackVlsm` collects each alignment gap.
- `HostPage` is a new record in `SubnetTypes.cs`.
- `Ipv4Prefix.IsContiguous` is used by `DescribeMask`.

---

## 4. DNS (PR15.04)

- `DnsClient` passes the pin to `UdpExchangeAsync` and `TcpExchangeAsync`.
- `OsDnsServers` adds the resolver files.
- `DnsProbeEngine.Map` maps the new statuses.

---

## 5. Trace, Path MTU and Pathping (PR15.05)

- `IcmpTraceEngine` works on a copy of the options and releases hops to `OnHop` in TTL order.
- `TraceStream` wraps the job with a channel.
- `PathMtuEngine` resolves once, checks the limits before each try and computes `Mtu`.
- `PathpingEngine` samples UDP and TCP hops toward the target with the hop's TTL.

---

## 6. Connections and Statistics (PR15.06)

- `NetworkWindowsTables` reads the IPv6 owner tables.
- `NetworkLinuxTables.GetOwnerPids` maps inodes.
- A new `NetworkMacTables` reads the macOS sysctls.
- Process names are cached for one call.

---

## 7. Routes (PR15.07)

- `NetworkRouteQuery` is a new record in `NetworkStackTypes.cs`.
- `NetworkLinuxNetlink` holds the rtnetlink dumps for routes and neighbors.
- `NetworkMacTables` parses the `rt_msghdr` messages of `NET_RT_DUMP`.

---

## 8. TLS (PR15.08)

- The validation callback of `TlsProbeEngine` records the certificate, the chain and the policy errors.
- The cipher comes from `SslStream.NegotiatedCipherSuite`.
- The name match uses `X509Certificate2.MatchesHostname`.

---

## 9. Neighbors (PR15.09)

- `NeighborResolve` uses the same layout as `NetworkWindowsTables`.
- On Linux and macOS the probe polls the neighbor table every 50 ms.
- `ProbeNeighbor` calls the async path and waits.

---

## 10. Adapters (PR15.10)

`NetworkInventoryEngine.Map` falls back to the IPv6 properties and to the platform readers. `LinuxDBus` wraps `Tmds.DBus.Protocol` for NetworkManager, systemd-networkd and systemd-resolved. `MacSystemConfiguration` reads the dynamic store.

- `NetworkHelper.Actions.cs` holds the new façade methods. `NetworkActionTypes.cs` holds `NetworkActionResult` and `DnsCacheEntry`.
- `WindowsNetworkActions` uses `IpReleaseAddress`, `IpRenewAddress` and the `MSFT_DNSClientCache` and `MSFT_DNSClient` WMI classes.
- `LinuxNetworkActions` and `MacNetworkActions` use the mechanisms of R-69 to R-73.

---

## 11. Elevation (PR15.11)

- `NetworkElevation.cs` holds `INetworkElevationProvider`, `NetworkOperation` and the attach point.
- Each listed operation asks `NetworkElevation.Route` before it runs. `GetDnsCache` asks only when the system refuses the read without rights.
- The provider is attached by the Vestigium console for `enable` and `--enable`, and the console process stays unprivileged.
- Requests carry plain values. Callbacks such as `OnHop` stay on the caller's side and are fed by the provider's progress messages.

---

## 12. Tests

See `PR15b -- TestSuite.md`.

---

## 13. Out of scope

As section 7 of `PR15 -- Requirements.md`.

---

## 14. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR15 implementation. |
| 2 | 29 Dec 2026 | Nathaniel Wilkinson | Renumbered to PR15 and added the actions and elevation parts. |
| 3 | 29 Dec 2026 | Nathaniel Wilkinson | Noted the DNS cache listing rule and the consumers of the elevation provider. |
