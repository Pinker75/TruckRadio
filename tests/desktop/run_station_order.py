"""Isolated station-order, pinning, availability and flicker checks; no sound or game."""
import argparse
import json
import os
from pathlib import Path
import subprocess

ROOT=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser();parser.add_argument('run',type=Path);args=parser.parse_args()
RUN=args.run.resolve();assert RUN.is_relative_to(ROOT/'lab/stage17-station-order')
RUN.mkdir(parents=True,exist_ok=False)
SDK=ROOT/'lab/stage1/.tools/dotnet';ART=RUN/'artifacts'
env=os.environ.copy();env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),NUGET_PACKAGES=str(RUN/'.nuget'),DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1')
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR',None);env.pop('TRUCKRADIO_STARTUP_ONLY',None)
def command(argv,log):
    with (RUN/log).open('w',encoding='utf-8') as output:
        result=subprocess.run([str(a) for a in argv],cwd=ROOT,env=env,stdout=output,stderr=subprocess.STDOUT,timeout=180,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:print((RUN/log).read_text(encoding='utf-8'));raise SystemExit(result.returncode)
    print('PASS '+log,flush=True)
command([SDK/'dotnet.exe','build',ROOT/'tests/desktop/TruckRadio.DesktopChecks.csproj','-c','Release','--artifacts-path',ART,'--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal','-p:UseSharedCompilation=false','-nodeReuse:false'],'build.log')
command([SDK/'dotnet.exe',ART/'bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll',ROOT,'http://127.0.0.1:1','--station-order-run',RUN],'checks.log')
result=json.loads((RUN/'station-order-results.json').read_text(encoding='utf-8'))
(RUN/'verification.json').write_text(json.dumps({'passed':result['passed'],'checks':len(result['checks']),'physicalAudio':False,'liveGame':False,'deployed':False}),encoding='utf-8')
print('Checks:',len(result['checks']))
