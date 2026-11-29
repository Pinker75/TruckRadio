"""Run the approved reconnect checks and existing desktop/audio regression on one build."""
import argparse,json,os,subprocess,sys
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser();parser.add_argument('run',type=Path);parser.add_argument('--ui',action='store_true');args=parser.parse_args()
RUN=args.run.resolve();assert RUN.is_relative_to(ROOT/'lab/stage11-game-wait')
SDK=ROOT/'lab/stage1/.tools/dotnet';DLL=RUN/'artifacts/bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll'
env=os.environ.copy();env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),NUGET_PACKAGES=str(RUN/'.nuget'),DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',PYTHONUTF8='1')
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR',None);env.pop('TRUCKRADIO_STARTUP_ONLY',None)
tag='gamewait-'+RUN.name
destination=ROOT/('lab/stage4d-settings' if args.ui else 'lab/stage4c-audio/runs')/tag
if not args.ui:destination=destination/'silent'
destination.mkdir(parents=True,exist_ok=False)
def run(mode,path,origin='http://127.0.0.1:1'):
    path.mkdir(parents=True,exist_ok=True)
    with (path/'checks.log').open('w',encoding='utf8') as log:
        result=subprocess.run([str(SDK/'dotnet.exe'),str(DLL),str(ROOT),origin,mode,str(path)],cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=300,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:print((path/'checks.log').read_text(encoding='utf8'));raise SystemExit(result.returncode)
    print('PASS '+mode,flush=True)
if args.ui:
    from prepare_fixtures import prepare
    prepare(destination)
    server_script=ROOT/'tests/output/fixture_server.py'
else:
    run('--gamewait-run',RUN/'regression')
    run('--stations-run',ROOT/'lab/stage10-signal-stations'/tag/'checks')
    server_script=ROOT/'tests/desktop/auto_format_fixture_server.py'
with (destination/'server-stderr.log').open('w',encoding='utf8') as log:
    server=subprocess.Popen([sys.executable,'-X','utf8',str(server_script),str(destination)],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=log,text=True,encoding='utf8',creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        run('--desktop-run' if args.ui else '--audio-diagnostic-silent',destination,origin)
    finally:server.terminate();server.wait(timeout=10)
(RUN/('ui-result.json' if args.ui else 'regression-result.json')).write_text(json.dumps({'passed':True,'destination':str(destination),'liveGame':False,'physicalAudio':False})+'\n',encoding='utf8')
