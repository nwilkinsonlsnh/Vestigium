# PR01 — Requirements

**Application:** Vestigium.Helpers.Network.Elevated
**Status:** Draft
**Release:** PR01 — Cross-Platform Elevated Network Helper
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network.Elevated PR01 adds `Vestigium.Helpers.Network.Elevated`, a new package that runs the few network operations that need administrator or root rights in a separate elevated helper process. It follows the pattern of `Vestigium.Helpers.Watch.Dns` and extends it to Linux and macOS. The package is published to NuGet as 1.0.0 under MIT.

This is part 02 of the 12 slices of the Vestigium-CLI 1.4.0 release, in the order listed in Helpers.Network PR15 and Console PR06. It depends on Helpers.Network PR15, whose `Vestigium.Helpers.Network` 2.2.0 must be published first. Console PR06 follows it.

Done means:

- A host attaches the elevation provider and opens one elevated session on request. In this release the host is the Vestigium console: `enable` in the interactive console, and `vestigium --enable <tool> ...` from a normal shell. Later, GUI applications such as PingIQ, TraceIQ and NicIQ can use the same package to elevate one action.
- Windows shows UAC, and Linux and macOS ask through `sudo` in the terminal, or through `pkexec` on a desktop.
- The host process stays unprivileged. Only the allow-listed privileged operations run inside the helper.
- The helper runs only the allow-listed operations with checked inputs.
- The helper exits when the session ends: on `disable` or console exit in the interactive console, after 5 minutes without a request, or as soon as the one command of `--enable` finishes.
- `Vestigium.Helpers.Network.Elevated` 1.0.0 is on NuGet.

## 2. Motivation

Some network operations need rights: raw ICMP on Linux, UDP and TCP trace hops on Windows, other users' process owners, and the DHCP and DNS cache actions of vIpConfig. Running the whole application elevated is more than those operations need.

`Vestigium.Helpers.Watch.Dns` already ships an elevated helper: a windowless executable with a `requireAdministrator` manifest, packed under `tools/`, copied next to the application by `build/Vestigium.Helpers.Watch.Dns.targets`, and reporting over an ACL-locked named pipe in `WatchPipe.cs`. It is Windows-only, runs one fixed job and only writes rows out.

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 Projects and Dependency

| ID | Requirement |
|---|---|
| R-01 | `Helpers/Network/Vestigium.Helpers.Network.Elevated` is a `net10.0` library that is the package. It holds the client side: the provider, the launchers and the channel. |
| R-02 | `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host` is a `net10.0` executable with `IsPackable` false. It is the helper process and is shipped inside the package. On Windows it is windowless. |
| R-03 | Both reference `Vestigium.Helpers.Network` 2.2.0. `Vestigium.Helpers.Network` does not reference this package. The host uses the internal implementations of that library through `InternalsVisibleTo` (Q-02). |
| R-04 | Applications call `NetworkHelper`. Only the host application attaches the provider and opens the session. Tools never start the helper themselves. |
| R-05 | The tests are `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `net10.0`, xUnit. The projects are listed under `/Helpers/Network/` and `/Tests/Helpers/Network/` in `Vestigium.slnx`. |

### 3.2 Allow-List and Protocol

| Operation | Input checked | Used by |
|---|---|---|
| `IcmpEcho` | Target, count, timeout, payload size, family, source address | vPing |
| `Trace` | Target, protocol, hops, probes, timeout, port, family, source address | vTrace |
| `PathMtu` | Target, family, payload limit, duration and probe limits | vTrace `--mtu` |
| `Pathping` | Target, samples, interval, hops, probes, timeout, family, source address | vPathPing |
| `GetConnections` | The fields of `NetworkConnectionQuery` | vNetstat |
| `ProbeNeighbor` | One IPv4 or IPv6 address and a timeout | vArp, only when access is refused |
| `ReleaseDhcp`, `RenewDhcp` | An interface index that exists on the machine | vIpConfig `/release`, `/renew` |
| `FlushDnsCache`, `RegisterDns` | No input | vIpConfig `/flushdns`, `/registerdns` |
| `GetDnsCache` | No input | vIpConfig `/displaydns`, only where reading the cache needs rights, which is Linux with systemd-resolved. On Windows `/displaydns` reads the cache in normal mode |

| ID | Requirement |
|---|---|
| R-06 | The helper accepts only the operations of `NetworkOperation` listed above, plus the control messages `Hello`, `Cancel` and `Shutdown`. Any other operation is refused. |
| R-07 | Every input is validated in the helper before it runs: addresses parse, numbers are within the library's limits, and an interface index exists. File paths, command lines and free-form scripts are never accepted. |
| R-08 | Messages are length-prefixed JSON frames. A request is at most 64 KiB. Each request has an ID, and progress messages such as trace hops carry that ID. |
| R-09 | `Cancel` stops one running request. At most four requests run at once. |
| R-10 | The helper starts no other process, with one exception: on macOS, DHCP release and the renewal after it run `/usr/sbin/ipconfig set <interface> NONE` or `DHCP` with an argument list, no shell, and an interface name taken from the system's own interface list (Q-05). |
| R-11 | Route changes are not on the allow-list in this release. |

### 3.3 Starting the Helper and the Channel

| ID | Requirement |
|---|---|
| R-12 | On Windows the host has an `app.manifest` with `requireAdministrator`. The client starts it with `UseShellExecute` and the `runas` verb, so UAC is shown. A declined prompt returns `Declined`. |
| R-13 | On Windows the helper hosts a named pipe with a random name, one instance and `FirstPipeInstance`. Its ACL allows only the SID of the launching user, which is passed at start, and denies network logons. The helper checks that the client process ID is the launching process, and the client checks that the server process ID is the helper it started. The client connects with `TokenImpersonationLevel.Identification`. |
| R-14 | On Linux the client starts the helper with `/usr/bin/sudo -- <helper> ...`, so the password is asked in the terminal. `ElevationMethod.Pkexec` uses `/usr/bin/pkexec` instead on a desktop. |
| R-15 | On Linux an administrator may instead install the helper in a root-owned folder and run `sudo setcap cap_net_raw,cap_net_admin+ep <helper>`. The client then starts it without a prompt. This covers the socket operations only. Operations that need root, such as the D-Bus actions and other users' process owners, report that `sudo` is needed (Q-06). |
| R-16 | On macOS the client starts the helper with `/usr/bin/sudo -- <helper> ...`. A signed `SMAppService` privileged helper is left for later, because it needs an Apple Developer account and notarization. |
| R-17 | On Linux and macOS the client creates a private folder with mode `0700` under `$XDG_RUNTIME_DIR` or the user's temporary folder, and binds a Unix domain socket with mode `0600` in it. The helper connects to that socket. The folder is removed when the session ends. |
| R-18 | On Linux and macOS the helper reads the peer credentials of the socket (`SO_PEERCRED` on Linux, `LOCAL_PEERCRED` and `LOCAL_PEERPID` on macOS) and accepts only the user named by `SUDO_UID` or `PKEXEC_UID` and the client process ID passed at start. The client accepts only a peer that is root, or the process it started when `setcap` is used. |
| R-19 | On every system the first message is `Hello` with a protocol version and a one-time random token passed at start. A mismatch closes the channel and ends the helper. |
| R-20 | The helper is found only in the `elevated/<rid>/` folder beside the application, or in the root-owned `setcap` folder named in the options. It is never searched for on `PATH` or in the NuGet cache. |

### 3.4 Session

| ID | Requirement |
|---|---|
| R-21 | `ElevatedNetworkProvider` implements `INetworkElevationProvider`. `StartAsync` opens the session and enables it. `StopAsync` disables it and shuts the helper down. The provider has two session kinds: an interactive session, started by `enable`, which serves privileged operations until it ends, and a one-command session, started by `vestigium --enable <tool> ...`, which serves that one command and ends as soon as it finishes (Q-07). |
| R-22 | When the process is already elevated, `StartAsync` enables the provider without starting a helper. The macOS DHCP release of R-10 is then run by the provider in the same process. |
| R-23 | The helper exits when the channel closes, when the client process ends, or on `Shutdown`. In an interactive session it also exits after 5 minutes without a request, like the `sudo` timestamp, and the provider reports that the session ended so the console can return to normal mode. In a one-command session the client stops the helper as soon as the command finishes (Q-07). |
| R-24 | On Linux and macOS the helper leaves the terminal's foreground process group after it connects, so Ctrl+C in the console cancels a request through `Cancel` and does not end the session. |
| R-25 | A failed start returns a result with `Declined`, `NotAvailable` or `Failed` and a reason. Nothing is retried without a new request. |

### 3.5 Packaging

| ID | Requirement |
|---|---|
| R-26 | The host is built framework-dependent for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64` and packed under `tools/<rid>/`. Framework-dependent builds can be produced by the `windows-latest` publishing job. |
| R-27 | The host and the library use `<DebugType>embedded</DebugType>`, and no `.pdb` is packed beside the helper. |
| R-28 | `build/Vestigium.Helpers.Network.Elevated.targets`, also packed in `buildTransitive/`, adds the helper files as content under `elevated/<rid>/` with copy to the output and publish folders, so a `PackAsTool` consumer such as Vestigium-CLI includes them. A consumer with a `RuntimeIdentifier` gets only that one; a portable consumer gets all six. |
| R-29 | On Linux and macOS the client restores the executable bit of the helper when it is missing. |
| R-30 | The package license is MIT through `PackageLicenseExpression`. |

### 3.6 Tests and Release

| ID | Requirement |
|---|---|
| R-31 | The tests run on `windows-latest`, `ubuntu-latest` and `macos-latest` in `.github/workflows/network-tests.yml`. |
| R-32 | The version is 1.0.0. |
| R-33 | At close-out, `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` and `DesignSpec-Rev-1a.md` and the package `README.md` are written from the code. |
| R-34 | After the feature is squash-merged into `main`, the user publishes `Vestigium.Helpers.Network.Elevated` 1.0.0 with vNugetPub through the `publish-nuget.yml` workflow and Trusted Publishing. |
| R-35 | After 1.0.0 is on NuGet, Console PR06 references it through a new `VestigiumNetworkElevatedVersion` property. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2026-12-29 | Decided | User | A separate elevated helper package, modeled on `Vestigium.Helpers.Watch.Dns`, named `Vestigium.Helpers.Network.Elevated`. | Requested by the user. The name follows `Vestigium.Helpers.Network.RawSocket`. |
| Q-02 | 2026-12-29 | Resolved | Design | The package depends on `Vestigium.Helpers.Network` and plugs in through `INetworkElevationProvider`. | Avoids a circular dependency and reuses the library's implementations. |
| Q-03 | 2026-12-29 | Resolved | Design | UAC on Windows, `sudo` on Linux and macOS, optional `pkexec` and `setcap` on Linux. | The standard elevation path of each system. |
| Q-04 | 2026-12-29 | Resolved | Design | The helper hosts the pipe on Windows; the client hosts the socket on Linux and macOS. | Keeps the socket owned by the normal user and leaves no root-owned file. |
| Q-05 | 2026-12-29 | Resolved | User | One fixed macOS system command is allowed for DHCP release: `/usr/sbin/ipconfig set <interface> NONE`, and `DHCP` to restore it, with no shell and a validated interface name. | Accepted by the user. macOS has no public API for releasing a DHCP lease. |
| Q-06 | 2026-12-29 | Resolved | Design | `setcap` is documented as a partial option. | File capabilities do not grant D-Bus authorization or access to other users' processes. |
| Q-07 | 2026-12-29 | Resolved | User | Least privilege: the console stays unprivileged, `enable` starts the helper for privileged operations only, the helper exits on `disable`, on console exit, or after 5 idle minutes, and `--enable` elevates one command. The helper package stays in this release. | Chosen by the user, so admin rights are held only while they are needed. |
| Q-08 | 2026-12-29 | Resolved | User | `/displaydns` works in normal mode where the system allows reading the cache without rights. `GetDnsCache` stays on the allow-list for Linux, where systemd-resolved requires administrator authentication to dump the cache. | Chosen by the user. |

No question is open.

## 5. Test Cases

The cases are proved by the tests in `PR01b -- TestSuite.md`.

| ID | Requirement | Case | Expected |
|---|---|---|---|
| TC-01 | R-06, R-07 | An unknown operation and an invalid input. | Refused. |
| TC-02 | R-12 to R-16 | Start a session on each system. | UAC or `sudo` is shown and the session opens. |
| TC-03 | R-13, R-18, R-19 | A connection from another process or with a wrong token. | Refused. |
| TC-04 | R-21, R-23 | Stop the session. | The helper exits. |
| TC-05 | R-26 to R-28 | Pack and consume the package. | Six RID folders, copied to `elevated/<rid>/`. |

## 6. Affected Documents

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md`, `DesignSpec-Rev-1a.md` | Written at close-out from the code, replacing `Placeholder.md`. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Written with usage, the allow-list and the per-system elevation notes. |
| `_Documentation/Vestigium.Documentation/_Solution/Vestigium_ProjectMap.md`, `Vestigium_Composition.md` | The new package and its dependency on `Vestigium.Helpers.Network`. |
| `nwilkinsonlsnh/Vestigium.Web`: `index.html` | The new package, with the website update of Arp PR01. |

## 7. Out of scope

- A signed macOS `SMAppService` helper.
- Route changes and other write operations.
- A permanently installed service or daemon.
- The console's `enable` and `disable` commands, which are Console PR06.

## 8. Path

The documentation is on `documentation/PR01-Helpers-Network-Elevated-cross-platform-elevated-network-helper`, from `main` at `720ec5f`. The implementation is on `feature/PR01-Helpers-Network-Elevated-cross-platform-elevated-network-helper`, after this documentation and Helpers.Network PR15 are on `main` and `Vestigium.Helpers.Network` 2.2.0 is on NuGet.

| Part | Project | Description |
|---|---|---|
| PR01.01 | Vestigium.Helpers.Network.Elevated | Review and squash-merge this documentation into `main`. |
| PR01.02 | Vestigium.Helpers.Network.Elevated | Create the client library, the host project and the test project (R-01 to R-05). |
| PR01.03 | Vestigium.Helpers.Network.Elevated | Add the IPC protocol, the allow-list and input validation (R-06 to R-11). |
| PR01.04 | Vestigium.Helpers.Network.Elevated | Add the Windows, Linux and macOS launchers and secure channels (R-12 to R-20). |
| PR01.05 | Vestigium.Helpers.Network.Elevated | Implement `INetworkElevationProvider` and the session lifetime (R-21 to R-25). |
| PR01.06 | Vestigium.Helpers.Network.Elevated | Add the RID-specific packaging and the `.targets` file (R-26 to R-30). |
| PR01.07 | Vestigium.Helpers.Network.Elevated tests | Add the tests and the CI matrix (R-31). |
| PR01.08 | Vestigium.Helpers.Network.Elevated | Set 1.0.0, write the living documents and README, move this folder to `Completed`, and squash-merge the feature into `main` (R-32, R-33). |
| PR01.09 | vNugetPub | The user publishes `Vestigium.Helpers.Network.Elevated` 1.0.0 (R-34). |
| PR01.10 | Vestigium.Suite | Console PR06 uses the package for `enable` and `disable` (R-35). |

## 9. Slices

- [x] `PR01a -- Implementation.md` — the change
- [x] `PR01b -- TestSuite.md` — what proves it
- [x] `PR01c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft for Helpers.Network.Elevated PR01: Cross-Platform Elevated Network Helper. |
| 2 | 29 Dec 2026 | Nathaniel Wilkinson | Applied the least-privilege model: the console's `enable` and `--enable` are the consumers, the idle timeout is 5 minutes, and a one-command session ends when the command finishes. Recorded the accepted macOS DHCP release command and `/displaydns` in normal mode. |
