# PR21b — Connection Owners and UDP States — Test Suite

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR21-TEST
**Version:** 2
**Status:** Completed — 1 January 2027
**Follow-up:** PR21.09 is done by the user; PR21.10–PR21.11 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR21 -- Requirements.md`, `PR21a -- Implementation.md`, `PR21c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

Verification of the PR21 changes. The cases map to section 3 of `PR21 -- Requirements.md`.

## Coverage

### 1. Projects

- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests` gets `PR21ConnectionOwnersTests.cs`. Use recorded Windows, Linux and macOS buffers so the parsers run on every system, and live loopback sockets on the system running the test. Use `NetworkTestHooks` and the `CrossPlatform.SharedNetworkState` collection.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests` gets `PR21ConnectionOwnersElevationTests.cs`. Use `OperationDispatcher` and `ElevationFrame`.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests` keeps the Windows regression tests. Build on Linux with `-p:EnableWindowsTargeting=true`.
- Run each test project on its own, never the whole solution.
- New test names start with `PR21_` and the case number. Skip live IPv6 cases when IPv6 is unavailable.

## 2. Cases

| ID | Requirement | Case | Expected |
|---|---|---|---|
| U-01 | R-01, R-04 | Windows IPv4 and IPv6 UDP buffers with four rows on port 5353, owned by 39232, 1460, 38168 and 44808. | Four rows, each with its own process ID, in order. |
| U-02 | R-01, R-04 | Windows IPv4 and IPv6 TCP buffers with shared listening ports owned by different processes, and an established connection. | Each row has its own owner, state and endpoints. Listening rows have null remote fields. |
| U-03 | R-02 | Every platform fixture contains two identical UDP rows for `0.0.0.0:3702` with the same PID. | Both rows are returned. |
| U-04 | R-01, R-03 | Fixtures include rows whose ports match but whose addresses differ, and one row with no owner. | No row takes another row's owner. Row order follows R-03. |
| U-05 | R-03, R-04 | Windows IPv6 buffer with link-local addresses and nonzero scope IDs. On Windows, compare a live link-local socket with .NET when one is available. | Scope IDs appear in the same form as .NET. Scope 0 adds no suffix. |
| U-06 | R-05 | Linux fixtures for `tcp`, `tcp6`, `udp` and `udp6`, with shared ports and different inodes. | Each row gets the process that holds its own inode. |
| U-07 | R-05 | Linux fixture where two processes hold the same socket inode. | One row, owned by the lower process ID. |
| U-08 | R-05, R-08 | Linux connected and unconnected UDP sockets sharing a local port but using different addresses. | Only the connected row has a remote endpoint, and each keeps its own owner. |
| U-09 | R-06, R-08 | macOS TCP and UDP buffers, IPv4 and IPv6, with shared ports, different owners and a connected UDP socket. | Separate rows with their own owners and TCP states; the connected UDP row has its remote endpoint. |
| U-10 | R-06 | macOS sysctl row with a missing owner, plus libproc matches: first one unambiguous match, then two matching rows. | The unambiguous row gets the owner. The ambiguous rows stay without an owner. No extra rows are added. |
| U-11 | R-06, R-07 | macOS sysctl failure with libproc available, then both unavailable. | The first returns libproc rows, one per socket. The second reports an error. |
| U-12 | R-07 | Windows table grows between calls; a persistent Windows error; a truncated buffer; missing Linux IPv6 file; missing Linux IPv4 file. | Retry succeeds after growth. Persistent errors and truncated buffers fail. Missing IPv6 is skipped. Missing IPv4 fails. |
| U-13 | R-08 | Windows UDP fixtures and a live connected UDP socket on Windows. | The row is present with its own owner, and remote fields are null. |
| U-14 | R-09, R-10 | Windows TCP Time wait and UDP rows with PID 0, and a Windows row with PID 4. | PID 0 rows have no process ID or name, `OwnerStatus = NoOwner`, and `OwnerHidden = false`. PID 4 remains identified. |
| U-15 | R-09, R-10 | Linux inode 0, inaccessible Linux inode, macOS Time wait without a process, macOS active socket without a process, and a process that exits before its name is read. | Owner status follows requirements section 3.4. |
| U-16 | R-10 | Only no-owner rows, with elevation enabled through the test provider; then a hidden-owner row. | No-owner rows do not call the elevated helper. The hidden-owner row does. |
| U-17 | R-11, R-12 | Every Windows, Linux and macOS TCP state in requirements section 3.5.1, plus an unknown value. | `State` keeps the .NET name and `TcpConnectionState` has the matching value. Unknown values become `Unknown`. |
| U-18 | R-11 | UDP rows on every platform, connected and unconnected. | `State` and `TcpConnectionState` are null. |
| U-19 | R-13 | Filter a mix of TCP listening, TCP established, TCP Time wait, unconnected UDP and connected UDP, with `ListeningOnly`, alone and combined with each `Protocol`. Then `EstablishedOnly`, both filters together, and family, port and process filters. | Each combination returns exactly the rows in R-13. |
| U-20 | R-01, R-04 to R-06 | Live IPv4 and IPv6 loopback TCP listener, established TCP pair, unconnected UDP and connected UDP on each system. | Each row belongs to the test process and has the expected state. Connected UDP has its remote endpoint on Linux and macOS. |
| U-21 | R-01, R-05, R-06 | On Linux and macOS, start a child process that binds UDP sockets on the same port as the test process, using address and port reuse. | Both rows are returned, each with the process that owns it. If the operating system refuses the shared bind, report the test as skipped with that reason; fixture tests U-06 and U-09 cover the same case. |
| U-22 | R-11, R-14 | Elevated helper returns connection rows. | Rows, duplicates, owners and `OwnerStatus` survive the JSON frame. |
| U-23 | R-11, R-14 | Read older JSON with no `OwnerStatus`, including a UDP row with State `"Listen"`, directly and as an older elevated result. | The data loads. The UDP row's `TcpConnectionState` is null and `OwnerStatus` is `Unspecified`. A TCP-only listening query excludes that UDP row; connected UDP rows returned by the older helper are excluded by the new listening filter. |
| U-24 | R-11, R-16 | Reflect over the 2.7.0 public members of `NetworkConnection`, `NetworkConnectionQuery` and `GetConnectionsElevationRequest`. | All existing members, constructors and deconstruction remain unchanged. |

## 3. Existing Tests to Update

- `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests/Coverage/NetworkStackTests.cs`: `ListeningOnly_filters_listen_rows` currently expects every returned row to have State `Listen`. It now expects TCP listening rows or UDP rows with no state and no remote endpoint.
- `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests/PR15ConnectionsAndStatsTests.cs`: keep the live owner tests. Its manually created UDP row may keep the old value to show that older caller-created data still works.
- Update or retire tests of internal owner readers in `NetworkCoverageBoostTests.cs` and `Branch90CrapLinuxTablesTests.cs` if those readers are removed.
- Version assertions move to 2.8.0 and 1.6.0.

## 4. Continuous Integration

`.github/workflows/network-tests.yml` runs the cross-platform project and the Elevated tests on `windows-latest`, `ubuntu-latest` and `macos-latest`, and the Windows job also runs `Vestigium.Helpers.Network.Tests`. No new workflow is needed.

## 5. Manual Cases

These are done in the Suite follow-up with vNetstat.

| ID | Case | Expected |
|---|---|---|
| M-01 | On Windows, run `netstat -ano`, then immediately `netstat --export xlsx`. Compare stable rows such as UDP 5353, UDP 3702 and TCP 80. | Each shared port shows the same owners as Windows netstat. Repeated Windows rows remain repeated. |
| M-02 | Check UDP rows and TCP rows in the console and the workbook. | UDP State is `-` in the console and a plain `-` in the workbook. TCP states use plain words. |
| M-03 | Run `netstat --listening` and `netstat --tcp --listening`. | The second shows only TCP listening ports. The first also shows UDP ports as R-13 describes. |
| M-04 | Find a TCP row in Time wait with PID 0, without administrator rights. | Process shows `No owner`, not `Needs admin`. |
| M-05 | Repeat the connection list after `enable`. | Previously hidden owners appear when the system allows it. No-owner rows still show `No owner`. |

## 6. Not covered

Remote endpoints of Windows UDP sockets, which PR21 does not return. Listing every process that shares one inherited socket.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR21 to Completed. PR21.09 (publishing both packages with vNugetPub) is done by the user. PR21.10–PR21.11 follow in Vestigium.Suite. |
