# PR18c — Pipelined Pathping Sampling — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR18-DOC
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR18 -- Requirements.md`, `PR18a -- Implementation.md`, `PR18b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR18, and the release steps.

---

## 1. Documentation Updates

As in PR17, the living documents and package READMEs are updated at close-out of the feature, when the code can be checked.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | Record pipelined samples within a hop, sampling that starts during discovery, and `NetworkProgress` reported when each hop finishes. The roadmap lists PR18 with version 2.5.0, together with `Vestigium.Helpers.Network.Elevated` 1.3.0, before the `later` row. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | Sampling schedule, discovery hand-off, completion progress, the raw-socket sequence limit, and version 2.5.0. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.3.0 and its dependency on 2.5.0. Record that sampled-hop progress is sent when each hop finishes. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Status names Helpers.Network PR18 (1.3.0). The dispatcher row records completion-order `PathpingHop` frames. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.5.0. Say that the samples of one hop are sent on the `SampleInterval` schedule without waiting for earlier replies, and that progress reports finished hops as they finish. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.3.0, its dependency on `Vestigium.Helpers.Network` 2.5.0, and sampled-hop progress sent when each hop finishes. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.5.0: sends the samples of one path ping hop on the sample interval without waiting for earlier replies, starts sampling a hop as soon as it is discovered, and reports each finished hop through progress as soon as it finishes. Windows, Linux and macOS.
- `Vestigium.Helpers.Network.Elevated` 1.3.0: runs the pipelined path ping of `Vestigium.Helpers.Network` 2.5.0 and sends each sampled hop when that hop finishes.

This slice follows Helpers.Network PR17, the latest slice in the project's `Completed` folder. The Elevated changes are part of this slice and do not use an Elevated slice number. The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The PR18 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

The separate PathPing PR01 documentation in `nwilkinsonlsnh/Vestigium.Suite` is updated in that slice, after 2.5.0 is published: move to 2.5.0 and 1.3.0, and show sampled-hop progress on the spinner.

---

## 2. Release

1. Set `<Version>2.5.0</Version>` in `Vestigium.Helpers.Network.csproj`, and `<Version>1.3.0</Version>` in `Vestigium.Helpers.Network.Elevated.csproj` and `Vestigium.Helpers.Network.Elevated.Host.csproj`, on the feature branch. Set the host `app.manifest` to 1.3.0.0. Both packages keep MIT.
2. Build and test from source on Windows, Linux and macOS, as `PR18b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated dependency on 2.5.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub: `Vestigium.Helpers.Network` 2.5.0 first, then `Vestigium.Helpers.Network.Elevated` 1.3.0. No one else publishes.
5. In `nwilkinsonlsnh/Vestigium.Suite`, the open PathPing PR01 slice (Suite PR #76) moves to 2.5.0 and 1.3.0, and its spinner shows sampled-hop progress.

---

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.5.0 and 1.3.0 after the user publishes.

---

## 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR18. |
