# Vestigium Composition

How the pieces are supposed to work together. Direction of calls matters.

## Call direction

```
Suite host (CLI or WPF)
    |
    |-- Initialize / BindLifetime / Shutdown --> Vestigium.Logging
    |-- load theme ----------------------------> Vestigium.Themes (+ palette pack)
    |-- construct UI --------------------------> Vestigium.Controls (+ Themes.Controls)
    |-- bind converters -----------------------> Vestigium.Converters
    |
    +-- call capability libraries ------------> Helpers.*
                                              (FSO, Windows, Network, PerfMon,
                                               KQL, LogParser, Analytics, Charts,
                                               Encryption, Watch)
```

Libraries do not call back into a host. Libraries do not call `VestigiumLogger.Initialize`. They write through the existing host or no-op until one exists.

## Logging is the shared spine

`Directory.Build.props` adds a package reference to `Vestigium.Logging` 2.0.0 on every project except the logging project itself, its tests, and its demo. So a library can call `VestigiumLog.*` without an explicit project reference in its own csproj.

Contract on the library side:

- Never call `Initialize`.
- Writes before `Initialize` follow `UninitializedBehavior` (Throw by default, NoOp when the host sets it).
- Do not log secrets, payloads, command lines, PEM, Base64 bodies, or `Exception.ToString()` of user data. Library READMEs repeat this. Follow the local README.

`VestigiumLogger` is a process-wide singleton. `Initialize` with different AppId or log directory throws unless `Shutdown` ran first. Tests that touch it must run serially. The logging test assembly sets `CollectionBehavior(DisableTestParallelization = true)` for that reason.

## Themes and Controls

- `Vestigium.Themes` owns the contract and the manager. Palette packs are separate projects so a host can ship only the palettes it wants.
- `Vestigium.Themes.Controls` is the shared control language the packs style.
- `Vestigium.Controls.*` are the controls. They consume the theme, they do not own palettes.
- `Vestigium.Controls.ThemeLab` is the sample that proves the theme swap works. It is not a product host.

## Helpers that have a defined relationship

These are the non-obvious edges. Everything else is independent.

| From | To | Rule |
|---|---|---|
| Processes | Kql | Processes references Kql. Kql does not enumerate processes. |
| Charts | Analytics (or host) | Analytics computes. Charts draws. Charts does not compute UCL/CL/LCL, run rules, or KDE. |
| Encryption | Hashing | Hashing is not encryption. Content keys and envelopes live in Encryption. |
| FSO Json/Xml/Csv/ClosedXml | FileIo | Collision and unique-name policy is FileIo's. Document helpers do not invent a second one. |
| Services | Logging | `ServicesCatalog.Register` is host-only, during `Initialize`. |
| PerfMon probes | PerfMon | Shared SampleJob / CounterSet live in the core; Cpu/Disk/Gpu/Memory/Network/PageFile are the probes. |
| Network.Elevated | Network | Cross-platform elevated network helper; plugs into `INetworkElevationProvider` without a reverse dependency. |
| Network.RawSocket | Network | Raw TCP SYN scan is a separate package. It does not fall back to a connect scan. |

## Hosts (not in the solution yet)

`Suite/CLI` and `Suite/WPF` folders are reserved. When a host lands:

1. It is the only thing that calls `VestigiumLogger.Initialize` and `BindLifetime`.
2. It picks one AppId and one log directory for the process.
3. It loads one theme pack and the controls it needs.
4. It calls Helpers; Helpers do not know which host they are in.

## Tests

Test projects mirror the library they cover. Shared fixtures live in `Vestigium.Helpers.TestSupport`. Logging tests are special because of the singleton — see the logging test assembly for the parallelization attribute and the `VestigiumLogger` collection.

## What to do when you are unsure

- Task is inside one library: read that library's README first. This document is not the contract.
- Task crosses libraries: check the table above, then the local READMEs.
- Task wants a new dependency: prefer the existing direction. Do not make a lower layer reference a host or a higher layer.
