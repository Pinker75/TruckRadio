"""Isolated Auto full-pass checks. No player launch or physical audio output."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser()
parser.add_argument('run', type=Path)
parser.add_argument('--application-only', action='store_true')
args = parser.parse_args()
RUN = args.run.resolve()
assert RUN.is_relative_to(ROOT / 'lab/stage16-auto-full-pass')
RUN.mkdir(parents=True, exist_ok=True)
SDK = ROOT / 'lab/stage1/.tools/dotnet'
ART = RUN / 'artifacts'
env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(RUN / '.cli-home'),
           APPDATA=str(RUN / '.appdata'), NUGET_PACKAGES=str(RUN / '.nuget'),
           DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_CLI_TELEMETRY_OPTOUT='1',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1', PYTHONUTF8='1')
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR', None)
env.pop('TRUCKRADIO_STARTUP_ONLY', None)


def command(argv, log):
    log = RUN / log
    with log.open('w', encoding='utf-8') as output:
        result = subprocess.run([str(a) for a in argv], cwd=ROOT, env=env,
                                stdout=output, stderr=subprocess.STDOUT, timeout=300,
                                creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        print(log.read_text(encoding='utf-8'))
        raise SystemExit(result.returncode)
    print('PASS ' + log.name, flush=True)


def build(project, log):
    command([SDK / 'dotnet.exe', 'build', ROOT / project, '-c', 'Release',
             '--artifacts-path', ART, '--configfile', ROOT / 'tests/geography/NuGet.Config',
             '-v', 'minimal', '-p:UseSharedCompilation=false', '-nodeReuse:false'], log)


build('tests/application/TruckRadio.ApplicationChecks.csproj', 'application-build.log')
command([SDK / 'dotnet.exe', ART / 'bin/TruckRadio.ApplicationChecks/release/TruckRadio.ApplicationChecks.dll',
         ROOT, RUN / 'application'], 'application.log')
if not args.application_only:
    build('tests/desktop/TruckRadio.DesktopChecks.csproj', 'desktop-build.log')
    destination = ROOT / 'lab/stage4c-audio/runs' / ('full-pass-' + RUN.parent.name + '-' + RUN.name) / 'silent'
    destination.mkdir(parents=True, exist_ok=False)
    with (destination / 'server-stderr.log').open('w', encoding='utf-8') as log:
        server = subprocess.Popen([sys.executable, '-X', 'utf8',
                                   str(ROOT / 'tests/desktop/auto_format_fixture_server.py'), str(destination)],
                                  cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=log, text=True,
                                  encoding='utf-8', creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            origin = server.stdout.readline().strip()
            assert origin.startswith('http://127.0.0.1:')
            command([SDK / 'dotnet.exe', ART / 'bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll',
                     ROOT, origin, '--audio-diagnostic-silent', destination], 'silent-audio.log')
        finally:
            server.terminate()
            server.wait(timeout=10)
    (RUN / 'integration-path.json').write_text(json.dumps({'destination': str(destination)}), encoding='utf-8')
(RUN / 'verification.json').write_text(json.dumps({'passed': True, 'physicalAudio': False,
                                                  'playerLaunched': False, 'deployed': False}), encoding='utf-8')
