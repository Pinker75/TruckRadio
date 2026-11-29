"""Windows x64 MMF lab with a separate synthetic writer process. Never accesses game paths."""
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[2]
LAB = ROOT / 'lab/stage3b'
SDK = ROOT / 'lab/stage1/.tools/dotnet'
LAB.mkdir(parents=True, exist_ok=True)
fixtures = LAB / 'fixtures'
fixtures.mkdir(exist_ok=True)

# Independent implementation of the documented wire format; no C# encoder used here.
def frame(x=123.25, z=-456.5, flags=5):
    data = bytearray(128)
    struct.pack_into('<IHHIIqq', data, 0, 0x31525254, 1, 128, 1, 4242, 2, 3)
    data[32:48] = uuid.UUID('00112233-4455-6677-8899-aabbccddeeff').bytes
    struct.pack_into('<HHHHI', data, 48, 1, 61, 1, 9, flags)
    struct.pack_into('<ddqq', data, 64, x, z, 0, 0)
    struct.pack_into('<Q', data, 120, 0x31444e4552525455)
    return data

for name, data in {'valid': frame(), 'origin': frame(0, 0), 'paused': frame(flags=7),
                   'stopped': frame(0, 0, 8), 'truncated': frame()[:64]}.items():
    (fixtures / (name + '.bin')).write_bytes(data)

if '--fixtures-only' in sys.argv:
    raise SystemExit(0)

env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(LAB / '.cli-home'),
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
           APPDATA=str(LAB / '.appdata'), NUGET_PACKAGES=str(LAB / '.nuget'), PYTHONUTF8='1')

def run(command, log):
    with (LAB / log).open('w', encoding='utf8') as f:
        p = subprocess.run(command, cwd=ROOT, env=env, stdout=f, stderr=subprocess.STDOUT)
    if p.returncode:
        print((LAB / log).read_text(encoding='utf8'))
        raise SystemExit(p.returncode)

config = str(ROOT / 'tests/geography/NuGet.Config')
run([str(SDK / 'dotnet.exe'), 'build', str(ROOT / 'tests/telemetry/TruckRadio.TelemetryChecks.csproj'),
     '-c', 'Release', '--configfile', config, '-v', 'minimal'], 'build.log')
run([str(SDK / 'dotnet.exe'), str(ROOT / 'tests/telemetry/bin/Release/net10.0-windows/TruckRadio.TelemetryChecks.dll'), str(ROOT)], 'checks.log')
run([str(SDK / 'dotnet.exe'), 'build', str(ROOT / 'tests/application/TruckRadio.ApplicationChecks.csproj'),
     '-c', 'Release', '--configfile', config, '-v', 'minimal'], 'application-build.log')
run([str(SDK / 'dotnet.exe'), str(ROOT / 'tests/application/bin/Release/net10.0/TruckRadio.ApplicationChecks.dll'),
     str(ROOT), str(LAB / 'application')], 'application-checks.log')
env['TRUCKRADIO_GEOGRAPHY_LAB'] = 'lab/stage3b/geography'
run([sys.executable, '-X', 'utf8', str(ROOT / 'tests/geography/run_checks.py')], 'geography-checks.log')
run([sys.executable, '-X', 'utf8', '-m', 'unittest', 'discover', '-s', 'tests/catalogs', '-p', 'test_import.py', '-v'], 'catalog-tests.log')
run([sys.executable, '-X', 'utf8', str(ROOT / 'tools/catalog-import/catalog_import.py'), '--verify'], 'catalog-verify.log')
result = json.loads((LAB / 'telemetry-results.json').read_text(encoding='utf8'))
assert result['passed'] and result['concurrentUpdates'] == 100000
regression = json.loads((LAB / 'application/application-results.json').read_text(encoding='utf8'))
assert regression['passed'] and regression['scenarios'] == 42
baseline = json.loads((LAB / 'baseline.json').read_text(encoding='utf8'))
historical = {name: digest for name, digest in baseline.items()
              if name.startswith(('lab/stage2/', 'lab/stage2b/', 'lab/stage2c/', 'lab/stage2d/', 'lab/stage3a/', 'data/catalogs/ets2/', 'src/TruckRadio.Domain/'))}
assert all(hashlib.sha256((ROOT / name).read_bytes()).hexdigest() == digest for name, digest in historical.items())
(LAB / 'preserved-evidence.json').write_text(json.dumps({'unchangedFiles': len(historical), 'filesSha256': historical}, indent=2) + '\n', encoding='utf8')
files = [p for base in ['src/TruckRadio.Telemetry', 'src/TruckRadio.Application', 'tests/telemetry'] for p in (ROOT / base).rglob('*')
         if p.is_file() and not set(p.parts).intersection({'obj', 'bin', '__pycache__'})]
files += list(fixtures.glob('*.bin'))
files += [LAB / name for name in ['telemetry-results.json', 'application/application-results.json', 'build.log', 'checks.log',
                                  'application-build.log', 'application-checks.log', 'catalog-tests.log', 'catalog-verify.log',
                                  'geography/verification.json', 'preserved-evidence.json']]
manifest = {'passed': True, 'scenarios': result['scenarios'], 'concurrentUpdates': result['concurrentUpdates'],
            'applicationRegressionScenarios': regression['scenarios'], 'thirdPartyNugetPackages': [],
            'liveGameTested': False, 'nativeBridgeTested': False, 'actualAudioTested': False,
            'filesSha256': {str(p.relative_to(ROOT)).replace('\\', '/'): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(files)}}
(LAB / 'verification.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf8')
print(json.dumps({k: v for k, v in manifest.items() if k != 'filesSha256'}))
