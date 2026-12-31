# PR19c — Pathping Samples and Link Loss — Documentation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR19-DOC
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR19 -- Requirements.md`, `PR19a -- Implementation.md`, `PR19b -- TestSuite.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Purpose

The documents that change with PR19, and the release steps.

## 1. Documentation Updates

As in PR17 and PR18, the living documents and package READMEs are updated at close-out of the feature, when the code can be checked.

| Document | Change |
|---|---|
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/Requirements-Rev1a.md` | Record per-sample data, the limit of 1,000 samples per hop, fractional intervals, and the new link-loss rules and hop statuses. Record the breaking change of `LinkLossPercent` to `double?`. The roadmap lists PR19 with version 2.6.0, together with `Vestigium.Helpers.Network.Elevated` 1.4.0, before the `later` row. Record the three phase timings and `SampleSpan`. Record the minimum interval of 1 ms for multiple samples (at most 1,000 samples per second per hop), which replaces the PR17 allowance of a zero interval, and the new defaults of 100 samples every 10 ms. Record `NetworkHelper.IcmpEchoSeries`: paced non-blocking pings to one target, live callbacks, ordered results, timings, cancellation, `MaxDuration`, at most 10,000 echoes per run and at least 1 ms between echoes. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/_Network/Application/DesignSpec-Rev-1a.md` | `PathpingSample`, the new `PathpingHop` fields, scheduling from hop start with ticks, link-loss calculation, and version 2.6.0. Define the start and end of discovery, sampling and total elapsed time. Record the minimum interval of 1 ms for multiple samples (at most 1,000 samples per second per hop), which replaces the PR17 allowance of a zero interval, and the new defaults of 100 samples every 10 ms. Describe `IcmpEchoSeriesEngine` and its types, its use of the Windows event-based path, the non-blocking Linux `SendSampleAsync`, macOS asynchronous receiving, callbacks and timing definitions. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/Requirements-Rev1a.md` | Version 1.4.0 and its dependency on 2.6.0. Record 1,000 samples per hop, `SampleIntervalTicks`, and samples in progress and result frames. The helper returns all three phase timings. Record the minimum interval of 1 ms for multiple samples (at most 1,000 samples per second per hop), which replaces the PR17 allowance of a zero interval, and the new defaults of 100 samples every 10 ms. Record the new `IcmpEchoSeries` operation, its live progress and the same flood limits. |
| `_Documentation/Vestigium.Documentation/Helpers/Network/Elevated/Application/DesignSpec-Rev-1a.md` | Status names Helpers.Network PR19 (1.4.0). Update the validator and dispatcher rows for the new sample limit and optional ticks field, and record the JSON size at 1,000 samples × 30 hops. Record that the phase timings pass through the result unchanged. Record the minimum interval of 1 ms for multiple samples (at most 1,000 samples per second per hop), which replaces the PR17 allowance of a zero interval, and the new defaults of 100 samples every 10 ms. Add validator, dispatcher and progress rows for `IcmpEchoSeries`, and the behavior with an older helper. |
| `Helpers/Network/Vestigium.Helpers.Network/README.md` | Version 2.6.0. Describe `SampleDetails` and how callers can use it with `Vestigium.Helpers.Analytics`, 1,000 samples per hop, fractional intervals, and the new link-loss rules. State the breaking change and how callers handle `null`. Describe the phase timings, their overlap, and `SampleSpan`. Record the minimum interval of 1 ms for multiple samples (at most 1,000 samples per second per hop), which replaces the PR17 allowance of a zero interval, and the new defaults of 100 samples every 10 ms. Add an example of `IcmpEchoSeries` sending 300 echoes over 5 s with live callbacks, and state its limits and that existing `IcmpEcho` calls are unchanged. |
| `Helpers/Network/Vestigium.Helpers.Network.Elevated/README.md` | Version 1.4.0, its dependency on `Vestigium.Helpers.Network` 2.6.0, and the fractional interval and samples carried by the helper. Recommend pairing 2.6.0 with 1.4.0. The helper returns the phase timings. Record the minimum interval of 1 ms for multiple samples (at most 1,000 samples per second per hop), which replaces the PR17 allowance of a zero interval, and the new defaults of 100 samples every 10 ms. Mention forwarding of the paced echo series and that it requires 1.4.0. |

Both package project files get `PackageReleaseNotes`:

- `Vestigium.Helpers.Network` 2.6.0: returns every path ping sample and the time spent on route discovery, sampling and the whole run, allows up to 1,000 samples per hop with fractional-millisecond intervals, and computes link loss only between hops that answer. Breaking change: `PathpingHop.LinkLossPercent` is now `double?` and is null when link loss cannot be computed. Behavior change: multiple samples per hop now require a sample interval of at least 1 ms; PR17 through 2.5.0 allowed 0. The default is now 100 samples per hop every 10 ms. Adds `IcmpEchoSeries` for paced, non-blocking pings to one target, with live results and a limit of 10,000 echoes per run and 1,000 echoes per second. Windows, Linux and macOS.
- `Vestigium.Helpers.Network.Elevated` 1.4.0: runs the path ping of `Vestigium.Helpers.Network` 2.6.0, accepts up to 1,000 samples per hop, keeps fractional-millisecond sample intervals, returns every sample, the new hop statuses and the phase timings, and rejects a sample interval below 1 ms when sending multiple samples. It also runs the new paced echo series and returns its live results and timings.

This slice follows Helpers.Network PR18, the latest slice in the project's `Completed` folder, which holds PR15 through PR18. The Elevated changes are part of this slice and do not use an Elevated slice number. The Elevated `PushRelease/Active` folder keeps its `Placeholder.md`.

The documentation change removes `Placeholder.md` from `_Network/PushRelease/Active`. The PR19 slice folder stays in `Active` until the user moves it to `Completed`. When it moves, `Placeholder.md` is restored in `Active`, as earlier slices did.

Two separate Suite slices in `nwilkinsonlsnh/Vestigium.Suite` use this release. Each updates its own documentation with section 3.6 of `PR19 -- Requirements.md`:

- PathPing PR01 (Suite PR #76) for vPathPing.
- Ping PR06 (Suite PR #77) for vPing `--ping-rate`. Before that slice is implemented, replace its proposed library name `IcmpPingRate` with `IcmpEchoSeries`, as S-16 describes.

## 2. Release

1. Set `<Version>2.6.0</Version>` in `Vestigium.Helpers.Network.csproj`, and `<Version>1.4.0</Version>` in `Vestigium.Helpers.Network.Elevated.csproj` and `Vestigium.Helpers.Network.Elevated.Host.csproj`, on the feature branch. Set the host `app.manifest` to 1.4.0.0. Both packages keep MIT.
2. Build and test from source on Windows, Linux and macOS, as `PR19b -- TestSuite.md` describes.
3. Pack both packages locally and check the versions, the MIT license, the READMEs, the release notes and the Elevated dependency on 2.6.0.
4. After the feature is squash-merged into `main`, the user publishes with vNugetPub: `Vestigium.Helpers.Network` 2.6.0 first, then `Vestigium.Helpers.Network.Elevated` 1.4.0. No one else publishes.
5. In `nwilkinsonlsnh/Vestigium.Suite`, the open PathPing PR01 slice (Suite PR #76) moves to 2.6.0 and 1.4.0 and adds `--ping-rate`, the statistics table and sheet with Overview highlights, the Completed-in format, the new hop statuses, the plain export-locked message, the phase timing rows, the path summary and the Samples tab.
6. In `nwilkinsonlsnh/Vestigium.Suite`, after both packages are published and the Console slice for required time units and case-insensitive options is merged, Ping PR06 (Suite PR #77) moves to 2.6.0 and 1.4.0 and adds vPing `--ping-rate` using `NetworkHelper.IcmpEchoSeries`.

## 3. Website

The `Vestigium.Helpers.Network` and `Vestigium.Helpers.Network.Elevated` entries on `index.html` of `nwilkinsonlsnh/Vestigium.Web` show 2.6.0 and 1.4.0 after the user publishes.

## 4. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft documentation notes for PR19. |
| 2 | 31 Dec 2026 | Nathaniel Wilkinson | Added phase timings, per-hop sample span, and the vPathPing statistics layout, path summary and workbook tabs. |
| 3 | 31 Dec 2026 | Nathaniel Wilkinson | Added the per-hop limit of 1,000 samples per second, changed defaults to 100 samples over 1 s, and updated the vPathPing verdict thresholds. |
| 4 | 31 Dec 2026 | Nathaniel Wilkinson | Added the paced, non-blocking echo series to one target, its elevated operation, and the Ping PR06 follow-up. |
