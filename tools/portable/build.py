"""Prepare a fresh personal Windows x64 package; never install or modify the game."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import urllib.request

ROOT = Path(__file__).resolve().parents[2]
SDK = ROOT / 'lab/stage1/.tools/dotnet'
COUNTRY_CATALOG = ROOT / 'data/country-catalog'
COUNTRY_MANIFEST = Path('manifest/country-files.json')
BRIDGE_HASH = '4bab482d4343a09be85ddcc6c8b86a60877f6de2bd7a59c8265c0e60555320bf'


def digest(path):
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()


def country_catalog_files(directory):
    files = {path.name: path for path in directory.glob('*.json') if path.is_file()}
    manifest_path = directory / COUNTRY_MANIFEST
    if directory == COUNTRY_CATALOG or manifest_path.is_file():
        expected = json.loads(manifest_path.read_text(encoding='utf-8'))
        if files.keys() != expected.keys():
            missing = sorted(expected.keys() - files.keys())
            extra = sorted(files.keys() - expected.keys())
            raise ValueError(f'Country catalog files differ from manifest. Missing: {missing}. Extra: {extra}.')
        owners = {}
        for name, path in files.items():
            data = json.loads(path.read_text(encoding='utf-8'))
            if data['country'] != path.stem:
                raise ValueError(f'Country catalog name differs from filename: {name}.')
            regions = {row['id'] for row in data['regions']}
            for key in ('cities', 'stations'):
                regions.update(row['regionId'] for row in data[key])
            for key in ('replaceStationRegions', 'excludeStationRegions'):
                regions.update(data.get(key, []))
            for region in regions:
                owner = owners.setdefault(region, name)
                if owner != name:
                    raise ValueError(f'Radio region {region} is split between {owner} and {name}.')
            if regions != set(expected[name]):
                raise ValueError(f'Radio regions in {name} differ from the country manifest.')
    return sorted(files.values())


def map_profile_files(profile_id):
    root = ROOT / 'data/map-profiles'
    pointer = root / 'current.json'
    snapshot = json.loads(pointer.read_bytes())['snapshot']
    if not re.fullmatch(r'[0-9a-f]{64}', snapshot):
        raise ValueError('Invalid map snapshot ID')
    folder = root / 'snapshots' / snapshot
    manifest = folder / 'manifest.json'
    if digest(manifest) != snapshot:
        raise ValueError('Map profile manifest differs from the active snapshot ID')
    hashes = json.loads(manifest.read_bytes())['sha256']
    required = {'cities.json', 'legacy-links.json', 'references.json', 'identity-review.json',
                'profile.json', 'station-catalog.json', 'profile-assignments.json', 'projection.json'}
    if hashes.keys() != required:
        raise ValueError('Unexpected files in map profile manifest')
    for name, expected in hashes.items():
        if digest(folder / name) != expected:
            raise ValueError(f'Map profile file differs from manifest: {name}')
    if json.loads((folder / 'projection.json').read_bytes())['profileId'] != profile_id:
        raise ValueError('Requested map profile is not active')
    return snapshot, [pointer, manifest, *(folder / name for name in sorted(required))]


def main():
    parser = argparse.ArgumentParser(__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--countries-from', type=Path, default=COUNTRY_CATALOG)
    parser.add_argument('--map-profile', help='Include the active snapshot, requiring this exact profile ID')
    args = parser.parse_args()
    output = args.output.resolve()
    if not output.is_relative_to(ROOT / 'dist') or output.exists():
        parser.error('Use a fresh folder inside project/dist')
    country_data = args.countries_from.resolve()
    if not country_data.is_relative_to(ROOT):
        parser.error('Use a country data folder inside the project')
    try:
        country_files = country_catalog_files(country_data)
        map_snapshot, map_files = map_profile_files(args.map_profile) if args.map_profile else (None, [])
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.error(f'Invalid country catalog: {error}')
    if not country_files:
        parser.error('Use a country data folder with JSON files')
    bridge = ROOT / 'lab/stage3c/native/TruckRadio.TelemetryBridge.dll'
    assert digest(bridge) == BRIDGE_HASH, 'Bridge hash changed'
    work = ROOT / 'lab/portable-build'
    work.mkdir(parents=True, exist_ok=True)
    packages = work / 'packages'
    packages.mkdir(exist_ok=True)
    lock = json.loads((ROOT / 'tools/portable/runtime-lock.json').read_text(encoding='utf-8'))
    version = lock['runtime']
    audio_lock = json.loads((ROOT / 'tools/portable/audio-lock.json').read_text(encoding='utf-8'))
    for expected in audio_lock['files']:
        path = ROOT / expected['path']
        assert digest(path) == expected['sha256'] and path.stat().st_size == expected['bytes'], 'Audio dependency differs from lock'
    for expected in json.loads((ROOT / 'lab/stage1/evidence/audio-min-manifest.json').read_text(encoding='utf-8')):
        assert digest(ROOT / 'lab/stage1/.tools/vlc-audio-min-v2' / expected['path']) == expected['sha256'], 'Native audio dependency differs from manifest'
    downloads = []
    for expected in lock['packages']:
        filename = expected['file']
        path = packages / filename
        url = expected['url']
        if not path.exists():
            temporary = path.with_suffix('.tmp')
            with urllib.request.urlopen(url, timeout=60) as response, temporary.open('wb') as target:
                shutil.copyfileobj(response, target)
            assert digest(temporary) == expected['sha256'] and temporary.stat().st_size == expected['bytes'], 'Runtime download differs from lock'
            temporary.rename(path)
        assert digest(path) == expected['sha256'] and path.stat().st_size == expected['bytes'], 'Runtime cache differs from lock'
        downloads.append(dict(url=url, file=filename, sha256=digest(path), bytes=path.stat().st_size))
    (work / 'runtime-downloads.json').write_text(json.dumps(downloads, indent=2) + '\n', encoding='utf-8')
    env = os.environ.copy()
    env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(work / '.cli-home'),
               APPDATA=str(work / '.appdata'), DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
               NUGET_PACKAGES=str(work / '.nuget'), DOTNET_CLI_TELEMETRY_OPTOUT='1',
               DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1', DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false')
    command = [str(SDK / 'dotnet.exe'), 'publish', str(ROOT / 'src/TruckRadio.Desktop/TruckRadio.Desktop.csproj'),
               '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
               '--artifacts-path', str(work / 'artifacts' / output.name),
               '-p:PortableBuild=true', '-p:RuntimeFrameworkVersion=' + version,
               '-p:DebugType=none', '-p:DebugSymbols=false',
               '--configfile', str(ROOT / 'tools/portable/NuGet.Config'), '-o', str(output), '-v', 'minimal']
    with (work / 'publish.log').open('w', encoding='utf-8') as log:
        subprocess.run(command, cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT, check=True)
    # Binding API documentation is not a runtime dependency.
    documentation=output/'LibVLCSharp.xml'
    if documentation.exists(): documentation.unlink()
    origins = {}

    def copy(source, target):
        source, target = ROOT / source, output / target
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
        origins[target.relative_to(output).as_posix()] = source.relative_to(ROOT).as_posix()

    # Only the active frozen snapshot, never tests, the entire repo or personal settings.
    catalog = ROOT / 'data/catalogs/ets2'
    pointer = json.loads((catalog / 'current.json').read_text(encoding='utf-8'))
    for source in [catalog / 'current.json', *catalog.glob('*LICENSE*'), *catalog.glob('*NOTICE*'),
                   *(catalog / 'snapshots' / pointer['snapshot']).rglob('*')]:
        if source.is_file():
            copy(source, source.relative_to(ROOT))
    for source in [ROOT / 'data/geography/ets2-quper-expanded-v1.json',
                   ROOT / 'data/geography/ets2-quper-japan-translation-v1.json',
                   ROOT / 'data/playback/verified-formats.json',
                   ROOT / 'data/audio/local-radio/prepared.json',
                   ROOT / 'data/audio/local-radio/whitestatic.pcm',
                   ROOT / 'data/audio/local-radio/radio_switch.pcm']:
        if source.is_file():
            copy(source, source.relative_to(ROOT))
    copy('lab/stage1/evidence/audio-min-manifest.json', 'audio/audio-min-manifest.json')
    for source in country_files:
        copy(source, Path('data/countries') / source.name)
    for source in map_files:
        copy(source, source.relative_to(ROOT))
    if map_snapshot:
        guide = {'prepared:mega-map-0.1-country110-126': 'MEGA-MAP-0.1.md',
                 'prepared:mega-map-0.2': 'MEGA-MAP-0.2.md'}[args.map_profile]
        copy(Path('tools/portable') / guide, guide)
    native = ROOT / 'lab/stage1/.tools/vlc-audio-min-v2'
    for row in json.loads((ROOT / 'lab/stage1/evidence/audio-min-manifest.json').read_text(encoding='utf-8')):
        source = native / row['path']
        assert digest(source) == row['sha256'], source
        copy(source, Path('audio/vlc') / row['path'])
    telemetry = Path('Подключение телеметрии ETS2')
    copy(bridge, telemetry / bridge.name)
    copy('tools/portable/ТЕЛЕМЕТРИЯ.txt', telemetry / 'ИНСТРУКЦИЯ.txt')
    for name in ['upstream-LICENSE.txt', 'scs-sdk-LICENSE.txt', 'THIRD_PARTY_NOTICES.md']:
        copy(Path('src/TruckRadio.TelemetryBridge') / name, telemetry / name)
    copy('tools/portable/README.txt', 'НАЧНИТЕ ЗДЕСЬ.txt')
    copy('LICENSE', 'LICENSE')
    copy('THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_NOTICES.md')
    for source in sorted((ROOT / 'docs').rglob('*')):
        if source.is_file() and source.suffix.lower() in ('.md', '.png'):
            copy(source, source.relative_to(ROOT))
    for name in ['README.md', 'README.en.md']:
        copy(name, name)
    copy('tools/portable/START_HERE.txt', 'START_HERE.txt')
    copy('docs/en/telemetry-installation.md', telemetry / 'INSTALLATION.en.md')
    translated = output / telemetry / 'INSTALLATION.en.md'
    translated.write_text(translated.read_text(encoding='utf-8').replace('(getting-started.md)', '(../docs/en/getting-started.md)').replace('(../getting-started.md)', '(../docs/getting-started.md)'), encoding='utf-8')
    copy('CONTRIBUTING.md', 'CONTRIBUTING.md')
    copy('lab/stage1/.tools/dotnet/LICENSE.txt', 'licenses/dotnet-LICENSE.txt')
    copy('lab/stage1/.tools/dotnet/ThirdPartyNotices.txt', 'licenses/dotnet-ThirdPartyNotices.txt')
    for name in ['dotnet-runtime-LICENSE.txt', 'dotnet-runtime-ThirdPartyNotices.txt', 'windowsdesktop-LICENSE.txt']:
        copy(Path('licenses/runtime') / name, Path('licenses') / name)
    for directory in ['bridge', 'native-dependencies']:
        for source in sorted((ROOT / 'licenses' / directory).rglob('*')):
            if source.is_file():
                copy(source, source.relative_to(ROOT))
    copy('data/audio/local-radio/README.md', 'licenses/audio-provenance.md')
    for name in ['vlc-3.0.24-COPYING', 'vlc-3.0.24-COPYING.LIB', 'LibVLCSharp-3.10.2-LICENSE',
                 'FFmpeg-license.txt']:
        copy(Path('lab/stage1/evidence/licenses') / name, Path('licenses') / name)
    copy('lab/stage1/evidence/audio-min-license-summary.md', 'licenses/audio-min-license-summary.md')
    # Add available source licence evidence; this is not a public distribution clearance.
    copy('data/catalogs/ets2/upstream-LICENSE.md', 'licenses/upstream-LICENSE.md')
    files = [dict(path=p.relative_to(output).as_posix(), bytes=p.stat().st_size, sha256=digest(p),
                  source=origins.get(p.relative_to(output).as_posix(), 'dotnet publish win-x64 self-contained; source in project/src'))
             for p in sorted(output.rglob('*')) if p.is_file()]
    manifest_path=work/(output.name+'-manifest.json')
    manifest = dict(schemaVersion=1, platform='win-x64',
        runtime=version, selfContained=True, singleFile=True, cleanWindowsTested=False,
        personalLocalPackage=True, files=files)
    if map_snapshot:
        manifest['mapProfile'] = dict(id=args.map_profile, snapshot=map_snapshot)
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    if map_snapshot:
        shutil.copy2(manifest_path, output / 'manifest.json')
    print(json.dumps(dict(output=str(output), files=len(files), bytes=sum(f['bytes'] for f in files)), ensure_ascii=False))


if __name__ == '__main__':
    main()
