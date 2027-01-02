# PR01a — Cross-Platform Elevated Network Helper — Implementation

**Application:** Vestigium.Helpers.Network.Elevated
**Document ID:** VEST-HLP-NETWORK-ELEVATED-PR01-IMP
**Version:** 2
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR01 -- Requirements.md`, `PR01b -- TestSuite.md`, `PR01c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Approach

This change is designed against `main` at `720ec5f` and the plan of Helpers.Network PR15. It is implemented on `feature/PR01-Helpers-Network-Elevated-cross-platform-elevated-network-helper`, with one commit for each part.

- The client library and the host share the protocol code.
- The host dispatches each allow-listed operation to the internal engines of `Vestigium.Helpers.Network`.

---

## 1. Parts

The parts are the same as in section 8 of `PR01 -- Requirements.md`.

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

---

## 2. Projects (PR01.02)

- `Vestigium.Helpers.Network.Elevated` references `Vestigium.Helpers.Network` with a `ProjectReference`.
- `Vestigium.Helpers.Network.Elevated.Host` references the client library and has `RuntimeIdentifiers` for the six RIDs.

---

## 3. Protocol (PR01.03)

- `ElevationFrame` reads and writes the frames. `OperationDispatcher` maps `NetworkOperation` to a handler.
- `RequestValidator` checks each request type.

---

## 4. Launchers and Channels (PR01.04)

- `WindowsLauncher` and `WindowsPipeChannel`, modeled on `WatchPipe.cs`.
- `UnixLauncher` and `UnixSocketChannel` for Linux and macOS.
- `PeerCheck` holds the process and credential checks.

---

## 5. Session (PR01.05)

- `ElevatedNetworkProvider` owns one session and serializes requests over the channel.
- The session kind decides the lifetime: an interactive session ends on `StopAsync` or after 5 minutes without a request, and a one-command session ends as soon as the command finishes.
- `MacDhcpCommand` runs `/usr/sbin/ipconfig` with an argument list and no shell, after checking the interface name against the system's interface list.
- `MacDhcpCommand` holds the fixed `/usr/sbin/ipconfig` call.

---

## 6. Packaging (PR01.06)

- A `PackElevatedHost` target publishes the host for each RID before `_GetPackageFiles` and adds the files under `tools/<rid>/`.
- `build/Vestigium.Helpers.Network.Elevated.targets` adds the files as `None` items with `CopyToOutputDirectory` and `CopyToPublishDirectory`.

---

## 7. Tests

See `PR01b -- TestSuite.md`.

---

## 7a. Publishing Workflow

- Updated `.github/workflows/publish-nuget.yml` to include the vNugetPub `Check symbols` step (matching `Vestigium.Suite`), keeping Vestigium's existing inputs.

---

## 8. Out of scope

As section 7 of `PR01 -- Requirements.md`.

---

## 9. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR01 implementation. |
| 2 | 29 Dec 2026 | Nathaniel Wilkinson | Described the session lifetimes of the least-privilege model. |
| 3 | 30 Dec 2026 | Vestigium | Recorded the `.github/workflows/publish-nuget.yml` Check symbols step update. |
