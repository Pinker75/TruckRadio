# Rebuilding with a modified LibVLCSharp

[Русский](../binding-rebuild.md) · [English home](../../README.en.md)

TruckRadio accepts a compatible LibVLCSharp assembly through the `LibVLCSharpPath` MSBuild property. The default retains version 3.10.2. You can obtain its source, modify it and rebuild the application with your DLL.

## Source version and build

The supplied source is pinned to commit `3082c09ca955131c705fc4767fde03e9c4a14999`, matching the package metadata. Preserve its VideoLAN and LGPL notices. [Source archive](https://codeload.github.com/videolan/libvlcsharp/tar.gz/3082c09ca955131c705fc4767fde03e9c4a14999).

`tools/release/binding-rebuild/ModifiedLibVLCSharp.csproj` builds the desktop binding for .NET 10 using C# files from the extracted `src/LibVLCSharp`, excluding mobile platform implementations. It requires .NET SDK 10. Use VideoLAN's upstream project for other targets.

Provide the extracted source path and a separate artifacts directory:

```powershell
dotnet build tools/release/binding-rebuild/ModifiedLibVLCSharp.csproj -c Release --artifacts-path lab/binding-rebuild/artifacts -p:LibVLCSharpSourcePath=C:/sources/libvlcsharp/src/LibVLCSharp
```

Then supply the resulting DLL when publishing the player:

```powershell
dotnet publish src/TruckRadio.Desktop/TruckRadio.Desktop.csproj -c Release -r win-x64 --self-contained true --artifacts-path lab/binding-rebuild/app-artifacts -p:PortableBuild=true -p:RuntimeFrameworkVersion=10.0.15 -p:LibVLCSharpPath=C:/sources/TruckRadio/lab/binding-rebuild/artifacts/bin/ModifiedLibVLCSharp/release/LibVLCSharp.dll -o lab/binding-rebuild/app
```

Running this executable also requires the data, PCM cache, native decoder, manifest and telemetry bridge from a complete portable distribution. See [development](development.md) for dependency preparation and build limitations.

## Replacement probe

The included `ReplacementProbe.cs` is LGPL-2.1-or-later. When `TRUCKRADIO_LGPL_PROBE` is set, it writes a marker to that path when the modified binding loads. This is test code; the normal release uses the original VideoLAN binding.

The replacement path has been exercised: a rebuilt single-file player loaded a modified binding, wrote the marker, loaded the catalogue and initialised the native decoder without an audio device. The modified DLL had a different hash from the supplied binding. This establishes the tested desktop .NET 10 replacement workflow. It is separate from the native VLC source kit; a complete native VLC rebuild from that kit has not been performed.
