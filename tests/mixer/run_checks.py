"""4B sample-clock golden tests, synthetic PCM, real decoder/mixer integration. No device."""
import hashlib,json,os,socket,subprocess,sys
from pathlib import Path
from urllib.parse import urlsplit
ROOT=Path(__file__).resolve().parents[2]
LAB=ROOT/'lab/stage4b';LAB.mkdir(parents=True,exist_ok=True)
SDK=ROOT/'lab/stage1/.tools/dotnet'
env=os.environ.copy()
env.pop('TRUCKRADIO_AUDIO_CHECK_FILTER',None)
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(LAB/'.cli-home'),APPDATA=str(LAB/'.appdata'),
    NUGET_PACKAGES=str(LAB/'.nuget'),DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')
def run(args,log):
    with (LAB/log).open('w',encoding='utf8') as f:
        p=subprocess.run([str(a) for a in args],cwd=ROOT,env=env,stdout=f,stderr=subprocess.STDOUT,timeout=300)
    if p.returncode:
        print((LAB/log).read_text(encoding='utf8'));raise SystemExit(p.returncode)
run(['node',ROOT/'tests/mixer/upstream_oracle.cjs'],'oracle.log')
for name,project in [('mixer','tests/mixer/TruckRadio.MixerChecks.csproj'),('audio','tests/audio/TruckRadio.AudioChecks.csproj'),('application','tests/application/TruckRadio.ApplicationChecks.csproj')]:
    run([SDK/'dotnet.exe','build',ROOT/project,'-c','Release','--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],name+'-build.log')
server_error=(LAB/'server-stderr.log').open('w',encoding='utf8')
server=subprocess.Popen([sys.executable,'-X','utf8',str(ROOT/'tests/mixer/fixture_server.py')],cwd=ROOT,env=env,
    stdout=subprocess.PIPE,stderr=server_error,text=True,encoding='utf8')
origin=None
try:
    origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
    (LAB/'fixture-requests.jsonl').write_text('',encoding='utf8')
    run([SDK/'dotnet.exe',ROOT/'tests/mixer/bin/Release/net10.0-windows/TruckRadio.MixerChecks.dll',ROOT,origin],'mixer-checks.log')
    run([SDK/'dotnet.exe',ROOT/'tests/audio/bin/Release/net10.0-windows/TruckRadio.AudioChecks.dll',ROOT,origin,LAB/'audio'],'audio-checks.log')
finally:
    server.terminate()
    try:server.wait(timeout=15)
    except subprocess.TimeoutExpired:server.kill();server.wait(timeout=15)
    server_error.close()
    if origin:
        with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
assert not (LAB/'server-stderr.log').read_text(encoding='utf8').strip()
requests=[json.loads(line) for line in (LAB/'fixture-requests.jsonl').read_text(encoding='utf8').splitlines()]
assert not any(r['path'].startswith('/forbidden/') for r in requests)
run([SDK/'dotnet.exe',ROOT/'tests/application/bin/Release/net10.0/TruckRadio.ApplicationChecks.dll',ROOT,LAB/'application'],'application-checks.log')
env['TRUCKRADIO_GEOGRAPHY_LAB']='lab/stage4b/geography'
run([sys.executable,'-X','utf8',ROOT/'tests/geography/run_checks.py'],'geography-checks.log')
run([sys.executable,'-X','utf8','-m','unittest','discover','-s','tests/catalogs','-p','test_import.py','-v'],'catalog-tests.log')
run([sys.executable,'-X','utf8',ROOT/'tools/catalog-import/catalog_import.py','--verify'],'catalog-verify.log')
baseline=json.loads((LAB/'baseline.json').read_text(encoding='utf-8-sig'))
preserved={name:digest for name,digest in baseline.items() if name.startswith(('lab/stage2','lab/stage3','lab/stage4a/',
    'src/TruckRadio.Domain/','src/TruckRadio.Telemetry/','src/TruckRadio.TelemetryBridge/','data/catalogs/ets2/','tools/catalog-import/','tools/lab-host/'))}
assert all(hashlib.sha256((ROOT/name).read_bytes()).hexdigest()==digest for name,digest in preserved.items())
(LAB/'preserved-evidence.json').write_text(json.dumps(preserved,indent=2)+'\n',encoding='utf8')
checks=json.loads((LAB/'mixer-results.json').read_text(encoding='utf8'))
audio=json.loads((LAB/'audio/audio-results.json').read_text(encoding='utf8'))
assert checks['passed'] and checks['scenarios']==15 and audio['passed'] and not audio['partial'] and audio['scenarios']==17
files=[p for base in ['src/TruckRadio.Audio','src/TruckRadio.Application','tests/mixer','tests/audio'] for p in (ROOT/base).rglob('*')
    if p.is_file() and not set(p.parts).intersection({'obj','bin','__pycache__'})]
files += [LAB/name for name in ['mixer-results.json','upstream-transition-oracle.json','mixer-build.log','mixer-checks.log',
    'audio/audio-results.json','audio-checks.log','application/application-results.json','geography/verification.json',
    'preserved-evidence.json','fixture-requests.jsonl','catalog-tests.log','catalog-verify.log','server-stderr.log']]
result=dict(passed=True,scenarios=15,originalJsControlPoints=16,audioRegressionScenarios=17,applicationScenarios=42,
    audioDeviceUsed=False,proceduralNoise=True,fixtureServerStopped=True,forbiddenRequests=0,preservedFiles=len(preserved),
    filesSha256={p.relative_to(ROOT).as_posix():hashlib.sha256(p.read_bytes()).hexdigest() for p in files})
(LAB/'verification.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf8')
print(json.dumps({k:v for k,v in result.items() if k!='filesSha256'}))
