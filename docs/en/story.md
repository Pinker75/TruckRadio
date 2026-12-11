# TruckRadio: local radio along your ETS2 route

[Русский](../story.md) · [English home](../../README.en.md)

An internet station normally sounds the same wherever you drive. TruckRadio gives it a geographic context: local broadcasts become available in different areas, reception weakens at the edge of coverage, and Auto can find another station as you travel.

## The foundation and what changed

The project builds on ETS2 Local Radio by Koenvh1 and contributors. The original catalogue, geographic radio idea, noise and switching effects provided the foundation. Automatic selection, favourites and hotkeys were already present upstream.

TruckRadio replaces the local-server/web-player arrangement with a standalone Windows WPF application and a VLC audio engine. A compact external panel shows the station, signal and mode over the game.

Much of the work concerns the Quper Mega Map Combo geography. Cities and special locations were compared with game sectors, coordinates refined, and settlements and local stations added. Coverage multipliers use a shared population scale, with separate decisions for small settlements and special sites.

In the original algorithm, the country with the best reception is selected, followed by its favourite or first station. TruckRadio compares individual stations using their own coverage centres. It combines stations from overlapping areas and uses a consistent calculation for the station list, meter, sound and Auto. Station holding and sequential recovery through available addresses reduce unnecessary switching and handle network failures.

The sound model adds a gradual stereo-to-mono transition, fading and attenuation as reception weakens. Original noise and switching recordings retain their upstream attribution. A dedicated telemetry bridge checks the game process and session, frame integrity and position freshness.

This comparison refers to [the specific upstream commit used for development](https://github.com/Koenvh1/ets2-local-radio/tree/58596d4dcc2eca65694ece5cd22300f18f3d8cda), not every later version of Local Radio.

## From position to a broadcast

The telemetry module reads position through SCS's official interface. The player reads local shared memory and checks that the data belongs to the current session and is fresh. It waits for consistent driving frames after connecting.

Each station has coverage areas. The player calculates reception from the truck's position and combines overlapping areas. A local station can remain available as you cross from one area to another while its own signal remains usable.

As reception weakens, noise and fading increase and stereo changes. At coverage boundaries, the broadcast fades in and out gradually. The same model drives the list, meter, audio effects and Auto.

## Auto and manual control

On startup, Auto chooses the strongest available favourite with at least 60% signal. It holds a playing favourite at 60% or above. Below 60%, another station must stay at least 15 percentage points stronger for five seconds to replace it. While an ordinary station is playing, Auto returns to a favourite after five continuous seconds at or above 60%. Switching between ordinary stations keeps the 80% hold threshold, 10-point lead and three-second delay. Complete loss of reception triggers immediate selection.

Internet streams sometimes stop responding. Auto tries other available addresses and stations, then waits before trying again when the options are exhausted. Network availability and simulated reception affect different parts of this decision.

You can also select stations manually, search and keep favourites. Global shortcuts allow control while driving. Russian and English interfaces can be switched instantly without interrupting playback.

## Geography and future development

Modded ETS2 geography requires comparison with the game itself. Names can be ambiguous, settlements can be displaced from their real-world positions, and map combinations change the result. Country additions are kept separately from the frozen upstream catalogue so their origins and corrections can be followed.

The model remains an approximation of radio in the game and depends on the selected maps and prepared coverage zones. Connection uses SDK capabilities rather than the checksum of one game executable, but compatibility with every game update is not guaranteed.

A user station catalogue for adding stations and correcting stream addresses while retaining identifiers and favourites is planned. It is not part of this release. Report problems using the [feedback guide](contributing.md).
