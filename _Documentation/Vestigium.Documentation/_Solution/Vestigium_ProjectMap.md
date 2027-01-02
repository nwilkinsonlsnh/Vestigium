# Vestigium Project Map

Inventory from `Vestigium.slnx`. Paths are relative to the repo root.

## Root

| Project | Path | Role |
|---|---|---|
| Vestigium | `Vestigium.csproj` | Empty umbrella. Compiles nothing. Do not put library code here. |

Shared build: root `Directory.Build.props` sets nullable + implicit usings, injects `Vestigium.Logging` 2.0.0 into every project except `Vestigium.Logging`, `Vestigium.Logging.Tests`, and `Vestigium.Logging.Demo`, and adds a global `using Xunit` to `*.Tests` projects.

## Logging

| Project | Path |
|---|---|
| Vestigium.Logging | `Logging/Vestigium.Logging` |

## Themes

| Project | Path |
|---|---|
| Vestigium.Themes | `Themes/Vestigium.Themes` |
| Vestigium.Themes.Controls | `Themes/Vestigium.Themes.Controls` |
| Vestigium.Themes.Pack | `Themes/Vestigium.Themes.Pack` |
| Vestigium.Themes.DarkMode | `Themes/Vestigium.Themes.DarkMode` |
| Vestigium.Themes.Dracula | `Themes/Vestigium.Themes.Dracula` |
| Vestigium.Themes.LightBlue | `Themes/Vestigium.Themes.LightBlue` |
| Vestigium.Themes.Monokai | `Themes/Vestigium.Themes.Monokai` |
| Vestigium.Themes.Nord | `Themes/Vestigium.Themes.Nord` |
| Vestigium.Themes.SolarizedDark | `Themes/Vestigium.Themes.SolarizedDark` |
| Vestigium.Themes.StandardWPF | `Themes/Vestigium.Themes.StandardWPF` |
| Vestigium.Themes.Sublime | `Themes/Vestigium.Themes.Sublime` |
| Vestigium.Themes.Terminal | `Themes/Vestigium.Themes.Terminal` |

## Controls

| Project | Path |
|---|---|
| Vestigium.Controls | `Controls/Vestigium.Controls` |
| Vestigium.Controls.NumericUpDown | `Controls/Vestigium.Controls.NumericUpDown` |
| Vestigium.Controls.QueryBar | `Controls/Vestigium.Controls.QueryBar` |
| Vestigium.Controls.StatusBar | `Controls/Vestigium.Controls.StatusBar` |
| Vestigium.Controls.UnderConstruction | `Controls/Vestigium.Controls.UnderConstruction` |
| Vestigium.Controls.ThemeLab | `Controls/Vestigium.Controls.ThemeLab` |

## Converters

| Project | Path |
|---|---|
| Vestigium.Converters | `Converters/Vestigium.Converters` |

## Helpers

### Analytics / Charts / Encryption

| Project | Path |
|---|---|
| Vestigium.Helpers.Analytics | `Helpers/Analytics/Vestigium.Helpers.Analytics` |
| Vestigium.Helpers.Charts | `Helpers/Charts/Vestigium.Helpers.Charts` |
| Vestigium.Helpers.Encryption | `Helpers/Encryption/Vestigium.Helpers.Encryption` |

### FSO (file and document)

| Project | Path |
|---|---|
| Vestigium.Helpers.ClosedXml | `Helpers/FSO/Vestigium.Helpers.ClosedXml` |
| Vestigium.Helpers.Csv | `Helpers/FSO/Vestigium.Helpers.Csv` |
| Vestigium.Helpers.FileIo | `Helpers/FSO/Vestigium.Helpers.FileIo` |
| Vestigium.Helpers.FileSystemPaths | `Helpers/FSO/Vestigium.Helpers.FileSystemPaths` |
| Vestigium.Helpers.Hashing | `Helpers/FSO/Vestigium.Helpers.Hashing` |
| Vestigium.Helpers.Json | `Helpers/FSO/Vestigium.Helpers.Json` |
| Vestigium.Helpers.Pdf | `Helpers/FSO/Vestigium.Helpers.Pdf` |
| Vestigium.Helpers.Xml | `Helpers/FSO/Vestigium.Helpers.Xml` |

### KQL / LogParser

| Project | Path |
|---|---|
| Vestigium.Helpers.Kql | `Helpers/KQL/Vestigium.Helpers.Kql` |
| Vestigium.Helpers.Kql.ActiveSetup | `Helpers/KQL/Vestigium.Helpers.Kql.ActiveSetup` |
| Vestigium.Helpers.Kql.AppMgmt | `Helpers/KQL/Vestigium.Helpers.Kql.AppMgmt` |
| Vestigium.Helpers.LogParser | `Helpers/LogParser/Vestigium.Helpers.LogParser` |
| Vestigium.Helpers.LogParser.Har | `Helpers/LogParser/Vestigium.Helpers.LogParser.Har` |
| Vestigium.Helpers.LogParser.Url | `Helpers/LogParser/Vestigium.Helpers.LogParser.Url` |

### Network / PerfMon / Watch

| Project | Path |
|---|---|
| Vestigium.Helpers.Network | `Helpers/Network/Vestigium.Helpers.Network` |
| Vestigium.Helpers.Network.Elevated | `Helpers/Network/Vestigium.Helpers.Network.Elevated` |
| Vestigium.Helpers.Network.Elevated.Host | `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host` |
| Vestigium.Helpers.Network.RawSocket | `Helpers/Network/Vestigium.Helpers.Network.RawSocket` |
| Vestigium.Helpers.PerfMon | `Helpers/PerfMon/Vestigium.Helpers.PerfMon` |
| Vestigium.Helpers.PerfMon.Cpu | `Helpers/PerfMon/Vestigium.Helpers.PerfMon.Cpu` |
| Vestigium.Helpers.PerfMon.Disk | `Helpers/PerfMon/Vestigium.Helpers.PerfMon.Disk` |
| Vestigium.Helpers.PerfMon.Gpu | `Helpers/PerfMon/Vestigium.Helpers.PerfMon.Gpu` |
| Vestigium.Helpers.PerfMon.Memory | `Helpers/PerfMon/Vestigium.Helpers.PerfMon.Memory` |
| Vestigium.Helpers.PerfMon.Network | `Helpers/PerfMon/Vestigium.Helpers.PerfMon.Network` |
| Vestigium.Helpers.PerfMon.PageFile | `Helpers/PerfMon/Vestigium.Helpers.PerfMon.PageFile` |
| Vestigium.Helpers.Watch.Dns | `Helpers/Watch/Vestigium.Helpers.Watch.Dns` |

### Windows

| Project | Path |
|---|---|
| Vestigium.Helpers.Processes | `Helpers/Windows/Vestigium.Helpers.Processes` |
| Vestigium.Helpers.Services | `Helpers/Windows/Vestigium.Helpers.Services` |
| Vestigium.Helpers.SystemInfo | `Helpers/Windows/Vestigium.Helpers.SystemInfo` |
| Vestigium.Helpers.WinReg | `Helpers/Windows/Vestigium.Helpers.WinReg` |

## Suite (reserved, empty in current slnx)

Folders exist in the solution with no projects:

- `Suite/CLI/Network`, `Suite/CLI/Windows`
- `Suite/WPF/Network`, `Suite/WPF/Windows`

## Tests

Mirror of the library tree under `Tests/`. Notable non-mirror:

| Project | Path |
|---|---|
| Vestigium.Helpers.TestSupport | `Tests/Helpers/Vestigium.Helpers.TestSupport` |
| Vestigium.Helpers.Hashing.Argon2.Tests | `Tests/Helpers/FSO/Vestigium.Helpers.Hashing.Argon2.Tests` |

Every other library listed above has a corresponding `*.Tests` project under `Tests/<area>/`.

## Documentation and scripts

| Project | Path |
|---|---|
| Vestigium.Documentation | `_Documentation/Vestigium.Documentation` |
| Vestigium.Scripts | `_Documentation/_Scripts/Vestigium.Scripts` |

## Run settings

- `Vestigium.runsettings`
- `Vestigium.All.runsettings`
