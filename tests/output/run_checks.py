"""Explicitly authorized quiet physical trial. Never run as an unattended regression."""
import json,os,socket,subprocess,sys
from pathlib import Path
from urllib.parse import urlsplit
ROOT=Path(__file__).resolve().parents[2]
LAB=ROOT/'lab/stage4b-output'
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
run([SDK/'dotnet.exe','build',ROOT/'tests/output/TruckRadio.OutputChecks.csproj','-c','Release',
    '--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],'build.log')
errors=(LAB/'server-stderr.log').open('w',encoding='utf8')
server=subprocess.Popen([sys.executable,'-X','utf8',ROOT/'tests/output/fixture_server.py'],cwd=ROOT,env=env,
    stdout=subprocess.PIPE,stderr=errors,text=True,encoding='utf8')
origin=None
try:
    origin=server.stdout.readline().strip()
    assert origin.startswith('http://127.0.0.1:')
    (LAB/'fixture-requests.jsonl').write_text('',encoding='utf8')
    run([SDK/'dotnet.exe',ROOT/'tests/output/bin/Release/net10.0-windows/TruckRadio.OutputChecks.dll',ROOT,origin],'checks.log')
finally:
    server.terminate()
    try:server.wait(timeout=10)
    except subprocess.TimeoutExpired:server.kill();server.wait(timeout=10)
    errors.close()
    if origin:
        with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
    (LAB/'server-stopped.json').write_text(json.dumps(dict(stopped=server.poll() is not None)),encoding='utf8')
