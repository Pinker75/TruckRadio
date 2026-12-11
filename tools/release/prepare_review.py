"""Create a local, reviewable source snapshot without publishing or compiling."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[2]
PREFIXES = (
    'src/', 'tests/', 'tools/catalog-import/', 'tools/audio/', 'tools/portable/',
    'tools/release/', 'data/catalogs/ets2/', 'data/country-catalog/',
    'data/playback/', 'data/audio/local-radio/', 'data/schemas/',
    'references/scs-sdk-1.16/', 'lab/stage1/evidence/licenses/', 'licenses/',
    'lab/stage1/telemetry-fixtures/',
)
EXTRA = (
    'README.md', 'README.en.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'CONTRIBUTING.md',
    'GAME_COMPATIBILITY.md', '.gitignore',
    'src/TruckRadio.Application/GameCompatibility.cs',
    'src/TruckRadio.Desktop/GameExecutable.cs',
    'src/TruckRadio.Desktop/UiText.cs',
    'src/TruckRadio.Desktop/Strings.en.json',
    'tests/localization/LocalizationChecks.csproj',
    'tests/localization/Program.cs',
    'tests/localization/run_checks.py',
    'tools/portable/START_HERE.txt',
    'lab/stage1/evidence/audio-min-manifest.json',
    'lab/stage1/evidence/audio-min-license-summary.md',
    'references/quper-mega-boosty-map-161.txt',
    'references/quper-260-geography-comparison.json',
    'references/quper-retrieval.json',
    'data/geography/ets2-quper-expanded-v1.json',
    'data/geography/ets2-quper-japan-translation-v1.json',
    'lab/stage1/native/fixtures.cpp',
    'source/ets2-local-radio/LICENSE.md',
    'source/ets2-local-radio/plugin/LICENSE',
    'source/ets2-local-radio/web/cities/cities-ets2.js',
    'source/ets2-local-radio/web/stations/stations-europe.js',
)
SECRET_NAME = re.compile(r'(^|/)(\.env(?:\..*)?|credentials[^/]*|secrets?[^/]*)$', re.I)
TOKEN = re.compile(rb'(?:gh[pousr]_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9_-]{24,}|-----BEGIN [A-Z ]*PRIVATE KEY-----)')


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def main():
    parser = argparse.ArgumentParser(__doc__)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    if not output.is_relative_to(ROOT / 'lab/public-release') or output.exists():
        parser.error('Use a new folder inside lab/public-release')
    output.mkdir(parents=True)
    repository = output / 'repository'
    repository.mkdir()
    tracked = subprocess.check_output(['git', 'ls-files', '-z'], cwd=ROOT).decode('utf-8').split('\0')
    selected = {name for name in tracked if name.startswith(PREFIXES)}
    map_root = ROOT / 'data/map-profiles'
    pointer = map_root / 'current.json'
    snapshot = json.loads(pointer.read_bytes())['snapshot']
    if not re.fullmatch(r'[0-9a-f]{64}', snapshot):
        raise ValueError('Invalid map snapshot ID')
    selected.add(pointer.relative_to(ROOT).as_posix())
    selected.update(p.relative_to(ROOT).as_posix() for p in (map_root / 'snapshots' / snapshot).glob('*.json'))
    selected.update(('tools/portable/MEGA-MAP-0.2.md', 'tests/application/AutoSelectionChecks.cs',
                     'tests/application/AutoRecoveryChecks.cs', 'lab/map-revision/20261206/recovery-scan-v2/reconciliation/map-labels.json',
                     'lab/map-revision/20261210/step-6-review/coverage-by-map-node.json'))
    selected.update(name for name in EXTRA if (ROOT / name).is_file())
    selected.add('tools/release/prepare_review.py')
    selected.update(path.relative_to(ROOT).as_posix() for path in (ROOT / 'licenses').rglob('*') if path.is_file())
    for folder in ('source/ets2-local-radio/plugin/scs-telemetry/inc', 'source/ets2-local-radio/plugin/scs_sdk/include'):
        selected.update(path.relative_to(ROOT).as_posix() for path in (ROOT / folder).rglob('*')
                        if path.is_file() and path.suffix.lower() in ('.h', '.hpp', '.txt'))
    for folder in ('docs', '.github', 'tools/release'):
        selected.update(path.relative_to(ROOT).as_posix() for path in (ROOT / folder).rglob('*')
                        if path.is_file() and not set(path.parts).intersection({'public-release', '__pycache__', 'bin', 'obj'}))
    selected = {name for name in selected if not
                (name.startswith('tests/') and Path(name).suffix.lower() in ('.png', '.jpg', '.jpeg'))}
    rows, excluded, token_matches = [], [], []
    for name in sorted(selected):
        source = ROOT / name
        if (SECRET_NAME.search(name) or source.suffix.lower() in ('.pem', '.key', '.pfx', '.p12', '.kdbx', '.dll', '.exe', '.pdb')
                or not source.is_file() or not source.resolve().is_relative_to(ROOT)):
            excluded.append(name)
            continue
        data = source.read_bytes()
        if TOKEN.search(data):
            token_matches.append(name)
        target = repository / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        rows.append(dict(path=name, bytes=len(data), sha256=digest(target)))
    if token_matches:
        raise RuntimeError('Potential credentials detected in selected files. Review filenames locally before archiving.')
    prepared = ROOT / 'lab/friend-sharing-check/prepared-notices'
    notice_rows = json.loads((prepared.parent / 'prepared-notices.json').read_text(encoding='utf-8'))
    supplement = output / 'package-supplement/licenses'
    supplement.mkdir(parents=True)
    for row in notice_rows:
        source = prepared / row['preparedFile']
        if digest(source) != row['sha256']:
            raise ValueError('Runtime notice differs from its recorded source')
        shutil.copy2(source, supplement / source.name)
    manifest = dict(baseCommit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip(),
                    includesUncommittedChanges=True, licenseApproved=(ROOT / 'LICENSE').is_file(),
                    cleanCheckoutBuildVerified=False, files=rows, excluded=excluded)
    (output / 'source-manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')
    archive = output / 'TruckRadio-source-review.zip'
    with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED) as bundle:
        for row in rows:
            bundle.write(repository / row['path'], 'TruckRadio/' + row['path'])
        bundle.write(output / 'source-manifest.json', 'TruckRadio/source-manifest.json')
    with zipfile.ZipFile(archive) as bundle:
        if bundle.testzip() is not None:
            raise ValueError('Source archive CRC check failed')
        for row in rows:
            if hashlib.sha256(bundle.read('TruckRadio/' + row['path'])).hexdigest() != row['sha256']:
                raise ValueError('Source archive differs from manifest')
    (output / 'SHA256SUMS.txt').write_text(f'{digest(archive)}  {archive.name}\n', encoding='ascii')
    print(json.dumps(dict(files=len(rows), bytes=sum(row['bytes'] for row in rows),
                         archive=str(archive), credentialsPatternMatches=len(token_matches),
                         published=False, compiled=False), ensure_ascii=False))


if __name__ == '__main__':
    main()
