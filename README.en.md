<p align="center"><img src="docs/images/logo.png" width="96" alt="TruckRadio"></p>

# TruckRadio

[Русский](README.md) · **English**

Radio on the road for Euro Truck Simulator 2: local stations, changing reception and automatic switching along your route.

TruckRadio is a standalone Windows x64 player. It reads your truck's position through ETS2 telemetry, calculates which stations are in range and plays their internet streams. Signal strength, noise and the sound of the broadcast change as you drive.

[Get started](docs/en/getting-started.md) · [Project story](docs/en/story.md) · [Compatibility](docs/en/compatibility.md) · [Report a problem](docs/en/contributing.md)

[What’s new in v1.2.0](docs/en/releases/v1.2.0.md)

## How it differs from ETS2 Local Radio

TruckRadio builds on the original idea of location-based radio, with changes to the application, map data, reception model, station selection and game connection.

| Area | Local Radio version used as the foundation | TruckRadio |
| --- | --- | --- |
| Application | Local server and web player | Standalone Windows WPF player, VLC audio engine and a panel over ETS2 |
| Geography | Original city catalogue and country radio regions | Extended Quper Mega Map Combo profile, coordinates checked against game sectors, additional settlements and local stations |
| Coverage radius | Country radius with individual city multipliers | Shared population-based multiplier scale and specific treatment of small settlements and special locations |
| Reception | Best reception for a country across its cities | Each station's own coverage centres, overlapping areas combined, and one reception calculation for the list, meter, sound and Auto |
| Auto | Best-reception country, then its favourite or first station | Selection by station signal, priority for favourites at or above 60%, and protection against frequent switching |
| Stream failures | Error handling through the web player event | Auto tries available unique addresses in sequence, limits retries and schedules recovery |
| Sound | Geographic noise and switching effects | Additional gradual stereo-to-mono transition, fading and attenuation as reception weakens |
| Telemetry | Local Radio plugin sends position to the web player | Dedicated bridge, process/session checks, frame integrity and freshness checks, and three consistent driving frames before playback |

Automatic switching, favourites, hotkeys and sound effects already existed in Local Radio. The catalogue and original noise recordings retain their upstream attribution. This comparison refers to the specific version used to develop TruckRadio: [upstream commit 58596d4](https://github.com/Koenvh1/ets2-local-radio/tree/58596d4dcc2eca65694ece5cd22300f18f3d8cda).

## Screenshots

<img src="docs/images/player-en.png" width="440" alt="TruckRadio player in English">

English player interface with a demonstration station selected. The image is rendered by the application's offline UI test; it is not an in-game screenshot.

<img src="docs/images/stations-en.png" width="700" alt="English station catalogue with search and favourites">

Station catalogue in the English interface. Station and region names keep their original spelling. Demonstration catalogue view, without a live game position.

<img src="docs/images/radio-hud-en.png" width="352" alt="Compact radio panel in English">

Compact radio panel with a demonstration station and signal.

## Features

- Manual selection and Auto based on calculated reception.
- Stations from overlapping areas and gradually changing signal strength along the route.
- Weak-signal effects, noise and stereo-to-mono transition.
- Station search and favourites.
- Configurable global keyboard shortcuts.
- A compact radio panel over the ETS2 window.
- Russian and English interfaces with instant language switching.
- Portable folder with .NET and the audio decoder included.

## Requirements and download

Windows x64, ETS2 x64 and an internet connection for the streams. Connection is designed for ETS2 1.x from 1.14 onward with compatible telemetry. Compatibility with every game version is not guaranteed.

The geography profile is prepared for **Quper Mega Map Combo**. Radio areas may differ with other map combinations. ATS is not supported. See [compatibility](docs/en/compatibility.md).

Download the archive ending in `win-x64.zip` from [Releases](https://github.com/Pinker75/TruckRadio/releases) and extract the whole folder. Source archives are for studying or modifying the software and are not needed to run it.

## First launch

1. Extract the complete archive to a separate writable folder and run `TruckRadio.exe`.
2. In Settings, choose the ETS2 installation folder and its `game.log.txt`.
3. Close the game and install telemetry using the button in the player.
4. Start ETS2, load your profile into the cab and wait for the connection.
5. Choose a station or Auto, then press Play.

Use **Settings → Interface language** to switch between Русский and English. The change is immediate and does not interrupt playback.

The [getting started guide](docs/en/getting-started.md) covers installation, upgrades, troubleshooting and removal.

## Project and contributions

TruckRadio grew out of ETS2 Local Radio. The catalogue, sound effects and parts of the logic build on the work of Koenvh1 and upstream contributors. TruckRadio adds a WPF player, its own telemetry bridge, session handling, geography additions and an external game panel.

For application bugs, station problems and suggestions, see [contributing](docs/en/contributing.md). Developers can find the [source layout and build requirements](docs/en/development.md).

## Licence and acknowledgements

New TruckRadio components are available under [MPL-2.0](LICENSE) unless a file states otherwise. Thanks to the authors of ETS2 Local Radio and the libraries used by this project. Their licences and notices are included; see [third-party notices](docs/en/third-party-notices.md).
