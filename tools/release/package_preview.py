"""Assemble local release-review assets from an explicitly verified package manifest."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import zipfile

ROOT = Path(__file__).resolve().parents[2]
VERSION = '1.2.0'
DOCUMENTS = (
    'README.md', 'README.en.md',
    'LICENSE', 'THIRD_PARTY_NOTICES.md', 'CONTRIBUTING.md',
    'docs/getting-started.md', 'docs/compatibility.md',
    'docs/development.md', 'docs/binding-rebuild.md', 'docs/native-sources.md',
)


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def main():
    parser = argparse.ArgumentParser(__doc__)
    parser.add_argument('package', type=Path)
    parser.add_argument('source_review', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    package, source_review, output = (p.resolve() for p in (args.package, args.source_review, args.output))
    if not package.is_relative_to(ROOT / 'dist') or not source_review.is_relative_to(ROOT / 'lab/public-release'):
        parser.error('Use a project dist package and a lab/public-release source review')
    if not output.is_relative_to(ROOT / 'dist') or output.exists():
        parser.error('Use a fresh output directory inside dist')
    source_archive = source_review / 'TruckRadio-source-review.zip'
    if not source_archive.is_file():
        parser.error('Prepare the source review archive first')
    original_manifest = ROOT / 'lab/portable-build' / (package.name + '-manifest.json')
    original = json.loads(original_manifest.read_text(encoding='utf-8'))
    for row in original['files']:
        path = package / row['path']
        if not path.resolve().is_relative_to(package) or digest(path) != row['sha256']:
            raise ValueError('Package differs from its build manifest')
    output.mkdir(parents=True)
    staged = output / ('TruckRadio-v' + VERSION + '-win-x64')
    staged.mkdir()
    for row in original['files']:
        target = staged / row['path']
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(package / row['path'], target)
    for name in DOCUMENTS:
        target = staged / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / name, target)
    for folder in ('docs/en', 'docs/images'):
        shutil.copytree(ROOT / folder, staged / folder, dirs_exist_ok=True)
    shutil.copy2(ROOT / 'tools/portable/START_HERE.txt', staged / 'START_HERE.txt')
    shutil.copy2(ROOT / 'docs/en/telemetry-installation.md', staged / 'Подключение телеметрии ETS2/INSTALLATION.en.md')
    translated = staged / 'Подключение телеметрии ETS2/INSTALLATION.en.md'
    translated.write_text(translated.read_text(encoding='utf-8').replace('(getting-started.md)', '(../docs/en/getting-started.md)').replace('(../getting-started.md)', '(../docs/getting-started.md)'), encoding='utf-8')
    shutil.copy2(ROOT / 'tools/portable/README.txt', staged / 'НАЧНИТЕ ЗДЕСЬ.txt')
    shutil.copy2(ROOT / 'data/catalogs/ets2/NOTICES.md', staged / 'data/catalogs/ets2/NOTICES.md')
    shutil.copy2(ROOT / 'data/audio/local-radio/README.md', staged / 'licenses/audio-provenance.md')
    for directory in ['bridge', 'native-dependencies']:
        for source in sorted((ROOT / 'licenses' / directory).rglob('*')):
            if source.is_file():
                target = staged / source.relative_to(ROOT)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, target)
    source_name = 'TruckRadio-v' + VERSION + '-source.zip'
    shutil.copy2(source_archive, output / source_name)
    (staged / 'SOURCE_INFORMATION.txt').write_text(
        'TruckRadio ' + VERSION + '\n\n'
        'Переносимый радиоплеер для Euro Truck Simulator 2.\n'
        'Новые части проекта распространяются под MPL-2.0.\n'
        'Исходники этого комплекта находятся в ' + source_name + '.\n'
        'SHA-256 исходного архива ' + digest(source_archive) + '\n\n'
        'Сторонние исходники находятся в отдельном архиве third-party-sources.\n'
        'Лицензии и уведомления сторонних компонентов сохранены в папке licenses.\n', encoding='utf-8')
    files = [dict(path=p.relative_to(staged).as_posix(), bytes=p.stat().st_size, sha256=digest(p))
             for p in sorted(staged.rglob('*')) if p.is_file()]
    manifest = dict(**{k: original[k] for k in ('selfContained', 'singleFile', 'mapProfile') if k in original}, version=VERSION, reviewOnly=False, platform='win-x64', runtime=original['runtime'],
                    manifestExcludesItself=True, sourceArchive=source_name, sourceArchiveSha256=digest(source_archive),
                    originalBuildManifest=original_manifest.relative_to(ROOT).as_posix(), files=files)
    (staged / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')
    binary_archive = output / (staged.name + '.zip')
    with zipfile.ZipFile(binary_archive, 'w', zipfile.ZIP_DEFLATED) as bundle:
        for path in sorted(staged.rglob('*')):
            if path.is_file():
                bundle.write(path, staged.name + '/' + path.relative_to(staged).as_posix())
    with zipfile.ZipFile(binary_archive) as bundle:
        if bundle.testzip() is not None:
            raise ValueError('Binary archive CRC check failed')
        for row in files:
            if hashlib.sha256(bundle.read(staged.name + '/' + row['path'])).hexdigest() != row['sha256']:
                raise ValueError('Binary archive differs from its manifest')
    vendor = ROOT / 'lab/public-release/20261128/vendor-source'
    vendor_rows = json.loads((vendor / 'downloads.json').read_text(encoding='utf-8'))
    vendor_archive = output / ('TruckRadio-v' + VERSION + '-third-party-sources.zip')
    with zipfile.ZipFile(vendor_archive, 'w', zipfile.ZIP_DEFLATED) as bundle:
        for row in vendor_rows:
            path = vendor / row['file']
            if digest(path) != row['sha256']:
                raise ValueError('Vendor source archive differs from recorded download')
            bundle.write(path, 'third-party-sources/files/' + path.name)
        for name in ['downloads.json', 'native-source-plan.json', 'native-source-coverage.json']:
            bundle.write(vendor / name, 'third-party-sources/' + name)
        russian = (ROOT / 'docs/native-sources.md').read_text(encoding='utf-8').replace('(en/native-sources.md)', '(README.en.md)')
        english = (ROOT / 'docs/en/native-sources.md').read_text(encoding='utf-8').replace('(../native-sources.md)', '(README.md)')
        english = english.replace('(../../README.en.md)', '(https://github.com/Pinker75/TruckRadio/blob/v' + VERSION + '/README.en.md)')
        english = english.replace('(binding-rebuild.md)', '(https://github.com/Pinker75/TruckRadio/blob/v' + VERSION + '/docs/en/binding-rebuild.md)')
        bundle.writestr('third-party-sources/README.md', russian)
        bundle.writestr('third-party-sources/README.en.md', english)
    with zipfile.ZipFile(vendor_archive) as bundle:
        if bundle.testzip() is not None:
            raise ValueError('Vendor source archive CRC check failed')
    assets = [binary_archive, output / source_name, vendor_archive]
    (output / 'SHA256SUMS.txt').write_text(''.join(f'{digest(path)}  {path.name}\n' for path in assets), encoding='ascii')
    print(json.dumps(dict(output=str(output), payloadFiles=len(files), archiveBytes=binary_archive.stat().st_size,
                          reviewOnly=False, published=False), ensure_ascii=False))


if __name__ == '__main__':
    main()
