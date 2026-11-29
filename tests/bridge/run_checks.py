"""Build only with the portable toolchain already present in this workspace; no game access."""
import hashlib
import json
import os
import re
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
LAB = ROOT / os.environ.get('TRUCKRADIO_BRIDGE_LAB', 'lab/stage3c')
assert LAB.resolve().is_relative_to(ROOT / 'lab')
LAB.mkdir(parents=True, exist_ok=True)
focused = '--compatibility' in sys.argv
subprocess.run([sys.executable, '-X', 'utf8', ROOT / 'tests/telemetry/run_checks.py', '--fixtures-only'], check=True)
NATIVE = LAB / 'native'
NATIVE.mkdir(parents=True, exist_ok=True)
TOOLS = ROOT / 'lab/stage1/.tools/llvm/llvm-mingw-20261104-ucrt-x86_64/bin'
SDK = ROOT / 'lab/stage1/.tools/dotnet'
env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(LAB / '.cli-home'),
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
           APPDATA=str(LAB / '.appdata'), NUGET_PACKAGES=str(LAB / '.nuget'), PYTHONUTF8='1')

def run(command, log):
    with (LAB / log).open('w', encoding='utf8') as output:
        p = subprocess.run([str(a) for a in command], cwd=ROOT, env=env, stdout=output, stderr=subprocess.STDOUT)
    if p.returncode:
        print((LAB / log).read_text(encoding='utf8'))
        raise SystemExit(p.returncode)

common = [TOOLS / 'x86_64-w64-mingw32-clang++.exe', '-std=c++17', '-O2', '-Wall', '-Wextra', '-Werror',
          '-static-libgcc', '-static-libstdc++', '-Wl,--no-insert-timestamp',
          '-I' + str(ROOT / 'references/scs-sdk-1.16/include'), '-I' + str(ROOT / 'src/TruckRadio.TelemetryBridge')]
source = ROOT / 'src/TruckRadio.TelemetryBridge/Bridge.cpp'
exports = ROOT / 'src/TruckRadio.TelemetryBridge/exports.def'
for directory, lab in [(NATIVE, False), (NATIVE / 'repeat', False), (NATIVE / 'lab', True)]:
    directory.mkdir(exist_ok=True)
    run(common + (['-DTRUCKRADIO_LAB=1'] if lab else []) + ['-shared', source, exports, '-lversion', '-lole32',
        '-o', directory / 'TruckRadio.TelemetryBridge.dll'], 'native-' + ('lab' if lab else directory.name) + '-build.log')
for name, minor in [('host', 61), ('older-host', 60), ('newer-host', 62), ('minimum-host', 14), ('wrong-version-host', 13)]:
    resource = NATIVE / (name + '.res')
    run([TOOLS / 'x86_64-w64-mingw32-windres.exe', '-DGAME_MINOR=' + str(minor),
         ROOT / 'tests/bridge/version.rc', '-O', 'coff', '-o', resource], name + '-resource.log')
    run(common + [ROOT / 'tests/bridge/Host.cpp', resource, '-o', NATIVE / (name + '.exe')], name + '-build.log')
run(common + [ROOT / 'tests/bridge/Host.cpp', '-o', NATIVE / 'unversioned-host.exe'], 'unversioned-build.log')
run([TOOLS / 'llvm-readobj.exe', '--file-headers', '--coff-exports', '--coff-imports', NATIVE / 'TruckRadio.TelemetryBridge.dll'], 'pe-inspection.log')
pe = (LAB / 'pe-inspection.log').read_text(encoding='utf8')
assert 'IMAGE_FILE_MACHINE_AMD64' in pe
assert re.findall(r'Export \{.*?Name: (\S+)',pe,re.S) == ['scs_telemetry_init','scs_telemetry_shutdown']
native_hash = hashlib.sha256((NATIVE / 'TruckRadio.TelemetryBridge.dll').read_bytes()).hexdigest()
assert native_hash == hashlib.sha256((NATIVE / 'repeat/TruckRadio.TelemetryBridge.dll').read_bytes()).hexdigest()
run([NATIVE / 'host.exe', 'fixture', LAB / 'native-golden.bin'], 'native-fixture.log')
assert (LAB / 'native-golden.bin').read_bytes() == (ROOT / 'lab/stage3b/fixtures/valid.bin').read_bytes()
run([SDK / 'dotnet.exe', 'build', ROOT / 'tests/bridge/TruckRadio.BridgeChecks.csproj', '-c', 'Release',
     '--artifacts-path', LAB / 'artifacts', '--configfile', ROOT / 'tests/geography/NuGet.Config',
     '-p:UseSharedCompilation=false', '-nodeReuse:false', '-v', 'minimal'], 'managed-build.log')
run([SDK / 'dotnet.exe', LAB / 'artifacts/bin/TruckRadio.BridgeChecks/release/TruckRadio.BridgeChecks.dll', ROOT], 'checks.log')

# Regressions have separate evidence destinations; historical proof remains byte-identical.
run([SDK / 'dotnet.exe', 'build', ROOT / 'tests/telemetry/TruckRadio.TelemetryChecks.csproj', '-c', 'Release',
     '--artifacts-path', LAB / 'artifacts', '--configfile', ROOT / 'tests/geography/NuGet.Config',
     '-p:UseSharedCompilation=false', '-nodeReuse:false', '-v', 'minimal'], 'telemetry-build.log')
telemetry = LAB / 'telemetry'
(telemetry / 'fixtures').mkdir(parents=True, exist_ok=True)
for fixture in (ROOT / 'lab/stage3b/fixtures').glob('*.bin'):
    (telemetry / 'fixtures' / fixture.name).write_bytes(fixture.read_bytes())
run([SDK / 'dotnet.exe', LAB / 'artifacts/bin/TruckRadio.TelemetryChecks/release/TruckRadio.TelemetryChecks.dll', ROOT, telemetry], 'telemetry-checks.log')
run([SDK / 'dotnet.exe', 'build', ROOT / 'tests/application/TruckRadio.ApplicationChecks.csproj', '-c', 'Release',
     '--artifacts-path', LAB / 'artifacts', '--configfile', ROOT / 'tests/geography/NuGet.Config',
     '-p:UseSharedCompilation=false', '-nodeReuse:false', '-v', 'minimal'], 'application-build.log')
run([SDK / 'dotnet.exe', LAB / 'artifacts/bin/TruckRadio.ApplicationChecks/release/TruckRadio.ApplicationChecks.dll', ROOT, LAB / 'application'], 'application-checks.log')
preserved = {}
if not focused:
    env['TRUCKRADIO_GEOGRAPHY_LAB'] = 'lab/stage3c/geography'
    run([sys.executable, '-X', 'utf8', ROOT / 'tests/geography/run_checks.py'], 'geography-checks.log')
    run([sys.executable, '-X', 'utf8', '-m', 'unittest', 'discover', '-s', 'tests/catalogs', '-p', 'test_import.py', '-v'], 'catalog-tests.log')
    run([sys.executable, '-X', 'utf8', ROOT / 'tools/catalog-import/catalog_import.py', '--verify'], 'catalog-verify.log')
    baseline = json.loads((LAB / 'baseline.json').read_text(encoding='utf-8-sig'))
    preserved = {name: digest for name,digest in baseline.items() if name.startswith(('lab/stage2','lab/stage3a/','lab/stage3b/','src/TruckRadio.Domain/','data/catalogs/ets2/'))}
    assert all(hashlib.sha256((ROOT / name).read_bytes()).hexdigest() == digest for name,digest in preserved.items())
(LAB / 'preserved-evidence.json').write_text(json.dumps(preserved,indent=2)+'\n',encoding='utf8')
checks = json.loads((LAB / 'bridge-results.json').read_text(encoding='utf8'))
assert checks['passed']
manifest = dict(passed=True, nativeReproducible=True, nativeSha256=native_hash, liveGameTested=False,
                scenarios=checks['scenarios'], stress=checks['stress'], preservedFiles=len(preserved))
files = [p for base in ['src/TruckRadio.TelemetryBridge','src/TruckRadio.Telemetry','tests/bridge','tests/telemetry']
         for p in (ROOT / base).rglob('*') if p.is_file() and not set(p.parts).intersection({'obj','bin','__pycache__'})]
files += [LAB / 'bridge-results.json', LAB / 'native-golden.bin', LAB / 'pe-inspection.log', LAB / 'preserved-evidence.json',
          NATIVE / 'TruckRadio.TelemetryBridge.dll',NATIVE / 'lab/TruckRadio.TelemetryBridge.dll']
manifest['filesSha256'] = {p.relative_to(ROOT).as_posix():hashlib.sha256(p.read_bytes()).hexdigest() for p in files}
(LAB / 'verification.json').write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf8')
print(json.dumps({k:v for k,v in manifest.items() if k!='filesSha256'}))
