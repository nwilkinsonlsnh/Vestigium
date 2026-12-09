# Vestigium solution onboarding

Short documents for a human or an AI that needs the shape of the monorepo without reading every project.

Hand these in order. Stop when the task is local to one library.

| Order | File | What it answers |
|---|---|---|
| 1 | [Vestigium_DesignSpec.md](Vestigium_DesignSpec.md) | What this is, the layers, how a host is supposed to start |
| 2 | [Vestigium_ProjectMap.md](Vestigium_ProjectMap.md) | Every project in `Vestigium.slnx`, grouped |
| 3 | [Vestigium_Composition.md](Vestigium_Composition.md) | Who calls whom, and what must not call the other way |
| 4 | [Vestigium_Invariants.md](Vestigium_Invariants.md) | Rules that do not move. Violating these is a bug |

## Scope

These files describe the monorepo at `nwilkinsonlsnh/Vestigium` as of the commit that added them. They are not a requirements spec for any single library. Library contracts live next to the library (for Logging, under `Logging/Vestigium.Logging/_Documentation/` and the project README).

## What this set is not

- Not an API reference.
- Not a substitute for a library README when the task is inside one package.
- Not a claim that Suite hosts exist yet. The `Suite/` folders are in the solution; no host projects are listed in the current `Vestigium.slnx`.

## Source of truth

- Solution layout: `Vestigium.slnx`
- Shared build: root `Directory.Build.props`
- Root project: `Vestigium.csproj` (empty umbrella)
- Logging package version injected into other projects: `Vestigium.Logging` 2.0.0 via `Directory.Build.props`
