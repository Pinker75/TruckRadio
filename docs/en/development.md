# Source code and development

[Русский](../development.md) · [English home](../../README.en.md)

TruckRadio consists of a .NET/WPF player and a native Windows x64 telemetry bridge. The layers in `src` are Domain, Application, Data, Audio, Telemetry, Desktop and TelemetryBridge. Tests are in `tests`, utilities in `tools`.

## Build dependencies

| Dependency | Use |
| --- | --- |
| .NET SDK 10.0.403 | C# and WPF builds |
| .NET runtime 10.0.15 | Included runtime; versions and SHA-256 in `tools/portable/runtime-lock.json` |
| LibVLCSharp 3.10.2 | Managed binding; default path in `TruckRadio.Audio.csproj` |
| LibVLC 3.0.24 | Selected native DLLs in `lab/stage1/evidence/audio-min-manifest.json` |
| llvm-mingw 20261104 UCRT x86_64 | Native bridge and synthetic SDK hosts |
| SCS Telemetry SDK 1.16 | Headers in `references/scs-sdk-1.16` |
| Python 3.11 | Checks and packaging |
| FFmpeg | Prepare the original-sound PCM cache |

Downloaded tools and binaries are kept in ignored local directories and are not included in the repository. Obtain the exact dependencies and prepare the paths expected by the scripts before building. The player and bridge have been rebuilt from the selected source snapshot using an existing toolchain and dependency cache; this does not establish a fully automated build from a new machine.

## Commands for developers

After preparing dependencies, the bridge/compatibility checks are run through `tests/bridge/run_checks.py --compatibility`; connection settings through `tests/portable/run_connections.py`. Both take fresh result-directory arguments; see the scripts and the source snapshot's `GAME_COMPATIBILITY.md` for their bounds. Legacy fixtures and their C++ generator are included; current wire fixtures are generated before checking. Some historical full suites require additional laboratory inputs.

`tools/portable/build.py` takes a new output directory inside `dist`. It checks pinned dependencies, the bridge DLL and country-file inventory, then compiles a portable package. It requires the toolchain, prepared PCM cache and native bridge. This is a developer build command, not part of game-user installation.

LibVLCSharp is included in the single-file bundle. A compatible modified binding can be supplied using `LibVLCSharpPath`; see [binding rebuild](binding-rebuild.md). Native VLC source inputs are described in [third-party sources](native-sources.md). A complete native VLC rebuild from that kit has not been performed.

## Interface languages

`src/TruckRadio.Desktop/Strings.en.json` maps Russian presentation text to English. It is embedded in the assembly. `UiText` stores the language choice and notifies `Loc` bindings. Translation happens at display time without recreating the audio session or changing canonical application state. Station, region and city names, IDs and user paths are retained.

Run the offline UI checks after changing text:

```powershell
python -X utf8 tests/localization/run_checks.py lab/localization/new-check
```

Use a new directory each time. This compiles a test project and exercises real WPF bindings and language switching during simulated playback. It does not use a game, internet streams or physical audio, and does not create a portable package.

## Data provenance

The upstream ETS2 Local Radio catalogue is pinned to commit `58596d4dcc2eca65694ece5cd22300f18f3d8cda`. The frozen snapshot is in `data/catalogs/ets2`, country additions in `data/country-catalog`. Station identifiers must remain stable for favourites and updates.

Preserve licences, versions and transformation inputs when preparing source distributions. Research exports of mods and local game files need separate review and are not automatically publishable just because they exist in a developer checkout.
