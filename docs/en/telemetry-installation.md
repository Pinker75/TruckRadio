# ETS2 telemetry installation

[English getting started](getting-started.md) · [Русская инструкция](../getting-started.md)

Use **Settings → ETS2 connection** to choose the game folder and `game.log.txt`, then click **Save and verify**. Close ETS2 before clicking **Install telemetry**. Start the game, confirm the SDK prompt if shown, load your profile into the cab and wait for fresh position data.

The player installs `TruckRadio.TelemetryBridge.dll` into the selected game's `bin/win_x64/plugins`. The telemetry folder in the portable distribution is named `Подключение телеметрии ETS2`; keep that folder name unchanged because the player uses it to find the bundled DLL.

## Manual installation

If the player cannot write to the game directory:

1. Close ETS2 completely.
2. Locate `bin/win_x64/plugins` in the correct installation. Create the `plugins` folder if it is missing.
3. Copy the supplied `TruckRadio.TelemetryBridge.dll` from `Подключение телеметрии ETS2` into it.
4. Keep all other plugins unchanged. Do not leave renamed additional copies of this DLL in `plugins`.
5. Start ETS2 and load your profile. Check TruckRadio messages in `game.log.txt` if the connection does not appear.

An identical installed DLL can be reused. A different file with the same name is not overwritten by the installer: back it up outside `plugins` before installing. To upgrade the older ETS2-1.61-only module, close the game, move that DLL to a backup location and install the new one. Version 1.1.0 uses the same module as 1.0.0, so working 1.0.0 telemetry does not need replacing.

Connection is intended for ETS2 x64 1.x from 1.14 onward with SCS SDK interface 1.01 and the required telemetry channels. It checks the selected installation, process and current session. ATS and x86 are not supported. The radio profile targets Quper Mega Map Combo, not automatic adaptation to every map combination.

## Removing or rolling back

Close the game. Remove only `TruckRadio.TelemetryBridge.dll` from `bin/win_x64/plugins`. Restore any previously backed-up module if returning to an older release. Keep other plugins and settings. Without the bridge, the player remains waiting for telemetry.

Bundled DLL SHA-256:

```text
4bab482d4343a09be85ddcc6c8b86a60877f6de2bd7a59c8265c0e60555320bf
```
