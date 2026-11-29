"""Isolated approved-profile checks and existing silent recovery regression; no game or output device."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
SDK = ROOT / 'lab/stage1/.tools/dotnet'
RUN = Path(sys.argv[1]).resolve()
assert RUN.is_relative_to(ROOT / 'lab/stage7-geography') and RUN.exists()
LAB = RUN / 'checks-final'
LAB.mkdir(exist_ok=False)
ARTIFACTS = RUN / 'artifacts'
env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(RUN / '.cli-home'),
           APPDATA=str(RUN / '.appdata'), NUGET_PACKAGES=str(RUN / '.nuget'),
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
           MSBUILDDISABLENODEREUSE='1', PYTHONUTF8='1')
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR', None)
env.pop('TRUCKRADIO_STARTUP_ONLY', None)


def run(argv, path, timeout=180):
    with path.open('w', encoding='utf8') as log:
        p = subprocess.run([str(a) for a in argv], cwd=ROOT, env=env, stdout=log,
                           stderr=subprocess.STDOUT, timeout=timeout,
                           creationflags=subprocess.CREATE_NO_WINDOW)
    if p.returncode:
        print(path.read_text(encoding='utf8'))
        raise SystemExit(p.returncode)
    print('PASS ' + path.name, flush=True)


def build(folder, project):
    run([SDK / 'dotnet.exe', 'build', ROOT / f'tests/{folder}/TruckRadio.{project}Checks.csproj',
         '-c', 'Release', '--artifacts-path', ARTIFACTS, '--configfile', ROOT / 'tests/geography/NuGet.Config',
         '-v', 'minimal', '-p:UseSharedCompilation=false', '-nodeReuse:false'], LAB / f'{folder}-build.log')


def assembly(project):
    return ARTIFACTS / f'bin/TruckRadio.{project}Checks/release/TruckRadio.{project}Checks.dll'


before = {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest()
          for p in (ROOT / 'data/catalogs/ets2').rglob('*') if p.is_file()}
for folder, project in [('desktop', 'Desktop'), ('application', 'Application'), ('geography', 'Geography')]:
    build(folder, project)
run([SDK / 'dotnet.exe', assembly('Desktop'), ROOT, 'http://127.0.0.1:1', '--geography-run', LAB], LAB / 'geography-checks.log')
run([SDK / 'dotnet.exe', assembly('Application'), ROOT, LAB], LAB / 'application-checks.log')
domain_lab = LAB / 'domain'
domain_lab.mkdir()
shutil.copyfile(ROOT / 'lab/stage2d/upstream-oracle.json', domain_lab / 'upstream-oracle.json')
run([SDK / 'dotnet.exe', assembly('Geography'), ROOT, domain_lab], LAB / 'domain-checks.log')

# Existing integration checks restrict diagnostic output to this prepared lab subtree.
silent = ROOT / 'lab/stage4c-audio/runs' / ('geography-' + RUN.name) / 'silent'
silent.mkdir(parents=True, exist_ok=False)
with (silent / 'server-stderr.log').open('w', encoding='utf8') as errors:
    server = subprocess.Popen([sys.executable, '-X', 'utf8', ROOT / 'tests/desktop/auto_format_fixture_server.py', silent],
                              cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=errors,
                              text=True, encoding='utf8', creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        origin = server.stdout.readline().strip()
        assert origin.startswith('http://127.0.0.1:')
        run([SDK / 'dotnet.exe', assembly('Desktop'), ROOT, origin, '--audio-diagnostic-silent', silent], silent / 'checks.log')
    finally:
        server.terminate()
        server.wait(timeout=10)
after = {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest()
         for p in (ROOT / 'data/catalogs/ets2').rglob('*') if p.is_file()}
assert before == after
result = dict(passed=True, catalogUnchanged=True, physicalAudio=False, liveGame=False,
              expandedChecks=str(LAB / 'geography-results.json'), domainChecks=str(LAB / 'domain-checks.log'),
              applicationChecks=str(LAB / 'application-results.json'), silentRegression=str(silent / 'silent-results.json'))
(LAB / 'runner-results.json').write_text(json.dumps(result, indent=2) + '\n', encoding='utf8')
print(json.dumps(result), flush=True)
