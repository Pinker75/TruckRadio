"""Original assets, envelopes and silent decoder regression; never starts the real player."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser();parser.add_argument('run',type=Path);args=parser.parse_args()
RUN=args.run.resolve();assert RUN.is_relative_to(ROOT/'lab/stage18-original-audio')
RUN.mkdir(parents=True,exist_ok=False)
SDK=ROOT/'lab/stage1/.tools/dotnet';ART=RUN/'artifacts'
env=os.environ.copy();env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),NUGET_PACKAGES=str(RUN/'.nuget'),DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR',None);env.pop('TRUCKRADIO_STARTUP_ONLY',None)
def command(argv,log):
    with (RUN/log).open('w',encoding='utf-8') as output:
        result=subprocess.run([str(a) for a in argv],cwd=ROOT,env=env,stdout=output,stderr=subprocess.STDOUT,timeout=600,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:print((RUN/log).read_text(encoding='utf-8'));raise SystemExit(result.returncode)
    print('PASS '+log,flush=True)
for project in ['application/TruckRadio.ApplicationChecks','mixer/TruckRadio.MixerChecks','desktop/TruckRadio.DesktopChecks']:
    command([SDK/'dotnet.exe','build',ROOT/'tests'/(project+'.csproj'),'-c','Release','--artifacts-path',ART,'--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal','-p:UseSharedCompilation=false','-nodeReuse:false'],project.split('/')[0]+'-build.log')
command([SDK/'dotnet.exe',ART/'bin/TruckRadio.ApplicationChecks/release/TruckRadio.ApplicationChecks.dll',ROOT,RUN/'application'],'application.log')
mixer=RUN/'mixer';mixer.mkdir();shutil.copyfile(ROOT/'lab/stage4b/upstream-transition-oracle.json',mixer/'upstream-transition-oracle.json')
with (RUN/'server-stderr.log').open('w',encoding='utf-8') as log:
    server=subprocess.Popen([sys.executable,'-X','utf8',str(ROOT/'tests/desktop/auto_format_fixture_server.py'),str(RUN)],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=log,text=True,encoding='utf-8',creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        command([SDK/'dotnet.exe',ART/'bin/TruckRadio.MixerChecks/release/TruckRadio.MixerChecks.dll',ROOT,origin,mixer],'mixer.log')
        command([SDK/'dotnet.exe',ART/'bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll',ROOT,origin,'--original-audio-run',RUN],'original-audio.log')
    finally:server.terminate();server.wait(timeout=10)
counts={'application':json.loads((RUN/'application/application-results.json').read_text())['scenarios'],
        'mixer':json.loads((mixer/'mixer-results.json').read_text())['scenarios'],
        'desktop':len(json.loads((RUN/'original-audio-results.json').read_text())['checks'])}
(RUN/'verification.json').write_text(json.dumps({'passed':True,'counts':counts,'physicalAudio':False,'liveGame':False,'deployed':False},indent=2),encoding='utf-8')
print(json.dumps(counts))
