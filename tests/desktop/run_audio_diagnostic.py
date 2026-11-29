"""Approved audio-error checks and one separately invoked quiet physical trial."""
import argparse
from datetime import datetime,timezone
import json,os,socket,subprocess,sys,uuid
from pathlib import Path
from urllib.parse import urlsplit
ROOT=Path(__file__).resolve().parents[2];SDK=ROOT/'lab/stage1/.tools/dotnet'
parser=argparse.ArgumentParser();mode=parser.add_mutually_exclusive_group();mode.add_argument('--output-run',type=Path);mode.add_argument('--pure-tone-run',type=Path);mode.add_argument('--probe-run',type=Path);mode.add_argument('--station-run',type=Path);mode.add_argument('--auto-format-public',action='store_true');mode.add_argument('--recovery-only',action='store_true');parser.add_argument('--probe-phase',choices=['probe','probe-verified'],default='probe');parser.add_argument('--station-name');parser.add_argument('--skip-build',action='store_true');args=parser.parse_args()
if args.output_run or args.pure_tone_run or args.probe_run or args.station_run:
    RUN=(args.output_run or args.pure_tone_run or args.probe_run or args.station_run).resolve();assert RUN.is_relative_to(ROOT/'lab/stage4c-audio/runs')
    assert json.loads((RUN/'silent/silent-results.json').read_text())['passed']
    MODE='probe' if args.probe_run else 'station' if args.station_run else 'tone' if args.pure_tone_run else 'output'
    if MODE=='station':assert any(p.exists() and json.loads(p.read_text())['passed'] for p in [RUN/'probe/probe-results.json',RUN/'probe-verified/probe-results.json'])
else:
    RUN=ROOT/'lab/stage4c-audio/runs'/(datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ-')+uuid.uuid4().hex[:8])
    RUN.mkdir(parents=True,exist_ok=False);MODE='recovery' if args.recovery_only else 'auto-public' if args.auto_format_public else 'silent'
PHASE=RUN/(args.probe_phase if MODE=='probe' else MODE);PHASE.mkdir(exist_ok=False)
env=os.environ.copy();env.pop('TRUCKRADIO_DIAGNOSTIC_DIR',None);env.pop('TRUCKRADIO_STARTUP_ONLY',None)
env.pop('TRUCKRADIO_TEST_STATION',None)
if args.station_name:env['TRUCKRADIO_TEST_STATION']=args.station_name
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),NUGET_PACKAGES=str(RUN/'.nuget'),
    DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',MSBUILDDISABLENODEREUSE='1',PYTHONUTF8='1')
def write_new(path,value):
    with path.open('x',encoding='utf8') as f:json.dump(value,f,indent=2);f.write('\n')
def run(argv,name,timeout=60):
    with (PHASE/(name+'-stdout.log')).open('xb') as stdout,(PHASE/(name+'-stderr.log')).open('xb') as stderr:
        child=subprocess.Popen([str(a) for a in argv],cwd=ROOT,env=env,stdout=stdout,stderr=stderr,creationflags=subprocess.CREATE_NO_WINDOW)
        write_new(PHASE/(name+'-started.json'),dict(pid=child.pid,at=datetime.now(timezone.utc).isoformat()))
        timed_out=False
        try:code=child.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            timed_out=True;child.kill();code=child.wait(timeout=10)
        write_new(PHASE/(name+'-finished.json'),dict(pid=child.pid,exitCode=code,timedOut=timed_out,at=datetime.now(timezone.utc).isoformat()))
    if code or timed_out:
        print((PHASE/(name+'-stdout.log')).read_text(encoding='utf8',errors='replace'))
        print((PHASE/(name+'-stderr.log')).read_text(encoding='utf8',errors='replace'))
        raise SystemExit(code or 1)
    print('PASS '+name,flush=True)
print('Evidence: '+str(RUN),flush=True)
if MODE in ('silent','auto-public','recovery') and not args.skip_build:
    run([SDK/'dotnet.exe','build',ROOT/'tests/desktop/TruckRadio.DesktopChecks.csproj','-c','Release','--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal',
        '-p:UseSharedCompilation=false','-nodeReuse:false'],'build')
with (PHASE/'server-stderr.log').open('xb') as stderr:
    server=subprocess.Popen([sys.executable,'-X','utf8',ROOT/('tests/desktop/auto_format_fixture_server.py' if MODE in ('silent','recovery') else 'tests/output/fixture_server.py'),PHASE],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=stderr,
        text=True,encoding='utf8',creationflags=subprocess.CREATE_NO_WINDOW)
    origin=None
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        run([SDK/'dotnet.exe',ROOT/'tests/desktop/bin/Release/net10.0-windows/TruckRadio.DesktopChecks.dll',ROOT,origin,'--audio-diagnostic-'+MODE,PHASE],'checks',timeout=180)
        if MODE=='silent':
            for step in ('write','read'):
                run([SDK/'dotnet.exe',ROOT/'tests/desktop/bin/Release/net10.0-windows/TruckRadio.DesktopChecks.dll',ROOT,origin,'--audio-diagnostic-settings-'+step,PHASE],'settings-'+step)
    finally:
        server.terminate();server.wait(timeout=10)
        if origin:
            with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
write_new(PHASE/'runner-result.json',dict(passed=True,audioDeviceUsed=MODE in ('output','tone','station'),fixtureStopped=True,publicStreams=MODE in ('probe','station','auto-public')))
