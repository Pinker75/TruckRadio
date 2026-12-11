# Getting started with TruckRadio

[Русский](../getting-started.md) · [English home](../../README.en.md)

## Installation

Extract the entire release archive into a separate writable folder. Keep `TruckRadio.exe`, `audio`, `data`, `licenses` and `Подключение телеметрии ETS2` (ETS2 telemetry connection) together. No separate .NET or VLC installation is needed.

Close any previous player instance and run `TruckRadio.exe`. Playback starts stopped.

## Connecting ETS2

1. Find the game installation folder using Steam's ETS2 properties and the installed-files browser.
2. Open **Settings → ETS2 connection** in TruckRadio and choose that folder. The game executable is inside `bin/win_x64`.
3. Check `game.log.txt` in the ETS2 documents folder. If you use relocated documents, OneDrive or `-homedir`, select the actual log for your profile.
4. Click **Save and verify**. A version marked as untested can still connect if it supplies compatible, fresh telemetry.
5. Close ETS2 completely, then click **Install telemetry**. The player copies its DLL into `bin/win_x64/plugins`.
6. Start the game, confirm the SDK prompt if it appears and load your profile into the cab.
7. Wait for fresh position data and available stations. Choose a station or Auto and press Play.

If the game folder is not writable, follow [manual telemetry installation](telemetry-installation.md). Do not put the release archive in ETS2's `mod` folder: TruckRadio runs as a separate application.

## Language

Choose **Русский / English** in Settings. Existing windows, tooltips, messages and the radio panel update immediately, without restarting or interrupting playback. Your choice is saved for future launches. On first launch, Russian is used for Russian-language Windows and English for other system languages.

The preference is stored in `%LOCALAPPDATA%/TruckRadio/ui-language.json`. Damaged settings fall back to the default language. If saving fails, the selected language remains active until the player closes and a notice explains the problem. Station and region names retain their original spelling. Standard file dialogs use the Windows language.

## Stations, shortcuts and the radio panel

The Stations window provides search by name or region, favourites and **Play selected**. Selecting a row alone does not start playback. Auto chooses by reception, prefers favourites at or above 60% and returns to them after five seconds of sustained reception and handles stream failures.

Configure global keyboard shortcuts in Settings. They control playback, station selection, volume and Auto/Manual. Shortcut conflicts are reported in the shortcut settings.

The radio panel appears when telemetry is connected and ETS2 is in the foreground. Its visibility is controlled in Settings. If it is not visible in exclusive fullscreen mode, try borderless windowed mode.

## Updating

Extract each new release into a separate folder. Settings and favourites are stored in `%LOCALAPPDATA%/TruckRadio` and remain available when you replace the application folder. Always keep the EXE and data from the same release together.

Version 1.2.0 uses the same telemetry DLL as 1.1.0. If that module is already installed and working, it does not need replacing.

For older telemetry restricted to ETS2 1.61, close the game and back up `TruckRadio.TelemetryBridge.dll` outside `plugins`, then install the newer module through Settings. The installer will explain this when it recognises the older DLL. Keep the backup if you need to return to the older player.

## Troubleshooting

- Choose the folder of the running game installation and the log of its current session.
- Load your profile into the cab. Check the DLL in `bin/win_x64/plugins` and TruckRadio messages in `game.log.txt`.
- The player distinguishes missing connection, pause, stale position and incompatible telemetry. After restarting the game, press Play to resume.
- After a game update, check SDK compatibility and the installed module version.
- If telemetry works but radio areas seem wrong, compare your maps with **Quper Mega Map Combo**.
- If one station fails, try another and report its name, region and the error using the [contribution guide](contributing.md). Internet stream addresses can change.

The EXE is unsigned. Windows SmartScreen may show an unrecognised-app warning after downloading. If you obtained the archive from [the project's release page](https://github.com/Pinker75/TruckRadio/releases) and trust that source, use **More info → Run anyway**. Do not disable Windows protection globally. Release checksums are provided in `SHA256SUMS.txt`.

## Removal

Close the game and player. Remove only `TruckRadio.TelemetryBridge.dll` from `bin/win_x64/plugins`, keeping other plugins. The player folder can be deleted separately. Preferences in `%LOCALAPPDATA%/TruckRadio` are stored outside that folder.
