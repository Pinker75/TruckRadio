# Third-party library sources

[Русский](../native-sources.md) · [English home](../../README.en.md)

The `third-party-sources` release archive accompanies TruckRadio. It contains the pinned LibVLCSharp source, VLC 3.0.24 and an extended set of source inputs from VLC's release build recipes. It is not required for normal playback.

## Contents and provenance

`downloads.json` records URL, size and SHA-256 for each file. The VLC archive matches VideoLAN's published SHA-256. Contrib inputs were compared with the SHA-512 entries in `contrib/src/<component>/SHA512SUMS` inside the VLC source archive.

`native-source-plan.json` describes 13 dependency groups. The kit includes 27 recipe inputs, including FFmpeg, mpg123, gettext, iconv, libgcrypt, gpg-error, zlib, GSM, LAME, OpenJPEG, libxml2 and conditional AMF/Direct3D SDK inputs. Some files belong to conditional build branches. Archives and headers retain their source texts and notices.

The inventory follows FFmpeg/mpg123 dependencies, libvlccore references in the release Makefile and corresponding recipes. `native-source-coverage.json` records coverage of that inventory. A complete native VLC rebuild from this set has not been performed.

LibVLCSharp is pinned to source commit `3082c09ca955131c705fc4767fde03e9c4a14999`. Building its desktop variant and using a modified binding inside the single-file player has been exercised; see [binding rebuild](binding-rebuild.md).

## Using the kit

1. Extract the source archives you need from `files`.
2. For VLC, use its root `INSTALL` and the Windows script from the official 3.0.24 tag. The script is additionally included as `files/vlc-3.0.24-build.sh`, because the source release archive omits it. Copy it to `extras/package/win32/build.sh` in the extracted VLC tree. The script documents its options through `-h`. Recipes and patches are under `contrib/src`; the configure wrapper is `extras/package/win32/configure.sh`.
3. Place contrib inputs in `contrib/tarballs` if needed. Expected names and checksums are defined by the preserved recipes.
4. Prepare the upstream toolchain separately. Compilers and system SDKs are not included.

Licences remain in the source archives. Copies of collected notices are included in `licenses/native-dependencies` in TruckRadio's source and portable distributions. Bridge toolchain/runtime notices are in `licenses/bridge`.

Primary source: [VideoLAN VLC 3.0.24 sources](https://download.videolan.org/pub/videolan/vlc/3.0.24/).
