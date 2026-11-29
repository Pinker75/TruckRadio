"""Fresh evidence for existing Application/audio/mixer checks; never opens an output device."""
import os,shutil,socket,subprocess,sys
from pathlib import Path
from urllib.parse import urlsplit
ROOT=Path(__file__).resolve().parents[2];LAB=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/'lab/stage4c/regression';SDK=ROOT/'lab/stage1/.tools/dotnet'
if not LAB.resolve().is_relative_to(ROOT/'lab'):raise ValueError('Regression evidence must remain under workspace lab')
if len(sys.argv)>1 and LAB.exists():raise ValueError('Use a fresh regression evidence directory')
LAB.mkdir(parents=True,exist_ok=True)
env=os.environ.copy()
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(LAB/'.cli-home'),APPDATA=str(LAB/'.appdata'),NUGET_PACKAGES=str(LAB/'.nuget'),
    DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')
def run(args,name,timeout=240):
    with (LAB/name).open('w',encoding='utf8') as log:
        result=subprocess.run([str(a) for a in args],cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=timeout)
    if result.returncode:print((LAB/name).read_text(encoding='utf8'));raise SystemExit(result.returncode)
    print('PASS '+name,flush=True)
for directory,project in [('application','Application'),('audio','Audio'),('mixer','Mixer')]:
    run([SDK/'dotnet.exe','build',ROOT/f'tests/{directory}/TruckRadio.{project}Checks.csproj','-c','Release','--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],directory+'-build.log')
run([SDK/'dotnet.exe',ROOT/'tests/application/bin/Release/net10.0/TruckRadio.ApplicationChecks.dll',ROOT,LAB],'application.log')
shutil.copyfile(ROOT/'lab/stage4b/upstream-transition-oracle.json',LAB/'upstream-transition-oracle.json')
with (LAB/'server-stderr.log').open('w',encoding='utf8') as errors:
    server=subprocess.Popen([sys.executable,'-X','utf8',ROOT/'tests/output/fixture_server.py',LAB],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=errors,text=True,encoding='utf8')
    origin=None
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        for directory,project in [('audio','Audio'),('mixer','Mixer')]:
            run([SDK/'dotnet.exe',ROOT/f'tests/{directory}/bin/Release/net10.0-windows/TruckRadio.{project}Checks.dll',ROOT,origin,LAB],directory+'.log')
    finally:
        server.terminate();server.wait(timeout=10)
        if origin:
            with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
