"""Use the existing portable SDK; keep build/cache environment inside this workspace."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
LAB = (ROOT / os.environ.get('TRUCKRADIO_GEOGRAPHY_LAB', 'lab/stage2d')).resolve()
LAB.relative_to(ROOT / 'lab')
SDK = ROOT / 'lab/stage1/.tools/dotnet'
LAB.mkdir(parents=True, exist_ok=True)
env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(LAB / '.cli-home'),
           PYTHONUTF8='1',
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
           APPDATA=str(LAB / '.appdata'), NUGET_PACKAGES=str(LAB / '.nuget'))


def run(command, log):
    with (LAB / log).open('w', encoding='utf8') as f:
        p = subprocess.run(command, cwd=ROOT, env=env, stdout=f, stderr=subprocess.STDOUT)
    if p.returncode:
        print((LAB / log).read_text(encoding='utf8'))
        raise SystemExit(p.returncode)


run([sys.executable, '-X', 'utf8', str(ROOT / 'tests/geography/generate_cases.py')], 'generate-cases.log')
run([sys.executable, '-X', 'utf8', str(ROOT / 'tests/geography/prepare_coordinates.py')], 'prepare-coordinates.log')
run(['node', str(ROOT / 'tests/geography/upstream_oracle.cjs')], 'upstream-oracle.log')
run([str(SDK / 'dotnet.exe'), 'build', str(ROOT / 'tests/geography/TruckRadio.GeographyChecks.csproj'), '-c', 'Release',
     '--configfile', str(ROOT / 'tests/geography/NuGet.Config'), '-v', 'minimal'], 'build.log')
run([str(SDK / 'dotnet.exe'), str(ROOT / 'tests/geography/bin/Release/net10.0/TruckRadio.GeographyChecks.dll'), str(ROOT), str(LAB)], 'checks.log')
result = json.loads((LAB / 'geography-results.json').read_text(encoding='utf8'))
assert result['passed'] and result['goldenCases'] >= 20 and result['verifiedGameControlPoints'] == 0
files = [p for base in ['src/TruckRadio.Domain', 'tests/geography'] for p in (ROOT / base).rglob('*')
         if p.is_file() and not set(p.parts).intersection({'obj', 'bin', '__pycache__'})]
files += [LAB / 'upstream-oracle.json', LAB / 'geography-results.json', LAB / 'build.log', LAB / 'checks.log']
manifest = {'passed': True, 'sdkVersion': subprocess.check_output([str(SDK / 'dotnet.exe'), '--version'], env=env, text=True).strip(),
            'thirdPartyNugetPackages': [], 'goldenCases': result['goldenCases'], 'parityCases': result['parityCases'],
            'expectedDifferenceCases': result['expectedDifferenceCases'], 'invariantChecks': result['invariantChecks'],
            'coordinateCandidateChecks': result['coordinateCandidateChecks'], 'verifiedGameControlPoints': 0,
            'receptionCases': result['receptionCases'], 'approximateProfileChecks': result['approximateProfileChecks'],
            'filesSha256': {str(p.relative_to(ROOT)).replace('\\', '/'): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(files)}}
(LAB / 'verification.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf8')
print(json.dumps({k: v for k, v in manifest.items() if k != 'filesSha256'}))
