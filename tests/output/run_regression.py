"""Silent mixer regression with new evidence; does not open any output device."""
import os,shutil,socket,subprocess,sys
from pathlib import Path
from urllib.parse import urlsplit
ROOT=Path(__file__).resolve().parents[2]
LAB=ROOT/'lab/stage4b-output/regression';LAB.mkdir(parents=True,exist_ok=True)
SDK=ROOT/'lab/stage1/.tools/dotnet'
env=os.environ.copy()
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(LAB/'.cli-home'),APPDATA=str(LAB/'.appdata'),
    NUGET_PACKAGES=str(LAB/'.nuget'),DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')
def run(args,name):
    with (LAB/name).open('w',encoding='utf8') as log:
        result=subprocess.run([str(a) for a in args],cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=120)
    print((LAB/name).read_text(encoding='utf8'))
    if result.returncode:raise SystemExit(result.returncode)
shutil.copyfile(ROOT/'lab/stage4b/upstream-transition-oracle.json',LAB/'upstream-transition-oracle.json')
run([SDK/'dotnet.exe','build',ROOT/'tests/mixer/TruckRadio.MixerChecks.csproj','-c','Release',
    '--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],'build.log')
with (LAB/'server-stderr.log').open('w',encoding='utf8') as errors:
    server=subprocess.Popen([sys.executable,'-X','utf8',ROOT/'tests/output/fixture_server.py',LAB],cwd=ROOT,env=env,
        stdout=subprocess.PIPE,stderr=errors,text=True,encoding='utf8')
    origin=None
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        run([SDK/'dotnet.exe',ROOT/'tests/mixer/bin/Release/net10.0-windows/TruckRadio.MixerChecks.dll',ROOT,origin,LAB],'checks.log')
    finally:
        server.terminate();server.wait(timeout=10)
        if origin:
            with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
