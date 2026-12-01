# Third-party components and notices

[Русский — canonical component inventory](../../THIRD_PARTY_NOTICES.md) · [English home](../../README.en.md)

New TruckRadio code, tests, tools, documentation and data are distributed under [MPL-2.0](../../LICENSE), unless a particular file specifies different terms. Third-party components retain their own licences. This English guide does not replace the licence texts and copyright notices included with the software.

| Component | Origin and terms |
| --- | --- |
| ETS2 Local Radio, catalogue and original sound effects | Koenvh1 and contributors; pinned commit `58596d4dcc2eca65694ece5cd22300f18f3d8cda`, MPL-2.0; provenance in `data/catalogs/ets2/NOTICES.md` and `data/audio/local-radio/README.md` |
| Head-position calculation in the telemetry bridge | Adapted SCS client Hans / Local Radio code; MIT notice in `src/TruckRadio.TelemetryBridge/upstream-LICENSE.txt` |
| SCS Telemetry SDK headers | SDK 1.16; SCS Software permission text in `src/TruckRadio.TelemetryBridge/scs-sdk-LICENSE.txt` |
| LibVLCSharp | 3.10.2, source commit `3082c09ca955131c705fc4767fde03e9c4a14999`; LGPL-2.1-or-later |
| LibVLC and selected native modules | 3.0.24; exact DLL inventory and hashes in `lab/stage1/evidence/audio-min-manifest.json` in the source distribution |
| Native module dependencies | Preserved release recipe inputs; notices in `licenses/native-dependencies`, sources in the separate `third-party-sources` archive |
| Bridge toolchain/runtime | llvm-mingw 20261104 UCRT x86_64; notices and origins in `licenses/bridge` |
| .NET and WindowsDesktop runtime | 10.0.15; MIT and third-party notices preserved from the exact runtime packages |
| FFmpeg used to prepare the sound cache | Tool licence retained; dependencies embedded in native VLC have their own inventory |

The portable package includes required notices in `licenses`, the telemetry folder and the catalogue. Exact runtime notice sources and hashes are also recorded under `licenses/runtime` in the source distribution. Corresponding sources are supplied as separate release downloads.

See [binding rebuild](binding-rebuild.md) for replacing LibVLCSharp and [native sources](native-sources.md) for the VLC/contrib kit and its limits. A full native VLC rebuild has not been performed. Rights to use maps for geographic comparison do not grant rights to redistribute mod archives; those archives are not part of the public distribution.
