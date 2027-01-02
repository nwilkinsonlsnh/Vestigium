# PR21a — Connection Owners and UDP States — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR21-IMP
**Version:** 2
**Status:** Completed — 1 January 2027
**Follow-up:** PR21.09 is done by the user; PR21.10–PR21.11 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR21 -- Requirements.md`, `PR21b -- TestSuite.md`, `PR21c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## Change

`GetConnections` reads each connection directly from the operating system together with its owner. UDP rows have no state, and the library distinguishes a connection with no owner from one whose owner is hidden. All of this stays in the library.

## 1. Parts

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

## Technical detail

Files are in `Helpers/Network/Vestigium.Helpers.Network/` unless another path is given.

### 2. Types, States and Filters (PR21.02)

1. `NetworkStackTypes.cs`: add `ConnectionOwnerStatus` and the init-only `OwnerStatus` property to `NetworkConnection`. Add the computed `TcpConnectionState`. Do not add parameters to positional records. Mark `TcpConnectionState` with `[JsonIgnore]` so JSON stays compact and the value cannot disagree with `State`; every reader computes it again from `Protocol` and `State`.
2. Parse `State` only as defined enum names, ignoring case. Do not accept numeric strings as state names. `TcpState.Unknown` is a valid result for an unrecognized TCP state.
3. For an `OwnerStatus` of `Unspecified`, as in older JSON or a manually created record, callers use the existing fields: `OwnerHidden` true means hidden; a positive `ProcessId` means identified; otherwise unknown. Do not guess that an older row had no owner. Suite `Cli.Core` applies this rule when displaying rows.
4. `NetworkStackEngine.GetConnections`: dispatch to the new row readers for Windows, Linux and macOS. On other systems, keep the existing .NET path, but apply the new UDP state and owner status rules.
5. Fill in process names after reading rows, caching the name by process ID for that call only. Never look up process 0. Use `ArgumentException` from `Process.GetProcessById` to recognize a process that exited.
6. `FilterConnections`: `ListeningOnly` keeps a row when it is TCP with `TcpConnectionState == TcpState.Listen`, or UDP with both `RemoteAddress` and `RemotePort` null. `EstablishedOnly` keeps only TCP with `TcpState.Established`.
7. Keep internal older owner readers only if other code still uses them; otherwise remove them. They are not public API.

### 3. Windows (PR21.03)

1. Add a direct row reader to `NetworkWindowsTables.cs`, returning lists of `NetworkConnection`. Read the tables with `bOrder = false` and sort only by the groups in R-03, keeping native order within each group.
2. Use the layouts already noted in the file:

| Table | Size | Fields used |
|---|---|---|
| `MIB_TCPROW_OWNER_PID` | 24 bytes | state 0, local address 4, local port 8, remote address 12, remote port 16, PID 20 |
| `MIB_TCP6ROW_OWNER_PID` | 56 bytes | local address 0, local scope 16, local port 20, remote address 24, remote scope 40, remote port 44, state 48, PID 52 |
| `MIB_UDPROW_OWNER_PID` | 12 bytes | local address 0, local port 4, PID 8 |
| `MIB_UDP6ROW_OWNER_PID` | 28 bytes | local address 0, local scope 16, local port 20, PID 24 |

3. Convert ports from network byte order using the existing `PortFromNetwork`. Include nonzero IPv6 scope IDs in a new address conversion used by these rows. Microsoft documents the scope fields as network byte order; confirm the byte order against .NET's `IPGlobalProperties` output in the Windows test and match .NET.
4. Read the table size, allocate the buffer, and retry if the table grows between calls (`ERROR_INSUFFICIENT_BUFFER`, 122). Free and reallocate on each retry, up to 5 attempts. Check that the returned row count fits inside the buffer before reading rows.
5. Treat an IPv4 or IPv6 table as empty only when that address family is disabled. Otherwise throw `NetworkInformationException` for a failed read, as .NET does.
6. Map PID 0 to `NoOwner` and positive PIDs to `Identified`. Leave UDP remote fields null (requirements section 3.6). Keep internal parsers operating on byte arrays so recorded buffers can be tested on Linux.

### 4. Linux (PR21.04)

1. Add a direct row reader to `NetworkLinuxTables.cs`. Extend parsing internally to return the state field (index 3) along with the existing addresses, ports and inode. Keep the existing internal parser for current tests, or update those callers.
2. Scan process file descriptors once, and only once per `GetConnections` call. When several processes hold the same inode, keep the lowest PID.
3. Respect `NetworkTestHooks.ProcPath` so tests can supply socket tables. Add an internal test input for the inode-to-process mapping.
4. A UDP row has a remote endpoint when its remote port is greater than 0 and its remote address is neither `0.0.0.0` nor `::`, the same rule as the current `ReadConnectedUdp`.
5. A missing `tcp6` or `udp6` file means IPv6 is unavailable. A missing IPv4 file or an I/O error while reading a required table fails the call. Throw an error for a malformed line rather than silently dropping a row; an empty line may be ignored.
6. Inode 0 means `NoOwner`. A nonzero inode with no readable process means `Hidden`, as today. In a rare race the process may have exited during the scan; the next call reflects the new state.

### 5. macOS (PR21.05)

1. Add a list parser beside `ParsePcbListN` in `NetworkMacTables.cs`. Keep each `xinpcb_n` group as a separate row, including identical endpoints.
2. Read `XSO_TCPCB` in each TCP group, using the constant from Apple's XNU headers. In Apple's `xtcpcb_n`, `t_state` is at byte offset 36: length and kind (8 bytes), `t_segq` (8), `t_dupacks` (4), and four timer values (16). Confirm this offset with recorded buffers and live sockets on macOS. Map states using requirements section 3.5.1.
3. Read the process ID from offset 68 of `XSO_SOCKET` (`so_last_pid`), then the effective process ID from offset 72 (`so_e_pid`). Apple declares these structures under `#pragma pack(4)`. In `xinpcb_n`, `inp_vflag` is at offset 44 and the remote and local addresses are at offsets 48 and 64; their IPv4 addresses are at offsets 60 and 76. These offsets were confirmed by the live macOS tests.
4. When sysctl succeeds, use libproc only to fill a missing owner. Fill it only when exactly one sysctl row and exactly one accessible process have the same protocol, family and full local and remote endpoints. Never add rows from libproc in this case. Do not assign an owner to a Time wait or Closed TCP row that has no owner.
5. If sysctl fails or returns an unreadable buffer for a protocol, build that protocol's rows from libproc and use the socket identity (`soi_so`) to avoid repeating a socket shared by several processes. Libproc exposes TCP state in `tcp_sockinfo`; read `tcpsi_state` at offset 344 of `socket_fdinfo` after confirming it on macOS, or report `Unknown` if it cannot be read. This fallback can miss other users' sockets, and the README describes that limit. If both readers fail, throw an error.
6. If both sysctl lists are readable and empty, return an empty list. Apple does not present these `pcblist_n` structures as a stable public API; the library already uses them. The macOS tests guard against layout changes.
7. For macOS link-local IPv6 addresses, macOS embeds the interface index in the address itself. Move that index out of the address and write addresses in the same form as .NET, confirmed by the macOS tests.

### 6. Elevated Helper (PR21.06)

1. `Helpers/Network/Vestigium.Helpers.Network.Elevated/OperationDispatcher.cs` returns `NetworkHelper.GetConnections` results, so the new rows and `OwnerStatus` travel with them. Enums are already written as strings.
2. In `NetworkStackEngine.GetConnections`, pass the elevated result through `FilterConnections` before returning it. Filtering twice does not remove valid rows.
3. Keep `GetConnectionsElevationRequest` and the validator unchanged. Keep protocol version 1.
4. Rebuild the helper host with the updated library.

### 7. Versions (PR21.08)

- `Helpers/Network/Vestigium.Helpers.Network/Vestigium.Helpers.Network.csproj`: 2.8.0.
- `Helpers/Network/Vestigium.Helpers.Network.Elevated/Vestigium.Helpers.Network.Elevated.csproj` and `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host/Vestigium.Helpers.Network.Elevated.Host.csproj`: 1.6.0. Set the host `app.manifest` to 1.6.0.0.
- Both packages keep MIT.

## Out of scope

The items listed in section 7 of `PR21 -- Requirements.md`.

## Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 1 Jan 2027 | Nathaniel Wilkinson | Initial draft. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR21 to Completed. PR21.09 (publishing both packages with vNugetPub) is done by the user. PR21.10–PR21.11 follow in Vestigium.Suite. |
