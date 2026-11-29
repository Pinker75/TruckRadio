"""One approved, fail-closed startup/close run. No server, Play, device, or public streams."""
from datetime import datetime, timezone
import hashlib
import json
import os
import shutil
from pathlib import Path
import subprocess
import uuid

ROOT = Path(__file__).resolve().parents[2]
SDK = ROOT / 'lab/stage1/.tools/dotnet'
RUN = ROOT / 'lab/stage4c-crash/runs' / (datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ-') + uuid.uuid4().hex[:8])
RUN.mkdir(parents=True, exist_ok=False)
START = datetime.now(timezone.utc)
env = os.environ.copy()
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR', None)
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(RUN / '.cli-home'), APPDATA=str(RUN / '.appdata'),
           NUGET_PACKAGES=str(RUN / '.nuget'), DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1', MSBUILDDISABLENODEREUSE='1', PYTHONUTF8='1')

def write_new(path, value):
    with path.open('x', encoding='utf8') as f:
        json.dump(value, f, indent=2, ensure_ascii=False)
        f.write('\n')

def launch(name, argv, diagnostic=False):
    folder = RUN / name
    folder.mkdir(exist_ok=False)
    child_env = env.copy()
    if diagnostic:
        child_env['TRUCKRADIO_DIAGNOSTIC_DIR'] = str(folder)
        child_env['TRUCKRADIO_STARTUP_ONLY'] = '1'
    before = datetime.now(timezone.utc).isoformat()
    with (folder / 'stdout.log').open('xb') as stdout, (folder / 'stderr.log').open('xb') as stderr:
        child = subprocess.Popen([str(a) for a in argv], cwd=ROOT, env=child_env, stdout=stdout, stderr=stderr,
                                 creationflags=subprocess.CREATE_NO_WINDOW)
        write_new(folder / 'started.json', dict(pid=child.pid, at=before, argv=[str(a) for a in argv]))
        timed_out = False
        try:
            code = child.wait(timeout=40)
        except subprocess.TimeoutExpired:
            timed_out = True
            # Only the process this runner started; no system-wide process killing.
            child.kill()
            code = child.wait(timeout=10)
    write_new(folder / 'finished.json', dict(pid=child.pid, at=datetime.now(timezone.utc).isoformat(), exitCode=code,
                                           timedOut=timed_out, processExited=child.poll() is not None))
    if code or timed_out:
        raise RuntimeError(f'{name}: process failed; logs preserved')
    if diagnostic:
        result = json.loads((folder / 'scenario-result.json').read_text(encoding='utf8'))
        events = [json.loads(line) for line in (folder / 'events.jsonl').read_text(encoding='utf8').splitlines()]
        assert result['passed'] and result['processId'] == child.pid and result['audioDeviceUsed'] is False
        assert all(e['pid'] == child.pid for e in events)
        kinds = [e['kind'] for e in events]
        assert 'catalog-ready' in kinds and 'window-closed' in kinds and 'process-exit' in kinds
        assert not any(e['exception'] or e['kind'] in ('test-failure', 'audio-factory-requested') for e in events)
        write_new(folder / 'verified.json', dict(passed=True, pid=child.pid, events=kinds, exceptionEvents=0, processExited=True))
    print('PASS ' + name, flush=True)

write_new(RUN / 'scope.json', dict(authorized='One startup/close diagnostic after user agreement', at=START.isoformat(),
                                scenarios=['test-window', 'gui-apphost'], audio=False, game=False, networkFixtures=False, systemChanges=False))
print('Evidence: ' + str(RUN), flush=True)
status = dict(passed=False, historicalCrashCauseEstablished=False)
try:
    launch('build', [SDK / 'dotnet.exe', 'build', ROOT / 'tests/desktop/TruckRadio.DesktopChecks.csproj', '-c', 'Release',
                     '--configfile', ROOT / 'tests/geography/NuGet.Config', '-v', 'minimal',
                     '-p:UseSharedCompilation=false', '-nodeReuse:false'])
    launch('test-window', [SDK / 'dotnet.exe', ROOT / 'tests/desktop/bin/Release/net10.0-windows/TruckRadio.DesktopChecks.dll', ROOT, '--startup-check'], True)
    # No second GUI process if the first scenario failed.
    launch('gui-apphost', [ROOT / 'src/TruckRadio.Desktop/bin/Release/net10.0-windows/TruckRadio.Desktop.exe', '--root', ROOT, '--smoke'], True)
    status.update(passed=True, testWindowPassed=True, guiApphostPassed=True)
except Exception as e:
    status['failure'] = str(e)
finally:
    status['finishedAt'] = datetime.now(timezone.utc).isoformat()
    script = RUN / 'collect-events.ps1'
    script.write_text(r'''param([string]$StartUtc,[string]$EndUtc,[string]$Destination)
$ErrorActionPreference='Stop'
$from=([DateTimeOffset]::Parse($StartUtc)).LocalDateTime
$until=([DateTimeOffset]::Parse($EndUtc)).LocalDateTime
$results=foreach($channel in @('Application','Microsoft-Windows-WER-Diag/Operational','Microsoft-Windows-WER-PayloadHealth/Operational')) {
    try {
        $records=@(Get-WinEvent -FilterHashtable @{LogName=$channel;StartTime=$from;EndTime=$until} -ErrorAction SilentlyContinue)
        [pscustomobject]@{Channel=$channel;EventsInWindow=$records.Count;Relevant=@($records | Where-Object {$_.Message -match 'TruckRadio|dotnet\.exe|MediaContextNotificationWindow'} | Select-Object TimeCreated,Id,ProviderName,Message)}
    } catch {[pscustomobject]@{Channel=$channel;QueryFailed=$true}}
}
if(Test-Path -LiteralPath $Destination) {throw 'Refuse overwrite'}
$results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $Destination -Encoding utf8
''', encoding='utf-8-sig')
    try:
        shell = shutil.which('pwsh.exe') or 'powershell.exe'
        launch('event-query', [shell, '-NoProfile', '-File', script, '-StartUtc', START.isoformat(),
                              '-EndUtc', status['finishedAt'], '-Destination', RUN / 'windows-events.json'])
    except Exception as e:
        status['eventQueryFailure'] = str(e)
    write_new(RUN / 'result.json', status)
    hashes = {str(p.relative_to(RUN)): hashlib.sha256(p.read_bytes()).hexdigest() for p in RUN.rglob('*')
              if p.is_file() and not any(part.startswith('.') for part in p.relative_to(RUN).parts)}
    write_new(RUN / 'hashes.json', hashes)
    print(json.dumps(status, ensure_ascii=False), flush=True)
if not status['passed']:
    raise SystemExit(1)
