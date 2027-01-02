# PR16b — Path MTU Search Control and Refusal Origin — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR16-TEST
**Version:** 1
**Status:** Draft
**Date:** 30 December 2026
**Companions:** `PR16 -- Requirements.md`, `PR16a -- Implementation.md`, `PR16c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR16 changes. The cases map to section 3 of `PR16 -- Requirements.md`.

---

## 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets a new `PR16PathMtuTests.cs`, using xUnit. ICMP replies come from `IcmpTransportFactory.UseForTests` with the existing `FakeIcmpTransport` pattern of `PR15PlatformAndIcmpTests`. Adapters and routes come from the new `EgressLookup.UseForTests`. Elevation comes from a fake `INetworkElevationProvider` attached with `NetworkElevation.Attach`, as in `PR15AdaptersActionsElevationTests`. `PR16PathMtuTests` and `PR15AdaptersActionsElevationTests` share the `CrossPlatform.SharedNetworkState` collection, which disables parallelization with every other collection because `NetworkElevation` and `NetworkTestHooks.ProcRoot` are process-wide. Each test restores the previous state, and the test class checks that restoration in `Dispose`.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets a new `PR16PathMtuForwardingTests.cs`, using `OperationDispatcher`, `ElevationFrame` and the `SameUserHostLauncher` and `InMemoryChannelPair` helpers.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps its tests, including `PathMtuTests` and `AdapterMtuTests`.
- Existing tests updated for PR16: `PR15AdaptersActionsElevationTests.PR15_U46_Project_file_is_2_2_0_and_MIT` expects 2.3.0; `PR01ProtocolAndValidationTests.PR01_U01_Project_files_and_solution_match_R01_to_R05` expects Elevated 1.1.0; the package test in `PR01PlatformAndSessionTests` expects Elevated 1.1.0 with a dependency on Helpers.Network 2.3.0.
- The name of each new test method starts with `PR16_` and the number of its case.

---

## 2. Cases

A case marked with a platform runs only there and is skipped elsewhere. Fixture cases run everywhere.

| ID | Requirement | Case | Expected | Platform |
|---|---|---|---|---|
| U-01 | R-01, R-09 | Default options, and a default run against a fake transport. | Both new options are false; the probe order is that of 2.2.0; the adapter MTU is still reported. | All |
| U-02 | R-04, R-05, R-06, R-08 | IPv4, adapter MTU 1500, `MaxPayload` 8972, cap on. | `AdapterMtu` 1500, `RequestedMaxPayload` 8972, `EffectiveMaxPayload` 1472; no probe is larger than 1472. | All |
| U-03 | R-05, R-06 | One adapter with IPv4 MTU 1500 and IPv6 MTU 1400; IPv4 and IPv6 destinations with `Family` Pv4 and Pv6. | IPv4 reports 1500 and caps at 1472; IPv6 reports 1400 and caps at 1352. | All |
| U-04 | R-06 | Cap on: adapter MTU 9000 with the default maximum; adapter MTU 1500 with `MaxPayload` 1000; cap off with `MaxPayload` 8972. | Effective maximum 1472, 1000 and 8972; the adapter MTU is reported in each. | All |
| U-05 | R-05, R-07 | No adapter, a null MTU, MTU 0, an MTU of 28, and a lookup that throws. | `AdapterMtu` is null; the effective maximum equals the requested maximum; the search runs. | All |
| U-06 | R-07 | Cap on, adapter MTU 1280, `MinPayload` 1400. | `Failed`; no probe is sent. | All |
| U-07 | R-02, R-03, R-04 | Two adapters. `InterfaceIndex` of the second; `SourceAddress` of the second; a source address that is not on the chosen interface; a negative index. | The second adapter twice; then `ArgumentException` and `ArgumentOutOfRangeException`, as `EgressBind.Validate`. | All |
| U-08 | R-03, R-04 | Unpinned: the local address chosen by the system matches an adapter; no local address, with overlapping routes; two routes of the same prefix with different metrics; a route with only an interface name. | The adapter of the local address; the longest prefix; the lowest metric; the adapter matched by name. | All |
| U-09 | R-03, R-04 | Loopback `127.0.0.1` and `::1`; an IPv6 link-local destination with a scope; `Family` Pv4 with an IPv6 literal; a cancelled lookup. | The loopback adapter; the scoped adapter; `ArgumentException`; cancellation. | All |
| U-10 | R-02, R-05, R-36 | `GetEgressAsync` to `127.0.0.1` and `::1` on the real system; normalize MTU values. | Linux and macOS: a loopback adapter with a positive MTU, without elevation. Windows: `null` MTU and maximum payload when the system reports -1 or another unusable value, otherwise the usable value exactly; the search keeps its requested limit when the MTU is unknown. | All |
| U-11 | R-05, R-36 | Linux fallback files under `NetworkTestHooks.ProcRoot`, with the .NET MTU missing. | IPv6 reads the `/proc/sys/net/ipv6` value; IPv4 reads the `/sys/class/net` value. | All |
| U-12 | R-08, R-13 | A run with both options on, reusing one `PathMtuOptions`. | The caller's options are unchanged. | All |
| U-13 | R-10 | Largest size first; every probe passes. | Exactly one probe, at the effective maximum; `HitCeiling` true; MTU is that payload plus headers. | All |
| U-14 | R-11 | Largest size first; the path carries up to 1400 bytes. | First probe the maximum, second the minimum, then bisection below the maximum; `LargestPayload` is 1372 for IPv4; no size is probed twice. | All |
| U-15 | R-11 | Largest size first; the maximum is too big and the minimum fails. For IPv4 and IPv6. | Two probes; `Failed`; no `LargestPayload`. | All |
| U-16 | R-12 | Largest size first; the maximum times out; the minimum passes. Repeat with a minimum that times out. | Falls back to the minimum and bisects below the maximum without probing the maximum again; `HitCeiling` false. The repeat stops after two probes. | All |
| U-17 | R-12, R-13 | Largest size first; the maximum returns a payload-restricted reply or another unreachable reply. | `Unknown`; falls back to the minimum. | All |
| U-18 | R-13 | Largest size first with `MinPayload` equal to the effective maximum, passing and failing. | One probe in each run. | All |
| U-19 | R-14 | Largest size first with `MaxProbes` 1, 2 and 64; a transport where every size above the minimum times out or alternates. | Never more than `MaxProbes`; `LimitReached` is `MaxProbes` when it stops the search. | All |
| U-20 | R-14, R-13 | Largest size first with a short `MaxDuration`; cancellation during the second probe. | `LimitReached` is `MaxDuration`; cancellation returns `Cancelled` with the tries so far. | All |
| U-21 | R-15, R-16 | A fake transport returning passed, too-big without an origin, too-big with each origin, and unreachable. | `PathMtuOutcome` values and the search are unchanged; only too-big tries have `TooBigOrigin`; a missing origin is `Unknown`; `Detail` is copied. | All |
| U-22 | R-17, R-18, R-36 | Linux error-queue fixtures: local `EMSGSIZE`, ICMP type 3 code 4 from `192.0.2.1`, ICMPv6 type 2 from `2001:db8::1`, and another unreachable. | `Local`; `Path` with `192.0.2.1`; `Path` with `2001:db8::1`; not too big. | All |
| U-23 | R-18, R-36 | Linux raw-socket packets and macOS packets through `ParseLinuxPacket` and `ParseMacReply`, for IPv4 and IPv6. | Both map ICMP type 3 code 4 and ICMPv6 type 2 to `Path` with the sender. | All |
| U-24 | R-17, R-36 | The internal conversion of a send-time `SocketError.MessageSize` on Linux and macOS, without a pending error-queue entry. | `TooBig` with `Local`, `Detail` `MessageTooLong`, and no `ReplyAddress`. | All |
| U-25 | R-17, R-19 | `MapWindowsError` with 10040 and 11009; `MapWindowsStatus` with 11009 and responder `192.0.2.1` or `2001:db8::1`. | 10040 is `Local`; 11009 with a responder is `Path` and keeps that responder; no-reply errors have no `ReplyAddress`. | All |
| U-26 | R-20, R-21 | Windows 11009 fixtures: size above a known adapter MTU at 5 ms; no distinct reply at 0.4 ms; no distinct reply at 12 ms within the adapter MTU; a returned address equal to the destination; a distinct router at 0.4 ms. | `Local`; `Local`; `Unknown` for a reply status and `Local` for a no-reply error; the destination is not treated as distinct; the router is `Path`. `Detail` names the rule. | All |
| U-27 | R-19, R-23 | Windows echo and trace to loopback; existing trace fixtures. | `IcmpEchoReply.Address` and trace hops are as before. | Windows |
| U-28 | R-22 | Linux: a send or receive `MessageSize` with a pending ICMP error-queue entry, and without one, through the internal handler. | The entry decides when present; otherwise send is `Local` and receive is `Unknown`. | All |
| U-29 | R-24, R-25 | A forbidden first probe with a fake provider; the four combinations of the two options. | The provider receives both options and returns the new result fields unchanged. | All |
| U-30 | R-24, R-36 | `OperationDispatcher` runs a `PathMtu` request against a controlled adapter with a known MTU and with the Windows unknown-MTU sentinel; then it and `SameUserHostLauncher` run to loopback. The host also probes a real local adapter with a known MTU when one exists. | The helper caps a known adapter, probes the effective maximum first and returns `AdapterMtu`, both maximums and the try fields. Each option works independently. An unknown Windows loopback MTU is returned as `null` and keeps the requested limit. | All |
| U-31 | R-25, R-26 | Deserialize a 1.0.0-format request and a 1.0.0-format result without the new fields; serialize a result with null fields. | Both are read; missing options mean false; missing result fields are null; null fields are not written; protocol version is 1. | All |
| U-32 | R-14, R-27 | Forbidden first probe with `MaxProbes` 64, 2 and 1; a remaining duration below 100 ms. | The provider receives 63 and 1 probes and a reduced duration; with 1 probe or too little time the provider is not called and `LimitReached` names the limit. | All |
| U-33 | R-14, R-27 | Elevated dispatch is simulated in the cross-platform tests: a fake provider runs a second search with the forwarded limits against the same fake transport. | The attempts of the caller and the forwarded run together never exceed the caller's `MaxProbes`. | All |
| U-34 | R-23, R-28, R-36 | Echo, trace and pathping over a fake transport; a scan of the new source files for `Process.Start`; project references. | Their results are unchanged; the new lookup starts no process; Helpers.Network does not reference Elevated. | All |
| U-35 | R-32 | Both package project files and the host project file; locally packed packages. | 2.3.0 and 1.1.0; MIT; release notes present; Elevated depends on 2.3.0. | All |
| U-36 | R-15, R-29 | Compile a consumer that uses the 2.2.0 constructors and deconstructs `PathMtuTry`, `PathMtuResult` and `PathMtuElevationRequest`. | It compiles and runs. | All |

---

## 3. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the `windows-latest` job also runs the existing `Vestigium.Helpers.Network.Tests` for changes under `Helpers/Network/` and `Tests/Helpers/Network/`. No new workflow is needed. All of these build from source before publishing.

---

## 4. Manual Cases

Run T-01 to T-04 from source on the feature branch, with a small console program that references both library projects, before publishing.

| ID | Requirement | Steps | Expected | Result |
|---|---|---|---|---|
| T-01 | R-01 to R-10 | `PathMtu` to `1.1.1.1` with `MaxPayload` 8972 and both options on, on each system with a 1500 adapter. | `AdapterMtu` 1500; one passed try at 1472; MTU 1500. | Pending. |
| T-02 | R-15 to R-21 | The same run with `LimitToAdapterMtu` off. | The 9000-byte try is `TooBig`, `Local`, with no responder; the final MTU is 1500. | Pending. |
| T-03 | R-05, R-18 | `PathMtu` to an IPv6 destination, and to a destination behind a path with a smaller MTU, such as a VPN. | The IPv6 adapter MTU is used; a router refusal is `Path` with the router's address. | Pending. |
| T-04 | R-24 to R-27 | Run T-01 through the elevated helper on each system. | The same result fields. | Pending. |
| T-05 | R-34 | The user publishes both packages with vNugetPub. | 2.3.0 and 1.1.0 are on NuGet. | Pending. |

---

## 5. Not covered

- Networks that block ICMP entirely.
- Changing adapter MTUs in CI.
- Every combination of Linux policy routing rules.

---

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 30 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR16 test cases. |
