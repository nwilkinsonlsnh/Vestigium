# PR01b — Cross-Platform Elevated Network Helper — Test Suite

**Application:** Vestigium.Helpers.Network.Elevated
**Document ID:** VEST-HLP-NETWORK-ELEVATED-PR01-TEST
**Version:** 2
**Status:** Draft
**Date:** 29 December 2026
**Companions:** `PR01 -- Requirements.md`, `PR01a -- Implementation.md`, `PR01c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`

---

## 0. Purpose

Verification of the PR01 changes. The cases map to section 3 of `PR01 -- Requirements.md`.

---

## 1. Cases

The tests run the host logic in-process or as the same user through a test launcher. The name of each new test method starts with `PR01_` and the number of its case.

| ID | Requirement | Case | Expected | Platform |
|---|---|---|---|---|
| U-01 | R-01 to R-05 | Read the project files and `Vestigium.slnx`. | The settings and references of R-01 to R-05. | All |
| U-02 | R-06, R-11 | Every operation and an unknown one. | Known ones dispatch; the unknown one is refused. | All |
| U-03 | R-07 | Out-of-range and malformed inputs. | Refused. | All |
| U-04 | R-08, R-09 | Frames, an oversized frame, progress and `Cancel`. | Round trip; oversized refused; the request stops. | All |
| U-05 | R-10 | A scan of the source for process starts. | Only the launchers and `MacDhcpCommand`. | All |
| U-06 | R-12, R-13 | The manifest and the pipe ACL; a second client. | `requireAdministrator`; the launching user only; the second client is refused. | Windows |
| U-07 | R-14 to R-16 | The launcher command lines. | Absolute `sudo` or `pkexec` paths and the helper path. | Linux, macOS |
| U-08 | R-17, R-18 | Socket modes and a wrong peer. | `0700` and `0600`; the wrong peer is refused. | Linux, macOS |
| U-09 | R-19 | A wrong token or version. | The channel closes. | All |
| U-10 | R-20, R-29 | Locate the helper. | Only `elevated/<rid>/`; executable on Unix. | All |
| U-11 | R-21 to R-25 | Start, stop, an already elevated process, the 5-minute idle timeout of an interactive session, a one-command session and a declined start. | As specified; the helper exits after 5 idle minutes, and a one-command session ends when the command finishes. | All |
| U-12 | R-26 to R-30, R-32 | Pack the project. | Six `tools/<rid>/` folders, no `.pdb`, the `.targets` files, MIT and 1.0.0. | All |

---

## 2. Manual Cases

| ID | Requirement | Steps | Windows | Linux | macOS |
|---|---|---|---|---|---|
| T-01 | R-12 to R-16 | Start a session as a normal user. | UAC prompt. | `sudo` prompt. | `sudo` prompt. |
| T-02 | R-25 | Decline the prompt. | `Declined`. | `Declined`. | `Declined`. |
| T-03 | R-06 | Run each supported operation. | Succeeds. | Succeeds. | Succeeds. |
| T-04 | R-23 | Close the client. | The helper exits. | The helper exits. | The helper exits. |
| T-07 | R-21, R-23 | Start an interactive session and leave it idle for 5 minutes; run a one-command session. | The helper exits after 5 minutes; the helper exits when the command finishes. | The helper exits after 5 minutes; the helper exits when the command finishes. | The helper exits after 5 minutes; the helper exits when the command finishes. |
| T-05 | R-15 | Use a `setcap` helper. | Not applicable. | No prompt for socket operations. | Not applicable. |
| T-06 | R-34 | Publish with vNugetPub. | 1.0.0 is on NuGet. | 1.0.0 is on NuGet. | 1.0.0 is on NuGet. |

---

## 3. Not covered

- Real UAC and `sudo` prompts in CI.

---

## 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 29 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR01 test cases. |
| 2 | 29 Dec 2026 | Nathaniel Wilkinson | Updated the lifetime cases for the 5-minute idle timeout and one-command sessions. |
