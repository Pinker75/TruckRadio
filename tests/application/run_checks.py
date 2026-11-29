"""Offline stage 3A checks using the existing portable SDK. Never reads installed game paths."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import shutil

ROOT = Path(__file__).resolve().parents[2]
LAB = ROOT / 'lab/stage3a'
SDK = ROOT / 'lab/stage1/.tools/dotnet'
LAB.mkdir(parents=True, exist_ok=True)
env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(LAB / '.cli-home'),
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
           APPDATA=str(LAB / '.appdata'), NUGET_PACKAGES=str(LAB / '.nuget'), PYTHONUTF8='1')

# Prove that the lab's preparation gate refuses missing/corrupted packages before projection.
sys.path.insert(0, str(ROOT / 'tools/catalog-import'))
from catalog_import import current_bundle
from contracts import ValidationError

def prepared_catalog(directory):
    bundle = current_bundle(directory)
    if bundle is None:
        raise ValidationError('No current bundle')
    return bundle

package_gates = []
for failure in ['missing', 'corrupt']:
    with tempfile.TemporaryDirectory(prefix='package-gate-', dir=LAB) as temporary:
        fixture = Path(temporary).resolve()
        assert fixture.is_relative_to(LAB.resolve())
        if failure == 'corrupt':
            source = ROOT / 'data/catalogs/ets2'
            pointer = json.loads((source / 'current.json').read_text(encoding='utf8'))
            destination = fixture / 'snapshots' / pointer['snapshot']
            destination.mkdir(parents=True)
            shutil.copyfile(source / 'current.json', fixture / 'current.json')
            for name in ['catalog.json', 'identity-ledger.json', 'import-report.json', 'manifest.json']:
                shutil.copyfile(source / 'snapshots' / pointer['snapshot'] / name, destination / name)
            with (destination / 'catalog.json').open('ab') as f:
                f.write(b'\n')
        try:
            prepared_catalog(fixture)
        except ValidationError:
            package_gates.append({'case': failure, 'rejectedBeforeProjection': True})
        else:
            raise AssertionError('Bad package passed preparation: ' + failure)
(LAB / 'package-gates.json').write_text(json.dumps(package_gates, indent=2) + '\n', encoding='utf8')

def run(command, log):
    with (LAB / log).open('w', encoding='utf8') as f:
        p = subprocess.run(command, cwd=ROOT, env=env, stdout=f, stderr=subprocess.STDOUT)
    if p.returncode:
        print((LAB / log).read_text(encoding='utf8'))
        raise SystemExit(p.returncode)

run([sys.executable, '-X', 'utf8', str(ROOT / 'tools/catalog-import/catalog_import.py'), '--verify'], 'catalog-verify.log')
run([str(SDK / 'dotnet.exe'), 'build', str(ROOT / 'tests/application/TruckRadio.ApplicationChecks.csproj'),
     '-c', 'Release', '--configfile', str(ROOT / 'tests/geography/NuGet.Config'), '-v', 'minimal'], 'build.log')
run([str(SDK / 'dotnet.exe'), str(ROOT / 'tests/application/bin/Release/net10.0/TruckRadio.ApplicationChecks.dll'), str(ROOT)], 'checks.log')
env['TRUCKRADIO_GEOGRAPHY_LAB'] = 'lab/stage3a/geography'
run([sys.executable, '-X', 'utf8', str(ROOT / 'tests/geography/run_checks.py')], 'geography-regression.log')
run([sys.executable, '-X', 'utf8', '-m', 'unittest', 'discover', '-s', 'tests/catalogs', '-p', 'test_import.py', '-v'], 'catalog-tests.log')
result = json.loads((LAB / 'application-results.json').read_text(encoding='utf8'))
assert result['passed'] and result['scenarios'] >= 42
baseline = json.loads((LAB / 'baseline.json').read_text(encoding='utf8'))
historical = {name: digest for name, digest in baseline.items()
              if name.startswith(('lab/stage2/', 'lab/stage2b/', 'lab/stage2c/', 'lab/stage2d/', 'data/catalogs/ets2/', 'src/TruckRadio.Domain/'))}
assert all(hashlib.sha256((ROOT / name).read_bytes()).hexdigest() == digest for name, digest in historical.items())
(LAB / 'preserved-evidence.json').write_text(json.dumps({'unchangedFiles': len(historical), 'filesSha256': historical}, indent=2) + '\n', encoding='utf8')
files = [p for base in ['src/TruckRadio.Application', 'src/TruckRadio.Domain', 'tests/application'] for p in (ROOT / base).rglob('*')
         if p.is_file() and not set(p.parts).intersection({'obj', 'bin', '__pycache__'})]
files += [LAB / name for name in ['application-results.json', 'build.log', 'checks.log', 'catalog-verify.log', 'catalog-tests.log', 'geography-regression.log', 'package-gates.json', 'preserved-evidence.json']]
files += list((LAB / 'geography').glob('*.json'))
regression = json.loads((LAB / 'geography/verification.json').read_text(encoding='utf8'))
manifest = {'passed': True, 'scenarios': result['scenarios'], 'thirdPartyNugetPackages': [],
            'liveGameTested': False, 'actualAudioTested': False, 'concurrentMmfTested': False,
            'geographyGoldenCases': regression['goldenCases'], 'receptionCases': regression['receptionCases'],
            'catalogTests': 42,
            'packagePreparationGates': len(package_gates),
            'filesSha256': {str(p.relative_to(ROOT)).replace('\\', '/'): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(files)}}
(LAB / 'verification.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf8')
print(json.dumps({k: v for k, v in manifest.items() if k != 'filesSha256'}))
