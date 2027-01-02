# Vestigium.Helpers.Network.Elevated — Design Specification

**Application:** Vestigium.Helpers.Network.Elevated
**Document ID:** VEST-HLP-NETWORK-ELEVATED-DES-001
**Version:** 1a
**Status:** Active — PR01 + Helpers.Network PR16 + Helpers.Network PR17 + Helpers.Network PR18 + Helpers.Network PR19 (1.4.0)
**Date:** 30 December 2026
**Target:** .NET 10 LTS / `net10.0`
**Companions:** `Requirements-Rev1a.md`

---

## 1. Architecture

```
Host App (unprivileged)
  └─ NetworkHelper ──► NetworkElevation.Current (ElevatedNetworkProvider)
                             │  Length-prefixed JSON frames (64 KiB max req)
                             │  Windows: ACL-locked Named Pipe (SID + PID)
                             │  Linux/macOS: 0700 dir / 0600 Unix Socket (PEERCRED)
                             ▼
             Vestigium.Helpers.Network.Elevated.Host (elevated)
               └─ ElevationHostServer ─► RequestValidator ─► OperationDispatcher
                                                                 ├─ Vestigium.Helpers.Network
                                                                 └─ MacDhcpCommand (/usr/sbin/ipconfig)
```

---

## 2. Key Components

| File | Responsibility |
|---|---|
| `ElevationTypes.cs` | Public options (`ElevationOptions`), enums (`ElevationMethod`, `ElevationSessionKind`, `ElevationStartStatus`, `ElevationSessionEndedReason`), result records, and `IElevationLauncher`. |
| `ElevationFrame.cs` | Protocol version 1, 4-byte LE length-prefixed UTF-8 JSON frame codec, 64 KiB request limit, message DTOs. |
| `RequestValidator.cs` | Fixed 12-operation allow-list (adds `IcmpEchoSeries`), socket-only subset for `setcap`, and per-request bounds/format/interface checks. `Pathping` accepts `ProbesPerHop` 1-30, `SampleIntervalMs` 0-60000, and optional `ParallelHops` 1-30. Trace validation is unchanged. |
| `OperationDispatcher.cs` | Dispatches validated requests to `Vestigium.Helpers.Network` (including `Pathping` with up to 1,000 samples/hop, `SampleIntervalTicks`, >= 1 ms minimum interval for >1 samples, <= 4 MiB JSON at 1,000×30, pass-through phase timings, and `IcmpEchoSeries` with coalesced `IcmpEchoSeriesProgress` frames; older helpers return `UnknownOperation`) (including `PathMtu` `LimitToAdapterMtu` and `StartWithMaxPayload` within the forwarded remaining budget) and `MacDhcpCommand`, forwarding `IcmpTraceHop` and `PathpingHop` progress frames. `Pathping` runs the whole pipelined path ping with `ParallelHops` from the request, or 10 when it is null, and writes each sampled `PathpingHop` progress frame when that hop finishes (`OnHopCompleted`) before the result. |
| `MacDhcpCommand.cs` | Fixed `/usr/sbin/ipconfig set <iface> NONE|DHCP` invocation on macOS with `UseShellExecute=false` and system-verified interface name. |
| `HelperLocator.cs` | Resolves `elevated/<rid>/` (or root-owned `SetcapHelperDirectory`) and restores the Unix execute bit when missing. |
| `PeerCheck.cs` | Windows pipe PID P/Invokes, Linux `SO_PEERCRED`, macOS `LOCAL_PEERCRED`/`LOCAL_PEERPID`, Unix `setsid()`, and Linux `statx` root-ownership check. |
| `WindowsPipeChannel.cs` | Single-instance `FirstPipeInstance` named pipe server with launching-user SID allow + `NetworkSid` deny, and `Identification` client. |
| `UnixSocketChannel.cs` | Client-hosted `0700` dir / `0600` Unix domain socket listener with peer verification and automatic directory cleanup. |
| `WindowsLauncher.cs` | Starts helper with `UseShellExecute=true`, `Verb="runas"`, hidden window; maps `ERROR_CANCELLED` (1223) to `Declined`. |
| `UnixLauncher.cs` | Starts helper with `/usr/bin/sudo --`, `/usr/bin/pkexec`, or direct `setcap` execution, with fallback to the running `dotnet` host when `.NET` is user-local (e.g. `~/.dotnet`) and `sudo` resets `DOTNET_ROOT`. |
| `ElevationHostServer.cs` | Constant-time token + version + PID handshake, `setsid()` detach on Unix, 4-request concurrency cap, `Cancel`, `Shutdown`, idle timeout monitor, and client PID liveness monitor. |
| `ElevatedNetworkProvider.cs` | `INetworkElevationProvider` implementation owning interactive and one-command sessions, already-elevated in-process mode, frame multiplexing, and `SessionEnded` notifications. |
| `Host/Program.cs` | Helper entry point parsing launch arguments, connecting/accepting the peer-verified channel, and running `ElevationHostServer`. |

---

## 3. Packaging & Publishing

- `PackElevatedHost` target in `Vestigium.Helpers.Network.Elevated.csproj` restores and publishes the host framework-dependently for all 6 RIDs with `<DebugType>embedded</DebugType>` and excludes `.pdb` files.
- `build/Vestigium.Helpers.Network.Elevated.targets` is packed in both `build/` and `buildTransitive/` and copies `tools/<rid>/` (single RID when `RuntimeIdentifier` is set, all 6 when portable) to `elevated/<rid>/` on build and publish.
- `.github/workflows/publish-nuget.yml` includes the vNugetPub `Check symbols` step so symbol packages are validated before push.

## PR20

Status includes Helpers.Network PR20 (1.5.0). The new optional path ping fields pass through the existing result and progress frames. No new elevated operation is added.

## PR21

`OperationDispatcher` returns `NetworkConnection` rows carrying `OwnerStatus` through the existing JSON frames. `TcpConnectionState` is computed on read (`[JsonIgnore]`). The caller reapplies `FilterConnections` to elevated results so older helpers still honor updated filters. Protocol version stays 1.

## PR22

Rebuilt with `Vestigium.Helpers.Network` 2.9.0. No route operation is added and protocol version stays 1. `NetworkRoute`'s additive PR22 properties serialize and deserialize cleanly with `ElevationProtocol.JsonOptions`.
