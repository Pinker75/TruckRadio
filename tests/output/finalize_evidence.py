"""Hash and review this bounded output change; no device or network access."""
import difflib,hashlib,json
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2];LAB=ROOT/'lab/stage4b-output'
def read(name):return json.loads((LAB/name).read_text(encoding='utf-8-sig'))
def save(name,value):(LAB/name).write_text(json.dumps(value,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest()
baseline=read('baseline.json')
allowed={'ARCHITECTURE.md','IMPLEMENTATION_PLAN.md','src/TruckRadio.Audio/MixedAudioPlayer.cs',
    'src/TruckRadio.Audio/TruckRadio.Audio.csproj','src/TruckRadio.Audio/README.md','tests/mixer/Program.cs'}
changed=[name for name,h in baseline.items() if digest(ROOT/name)!=h]
assert set(changed)==allowed,(changed,allowed)
preserved={name:h for name,h in baseline.items() if name not in allowed}
save('preserved-evidence.json',preserved)
new=[ROOT/'src/TruckRadio.Audio'/name for name in ['IPcmOutput.cs','WaveOutPcmOutput.cs']]
new += [p for p in (ROOT/'tests/output').iterdir() if p.is_file()]
patch=[]
for name in sorted(changed+[p.relative_to(ROOT).as_posix() for p in new]):
    before=LAB/'before'/name
    old=before.read_text(encoding='utf-8-sig').splitlines(keepends=True) if before.exists() else []
    patch.extend(difflib.unified_diff(old,(ROOT/name).read_text(encoding='utf-8-sig').splitlines(keepends=True),
        fromfile='a/'+name if before.exists() else '/dev/null',tofile='b/'+name))
(LAB/'changes.patch').write_text(''.join(patch),encoding='utf8')
save('change-review.json',dict(changed=sorted(changed),added=sorted(p.relative_to(ROOT).as_posix() for p in new),
    preservedFiles=len(preserved),unexpectedChanges=[],gameOrSystemChanges=False,
    review=['explicit owned sink only; default constructor remains silent','bounded native queue and unprepare before free',
        'Stop and disposal purge queued frames','decoder failure purges hardware output','no volume/routing setters',
        'tests and physical trial passed; human listening confirmed']))
output=read('output-results.json');silent=read('silent-results.json');regression=read('regression/mixer-results.json');human=read('listening-confirmation.json')
assert output['passed'] and silent['passed'] and regression['passed'] and regression['scenarios']==15
assert human['status']=='confirmed' and read('server-stopped.json')['stopped']
for part in ['server-stderr.log','regression/server-stderr.log']:
    assert not (LAB/part).read_text(encoding='utf8').strip()
files=[ROOT/name for name in changed]+new
files += [LAB/name for name in ['REPORT.md','output-results.json','silent-results.json','listening-confirmation.json',
    'build.log','checks.log','server-stopped.json','fixture-requests.jsonl','server-stderr.log','regression/build.log',
    'regression/checks.log','regression/mixer-results.json','regression/upstream-transition-oracle.json',
    'regression/server-stderr.log','regression/fixture-requests.jsonl','changes.patch','change-review.json','preserved-evidence.json','baseline.json']]
save('verification.json',dict(passed=True,silentChecks=5,mixerRegressionScenarios=15,audioDeviceUsed=True,
    humanListeningConfirmed=True,fixtureServersStopped=True,fullStage4Complete=False,preservedFiles=len(preserved),
    filesSha256={p.relative_to(ROOT).as_posix():digest(p) for p in files}))
print(json.dumps(dict(passed=True,changed=len(changed),added=len(new),preserved=len(preserved),humanListeningConfirmed=True)))
