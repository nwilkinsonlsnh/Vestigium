# PR01a — Network Diagnostics Gaps and Cross-Platform Support — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR01-IMP
**Version:** 1
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR01 -- Requirements.md`, `PR01b -- TestSuite.md`, `PR01c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Approach

This change is designed against `main` at `720ec5f`. It is implemented on `feature/PR01-Helpers-Network-network-diagnostics-gaps-and-cross-platform-support`, with one commit for each part.

- `NetworkHelper` stays the only façade. New readers are internal.
- New fields are `init` properties on existing records.
- Native calls are declared with `LibraryImport` or `DllImport` and guarded by `OperatingSystem` checks.
- Parsers take byte spans or text, so they can be tested with fixtures.

---

## 1. Parts

The parts are the same as in section 8 of `PR01 -- Requirements.md`.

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

---

## 2. Platforms, Egress and ICMP (PR01.02)

- `NetworkPlatform` chooses the reader. `NetworkStackEngine` uses it instead of the Windows-or-Linux choice.
- `EgressBind.Apply` gets a branch for each system.
- `IcmpTransport` has `WindowsIcmpTransport`, `LinuxIcmpTransport` and `MacIcmpTransport`. `IcmpEchoEngine`, `IcmpTraceEngine` and `PathMtuEngine` use it. `BoundIcmpEcho` is folded into it.
- Linux reads errors with `recvmsg` and `MSG_ERRQUEUE`.

---

## 3. Subnets (PR01.03)

- `SubnetEngine.Split` takes an optional limit and fills `Unused` with `GreedyRemainders`.
- `PackVlsm` collects each alignment gap.
- `HostPage` is a new record in `SubnetTypes.cs`.
- `Ipv4Prefix.IsContiguous` is used by `DescribeMask`.

---

## 4. DNS (PR01.04)

- `DnsClient` passes the pin to `UdpExchangeAsync` and `TcpExchangeAsync`.
- `OsDnsServers` adds the resolver files.
- `DnsProbeEngine.Map` maps the new statuses.

---

## 5. Trace, Path MTU and Pathping (PR01.05)

- `IcmpTraceEngine` works on a copy of the options and releases hops to `OnHop` in TTL order.
- `TraceStream` wraps the job with a channel.
- `PathMtuEngine` resolves once, checks the limits before each try and computes `Mtu`.
- `PathpingEngine` samples UDP and TCP hops toward the target with the hop's TTL.

---

## 6. Connections and Statistics (PR01.06)

- `NetworkWindowsTables` reads the IPv6 owner tables.
- `NetworkLinuxTables.GetOwnerPids` maps inodes.
- A new `NetworkMacTables` reads the macOS sysctls.
- Process names are cached for one call.

---

## 7. Routes (PR01.07)

- `NetworkRouteQuery` is a new record in `NetworkStackTypes.cs`.
- `NetworkLinuxNetlink` holds the rtnetlink dumps for routes and neighbors.
- `NetworkMacTables` parses the `rt_msghdr` messages of `NET_RT_DUMP`.

---

## 8. TLS (PR01.08)

- The validation callback of `TlsProbeEngine` records the certificate, the chain and the policy errors.
- The cipher comes from `SslStream.NegotiatedCipherSuite`.
- The name match uses `X509Certificate2.MatchesHostname`.

---

## 9. Neighbors (PR01.09)

- `NeighborResolve` uses the same layout as `NetworkWindowsTables`.
- On Linux and macOS the probe polls the neighbor table every 50 ms.
- `ProbeNeighbor` calls the async path and waits.

---

## 10. Adapters (PR01.10)

`NetworkInventoryEngine.Map` falls back to the IPv6 properties and to the platform readers.

---

## 11. Tests

See `PR01b -- TestSuite.md`.

---

## 12. Out of scope

As section 7 of `PR01 -- Requirements.md`.

---

## 13. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR01 implementation. |
