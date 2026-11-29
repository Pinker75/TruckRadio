"""Auto selection and existing headless playback regression; no GUI or physical sound."""
import argparse,json,os,shutil,subprocess,sys
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser();parser.add_argument('run',type=Path);parser.add_argument('--attempt',type=int,default=1);args=parser.parse_args()
RUN=args.run.resolve();assert RUN.is_relative_to(ROOT/'lab/stage14-auto-selection')
SDK=ROOT/'lab/stage1/.tools/dotnet';ART=RUN/'artifacts';DLL=ART/'bin/TruckRadio.DesktopChecks/release/TruckRadio.DesktopChecks.dll'
env=os.environ.copy();env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),NUGET_PACKAGES=str(RUN/'.nuget'),DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',PYTHONUTF8='1')
env.pop('TRUCKRADIO_DIAGNOSTIC_DIR',None);env.pop('TRUCKRADIO_STARTUP_ONLY',None)
assert 1<=args.attempt<=20
suffix='' if args.attempt==1 else '-'+str(args.attempt)
tag='selection-'+RUN.name+suffix;validation=RUN/('validation'+suffix);validation.mkdir(exist_ok=False)
def command(argv,log):
    log.parent.mkdir(parents=True,exist_ok=True)
    with log.open('w',encoding='utf8') as output:
        result=subprocess.run([str(a) for a in argv],cwd=ROOT,env=env,stdout=output,stderr=subprocess.STDOUT,timeout=300,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:print(log.read_text(encoding='utf8'));raise SystemExit(result.returncode)
    print('PASS '+log.name,flush=True)
def harness(mode,path,origin='http://127.0.0.1:1'):
    path.mkdir(parents=True,exist_ok=False);command([SDK/'dotnet.exe',DLL,ROOT,origin,mode,path],path/'checks.log')
command([SDK/'dotnet.exe','build',ROOT/'tests/mixer/TruckRadio.MixerChecks.csproj','-c','Release','--artifacts-path',ART,'--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal','-p:UseSharedCompilation=false','-nodeReuse:false'],validation/'mixer-build.log')
command([SDK/'dotnet.exe',ART/'bin/TruckRadio.ApplicationChecks/release/TruckRadio.ApplicationChecks.dll',ROOT,validation/'application'],validation/'application.log')
harness('--noise-flicker-run',ROOT/'lab/stage13-noise-flicker'/tag/'checks')
harness('--japan-run',ROOT/'lab/stage12-japan-correction'/tag/'checks')
harness('--gamewait-run',ROOT/'lab/stage11-game-wait'/tag/'checks')
harness('--stations-run',ROOT/'lab/stage10-signal-stations'/tag/'checks')
harness('--geography-run',ROOT/'lab/stage7-geography'/tag/'checks')
destination=ROOT/'lab/stage4c-audio/runs'/tag/'silent';destination.mkdir(parents=True,exist_ok=False)
mixer=validation/'mixer';mixer.mkdir();shutil.copyfile(ROOT/'lab/stage4b/upstream-transition-oracle.json',mixer/'upstream-transition-oracle.json')
with (destination/'server-stderr.log').open('w',encoding='utf8') as log:
    server=subprocess.Popen([sys.executable,'-X','utf8',str(ROOT/'tests/desktop/auto_format_fixture_server.py'),str(destination)],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=log,text=True,encoding='utf8',creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        command([SDK/'dotnet.exe',ART/'bin/TruckRadio.MixerChecks/release/TruckRadio.MixerChecks.dll',ROOT,origin,mixer],mixer/'checks.log')
        command([SDK/'dotnet.exe',DLL,ROOT,origin,'--audio-diagnostic-silent',destination],destination/'checks.log')
    finally:server.terminate();server.wait(timeout=10)
(RUN/'regression-result.json').write_text(json.dumps({'passed':True,'destination':str(destination),'visibleWindows':False,'physicalAudio':False,'playerLaunched':False,'deployed':False})+'\n',encoding='utf8')
