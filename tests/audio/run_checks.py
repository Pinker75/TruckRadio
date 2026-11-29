"""4A real decoder, controlled HTTP fixtures; existing dependencies only."""
import hashlib,json,os,socket,subprocess,sys
from pathlib import Path
from urllib.parse import urlsplit

ROOT=Path(__file__).resolve().parents[2]
LAB=ROOT/'lab/stage4a'
SDK=ROOT/'lab/stage1/.tools/dotnet'
LAB.mkdir(parents=True,exist_ok=True)
env=os.environ.copy()
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(LAB/'.cli-home'),APPDATA=str(LAB/'.appdata'),
    NUGET_PACKAGES=str(LAB/'.nuget'),DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')

def run(args,log):
    with (LAB/log).open('w',encoding='utf8') as f:
        p=subprocess.run([str(a) for a in args],cwd=ROOT,env=env,stdout=f,stderr=subprocess.STDOUT,timeout=300)
    if p.returncode:
        print((LAB/log).read_text(encoding='utf8'));raise SystemExit(p.returncode)

run([SDK/'dotnet.exe','build',ROOT/'tests/audio/TruckRadio.AudioChecks.csproj','-c','Release',
    '--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],'build.log')
server_error=(LAB/'server-stderr.log').open('w',encoding='utf8')
server=subprocess.Popen([sys.executable,'-X','utf8',str(ROOT/'tests/audio/fixture_server.py')],
    cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=server_error,text=True,encoding='utf8')
origin=None
try:
    origin=server.stdout.readline().strip()
    assert origin.startswith('http://127.0.0.1:')
    (LAB/'fixture-requests.jsonl').write_text('',encoding='utf8')
    run([SDK/'dotnet.exe',ROOT/'tests/audio/bin/Release/net10.0-windows/TruckRadio.AudioChecks.dll',ROOT,origin],'checks.log')
finally:
    server.terminate()
    try:server.wait(timeout=15)
    except subprocess.TimeoutExpired:server.kill();server.wait(timeout=15)
    server_error.close()
    if origin:
        with socket.socket() as probe:
            assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0,'Fixture server still listening'
requests=[json.loads(line) for line in (LAB/'fixture-requests.jsonl').read_text(encoding='utf8').splitlines()]
assert not any(r['path'].startswith('/forbidden/') for r in requests)
assert not (LAB/'server-stderr.log').read_text(encoding='utf8').strip()
if env.get('TRUCKRADIO_AUDIO_CHECK_FILTER'):
    print('Partial audio check only; full verification is not issued.')
    raise SystemExit(0)
run([SDK/'dotnet.exe','build',ROOT/'tests/application/TruckRadio.ApplicationChecks.csproj','-c','Release',
    '--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],'application-build.log')
run([SDK/'dotnet.exe',ROOT/'tests/application/bin/Release/net10.0/TruckRadio.ApplicationChecks.dll',ROOT,LAB/'application'],'application-checks.log')
env['TRUCKRADIO_GEOGRAPHY_LAB']='lab/stage4a/geography'
run([sys.executable,'-X','utf8',ROOT/'tests/geography/run_checks.py'],'geography-checks.log')
run([sys.executable,'-X','utf8','-m','unittest','discover','-s','tests/catalogs','-p','test_import.py','-v'],'catalog-tests.log')
run([sys.executable,'-X','utf8',ROOT/'tools/catalog-import/catalog_import.py','--verify'],'catalog-verify.log')
baseline=json.loads((LAB/'baseline.json').read_text(encoding='utf-8-sig'))
preserved={name:digest for name,digest in baseline.items() if name.startswith(('lab/stage2','lab/stage3',
    'src/TruckRadio.Domain/','src/TruckRadio.Application/','src/TruckRadio.Telemetry/','src/TruckRadio.TelemetryBridge/',
    'src/TruckRadio.LabHost/','data/catalogs/ets2/','tools/catalog-import/','tools/lab-host/'))}
assert all(hashlib.sha256((ROOT/name).read_bytes()).hexdigest()==digest for name,digest in preserved.items())
(LAB/'preserved-evidence.json').write_text(json.dumps(preserved,indent=2)+'\n',encoding='utf8')
checks=json.loads((LAB/'audio-results.json').read_text(encoding='utf8'))
assert checks['passed'] and not checks['partial'] and checks['scenarios']==17
files=[p for base in ['src/TruckRadio.Audio','tests/audio'] for p in (ROOT/base).rglob('*')
    if p.is_file() and not set(p.parts).intersection({'obj','bin','__pycache__'})]
files += [LAB/name for name in ['audio-results.json','build.log','checks.log','fixture-requests.jsonl','server-stderr.log',
    'preserved-evidence.json','application/application-results.json','geography/verification.json','catalog-tests.log','catalog-verify.log']]
result=dict(passed=True,scenarios=checks['scenarios'],realDecodedPcm=True,audioDeviceUsed=False,liveGame=False,
    fixtureServerStopped=True,forbiddenRequests=0,preservedFiles=len(preserved),
    filesSha256={p.relative_to(ROOT).as_posix():hashlib.sha256(p.read_bytes()).hexdigest() for p in files})
(LAB/'verification.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf8')
print(json.dumps({k:v for k,v in result.items() if k!='filesSha256'}))
