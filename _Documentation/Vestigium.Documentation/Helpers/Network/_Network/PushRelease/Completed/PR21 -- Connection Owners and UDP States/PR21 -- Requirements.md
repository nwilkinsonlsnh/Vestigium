# PR21 — Requirements

**Application:** Vestigium.Helpers.Network
**Status:** Completed — 1 January 2027
**Follow-up:** PR21.09 is done by the user; PR21.10–PR21.11 follow in Vestigium.Suite.
**Release:** PR21 — Connection Owners and UDP States
**Slices:** a implementation, b test suite, c documentation

## 1. Summary

Helpers.Network PR21 makes the list of network connections match what the operating system reports. Each row is read directly from the system together with the program that owns it, so programs that share a port no longer get the wrong name. UDP rows no longer say they are listening. The library also tells a connection that has no owner apart from one whose owner is hidden because administrator rights are needed.

The result is published as `Vestigium.Helpers.Network` 2.8.0, a minor version because the public API only gains new members. `Vestigium.Helpers.Network.Elevated` moves to 1.6.0 because the elevated helper runs its own bundled copy of the library. Both packages stay MIT.

## 2. Motivation

The user compared Windows `netstat -ano` with vNetstat in Vestigium.Suite, which uses `NetworkHelper.GetConnections`.

| Place | What 2.7.0 does | Cost | Fixed by |
|---|---|---|---|
| `NetworkStackEngine.GetConnections` | Marks every UDP row with State `"Listen"`. UDP has no connection state, and Windows netstat leaves its State blank. `ListeningOnly` keeps every row whose State is `"Listen"`. | The user sees a state that does not exist. In the user's test, `--listening` returned 109 rows, including 38 UDP rows, alongside 71 TCP listeners. | R-11, R-13 |
| `EnrichOwners` and the platform owner readers | Builds rows from .NET `IPGlobalProperties`, then looks up owners by address and port. Each platform stores owners in a dictionary, and the engine falls back to matching by port only. | UDP port 5353 had four owners in netstat: 39232, 1460, 38168 and 44808. vNetstat showed msedge, 39232, on all four rows. | R-01 to R-08 |
| `connectedMap` | Fills in the other side of connected UDP sockets only on Linux. | Windows and macOS rows such as a browser's QUIC traffic on UDP `0.0.0.0:49515` to `172.217.112.4:443` show no remote side. | R-06, R-08 |
| `NetworkConnection`, `NetworkMacTables.ParsePcbListN` | Has no structured TCP state, and does not record whether a missing owner is absent or simply unknown. macOS marks every socket without a process ID as hidden, which can include closed connections waiting to expire. | Each app has to interpret state text itself, and a connection with no owner can be shown as "Needs admin". | R-09 to R-13 |

## 3. Specification

What the release requires. This file wins on scope. The slices do not add scope.

A `Q-` number refers to a decision in section 4.

### 3.1 Rows and Their Owners

| ID | Requirement |
|---|---|
| R-01 | On Windows, Linux and macOS, build each `NetworkConnection` directly from the operating system's table entry, with that entry's own owner. Do not replace an owner by matching another row's address or port. Remove the port-only fallback from `GetConnections`. Only the lookup of a program's name from its process ID may be shared between rows. |
| R-02 | Return one row for every valid entry in the system tables, before applying the caller's filters. If the system lists the same local address, port and process twice, such as UDP `0.0.0.0:3702` with the same PID, return both rows. Do not deduplicate, and do not merge rows from separate readers into additional rows. The exact list can differ slightly from a later `netstat` run because connections open and close. |
| R-03 | Return rows in this order: TCP rows that are not listening, TCP listening rows, then UDP rows. Within each group, put IPv4 before IPv6 and keep the order of the system table. Preserve existing address formatting, and on Windows include a nonzero IPv6 scope, such as `fe80::1%12`, as .NET does. TCP listening rows and UDP rows without a remote endpoint have `null` `RemoteAddress` and `RemotePort`. Other TCP rows keep the remote address and port that the system reports. |
| R-04 | On Windows, read IPv4 and IPv6 with `GetExtendedTcpTable` (`TCP_TABLE_OWNER_PID_ALL`) and `GetExtendedUdpTable` (`UDP_TABLE_OWNER_PID`). Use `MIB_TCPROW_OWNER_PID`, `MIB_TCP6ROW_OWNER_PID`, `MIB_UDPROW_OWNER_PID` and `MIB_UDP6ROW_OWNER_PID`. The owner-module tables add creation details and module information but no remote UDP endpoint, so they are not needed. |
| R-05 | On Linux, build rows from `/proc/net/tcp`, `/proc/net/tcp6`, `/proc/net/udp` and `/proc/net/udp6`, including each TCP row's state and each UDP row's remote endpoint. Scan `/proc/<pid>/fd` once per call and match each row through its own inode. The current Linux code already reads inodes, but then collapses the results into a dictionary keyed by endpoints. If several processes share one socket, for example after a parent starts a child, return one row and use the lowest process ID, so the result is repeatable. |
| R-06 | On macOS, build rows from `sysctl` `net.inet.tcp.pcblist_n` and `net.inet.udp.pcblist_n`. Each entry already contains the local and remote endpoints, the process IDs, and, for TCP, the TCP state. Return one row per entry and fill in UDP remote endpoints. Use libproc only as `PR21a -- Implementation.md` describes. macOS can show fewer socket details to a normal user than to root; this is a system limit. |
| R-07 | Read only the tables needed for the requested protocol and address family. If IPv6 is disabled on the system, skip the unavailable IPv6 tables. If another required table cannot be read, report an error instead of silently returning an incomplete list or guessing owners. Do not silently fall back to the old endpoint matching on Windows or Linux. Free native memory after every Windows read. |

### 3.2 Remote Side of UDP

| ID | Requirement |
|---|---|
| R-08 | On Linux and macOS, fill `RemoteAddress` and `RemotePort` for a UDP row when that row's own system entry has a remote endpoint. On Windows, leave both `null`, because the documented Windows tables do not provide them (section 3.6). Elevation does not change this. |

### 3.3 Owners and Permissions

| ID | Requirement |
|---|---|
| R-09 | Add the public enum `ConnectionOwnerStatus` with values `Unspecified = 0`, `Identified = 1`, `NoOwner = 2`, `Hidden = 3` and `Unknown = 4`, and an init-only property `ConnectionOwnerStatus OwnerStatus` on `NetworkConnection`. `GetConnections` sets it for every row it returns. Keep `ProcessId`, `ProcessName` and `OwnerHidden`. `OwnerHidden` is true only when `OwnerStatus` is `Hidden`. |
| R-10 | Apply the owner rules in section 3.4. A row with no owner never sets `OwnerHidden` and never causes the elevated helper to run. Keep the existing elevation rule otherwise: if any collected row has a hidden owner and elevation is enabled, ask the elevated helper. |

### 3.4 Owner Rules

| Case | `ProcessId` | `ProcessName` | `OwnerStatus` | `OwnerHidden` | vNetstat display |
|---|---|---|---|---|---|
| The system names a process | That process ID | The program's name, or `null` if the program has since exited | `Identified` | false | Its PID and program name; if the name is unavailable, the PID and Process `-` |
| Windows reports PID 0 | `null` | `null` | `NoOwner` | false | PID `-`, Process `No owner` |
| Linux inode 0, as for a TCP connection in Time wait | `null` | `null` | `NoOwner` | false | PID `-`, Process `No owner` |
| macOS TCP connection in Time wait or Closed, with no process ID | `null` | `null` | `NoOwner` | false | PID `-`, Process `No owner` |
| Linux or macOS reports a socket whose owner cannot be read without more rights | `null`, or the known PID | `null` | `Hidden` | true | `Needs admin` |
| Fallback or other source cannot determine the owner | `null` | `null` | `Unknown` | false | PID `-`, Process `-` |

Windows PID 0 is also the ID of System Idle. For a network row, Windows uses 0 when no owning process is available, most often for a TCP connection in Time wait, which the system keeps briefly after it closes. Treat every Windows network row with PID 0, for TCP or UDP, as no owner. Do not look up process 0 and do not call it "System Idle". Administrator rights do not restore an owner. Windows PID 4 is System; show PID 4 and the program "System" as a normal owner. PID 4 rows for ports 80 and 445 should keep that owner.

On macOS, a known process whose name cannot be read because of permissions remains hidden, as before. If the process has exited, keep the process ID as identified with no name. On Windows and Linux, preserve each row's own process ID even if that process exits before its name is read.

### 3.5 States and Listening Filter

| ID | Requirement |
|---|---|
| R-11 | Keep the existing `NetworkConnection.State` (`string?`). For newly returned TCP rows it keeps the existing .NET names, such as `Listen`, `Established` and `TimeWait`, or `Unknown` if the system reports a state the library does not recognize. For every newly returned UDP row it is `null`; the type already allows `null`. Add a read-only computed property `System.Net.NetworkInformation.TcpState? TcpConnectionState` to `NetworkConnection`. It returns `null` for every UDP row, including older rows saved with `"Listen"`. For TCP it reads the existing `State` and returns `TcpState.Unknown` if that value is missing or unrecognized. Because it is computed, older saved results and older elevated helpers need no new field. |
| R-12 | Put the plain-word display text in Vestigium.Suite's shared `Cli/Vestigium.Suite.Cli.Core`, using section 3.5.1. vNetstat uses the same text in the console and in exports. The library returns structured data and stores no display wording. |
| R-13 | `ListeningOnly` means "ports open and waiting for traffic". It returns TCP rows in Listening state and UDP rows with no remote endpoint. It excludes TCP connections in every other state and UDP sockets connected to a remote endpoint. A caller that wants only TCP uses the existing `Protocol = TransportProtocol.Tcp` together with `ListeningOnly = true`. `Protocol = TransportProtocol.Udp` with `ListeningOnly` returns only UDP sockets with no remote endpoint. Do not add another option. `EstablishedOnly` returns only TCP rows in Established state. If both `ListeningOnly` and `EstablishedOnly` are true, the result is empty because both filters apply. Other filters combine as before. |

#### 3.5.1 State Mapping and Display

| .NET `TcpState`, kept in `State` | Windows | Linux `/proc/net` | macOS | Display in Vestigium.Suite |
|---|---|---|---|---|
| `Closed` | 1 | 07 | 0 | Closed |
| `Listen` | 2 | 0A | 1 | Listening |
| `SynSent` | 3 | 02 | 2 | SYN sent |
| `SynReceived` | 4 | 03, 0C (new SYN received) | 3 | SYN received |
| `Established` | 5 | 01 | 4 | Established |
| `FinWait1` | 6 | 04 | 6 | FIN wait 1 |
| `FinWait2` | 7 | 05 | 9 | FIN wait 2 |
| `CloseWait` | 8 | 08 | 5 | Close wait |
| `Closing` | 9 | 0B | 7 | Closing |
| `LastAck` | 10 | 09 | 8 | Last ACK |
| `TimeWait` | 11 | 06 | 10 | Time wait |
| `DeleteTcb` | 12 | none | none | Delete TCB |
| `Unknown` | any other value | any other value | any other value | Unknown |
| UDP | no state | ignore UDP state | ignore UDP state | `-` in the console; a plain `-` in exports |

Use these display words everywhere in vNetstat, including help text.

#### 3.5.2 Listening Filter Examples

| vNetstat command | Result |
|---|---|
| `netstat --listening` | TCP ports waiting for connections, and UDP ports with no remote endpoint known to the library. |
| `netstat --tcp --listening` | Only TCP ports waiting for connections. |
| `netstat --udp --listening` | Only UDP ports with no remote endpoint known to the library. |
| `netstat --udp` | Every UDP row. |

On Windows, the library cannot tell a connected UDP socket from an unconnected one through the documented tables. Therefore `--listening` on Windows still returns every UDP row. The vNetstat verbose help says so and points to `--tcp --listening`.

### 3.6 Windows UDP Remote Endpoints

Checked on 1 January 2027.

- `GetExtendedUdpTable` has three documented table classes: `UDP_TABLE_BASIC`, `UDP_TABLE_OWNER_PID` and `UDP_TABLE_OWNER_MODULE`. None of their IPv4 or IPv6 rows contains a remote address or port. The older `GetUdpTable` and `GetUdp6Table` return only local endpoints. There is no documented `GetUdp6Table2` in the Windows SDK `iphlpapi.h`; the later "2" functions there are for TCP.
- The Microsoft description of `Get-NetUDPEndpoint` mentions local and remote UDP ports, but does not document a way to rely on it for this. PR21 does not use PowerShell output.
- Windows itself keeps the remote endpoint. System Informer reads it through NSI (Network Store Interface), an undocumented Windows interface whose structures can change between Windows versions.
- It was not established from public Microsoft documentation which interface the current `netstat.exe` uses for connected UDP. Do not assume it.
- Other known approaches copy socket handles from other processes or capture network traffic. They need administrator rights and inspect other programs.

Decision: PR21 documents this as a Windows limitation and leaves Windows UDP remote fields empty. The library does not parse `netstat.exe` output, because that output is language-dependent, slower and can differ between the two moments. Reconsider this if Microsoft documents an API that returns UDP remote endpoints.

Sources:

- [Microsoft: UDP_TABLE_CLASS](https://learn.microsoft.com/en-us/windows/win32/api/iprtrmib/ne-iprtrmib-udp_table_class)
- [Microsoft: MIB_UDPROW_OWNER_PID](https://learn.microsoft.com/en-us/windows/win32/api/udpmib/ns-udpmib-mib_udprow_owner_pid)
- [Microsoft: MIB_UDPROW_OWNER_MODULE](https://learn.microsoft.com/en-us/windows/win32/api/udpmib/ns-udpmib-mib_udprow_owner_module)
- [Microsoft: MIB_TCPROW_OWNER_PID](https://learn.microsoft.com/en-us/windows/win32/api/tcpmib/ns-tcpmib-mib_tcprow_owner_pid)
- [Microsoft: MIB_TCP6ROW_OWNER_PID](https://learn.microsoft.com/en-us/windows/win32/api/tcpmib/ns-tcpmib-mib_tcp6row_owner_pid)
- [System Informer: SystemInformer/netprv.c](https://github.com/winsiderss/systeminformer/blob/master/SystemInformer/netprv.c)
- [Apple XNU: bsd/netinet/in_pcblist.c](https://github.com/apple-oss-distributions/xnu/blob/main/bsd/netinet/in_pcblist.c)

### 3.7 Elevated Helper, Tests and Release

| ID | Requirement |
|---|---|
| R-14 | The elevated helper runs the updated library and returns the same rows, owners and `OwnerStatus` through the existing JSON frames. Keep protocol version 1. No new operation or request field is needed, because excluding UDP uses the existing `Protocol`. The caller applies the new filters again to rows returned by the elevated helper, so an older helper still respects the listening filter. An older helper (1.5.0) returns no `OwnerStatus`; display derives it from the existing owner fields as `PR21a -- Implementation.md` describes. Its wrong owners and duplicate handling remain until the user updates to 1.6.0. |
| R-15 | Add and run the tests in `PR21b -- TestSuite.md`. |
| R-16 | Publish `Vestigium.Helpers.Network` 2.8.0 and `Vestigium.Helpers.Network.Elevated` 1.6.0, and update documents as `PR21c -- Documentation.md` describes. The user publishes with vNugetPub. |

### 3.8 Suite Follow-up

These steps happen in `nwilkinsonlsnh/Vestigium.Suite` after both packages are published. They are not part of the library implementation.

| ID | Requirement |
|---|---|
| S-01 | In `Directory.Build.props`, set `VestigiumNetworkVersion` to 2.8.0 and `VestigiumNetworkElevatedVersion` to 1.6.0, on `feature/PR01-Connections-and-Protocol-Statistics` (Vestigium.Suite pull request 81, Netstat PR01, still open). If that branch has been merged by then, confirm the next Netstat slice number and use a new slice. |
| S-02 | Update vNetstat to use `TcpConnectionState`, each row's own owner and `OwnerStatus`. Add one shared formatter in `Cli.Core` for the plain-word states in section 3.5.1, and use it for the console and exports. UDP State is `-` in the console and a plain `-` in exports. Show rows with no owner as "No owner", and show the `enable` note only when at least one displayed row is hidden. Keep duplicate rows in the console and exports. |
| S-03 | Use the `ListeningOnly` behavior in R-13. Describe `--listening` as "ports open and waiting for traffic: TCP ports waiting for connections and UDP ports that are not tied to one remote address". Document `--tcp --listening` for TCP only. Update verbose help for the Windows limit on UDP remote endpoints, and update vNetstat tests and living documents. Check RouteIQ, which also reads `GetConnections`: it must still run, and its connection watch must not fail on a UDP row without a state. |

## 4. Decisions

| # | Date | Status | Decided by | Decision | Reason |
|---|---|---|---|---|---|
| Q-01 | 2027-01-01 | Decided | User | Display states in plain words: Listening, Established, Time wait, Close wait, and matching words for the other TCP states. | Easier to read than `Listen` or `TIME_WAIT`. |
| Q-02 | 2027-01-01 | Resolved | Design | Add a computed `TcpState? TcpConnectionState`. Keep existing `State` unchanged for TCP and set it to `null` for new UDP rows. | Same additive approach as PR20's `NullableCounters`. `State` is already a nullable string, so no type changes. Keeping UDP as "Listen" only for old callers would keep the wrong information. |
| Q-03 | 2027-01-01 | Resolved | Design | Put display text in Suite `Cli.Core`. | Display wording is presentation. One shared place keeps the console, exports and other command-line tools consistent, and wording can change without publishing the MIT library. |
| Q-04 | 2027-01-01 | Resolved | Design | `ListeningOnly` returns TCP listening rows and UDP rows with no remote endpoint. Use `Protocol = Tcp` to exclude UDP. | This answers "which ports are open and waiting for traffic", similar to Linux `ss -l`. The existing TCP filter already gives the narrower list. |
| Q-05 | 2027-01-01 | Resolved | Design | Leave Windows UDP remote endpoints empty and document the limit. | No documented Windows API found returns them for all sockets (section 3.6). |
| Q-06 | 2027-01-01 | Resolved | Design | Add `OwnerStatus` and show Windows PID 0 as "No owner". | The existing fields cannot distinguish no owner from an owner that was never determined. |
| Q-07 | 2027-01-01 | Resolved | Design | Build macOS rows from its socket lists too. | macOS can provide each entry's owner, TCP state and UDP remote endpoint from the lists the library already reads. |
| Q-08 | 2027-01-01 | Resolved | Design | Versions 2.8.0 and 1.6.0. | Public API changes are additive. Elevated bundles its own copy of the library and can run `GetConnections`. |

### 4.1 Compatibility

- No existing public member changes its name, type or position. Existing constructors, positional parameters and deconstruction of `NetworkConnection`, `NetworkConnectionQuery` and `GetConnectionsElevationRequest` stay the same. Existing callers compile and run without changes.
- `TcpConnectionState`, `OwnerStatus` and `ConnectionOwnerStatus` are additions.
- Behavior change: UDP rows returned by `GetConnections` have a `null` `State`. A caller that checked UDP rows for `State == "Listen"` must check `Protocol` instead.
- Behavior change: `ListeningOnly` no longer returns connected UDP rows on Linux and macOS.
- Behavior change: shared ports show the correct owner for each row, and duplicate system rows are preserved.
- Data created by older versions still loads. A caller-created `NetworkConnection` has `OwnerStatus = Unspecified` unless the caller sets it.
- An older elevated helper (1.5.0) still works with 2.8.0, with the old row and owner behavior. Use Elevated 1.6.0 with 2.8.0.

## 5. Test Cases

See `PR21b -- TestSuite.md`.

## 6. Affected Documents

See `PR21c -- Documentation.md`.

## 7. Out of scope

- Undocumented Windows interfaces, copying handles from other processes, packet capture and parsing `netstat.exe` output to find Windows UDP remote endpoints.
- Listing every process that shares one inherited socket.
- Changing statistics, routing, neighbors, path ping or other network operations.
- Closing or changing connections.
- The separate library backlog item for overlapping path ping progress updates, planned for after the sprint.
- Changing RouteIQ's display wording.
- Suite changes themselves, which are the follow-ups in section 3.8.
- Publishing. The user publishes with vNugetPub.

## 8. Path

This slice follows Helpers.Network PR20, merged into `main` as `e4b4f13` and published as 2.7.0 and Elevated 1.5.0. The numbering is per project: `_Network/PushRelease/Completed` ends at PR20, and neither `Active` nor `Completed` contains PR21. The Elevated changes are part of this slice and do not use an Elevated slice number.

The documentation is on `documentation/PR21-Connection-Owners-and-UDP-States`, from `main` at `e4b4f13`. The implementation is on `feature/PR21-Connection-Owners-and-UDP-States`, after this documentation is squash-merged into `main`.

| Part | Project | Description |
|---|---|---|
| PR21.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR21.02 | Vestigium.Helpers.Network | Add the structured TCP state and owner status, leave UDP states empty, and apply the listening filter (R-02, R-03, R-09 to R-13). |
| PR21.03 | Vestigium.Helpers.Network | Build Windows rows directly from the TCP and UDP tables that include each row's process ID (R-01 to R-04, R-07 to R-11). |
| PR21.04 | Vestigium.Helpers.Network | Build Linux rows from the system socket tables and find each owner through that socket's inode (R-01 to R-03, R-05, R-07 to R-11). |
| PR21.05 | Vestigium.Helpers.Network | Build macOS rows from the system socket lists, including UDP remote endpoints (R-01 to R-03, R-06 to R-11). |
| PR21.06 | Vestigium.Helpers.Network.Elevated | Pass the corrected rows and owner status through the elevated helper and rebuild it with the updated library (R-14). |
| PR21.07 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR21 tests and run the relevant test projects on Windows, Linux and macOS (R-15). |
| PR21.08 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set versions 2.8.0 and 1.6.0 and update release notes, READMEs and living documents (R-16). |
| PR21.09 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.8.0, then `Vestigium.Helpers.Network.Elevated` 1.6.0, with vNugetPub (R-16). |
| PR21.10 | Vestigium.Suite | Update `Directory.Build.props` to 2.8.0 and 1.6.0 on the Netstat PR01 branch (S-01). |
| PR21.11 | Vestigium.Suite | Update vNetstat in Netstat PR01 to show the plain-word states, correct owners and new listening behavior (S-02, S-03). |

## 9. Slices

- [x] `PR21a -- Implementation.md` — the change
- [x] `PR21b -- TestSuite.md` — what proves it
- [x] `PR21c -- Documentation.md` — requirements and design updates

## 10. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft for Helpers.Network PR21: Connection Owners and UDP States. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR21 to Completed. PR21.09 (publishing both packages with vNugetPub) is done by the user. PR21.10–PR21.11 follow in Vestigium.Suite. |
