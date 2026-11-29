"""WPF + C# loader checks; real decoder uses a silent test sink, never an audio device."""
import hashlib,json,os,subprocess,sys,socket
from pathlib import Path
from urllib.parse import urlsplit
from prepare_fixtures import prepare
ROOT=Path(__file__).resolve().parents[2];LAB=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/'lab/stage4c';SDK=ROOT/'lab/stage1/.tools/dotnet'
if len(sys.argv)>1:
    assert LAB.is_relative_to(ROOT/'lab/stage4d-settings') and not LAB.exists(),'Use a fresh stage4d evidence folder'
LAB.mkdir(parents=True,exist_ok=True)
env=os.environ.copy()
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(LAB/'.cli-home'),APPDATA=str(LAB/'.appdata'),NUGET_PACKAGES=str(LAB/'.nuget'),
    DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')
def run(args,name,timeout=180):
    with (LAB/name).open('w',encoding='utf8') as log:
        result=subprocess.run([str(a) for a in args],cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=timeout)
    print((LAB/name).read_text(encoding='utf8'))
    if result.returncode:raise SystemExit(result.returncode)

before={str(p.relative_to(ROOT)):hashlib.sha256(p.read_bytes()).hexdigest() for p in (ROOT/'data/catalogs/ets2').rglob('*') if p.is_file()}
prepare(LAB)
if '--skip-build' not in sys.argv:
    run([SDK/'dotnet.exe','build',ROOT/'tests/desktop/TruckRadio.DesktopChecks.csproj','-c','Release','--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],'build.log')
with (LAB/'server-stderr.log').open('w',encoding='utf8') as errors:
    server=subprocess.Popen([sys.executable,'-X','utf8',ROOT/'tests/output/fixture_server.py',LAB],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=errors,text=True,encoding='utf8')
    origin=None
    try:
        origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
        run([SDK/'dotnet.exe',ROOT/'tests/desktop/bin/Release/net10.0-windows/TruckRadio.DesktopChecks.dll',ROOT,origin]+(['--desktop-run',LAB] if len(sys.argv)>1 else []),'checks.log')
    finally:
        server.terminate();server.wait(timeout=10)
        if origin:
            with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
after={str(p.relative_to(ROOT)):hashlib.sha256(p.read_bytes()).hexdigest() for p in (ROOT/'data/catalogs/ets2').rglob('*') if p.is_file()}
assert before==after
(LAB/'catalog-unchanged.json').write_text(json.dumps(dict(passed=True,files=before),indent=2)+'\n',encoding='utf8')
