# PR16a — Path MTU Search Control and Refusal Origin — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR16-IMP
**Version:** 1
**Status:** Draft
**Date:** 30 December 2026
**Companions:** `PR16 -- Requirements.md`, `PR16b -- TestSuite.md`, `PR16c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Approach

This change is designed against `main` at `47e3e93`. It is implemented on `feature/PR16-Helpers-Network-path-mtu-search-control-and-refusal-origin`, with one commit for each part.

- `NetworkHelper` stays the only façade. New readers are internal.
- New fields are nullable `init` properties on existing records, except the new options, which are `bool` properties defaulting to `false`.
- Native calls are declared with `LibraryImport` or `DllImport` and guarded by `OperatingSystem` checks.
- Parsers take byte spans or text, so they can be tested with fixtures.

---

## 1. Parts

The parts are the same as in section 8 of `PR16 -- Requirements.md`.

| Part | Project | Description |
|---|---|---|
| PR16.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR16.02 | Vestigium.Helpers.Network | Add the public egress interface lookup and the adapter MTU limit (R-01 to R-08). |
| PR16.03 | Vestigium.Helpers.Network | Add the largest-size-first search (R-09 to R-14). |
| PR16.04 | Vestigium.Helpers.Network | Record the origin, responder and detail of each too-big refusal on Windows, Linux and macOS (R-15 to R-23). |
| PR16.05 | Vestigium.Helpers.Network.Elevated | Forward the new options and return the new result fields through the elevated helper, within one shared search budget (R-24 to R-28). |
| PR16.06 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the tests and run them from source on Windows, Linux and macOS (R-29 to R-31). |
| PR16.07 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.3.0 and 1.1.0, update the package notes, READMEs and living documents, pack locally, move this folder to `Completed`, and squash-merge the feature into `main` (R-32, R-33). |
| PR16.08 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.3.0, then `Vestigium.Helpers.Network.Elevated` 1.1.0, through Trusted Publishing (R-34). |
| PR16.09 | Vestigium.Suite | Separate consumer slice, Trace PR02, moves to both packages and updates vTrace (R-35). |

---

## 2. Egress Lookup and Adapter MTU (PR16.02)

- New public types `NetworkEgressQuery` and `NetworkEgress` go in `EgressTypes.cs`. `NetworkHelper` gets `GetEgressAsync`.
- A new internal `EgressLookup` implements the lookup for both the public method and `PathMtuEngine`. `PathMtuEngine` calls the internal entry with the address it already resolved, so the target is still resolved once.
- `EgressLookup` takes an internal `IEgressSource`: the list of adapters with their IPv4 and IPv6 indexes and MTUs, the routes, and the local address the operating system chooses. `EgressLookup.UseForTests`, an `AsyncLocal` like `IcmpTransportFactory.UseForTests`, replaces it in tests.
- The default source reads `NetworkInterface.GetAllNetworkInterfaces()` directly for the chosen adapter. It does not call `NetworkInventoryEngine.Capture`, which also reads drivers, DHCP and DNS settings for every adapter. Routes come from `NetworkStackEngine.GetRoutes`, the same reader as `NetworkHelper.GetRoutes`.
- The local address is read by connecting a UDP socket of the destination's family to the destination and reading `LocalEndPoint`. Connecting a UDP socket selects a route and sends no datagram. The socket is disposed at once.
- An explicit `InterfaceIndex` matches the adapter index of the destination's family, and also the index that `EgressBind.TryGetInterfaceIndex` returns, so every index that `EgressBind.Validate` accepts finds its adapter. A source address matches with `EgressBind.AddressLivesOn`.
- A route without an index is matched by `NetworkRoute.InterfaceName`. Adapters that are down are skipped in the unpinned route fallback.
- Windows, Linux and macOS use the family-specific .NET property first. Linux falls back to `/proc/sys/net/ipv6/conf/<name>/mtu` for IPv6 and `/sys/class/net/<name>/mtu` for IPv4, through `NetworkTestHooks.ProcPath`. On Windows, the loopback interface reports an MTU of 4,294,967,295 (`0xFFFFFFFF`), which .NET reads as `-1`. `GetEgressAsync` returns `null` for `Mtu` and `MaxPayload`, and `PathMtu` keeps the previous limits, as it does for any unknown adapter MTU. Linux and macOS return their reported loopback MTUs.
- `PathMtuTypes.cs` gets `PathMtuOptions.LimitToAdapterMtu` and `PathMtuResult.AdapterMtu`, `RequestedMaxPayload` and `EffectiveMaxPayload`.
- `PathMtuEngine.RunAsync` starts its stopwatch after resolution, before the lookup. It computes the 2.2.0 maximum exactly as today into `RequestedMaxPayload`, including raising an implicit IPv6 default to `MinPayload`, and then applies the cap. The headers are `Ipv4HeaderOverhead` (28) and `Ipv6HeaderOverhead` (48).
- `NetworkInformationException`, `SocketException` and other read failures in the lookup make the MTU unknown for `PathMtu`; they do not fail the job. Cancellation is not swallowed.
- If the cap leaves no payload at or above `MinPayload`, `EffectiveMaxPayload` is the adapter's largest payload and the job returns `Failed` with no tries.
- If target resolution fails, the existing failed result is returned with the new fields null.

---

## 3. Largest Size First (PR16.03)

- `PathMtuTypes.cs` gets `PathMtuOptions.StartWithMaxPayload`.
- `PathMtuEngine` keeps one loop, so cancellation, the time limit, the probe limit, progress reports and elevation are checked the same way for both orders.
- With the option off, the loop is unchanged.
- With the option on:
  1. The first probe is `maxPayload`, after the adapter cap.
  2. `Passed`: set `largest` and stop.
  3. If `maxPayload` equals `MinPayload`, stop on any other outcome too.
  4. `TooBig`: set `hi` to `maxPayload - 1`.
  5. `Unknown`: add `maxPayload` to `unknown` and set `hi` to `maxPayload - 1`, since the maximum has already been tried and is not known to pass.
  6. After `TooBig` or `Unknown`, probe `MinPayload` through the existing `checkingMin` branch. If it fails, stop. If it passes, continue with `NextSize`, `lo = MinPayload + 1`.
- All probes go through the same `IcmpProbeRequest`, with `DontFragment` true and the caller's `InterfaceIndex` and `SourceAddress`.
- `PathMtuEngine.Classify` keeps its signatures and results.

Example with `LimitToAdapterMtu` and `StartWithMaxPayload`, IPv4, adapter MTU 1500, `MaxPayload` 8972, and a path that carries 1500: one try, payload 1472, size 1500, `Passed`, `HitCeiling` true.

Example with the same options and a path that carries 1400: first try 1472 is `TooBig` from the path, second try is payload 1 and passes, then bisection between 2 and 1471 finds payload 1372.

---

## 4. Refusal Origin (PR16.04)

- `PathMtuTypes.cs` gets the public enum `PathMtuTooBigOrigin` and the `PathMtuTry` fields `TooBigOrigin`, `ReplyAddress` and `Detail`.
- The internal `IcmpProbeReply` gets three `init` fields: the origin, the actual responder address, and a flag that says the reply is an ambiguous Windows 11009 and which Windows function produced it. Its positional constructor stays, so existing fakes compile.
- The existing `IcmpProbeReply.Address` is not changed. `IcmpEchoEngine`, `IcmpTraceEngine` and `PathpingEngine` read it as before.

Windows, in `WindowsIcmpTransport`:

- `SendV4` passes the raw `native.Address`, and `SendV6` passes the raw reply address, to an internal overload of `MapWindowsStatus`, together with the stopwatch time. The existing private and internal signatures can remain as wrappers.
- `MapWindowsError` and `MapWindowsStatus` become `internal`, or get internal overloads, so the cross-platform tests can call them. `MapWindowsError` for 10040 marks `Local`. For 11009 it marks an ambiguous no-reply error. Neither has a responder.
- `MapWindowsStatus` for 11009 keeps the raw responder. A successful echo records its actual responder too.
- `PathMtuEngine` resolves ambiguous Windows 11009 replies after the probe, because it knows the adapter MTU and the packet size. The order is the one in R-21. It knows this computer's addresses from `EgressLookup`. The resolving function is internal and pure, so tests run it on every system.
- `Detail` for a heuristic result is, for example, `PacketTooBig; Local: size 9000 exceeds adapter MTU 1500`.

Linux, in `LinuxIcmpTransport`:

- `ParseSockExtendedErr` marks `SoEeOriginLocal` with `LinuxEmsgsize` as `Local`, and ICMP and ICMPv6 too-big entries as `Path`, with `offender` as the responder.
- `ParseLinuxPacket` marks ICMP type 3 code 4 and ICMPv6 type 2 as `Path`, with `remote`.
- The send and receive catches for `SocketError.MessageSize` call `TryReadErrorQueue` and use a too-big entry when one is returned. Without one, the send catch returns `Local` and the receive catch returns `Unknown`.

macOS, in `MacIcmpTransport`:

- The send catch for `SocketError.MessageSize` returns `Local`, through an internal helper shared with Linux.
- `ParseMacReply` marks the matching ICMP type 3 code 4 and ICMPv6 type 2 messages as `Path`, with `remote`.

`PathMtuEngine` copies these fields into each `PathMtuTry`. A reply that `Classify` calls `TooBig` only because of its detail text, such as one from an existing fake, gets `TooBigOrigin = Unknown`. The recorded `RoundtripTimeMs` stays as the transport reports it; displaying it as `-` is up to the consumer.

---

## 5. Elevated Forwarding (PR16.05)

- `NetworkElevation.cs`: `PathMtuElevationRequest` lives in `Vestigium.Helpers.Network`. It gets `public bool? LimitToAdapterMtu { get; init; }` and `public bool? StartWithMaxPayload { get; init; }`.
- `PathMtuEngine` sets both on the request and subtracts the used probes and elapsed time from `MaxProbes` and `MaxDurationMs`. The forwarded duration is rounded down to whole milliseconds.
- The existing validation ranges stay. No new validation is needed for boolean fields.
- `OperationDispatcher` in `Vestigium.Helpers.Network.Elevated` sets `opts.LimitToAdapterMtu = req.LimitToAdapterMtu ?? false` and `opts.StartWithMaxPayload = req.StartWithMaxPayload ?? false`. It already serializes the whole result, so the new result fields return without a separate mapping. The Elevated package is rebuilt against 2.3.0.
- `ElevationProtocol.JsonOptions` keeps ignoring unknown members and leaving out nulls. `ProtocolVersion` stays 1.
- The version of `Vestigium.Helpers.Network.Elevated.Host` follows the Elevated package.

---

## 6. Tests

See `PR16b -- TestSuite.md`.

---

## 7. Out of scope

As section 7 of `PR16 -- Requirements.md`.

---

## 8. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 30 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR16 implementation. |
