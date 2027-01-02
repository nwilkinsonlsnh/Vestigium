# PR20c — Protocol Statistics and Pathping Sampling Start — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR20-DOC
**Version:** 2
**Status:** Completed — 1 January 2027
**Follow-up:** PR20.08 is done by the user; PR20.09–PR20.11 follow in Vestigium.Suite.
**Date:** 1 January 2027
**Companions:** `PR20 -- Requirements.md`, `PR20a -- Implementation.md`, `PR20b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR20, and the release steps.

## Documents

### 1. Documentation Updates

As in PR19, the living documents and package READMEs are updated at close-out of the feature, when the code can be checked. The roadmap is updated with this documentation.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | This family's roadmap is section 13 of this file; the library family has no `Architecture.md`. The documentation change adds the PR20 row before `later`. At close-out, record the Linux and macOS statistics behavior, `NullableCounters`, early path ping sampling, the reverse-DNS limit and the new timing fields. Mark PR20 shipped after publishing. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Per-counter mapping, the Linux counter mapping, macOS support, compatibility of the existing `long` fields, early discovery handoff, separate reverse-DNS lookup with the 1,500 ms limit, and the timing definitions. Version 2.7.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.5.0 and its dependency on 2.7.0. Record that the helper returns the new path ping timings and handles older results. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Record that the new optional fields pass through the existing frames and that protocol version 1 is unchanged. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.7.0. In plain language, explain how to read `NullableCounters`, which counters each system provides, and that Linux and macOS share some counters between IPv4 and IPv6. Explain when path ping sampling starts and what each new timing means. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.5.0, its dependency on 2.7.0, and the recommendation to pair them. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.7.0: returns available TCP and UDP statistics on Linux and macOS, with nullable counters in the new `NullableCounters`, and reads unsupported Linux counters from the system tables. Starts path ping sampling as soon as a hop is found, looks up hop names separately with a 1.5 second limit, and returns per-hop timings and sample completion times. Windows, Linux and macOS.
- `Vestigium.Helpers.Network.Elevated` 1.5.0: runs the path ping of `Vestigium.Helpers.Network` 2.7.0, starts sampling each hop when it is found, and returns per-hop timings and sample completion times.

The Elevated changes are part of this slice and do not use an Elevated slice number. The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR20 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

## 2. Release

1. Set the versions on the feature branch: 2.7.0 for Helpers.Network, 1.5.0 for Elevated and its host. Both packages keep MIT.
2. Build and run the relevant test projects from source on Windows, Linux and macOS, as `PR20b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated dependency on 2.7.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub: `Vestigium.Helpers.Network` 2.7.0 first, then `Vestigium.Helpers.Network.Elevated` 1.5.0. No one else publishes.
5. In Vestigium.Suite, update `VestigiumNetworkVersion` to 2.7.0 and `VestigiumNetworkElevatedVersion` to 1.5.0 in `Directory.Build.props`, and update vPathPing to use the new timing fields (S-01, S-02).
6. In Vestigium.Suite, resume Netstat PR01 (vNetstat) on `feature/PR01-Connections-and-Protocol-Statistics` (S-03).

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.7.0 and 1.5.0 after the user publishes. This is deferred to the website update.

## Revision

### 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR20. |
| 2 | 1 Jan 2027 | Nathaniel Wilkinson | Completed the library implementation and moved PR20 to Completed. PR20.08 (publishing both packages with vNugetPub) is done by the user. PR20.09–PR20.11 follow in Vestigium.Suite. |
