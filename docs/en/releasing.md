# Preparing a release

[Русский](../releasing.md) · [English home](../../README.en.md)

1. Define the changes and version. Use a prerelease suffix and GitHub prerelease status for a preview release.
2. Check source, data and the bridge hash against the installer/build scripts. Preserve exact dependency versions, sources, licences and notices.
3. Run checks appropriate to the change. Verify changed bridge behaviour in ETS2 and changed reception/Auto behaviour on a game route.
4. Build a new portable folder. Verify every payload file, startup with the included runtime, catalogue, native decoder and normal launch/close.
5. Prepare the source snapshot and corresponding library sources. Keep binding replacement instructions and checks current.
6. Package only the explicit manifest. Exclude personal preferences and diagnostic logs. Verify ZIP CRC and SHA-256 after packing and extraction.
7. Update Russian and English guides and release notes, including compatibility, changes, limitations and upgrade steps. Keep language links working.
8. Present the concrete pages, images and archives to the project owner and obtain publication approval.
9. Tag the exact public commit, create the release with the intended status, and attach the player ZIP, source ZIP, third-party sources and `SHA256SUMS.txt`.
10. Check the public pages, README links and anonymous downloads. Record the results locally.

Retain previous releases for rollback. Back up an older telemetry DLL outside `plugins` while ETS2 is closed. Every distribution must retain the notices applicable to its components.
