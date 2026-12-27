# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

OrthoStreamXP is a .NET 10 desktop application for X-Plane 12 on Windows x64 and macOS 14 or later on Apple Silicon and Intel. The shared Avalonia 11 and FluentAvalonia UI drives a read-only filesystem that serves DDS photo scenery on demand from online aerial imagery. Start the app before X-Plane. See [README.md](README.md).

## Commands

On Windows, install the .NET 10 SDK and WinFsp with its **Developer** component. The desktop project references `%ProgramFiles(x86)%\WinFsp\bin\winfsp-msil.dll`. Use `-p:WinFspDir=<folder>` when the API is installed elsewhere.

```powershell
dotnet build OrthoStreamXP.slnx -c Release
dotnet test --solution OrthoStreamXP.slnx -c Release --no-build
.\build-installer.ps1 -Version x.y.z
```

On macOS, install the .NET 10 SDK and Xcode Command Line Tools (`xcode-select --install`; packaging also uses `jq`). Install FUSE-T or macFUSE separately for live mounts. The project builds the universal default FUSE shim automatically and ships the tracked universal BC1 encoder.

```bash
dotnet build OrthoStreamXP.slnx -c Release
dotnet test --solution OrthoStreamXP.slnx -c Release --no-build
dotnet run --project src/OrthoStreamXP -c Release
bash native/macos_fuse/tests/run.sh
bash build-installer-macos.sh --rid osx-arm64 --sign adhoc
bash build-installer-macos.sh --rid osx-x64 --sign adhoc
```

Tests run through Microsoft.Testing.Platform with xUnit v3. Use `--filter-method '*Name*'` or `--list-tests` on the solution command. The desktop fixtures use Avalonia headless with light and dark themes. Engine fixtures use `FakeTileServer` and `TempTree`. `MountSmokeTests` uses a real driver and requires it when `CI` is set.

## Branching

Don't commit anything to the repo

## Architecture

The desktop head in `src/OrthoStreamXP` and `src/OrthoStreamXP.Core` both target `net10.0`. The head opts out of default compile items and explicitly includes its GUI and mount adapters. Core links the existing engine trees from the head's source directory and owns configuration, mounts, scenery, textures and tuning. Keep new files in the owning project and preserve `TreatWarningsAsErrors=true`, `AnalysisMode=Recommended` and `Nullable=enable`.

The head's `Platform/Windows` uses WinFsp, and `Platform/MacOs` calls the native FUSE shim. Both feed shared `SceneryFileOperations`. Core's platform folders implement the desktop integration, paths, instance election and telemetry adapters. Views use `.axaml` and compiled bindings.

`Program` processes Velopack hooks first with automatic apply disabled, sets the invariant culture, acquires the per-user instance and enters `GuiHost`. The instance watcher and Avalonia reopen events restore the primary window. `ShutdownCoordinator` blocks new work, joins builders and mount cleanup, then the app stops background work, the tray and the watcher. The approved update helper waits for normal process exit. OS session-end uses the separate bounded cleanup path.

Settings are `%LOCALAPPDATA%\OrthoStreamXP\orthostreamxp.ini` on Windows and `~/Library/Application Support/OrthoStreamXP/orthostreamxp.ini` on macOS. Logs use `%LOCALAPPDATA%\OrthoStreamXP\logs` and `~/Library/Logs/OrthoStreamXP` respectively. `SettingsOptions.Schema` declares the INI keys and `MountSettings.FromValues` validates them.

Source layout under `src/OrthoStreamXP/`. Sub-folders are for navigation only: **namespaces stay at the top-level folder** (`OrthoStreamXP.Scenery`, `OrthoStreamXP.Gui`, ...; the root-level folders `Configuration`, `Mounting` and `Infrastructure` use `OrthoStreamXP`), so moving a file never needs `using`/XAML changes.

- `Configuration/` — `SettingsOptions`/`SettingsSchema` (the known settings and the ini reader), `SettingValues` (typed access), `SettingsException`; `MountSettings` turns the values into a mount's settings.
- `Mounting/` — `MountSession`: each scenery package gets its own `PackageMount` (overlay + build scheduler + load-ahead), sharing one downloader/encoder and the aircraft-position listener. `MountStatus` is the live snapshot for the UI.
- `Infrastructure/` — `Log`, `AtomicFile`.
- `Gui/` — `App`, `MainWindow`, `GuiHost`, `MountController` (drives a `MountSession` from the window) at the root; `Views/` (AXAML and code-behind for Home, Setup, Settings, Cache, Packages, Custom Scenery, Airports, Add-ons, Log and About), `ViewModels/`, `Settings/`, `Home/` and `Airports/` (the types those pages show), `Mvvm/` (`ObservableObject`, `RelayCommand`, converters), `Map/` (cities, flight charts).
- `Scenery/` — the runtime streaming pipeline:
  - `FileSystem/`: `SceneryFileOperations` → `SceneryOverlay` (resolves a path to a backing file, a streamed photo texture, or an in-memory terrain definition); `SceneryPacks`, `TerrainDefinitions`.
  - `Streaming/`: `TextureStreamer` and its read/stand-in/build types, `TextureScheduler`, `TextureCatalog`, `ReadLog`.
  - `Paging/`: `PagingModel`, `PagingMeasurements`, `PagingCalibration`.
  - `Prefetch/`: `LoadAheadPrefetcher`, `PrefetchPlanner`, `MipWarmer`.
  - `Aircraft/`: `AircraftPositionListener` (X-Plane UDP), `ViewTracker`, `SceneryLoads`.
  - `Colour/`: `SeasonClock` (seasonal tint by simulated date/location), `ObservedSeasons` (loads the satellite record per ~500 km tile for `season = satellite`).
- `Textures/` — imagery to DDS: `TextureBuilder` (fetch → stitch → resize → sharpen → mipmaps → BC1 encode → atomic write; SkiaSharp is decode-only), `TextureQuality`, `Images`, `Sharpening` (unsharp mask on brightness, not a setting: 100 % for the areas' textures below ZL18, 60 % for the airports' ZL18 and finer) at the root; `Tiles/` (`TileSource`/`TileStore`: download + cache; the low-zoom base is zoom 13 and coarser because Bing's zoom 12 is other, lighter imagery; a tile every provider definitively lacks throws `TileNotAvailableException`, and `TextureBuilder` then makes it from a parent at hand, never coarser than 13), `Dds/` (`Dds` layout/encode/decode; mip levels by `MipFilter` = 2x2 averages in linear light; BC1 by `IspcBc1` = Intel's ISPC `ispc_texcomp.dll` or `libispc_texcomp.dylib` from `native/ispc_texcomp/`, built separately and loaded from the app directory, with one-colour blocks and four-colour mode fixed after it and every other block's colours refined by least squares (`Bc1Refinement`); `Dds.EncodeRangeFit` is the fallback without the DLL), `Scheduling/` (priority gates), `Seasons/` (`SeasonModel` calendar, `ObservedSeason` + `GreennessYear`: grass and fields by a place's yearly NDVI against its greenest month, trees by the calendar), `Vegetation/` (`VegetationSource`: NASA GIBS monthly VIIRS NDVI, downloaded and kept under the low-zoom base; `VegetationTile`, `NdviPalette`), `Colour/` (`Exposure`, `Contrast` (fixed 60 % S-curve, always on, not a setting), `ColourTable` = the shared BC1 lookup-table recolouring, `PhotoColours` = season → contrast → exposure as one table (rounded to 565 once) applied as X-Plane reads, also used by the Settings preview).
- `Setup/` — `Settings/` (`SettingsDocument`, INI in the platform app data folder, `QualityPreset`, `ConnectionTest`), `Cache/` (inventory, areas, eviction), `Packages/` (downloads AutoOrtho's mesh regions from GitHub into the packages folder as `OrthoStream_*` packages: `MeshCatalog`, `AssetDownload`, `ZipUnpacker`, `OverlayPackage`, `RegionInstaller`; the tiles AutoOrtho lacks come from `flysimdev/orthostreamxp-scenery`'s latest-release `supplements.json` (`SupplementCatalog`, `RegionSupplement`) and are merged into their region without replacing any file, at install or, for regions installed before, by `Gui/Packages/SupplementUpdater` at each window start), `Airports/` (the Airports page's flattening, one airport at a time: `AptDatReader` lists the airports of an apt.dat, `AirportSources` + `AirportCatalog` pick each ident from the highest enabled package in scenery_packs.ini (`*GLOBAL_AIRPORTS*` = Global Scenery\Global Airports), `FlattenedAirports` keeps a copy of each flattened airport with `1302 flatten 1` in its own `Custom Scenery\OrthoStreamXP Flattened Airports` package listed above the airport's source; the source files are never changed, Undo removes the copy and the last one removes the package), `Installation/` (`AppPaths`, `AppUpdates`, `LegacyNames` migrating older settings/cache locations, `SystemCheck`, Velopack hooks).
- `Tuning/` — flight reports, facts and the preset/setting recommendations.
- Packages page — two tabs: "Build own packages" (`BuildSceneryView`, first and open at the start) and "Download kubilus1 packages" (`PackagesViewModel`, AutoOrtho's mesh regions), held by `Gui/ViewModels/PackagesPageViewModel`. The Build tab makes photo-terrain packages made from X-Plane's own Global Scenery, named `OrthoGlobal_<Continent>_XP` and `OrthoGlobal_Overlays_XP` unlike the downloaded `OrthoStream_*` regions (`GlobalScenery` reads `X-Plane 12 Global Scenery` and `X-Plane 12 Demo Areas`, a tile in both from the former) by OrthoGlobalXP's engine, `lib/OrthoGlobalXP.Core/OrthoGlobalXP.Core.dll` (compiled and checked in by its `build.ps1` from the sibling OrthoGlobalXP repo; needs the `SharpCompress` package at the engine's version). `Gui/ViewModels/BuildSceneryViewModel` drives `PackageBuilder`; the map is `Gui/Map/TileMapView` (Web Mercator over OpenStreetMap, `StreetMapTiles` cached in the app data folder under `osm`) with `TileMapModel`; `Gui/Building/RegionSearch` picks by region or country; how tiles are made is fixed, not a choice (ZL16, ZL18 within 2 km of runways, roads kept, DSFs packed, no .ter files, up-to-date tiles skipped: `SceneryBuildPreferences.ToPackageOptions`); the page's choices (target folder, map layers, picked tiles) are `Setup/Building/SceneryBuildPreferences`, kept in `scenery-build.json`.

## Packaging and release

PR CI runs Release build, tests and installer smoke checks on `windows-latest`, `macos-15` and `macos-15-intel`. Hosted Macs exclude only the live mount class and run the native fake driver suite. The trusted mount workflow runs the four driver profiles and the full suite on both native Mac architectures. MkDocs runs independently with `--strict`, including on documentation-only PRs.

The Windows installer uses `artifacts/releases/win-x64`, `OrthoStreamXP-Setup.msi`, package ID `OrthoStreamXP.App` and channel `win`. macOS packaging uses `artifacts/releases/<rid>`, channels `osx-arm64` and `osx-x64`, and package IDs `OrthoStreamXP.App.<rid>`. Each has one PKG, one ZIP and a full update package. The local `OrthoStreamXP.app` comes from the verified ZIP. The Apple bundle ID is shared so both architectures use the same application data and instance election.

A `vX.Y.Z` tag on the default branch starts release preflight, the three native builds and strict guide validation. Stable tags require `release-notes/<tag>.md`. See [release-notes/README.md](release-notes/README.md). Manual dispatch builds an existing tag into dry-run artifacts. Publication requires Developer ID packaging, the matching signed install and mount qualification, and review in the protected `desktop-release` environment. The publisher validates the complete draft before making it public.

Configure signing credentials in the protected `macos-signing` environment. Set the matching `MAC_APP_IDENTITY` and `MAC_INSTALLER_IDENTITY`, base64 P12s `MAC_APP_P12` and `MAC_INSTALLER_P12`, their corresponding `_PASSWORD` secrets, and the base64 `MAC_NOTARY_KEY` with `MAC_NOTARY_KEY_ID` and `MAC_NOTARY_ISSUER`. The signing wrapper imports them into a temporary keychain. Local Developer ID packaging takes an unlocked `MAC_KEYCHAIN` and `MAC_NOTARY_PROFILE` in addition to the two identities. Preserve the Apple build sequence across workflow replacements using `MAC_BUILD_NUMBER_OFFSET`.

Download the signed build artifacts, install the matching PKG on each dedicated qualification host and run `macos-mount-qualification.yml` from the default branch with the tag, release run and attempt. Keep engineering notes out of the public `docs/` site.

## C# / .NET Engineering Guidelines

### General principles

- Inspect the existing solution and conventions before making changes.
- Prefer object-oriented design, composition, and explicit dependencies.
- Leverage the rule one class - one responsibility. The classes should be small and easy to understand.
- Avoid static state and static service classes unless justified by the framework or an established project convention and performance.
- Follow SOLID where it improves maintainability; avoid unnecessary abstractions and over engineering.
- Make the smallest change that correctly solves the task.
- Do not introduce dependencies without explaining why they are needed.

### C# standards

- Follow the project's TargetFramework and LangVersion.
- Prefer modern, idiomatic C# supported by the project.
- Enable and respect nullable reference types where configured.
- Use async/await for asynchronous I/O.
- Propagate CancellationToken through cancellable async operations.
- Dispose resources correctly; use IDisposable or IAsyncDisposable
  when appropriate.
- Handle exceptions intentionally. Do not silently swallow exceptions.
- Avoid unnecessary allocations, reflection, and LINQ complexity in performance-sensitive code.

### Architecture

- Prefer constructor injection for external dependencies.
- Define clear interfaces at genuine architectural boundaries.
- Keep public APIs small, explicit, and backward-compatible where required.
- Follow existing naming, folder structure, and dependency direction.
- Do not refactor unrelated code as part of a feature or bug fix.

### Testing

- Add or update tests for new behavior and bug fixes.
- Cover edge cases and failure paths where relevant.
- Follow the test framework already used by the solution.
- Never change a test merely to hide a genuine regression.
- Do not claim tests passed unless they were actually executed.

### Workflow

1. Inspect the relevant code and existing tests.
2. Summarize the intended change and any important trade-offs.
3. Implement the smallest maintainable solution.
4. Build the affected projects.
5. Run relevant tests.
6. Review the diff for regressions, unnecessary changes, and security issues.
7. Report changed files, validation results, and any remaining risks.

### Tool usage

- Use the repository's existing SDK, NuGet configuration, and build tools.
- Prefer existing project scripts and documented commands.
- Do not modify generated files unless explicitly required.
- Ask before destructive operations, dependency upgrades, or broad
  architectural changes.
- Never expose secrets, tokens, or credentials in logs or source code.

