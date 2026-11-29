"""Isolated test compilation only; never publish/start the player's portable EXE."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
from datetime import datetime, timezone

ROOT = Path(__file__).resolve().parents[2]
p = argparse.ArgumentParser(__doc__)
p.add_argument('name')
p.add_argument('--phase', choices=['all', 'build', 'logs', 'load', 'latency', 'recovery', 'soak', 'memory', 'public', 'kyrgyzstan'], default='all')
p.add_argument('--runtime-root', type=Path)
p.add_argument('--test-artifacts', type=Path)
args = p.parse_args()
RUN = (ROOT / 'lab/stage7-tests' / args.name).resolve()
assert RUN.parent == (ROOT / 'lab/stage7-tests').resolve()
RUN.mkdir(parents=True, exist_ok=True)
SDK = ROOT / 'lab/stage1/.tools/dotnet'
HOST = args.runtime_root.resolve() if args.runtime_root else SDK
if args.runtime_root:
    assert HOST.is_relative_to(ROOT / 'lab/stage7-tests')
ART = args.test_artifacts.resolve() if args.test_artifacts else RUN / 'artifacts'
assert ART.is_relative_to(ROOT / 'lab/stage7-tests')
assert not (args.test_artifacts and args.phase in ['all', 'build']), 'Build into a fresh run instead'
env = os.environ.copy()
for key in ['TRUCKRADIO_DIAGNOSTIC_DIR', 'TRUCKRADIO_STARTUP_ONLY', 'TRUCKRADIO_TEST_STATION']:
    env.pop(key, None)
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(RUN / '.cli-home'),
           APPDATA=str(RUN / '.appdata'), LOCALAPPDATA=str(RUN / '.localappdata'),
           NUGET_PACKAGES=str(RUN / '.nuget'), DOTNET_CLI_TELEMETRY_OPTOUT='1',
           DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false')
if args.runtime_root:
    env['DOTNET_ROOT'] = str(HOST)


def run(command, phase, timeout=1800):
    log = RUN / (phase + '.log')
    with log.open('x', encoding='utf-8') as output:
        result = subprocess.run([str(a) for a in command], cwd=ROOT, env=env,
                                stdout=output, stderr=subprocess.STDOUT,
                                timeout=timeout, creationflags=subprocess.CREATE_NO_WINDOW)
    with (RUN / 'steps.jsonl').open('a', encoding='utf-8') as ledger:
        ledger.write(json.dumps(dict(phase=phase, exitCode=result.returncode,
                                    at=datetime.now(timezone.utc).isoformat())) + '\n')
    if result.returncode:
        print(log.read_text(encoding='utf-8')[-6000:], flush=True)
        raise SystemExit(result.returncode)
    print('PASS ' + phase, flush=True)


if args.phase in ['all', 'build']:
    run([SDK / 'dotnet.exe', 'build', ROOT / 'tests/desktop/TruckRadio.DesktopChecks.csproj',
         '-c', 'Release', '--artifacts-path', ART, '--configfile', ROOT / 'tests/geography/NuGet.Config',
         '-p:UseSharedCompilation=false', '-nodeReuse:false', '-v', 'minimal'], 'build', 180)
if args.phase == 'build':
    raise SystemExit(0)
with (RUN / ('server-' + args.phase + '.log')).open('x', encoding='utf-8') as stderr:
    server = subprocess.Popen([sys.executable, '-X', 'utf8', str(ROOT / 'tests/stage7/fixture_server.py'), str(RUN)],
                              cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=stderr,
                              text=True, encoding='utf-8', creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        origin = server.stdout.readline().strip()
        assert origin.startswith('http://127.0.0.1:')
        for phase in ['logs', 'load', 'latency', 'recovery'] if args.phase == 'all' else [args.phase]:
            output = RUN / phase
            output.mkdir()
            mode = '--stage7-' + phase
            if phase == 'soak':
                # Existing harness intentionally restricts soak evidence to this subtree.
                output = ROOT / 'lab/stage4e-stability/runs' / ('stage7-' + args.name)
                output.mkdir(parents=True)
                mode = '--stability-soak'
            run([HOST / 'dotnet.exe', ART / 'bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll',
                 ROOT, origin, mode, output], phase)
    finally:
        server.terminate()
        server.wait(timeout=10)
