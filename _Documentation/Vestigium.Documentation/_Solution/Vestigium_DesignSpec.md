# Vestigium Design Spec (solution)

Short orientation for the whole monorepo. Library-level contracts stay with the library.

## What this is

Vestigium is a .NET 10 LTS suite of libraries and (planned) hosts for lab and diagnostic tooling. One solution, many focused projects. The root `Vestigium.csproj` is an empty umbrella: it compiles nothing. Real code lives in child projects under the folders below.

Author: Nathaniel Wilkinson / LSNH. Target framework: `net10.0`. Nullable and implicit usings are on at the solution level.

## Layers

Bottom to top:

1. **Logging** — `Logging/Vestigium.Logging`. Owned JSON Lines logger. One host per process. Required EVENTID. Flood protection. Optional HMAC seal, archive, janitor. WPF-safe subscribers via a bounded channel. This is the foundation. Almost every other project references it.

2. **Helpers** — pure or near-pure capability libraries. They do not start the logger. Groups:
   - **FSO** — file and document ops: FileIo, FileSystemPaths, Json, Xml, Csv, ClosedXml, Pdf, Hashing
   - **Windows** — Processes, Services, SystemInfo, WinReg
   - **Network** — Network (ICMP/TCP/UDP/scan) and Network.RawSocket
   - **PerfMon** — shared SampleJob plus Cpu, Disk, Gpu, Memory, Network, PageFile probes
   - **KQL** — filter dialect; ActiveSetup and AppMgmt packs sit on top
   - **LogParser** — core plus Har and Url
   - **Analytics** — numbers (control charts, percentiles). Does not draw
   - **Charts** — ScottPlot wrapper. Draws numbers Analytics (or the host) already computed
   - **Encryption** — content keys and envelopes. Hashing is not encryption
   - **Watch** — Watch.Dns

3. **Themes** — `Vestigium.Themes` plus `Vestigium.Themes.Controls` plus palette packs (DarkMode, Dracula, Monokai, Nord, SolarizedDark, Terminal, LightBlue, Sublime, StandardWPF, and a Pack). Runtime swap, one control language.

4. **Controls** — WPF controls that consume Themes: NumericUpDown, StatusBar, QueryBar, UnderConstruction. ThemeLab is the sample host that exercises them.

5. **Converters** — DI-driven WPF `IValueConverter` catalog.

6. **Suite hosts** — folders exist under `Suite/CLI` and `Suite/WPF` (Network, Windows). No host projects are in the current `Vestigium.slnx`. Hosts are the thing that call `VestigiumLogger.Initialize` and compose the libraries above.

7. **Tests** — parallel test projects under `Tests/`, mirroring the library tree. `Vestigium.Helpers.TestSupport` is shared support.

8. **Documentation and scripts** — `_Documentation/Vestigium.Documentation` and `_Documentation/_Scripts`.

## How a host is supposed to start

```csharp
VestigiumLogger.Initialize(cfg =>
{
    cfg.AppId = "PingIQ";
    cfg.LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Vestigium", "Logs", "PingIQ");
    cfg.MinimumDiskLevel = VestigiumLogLevel.Information;
});
VestigiumLogger.BindLifetime(Application.Current);
```

Then the host loads a theme, constructs its WPF surface from Controls, and calls Helpers. Libraries do not call `Initialize`.

## Logging in one paragraph

One JSON object per line. LEVEL is severity; STATUS is outcome. EVENTID is required: 0–4999 library, 5000–9999 operations, ≥ 10000 custom. Flood identity is `(APPID, CATEGORY, LEVEL, MESSAGE)` — keep MESSAGE stable, put varying values in PROPERTIES. Operations log is on by default (APPID `Vestigium.Logging`). Seal, archive, and janitor are opt-in. `Flush` keeps accepting writes; `Shutdown` is process-exit. `VestigiumLoggerMini` is an instanced side logger that does not land in the host log.

## What this version is not

- Not a single god-library. Do not fold Helpers into the root project.
- Not a place for hosts to call library internals. Public surfaces are the READMEs and the types those READMEs name.
- Not yet a Suite of shipping WPF/CLI apps inside this solution. Those folders are reserved.

## Where to go next

- Inventory: [Vestigium_ProjectMap.md](Vestigium_ProjectMap.md)
- Call direction: [Vestigium_Composition.md](Vestigium_Composition.md)
- Rules that do not move: [Vestigium_Invariants.md](Vestigium_Invariants.md)
