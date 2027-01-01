# Vestigium.Helpers.Network.Elevated — Requirements Specification

**Application:** Vestigium.Helpers.Network.Elevated
**Document ID:** VEST-HLP-NETWORK-ELEVATED-SRS-001
**Version:** 1a
**Status:** Active — PR01
**Date:** 30 December 2026
**Target:** .NET 10 LTS / `net10.0`
**Companions:** `DesignSpec-Rev-1a.md`
**Package:** `Vestigium.Helpers.Network.Elevated` (1.4.0, MIT)

---

## 0. Purpose

`Vestigium.Helpers.Network.Elevated` runs the fixed allow-list of privileged network operations for `Vestigium.Helpers.Network` in a short-lived elevated helper process (`Vestigium.Helpers.Network.Elevated.Host`) while keeping the host application unprivileged.

---

## 1. Projects and Dependency

- `Helpers/Network/Vestigium.Helpers.Network.Elevated` is a `net10.0` library published as NuGet package `Vestigium.Helpers.Network.Elevated` 1.4.0 under MIT (updated as part of Helpers.Network PR19).
- `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host` is a `net10.0` executable (`WinExe` on Windows, `Exe` on Linux/macOS, `IsPackable=false`) packed inside the library package under `tools/<rid>/`.
- Both reference `Vestigium.Helpers.Network` 2.6.0. `Vestigium.Helpers.Network` does not reference this package and exposes internals through `InternalsVisibleTo`.
- Tests live in `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` (`net10.0`, xUnit) and run on `windows-latest`, `ubuntu-latest`, and `macos-latest` in `.github/workflows/network-tests.yml`.

---

## 2. Allow-List and Validation

Only the 11 `NetworkOperation` values are accepted:
`IcmpEcho`, `Trace`, `PathMtu`, `Pathping`, `GetConnections`, `ProbeNeighbor`, `ReleaseDhcp`, `RenewDhcp`, `FlushDnsCache`, `GetDnsCache`, `RegisterDns`, `IcmpEchoSeries`, plus control messages `Hello`, `Cancel`, and `Shutdown`.

- Route changes, arbitrary commands, file paths, and scripts are refused.
- Every request input is validated in the helper before execution (valid IP/hostname, bounds within `Vestigium.Helpers.Network` limits, existing network interface name for DHCP actions).
- At most 4 concurrent requests run at once; `Cancel` cancels one running request.
- `PathMtu` forwards optional nullable `LimitToAdapterMtu` and `StartWithMaxPayload` flags and returns the extended `PathMtuResult` fields within the caller's remaining probe and duration budget. Protocol version stays 1 so 1.0.0 and 1.1.0 messages remain mutually readable. When the outgoing adapter MTU is unknown, including the Windows loopback interface, `AdapterMtu` is `null` and the requested limit is kept.
- `IcmpEchoSeries` runs paced non-blocking echo series (1–10,000 echoes, >= 1 ms interval for >1 echoes), streams `IcmpEchoSeriesProgress` frames, and returns ordered results and timings.
- `Pathping` accepts up to 1,000 samples/hop, optional `SampleIntervalTicks`, rejects effective interval < 1 ms when `SamplesPerHop > 1` (default 100 samples every 10 ms), returns `SampleDetails` in progress and final frames, and returns `DiscoveryElapsed`/`SamplingElapsed`/`TotalElapsed`.
- `Pathping` runs the whole path ping, including discovery and sampling. The request carries optional nullable `ParallelHops`; `null` means 10. `ProbesPerHop` is 1-30, `SampleIntervalMs` is 0-60000, and `ParallelHops`, when present, is 1-30. Sampled-hop `PathpingHop` progress frames are sent when each hop finishes (`OnHopCompleted`) and finish before the result; the caller buffers `OnHop` into hop order and reports `NetworkProgress` in completion order. Protocol version stays 1.
- The helper starts no child processes except `/usr/sbin/ipconfig set <interface> NONE|DHCP` on macOS (no shell, interface verified against the system's interface list).

---

## 3. Elevation, Channel Security, and Lifetime

- **Windows**: `app.manifest` requests `requireAdministrator`; client launches via `UseShellExecute=true`, `Verb="runas"`, hidden window. Single-instance named pipe (`FirstPipeInstance`) whose ACL allows only the launching user's SID and denies `NetworkSid`; client connects with `TokenImpersonationLevel.Identification`; both sides verify peer PID.
- **Linux**: Client launches via `/usr/bin/sudo -- <helper> ...` (or `/usr/bin/pkexec` when `ElevationMethod.Pkexec` is chosen, or direct execution from a root-owned `SetcapHelperDirectory` for socket-only operations).
- **macOS**: Client launches via `/usr/bin/sudo -- <helper> ...`.
- **Unix socket**: Client creates a `0700` private directory under `$XDG_RUNTIME_DIR` or temp, binds a `0600` Unix domain socket, verifies peer credentials (`SO_PEERCRED` on Linux, `LOCAL_PEERCRED` + `LOCAL_PEERPID` on macOS), and deletes the directory on close.
- **Handshake**: First frame is `Hello` with protocol version 1, client PID, and a one-time 256-bit random token checked in constant time.
- **Helper lookup**: Only `elevated/<rid>/` beside the application or the configured root-owned `setcap` folder; never `PATH` or the NuGet cache. Restores the execute bit on Unix if missing.
- **Lifetime**: Interactive sessions exit on `StopAsync` (`Shutdown`), client exit, or 5 idle minutes (configurable via `ElevationOptions.IdleTimeout`). One-command sessions exit immediately when the command completes. Already-elevated processes run in-process without starting a helper.

---

## 4. Packaging

- Six framework-dependent RID builds (`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`) under `tools/<rid>/`.
- `<DebugType>embedded</DebugType>` on library and host; no `.pdb` files packed.
- `build/` and `buildTransitive/` `.targets` copy the matching RID (or all six for portable consumers) to `elevated/<rid>/` in output and publish directories.

## PR20

`Vestigium.Helpers.Network.Elevated` 1.5.0 depends on `Vestigium.Helpers.Network` 2.7.0. The helper runs the updated path ping and returns the new optional timing fields. Older results without those fields are read as `null`. Protocol version stays 1.

## PR21

`Vestigium.Helpers.Network.Elevated` 1.6.0 depends on `Vestigium.Helpers.Network` 2.8.0. The helper runs the updated `GetConnections` and returns each row with its own owner, empty UDP state, and `OwnerStatus`. Protocol version stays 1.

## PR22

`Vestigium.Helpers.Network.Elevated` 1.7.0 depends on `Vestigium.Helpers.Network` 2.9.0. `GetRoutes` is not an elevated operation; the helper is rebuilt with 2.9.0 and protocol version stays 1.
