"""Consumer stations, favorites and smooth signal verification. --ui requires the visible user desktop; audio remains silent."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
from urllib.parse import urlsplit

ROOT = Path(__file__).resolve().parents[2]
SDK = ROOT / 'lab/stage1/.tools/dotnet'
parser = argparse.ArgumentParser()
parser.add_argument('run', type=Path)
parser.add_argument('--ui', action='store_true')
parser.add_argument('--skip-build', action='store_true')
parser.add_argument('--attempt', type=int, default=1)
args = parser.parse_args()
if args.ui and not args.skip_build:
    parser.error('Build in the sandbox first, then run --ui --skip-build on the user desktop.')
RUN = args.run.resolve()
assert RUN.is_relative_to(ROOT / 'lab/stage10-signal-stations') and RUN.exists()
assert 1 <= args.attempt <= 20
suffix = '' if args.attempt == 1 else '-' + str(args.attempt)
LAB = RUN / (('ui-validation' if args.ui else 'validation') + suffix)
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
DLL = ARTIFACTS / 'bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll'


def run(argv, path, timeout=240):
    with path.open('w', encoding='utf8') as log:
        child = subprocess.run([str(a) for a in argv], cwd=ROOT, env=env, stdout=log,
                               stderr=subprocess.STDOUT, timeout=timeout,
                               creationflags=subprocess.CREATE_NO_WINDOW)
    if child.returncode:
        print(path.read_text(encoding='utf8'))
        raise SystemExit(child.returncode)
    print('PASS ' + path.name, flush=True)


def harness(mode, destination, origin='http://127.0.0.1:1'):
    destination.mkdir(parents=True, exist_ok=False)
    run([SDK / 'dotnet.exe', DLL, ROOT, origin, mode, destination], destination / 'checks.log')


before = {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest()
          for folder in ['data/catalogs/ets2', 'data/geography']
          for p in (ROOT / folder).rglob('*') if p.is_file()}
if not args.skip_build:
    run([SDK / 'dotnet.exe', 'build', ROOT / 'tests/desktop/TruckRadio.DesktopChecks.csproj',
         '-c', 'Release', '--artifacts-path', ARTIFACTS, '--configfile', ROOT / 'tests/geography/NuGet.Config',
         '-v', 'minimal', '-p:UseSharedCompilation=false', '-nodeReuse:false'], LAB / 'build.log')
if args.ui:
    from prepare_fixtures import prepare
    desktop = ROOT / 'lab/stage4d-settings' / ('stations-' + RUN.name + suffix)
    desktop.mkdir(parents=True, exist_ok=False)
    prepare(desktop)
    server_script = ROOT / 'tests/output/fixture_server.py'
    destination, mode = desktop, '--desktop-run'
else:
    app_lab = LAB / 'application'
    app_lab.mkdir()
    run([SDK / 'dotnet.exe', 'build', ROOT / 'tests/application/TruckRadio.ApplicationChecks.csproj', '-c', 'Release', '--artifacts-path', ARTIFACTS, '--configfile', ROOT / 'tests/geography/NuGet.Config', '-v', 'minimal', '-p:UseSharedCompilation=false', '-nodeReuse:false'], app_lab / 'build.log')
    run([SDK / 'dotnet.exe', ARTIFACTS / 'bin/TruckRadio.ApplicationChecks/release/TruckRadio.ApplicationChecks.dll', ROOT, app_lab], app_lab / 'checks.log')
    harness('--stations-run', LAB / 'stations')
    harness('--appearance-run', ROOT / 'lab/stage9-windows-themes' / ('stations-' + RUN.name + suffix) / 'settings')
    controls = ROOT / 'lab/stage8-controls' / ('stations-' + RUN.name + suffix) / 'controls'
    harness('--controls-run', controls)
    geography = ROOT / 'lab/stage7-geography' / ('stations-' + RUN.name + suffix) / 'checks'
    harness('--geography-run', geography)
    destination = ROOT / 'lab/stage4c-audio/runs' / ('stations-' + RUN.name + suffix) / 'silent'
    destination.mkdir(parents=True, exist_ok=False)
    server_script = ROOT / 'tests/desktop/auto_format_fixture_server.py'
    mode = '--audio-diagnostic-silent'
with (destination / 'server-stderr.log').open('w', encoding='utf8') as errors:
    server = subprocess.Popen([sys.executable, '-X', 'utf8', server_script, destination],
                              cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=errors,
                              text=True, encoding='utf8', creationflags=subprocess.CREATE_NO_WINDOW)
    origin = None
    try:
        origin = server.stdout.readline().strip()
        assert origin.startswith('http://127.0.0.1:')
        if args.ui:
            harness('--stations-visual', LAB / 'stations', origin)
            harness('--appearance-visual', ROOT / 'lab/stage9-windows-themes' / ('stations-' + RUN.name + suffix) / 'appearance', origin)
            controls = ROOT / 'lab/stage8-controls' / ('stations-' + RUN.name + suffix) / 'visual'
            harness('--controls-visual', controls, origin)
        run([SDK / 'dotnet.exe', DLL, ROOT, origin, mode, destination], destination / 'checks.log')
    finally:
        server.terminate()
        server.wait(timeout=10)
        if origin:
            with socket.socket() as probe:
                assert probe.connect_ex(('127.0.0.1', urlsplit(origin).port)) != 0
after = {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest()
         for folder in ['data/catalogs/ets2', 'data/geography']
         for p in (ROOT / folder).rglob('*') if p.is_file()}
assert before == after
(LAB / 'runner-result.json').write_text(json.dumps(dict(passed=True, catalogAndPresetUnchanged=True,
     physicalAudio=False, liveGame=False, visibleUi=args.ui, regression=str(destination)), indent=2) + '\n', encoding='utf8')
print('PASS consumer signal and stations ' + ('UI' if args.ui else 'silent') + ' verification', flush=True)
