# Compatibility

[Русский](../compatibility.md) · [English home](../../README.en.md)

| Component | Support |
| --- | --- |
| Player | Windows x64, WPF, .NET included in the portable distribution |
| Game | ETS2 x64 1.x from 1.14 onward, subject to compatible telemetry |
| Telemetry | SCS SDK interface 1.01, game-data schema 1.14 or newer, required channels and events |
| Radio geography | Approximate Quper Mega Map Combo profile |
| ATS, Linux, macOS, Windows x86 | Not supported |

A suitable newer ETS2 version can connect with a notice that it has not been tested in game. Connection requires successful SDK channel registration and valid, fresh data. Unknown TruckRadio protocol versions, wrong game IDs, other sessions and damaged frames are rejected. Compatibility with every ETS2 version is not guaranteed.

Telemetry compatibility and radio geography are separate concerns. A working connection does not confirm that coverage coordinates match another map combination. DLCs, mods and geographic changes can affect the result. Not every map or station has been checked.

Stations use public internet streams. Availability depends on the broadcaster, network and regional restrictions. The player handles MP3, AAC and the playlist variants it supports; some streams may need fixes or additional format support.

Playback waits for three fresh driving frames after connection, loading or session recovery. Pause and loss of connection suspend Auto. Press Play after restarting the game.

See [getting started](getting-started.md) if the connection does not appear.
