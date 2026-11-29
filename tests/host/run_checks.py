"""Exercise the single public laboratory entry with real immutable catalog packages."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
LAB = ROOT / 'lab/stage3d'
SDK = ROOT / 'lab/stage1/.tools/dotnet'
ENTRY = ROOT / 'tools/lab-host/truckradio_lab.py'
CATALOG = ROOT / 'data/catalogs/ets2'
LAB.mkdir(parents=True, exist_ok=True)
fixtures = LAB / 'fixtures'
fixtures.mkdir(exist_ok=True)
env = os.environ.copy()
env.update(DOTNET_ROOT=str(SDK), DOTNET_CLI_HOME=str(LAB / '.cli-home'), PYTHONUTF8='1',
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
           APPDATA=str(LAB / '.appdata'), NUGET_PACKAGES=str(LAB / '.nuget'))

def run(command, log):
    with (LAB / log).open('w', encoding='utf8') as f:
        result = subprocess.run([str(a) for a in command], cwd=ROOT, env=env, stdout=f, stderr=subprocess.STDOUT)
    if result.returncode:
        print((LAB / log).read_text(encoding='utf8'))
        raise SystemExit(result.returncode)

run([SDK / 'dotnet.exe', 'build', ROOT / 'src/TruckRadio.LabHost/TruckRadio.LabHost.csproj', '-c','Release',
     '--configfile',ROOT / 'tests/geography/NuGet.Config','-v','minimal'],'build.log')

sys.path.insert(0,str(ROOT / 'tools/catalog-import'))
from catalog_import import encoded, digest
pointer = json.loads((CATALOG / 'current.json').read_text(encoding='utf8'))
original = CATALOG / 'snapshots' / pointer['snapshot']
catalog = json.loads((original / 'catalog.json').read_text(encoding='utf8'))
city = next(c for c in catalog['cities'] if c['arrayId']=='ets2:array:cities_fr')
playable = {s['id'] for s in catalog['stations'] if s['playableCandidate']}
station = next(l['stationId'] for l in catalog['regionStations'] if l['regionId']==city['regionId'] and l['stationId'] in playable)
checks = []

def check(name, commands=None, profile='ets2:profile:dlc', arrays=None, directory=CATALOG, expected=None, favorites=None):
    args=[sys.executable,'-X','utf8',str(ENTRY),'--catalog',str(directory)]
    if profile is not None:args+=['--profile',profile]
    if arrays is None:arrays=['ets2:array:cities_fr']
    for a in arrays:args+=['--array',a]
    if commands is not None:
        command_file=fixtures/(name+'-commands.json');command_file.write_text(json.dumps(commands),encoding='utf8');args+=['--commands',str(command_file)]
    if favorites is not None:
        favorite_file=fixtures/(name+'-favorites.json');favorite_file.write_text(json.dumps(favorites),encoding='utf8');args+=['--favorites',str(favorite_file)]
    result=subprocess.run(args,cwd=ROOT,env=env,capture_output=True,encoding='utf8',timeout=60)
    assert not result.stderr,(name,result.stderr)
    data=json.loads(result.stdout)
    assert result.returncode==(2 if expected else 0),(name,result.stdout)
    assert data['started']==(expected is None),name
    if expected:assert data['diagnostics'][0]['code']==expected,(name,data)
    else:assert data['laboratory'] and not data['actualAudio'] and not data['liveGame'],name
    (LAB/(name+'.json')).write_text(json.dumps(data,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
    checks.append(dict(name=name,passed=True))
    print('PASS',name)
    return data

def command(kind, at=0, **kwargs):return dict(kind=kind,atMs=at,**kwargs)
def frame(at,x=None,z=None,**kwargs):return command('frame',at,x=city['x'] if x is None else x,z=city['z'] if z is None else z,**kwargs)
def actions(data):return [a for row in data['trace'] for a in row['actions']]
def last(data):return data['trace'][-1]['state']
def codes(row):return {d['code'] for d in row['diagnostics']}

for profile in ['ets2:profile:dlc','ets2:profile:quper-260']:
    name='profile-'+profile.rsplit(':',1)[-1]
    startup=check(name,profile=profile)
    assert last(startup)['mode']=='Manual' and last(startup)['connection']=='Disconnected' and not actions(startup)
    assert startup['arrayIds']==['ets2:array:cities_fr'] and startup['geographyVerification']=='unverified'
    assert 'FavoritesEmpty' in codes(startup['trace'][0]) and startup['approximateAutoAllowed']
    auto=check(name+'-auto',[command('auto'),command('play'),frame(250),frame(500),frame(750)],profile=profile)
    assert last(auto)['connection']=='Driving' and last(auto)['regionId']==city['regionId'] and last(auto)['q']==0
    assert len([a for a in actions(auto) if a['kind']=='Play'])==1
check('explicit-profile-required',profile=None,expected='ProfileRequired')
check('ats-profile-rejected',profile='ats',expected='ProfileRequired')
check('explicit-arrays-required',arrays=[],expected='ArraySelectionRequired')
check('repeated-array-rejected',arrays=['ets2:array:cities_fr']*2,expected='ArraySelectionRequired')
check('unknown-array-rejected',arrays=['unknown'],expected='ProfileSelectionInvalid')

missing=fixtures/'missing';missing.mkdir(exist_ok=True)
check('catalog-missing',directory=missing,expected='CatalogMissing')

def package(name, mutate, rehash=False):
    target=fixtures/name;target.mkdir(exist_ok=True)
    snapshot=target/'snapshots'/pointer['snapshot'];snapshot.mkdir(parents=True,exist_ok=True)
    (target/'current.json').write_bytes((CATALOG/'current.json').read_bytes())
    for file in ['catalog.json','identity-ledger.json','import-report.json','manifest.json']:
        shutil.copyfile(original/file,snapshot/file)
    mutate(target,snapshot)
    if rehash:
        hashes={name:hashlib.sha256((snapshot/name).read_bytes()).hexdigest() for name in ['catalog.json','identity-ledger.json','import-report.json']}
        (snapshot/'manifest.json').write_bytes(encoded(dict(schemaVersion=1,sha256=hashes)))
        new=digest(hashes);new_snapshot=snapshot.parent/new;new_snapshot.mkdir(exist_ok=True)
        for name in ['catalog.json','identity-ledger.json','import-report.json','manifest.json']:
            (new_snapshot/name).write_bytes((snapshot/name).read_bytes())
        (target/'current.json').write_bytes(encoded(dict(schemaVersion=1,snapshot=new)))
    return target

bad=package('hash-corrupt',lambda _,s:(s/'catalog.json').write_bytes((s/'catalog.json').read_bytes()+b'\n'))
check('hash-corrupt-rejected',directory=bad,expected='CatalogInvalid')
bad=package('manifest-corrupt',lambda _,s:(s/'manifest.json').write_text('{}',encoding='utf8'))
check('manifest-corrupt-rejected',directory=bad,expected='CatalogInvalid')
bad=package('missing-member',lambda _,s:(s/'identity-ledger.json').unlink())
check('member-missing-rejected',directory=bad,expected='CatalogInvalid')
bad=package('pointer-traversal',lambda t,_:(t/'current.json').write_text('{"schemaVersion":1,"snapshot":"../../outside"}',encoding='utf8'))
check('pointer-traversal-rejected',directory=bad,expected='CatalogInvalid')
bad=package('duplicate-json',lambda t,_:(t/'current.json').write_text('{"schemaVersion":1,"schemaVersion":1,"snapshot":"'+pointer['snapshot']+'"}',encoding='utf8'))
check('duplicate-json-rejected',directory=bad,expected='CatalogInvalid')
def semantic(_,s):
    value=json.loads((s/'catalog.json').read_text(encoding='utf8'));value['cities'][0]['regionId']='nonexistent'
    (s/'catalog.json').write_bytes(encoded(value))
bad=package('valid-hashes-bad-semantics',semantic,rehash=True)
check('semantic-corruption-rejected',directory=bad,expected='CatalogInvalid')
def ledger(_,s):
    (s/'identity-ledger.json').write_text('{}',encoding='utf8')
bad=package('valid-hashes-bad-ledger',ledger,rehash=True)
check('ledger-corruption-rejected',directory=bad,expected='CatalogInvalid')

fav=check('favorite-selection',[command('auto'),command('play'),frame(250),frame(500),frame(750)],favorites={city['regionId']:station})
assert last(fav)['stationId']==station and 'FavoritesEmpty' not in codes(fav['trace'][0])
check('favorite-invalid',favorites={city['regionId']:'unknown'},expected='FavoritesInvalid')
empty=check('empty-favorites',[command('favorites'),command('manual',stationId=station),command('audio-playing'),command('favorites',10)])
assert last(empty)['playback']=='Playing' and last(empty)['stationId']==station and 'FavoritesEmpty' in codes(empty['trace'][-1])
unknown=check('unknown-city-fallback',[command('auto'),command('play'),frame(250,10000000,10000000),frame(500,10000000,10000000),frame(750,10000000,10000000)])
assert last(unknown)['connection']=='Driving' and last(unknown)['regionId'] is not None and last(unknown)['q']>1
assert any(a['kind']=='Play' for a in actions(unknown))

commands=[command('manual',stationId=station)]
now=0
for i in range(4):
    commands.append(command('audio-failed',now));now+=1000;commands.append(command('tick',now))
    commands.append(command('audio-failed',now));now+=2000;commands.append(command('tick',now))
    commands.append(command('audio-failed',now))
commands += [frame(now+250),frame(now+500),frame(now+750),command('tick',now+60000)]
failed=check('all-streams-failed',commands)
assert last(failed)['playback']=='AllStreamsFailed' and 'AllStreamsFailed' in codes(failed['trace'][-1])
assert len([a for a in actions(failed) if a['kind']=='Play'])<=12
terminal=next(i for i,row in enumerate(failed['trace']) if row['state']['playback']=='AllStreamsFailed')
assert not any(a['kind']=='Play' for row in failed['trace'][terminal+1:] for a in row['actions'])
retry=check('all-streams-failed-explicit-retry',commands+[command('play',now+300001)])
assert last(retry)['playback']=='Buffering'
auto_commands=[command('auto'),command('play'),frame(250),frame(500),frame(750)]
now=750
for i in range(4):
    auto_commands += [frame(now),command('audio-failed',now)]
    now+=1000;auto_commands += [frame(now),command('tick',now),command('audio-failed',now)]
    now+=2000;auto_commands += [frame(now),command('tick',now),command('audio-failed',now)]
auto_commands += [frame(now+250),frame(now+500),frame(now+750),command('tick',now+60000)]
auto_failed=check('auto-all-streams-failed',auto_commands)
assert last(auto_failed)['mode']=='Auto' and last(auto_failed)['playback']=='AllStreamsFailed'
terminal=next(i for i,row in enumerate(auto_failed['trace']) if row['state']['playback']=='AllStreamsFailed')
assert not any(a['kind']=='Play' for row in auto_failed['trace'][terminal+1:] for a in row['actions'])
stopped=check('stop-never-restarts',[command('manual',stationId=station),command('audio-failed'),command('stop'),command('tick',5000)])
assert last(stopped)['playback']=='Stopped' and len([a for a in actions(stopped) if a['kind']=='Play'])==1
unavailable=check('unknown-station',[command('manual',stationId='unknown')])
assert 'StationUnavailable' in codes(unavailable['trace'][-1])
check('bad-command',[command('bogus')],expected='CommandInvalid')
check('negative-time',[command('tick',-1)],expected='CommandInvalid')
check('time-regression',[command('tick',2),command('tick',1)],expected='CommandInvalid')
check('overflow-coordinate',[frame(0,1e300,0)],expected='CommandInvalid')

# The validated object is an in-memory capture: changing the source after preparation
# cannot substitute unvalidated bytes in the C# worker.
spec=importlib.util.spec_from_file_location('lab_entry',ENTRY);entry=importlib.util.module_from_spec(spec);spec.loader.exec_module(entry)
copy=package('post-validation-source-change',lambda *_:None)
request=entry.prepare_request(copy,'ets2:profile:dlc',['ets2:array:cities_fr'],[],{},LAB)
(copy/'snapshots'/pointer['snapshot']/'catalog.json').write_text('{}',encoding='utf8')
assert request['catalog']['cities'] and request['catalog']['game']=='ets2'
frozen=subprocess.run([str(SDK/'dotnet.exe'),str(ROOT/'src/TruckRadio.LabHost/bin/Release/net10.0/TruckRadio.LabHost.dll')],
    input=json.dumps(request),capture_output=True,encoding='utf8',env=env,timeout=60)
assert frozen.returncode==0 and json.loads(frozen.stdout)['started']
checks.append(dict(name='verified-capture-not-reopened',passed=True))

run([SDK/'dotnet.exe','build',ROOT/'tests/application/TruckRadio.ApplicationChecks.csproj','-c','Release',
     '--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal'],'application-build.log')
run([SDK/'dotnet.exe',ROOT/'tests/application/bin/Release/net10.0/TruckRadio.ApplicationChecks.dll',ROOT,LAB/'application'],'application-checks.log')
env['TRUCKRADIO_GEOGRAPHY_LAB']='lab/stage3d/geography'
run([sys.executable,'-X','utf8',ROOT/'tests/geography/run_checks.py'],'geography-checks.log')
run([sys.executable,'-X','utf8','-m','unittest','discover','-s','tests/catalogs','-p','test_import.py','-v'],'catalog-tests.log')
run([sys.executable,'-X','utf8',ROOT/'tools/catalog-import/catalog_import.py','--verify'],'catalog-verify.log')
baseline=json.loads((LAB/'baseline.json').read_text(encoding='utf-8-sig'))
preserved={name:value for name,value in baseline.items() if name.startswith(('lab/stage2','lab/stage3a/','lab/stage3b/','lab/stage3c/',
    'src/TruckRadio.Domain/','src/TruckRadio.Application/','src/TruckRadio.Telemetry/','src/TruckRadio.TelemetryBridge/','data/catalogs/ets2/','tools/catalog-import/'))}
assert all(hashlib.sha256((ROOT/name).read_bytes()).hexdigest()==digest for name,digest in preserved.items())
(LAB/'preserved-evidence.json').write_text(json.dumps(preserved,indent=2)+'\n',encoding='utf8')
result=dict(passed=True,scenarios=len(checks),checks=checks,actualAudio=False,liveGame=False,productionPackage=False)
(LAB/'host-results.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf8')
files=[p for base in ['src/TruckRadio.LabHost','tools/lab-host','tests/host'] for p in (ROOT/base).rglob('*')
       if p.is_file() and not set(p.parts).intersection({'obj','bin','__pycache__'})]
files += list(LAB.glob('*.json'))+[LAB/'build.log',LAB/'application-checks.log',LAB/'geography/verification.json',LAB/'catalog-tests.log',LAB/'catalog-verify.log']
files=[p for p in files if p.name not in {'verification.json','baseline.json','change-review.json'}]
manifest=dict(passed=True,scenarios=len(checks),preservedFiles=len(preserved),actualAudio=False,liveGame=False,
    filesSha256={p.relative_to(ROOT).as_posix():hashlib.sha256(p.read_bytes()).hexdigest() for p in files})
(LAB/'verification.json').write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf8')
print(json.dumps({k:v for k,v in manifest.items() if k!='filesSha256'}))
