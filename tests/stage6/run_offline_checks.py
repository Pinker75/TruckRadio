"""Stage 6 source isolation. Own Lab mappings only; never accesses a real game or audio device."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import uuid

ROOT=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser();parser.add_argument('name');parser.add_argument('--resume-desktop',action='store_true');args=parser.parse_args()
RUN=(ROOT/'lab/stage6-source-isolation'/args.name).resolve()
assert RUN.parent==ROOT/'lab/stage6-source-isolation'
RUN.mkdir(parents=True,exist_ok=args.resume_desktop)
SDK=ROOT/'lab/stage1/.tools/dotnet';ART=RUN/'artifacts'
env=os.environ.copy()
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),
           LOCALAPPDATA=str(RUN/'.localappdata'),NUGET_PACKAGES=str(RUN/'.nuget'),
           DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_CLI_TELEMETRY_OPTOUT='1',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',PYTHONUTF8='1')
for key in ['TRUCKRADIO_DIAGNOSTIC_DIR','TRUCKRADIO_STARTUP_ONLY']:env.pop(key,None)

def command(argv,name,timeout=180):
    if args.resume_desktop and (RUN/(name+'.log')).exists():
        suffix=2
        while (RUN/f'{name}-{suffix:02}.log').exists():suffix+=1
        name=f'{name}-{suffix:02}'
    with (RUN/(name+'.log')).open('w',encoding='utf-8') as output:
        result=subprocess.run([str(a) for a in argv],cwd=ROOT,env=env,stdout=output,stderr=subprocess.STDOUT,
                              timeout=timeout,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        print((RUN/(name+'.log')).read_text(encoding='utf-8'),flush=True);raise SystemExit(result.returncode)
    print('PASS '+name,flush=True)

def build(directory,project):
    command([SDK/'dotnet.exe','build',ROOT/f'tests/{directory}/TruckRadio.{project}Checks.csproj','-c','Release',
             '--artifacts-path',ART,'--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal',
             '-p:UseSharedCompilation=false','-nodeReuse:false'],directory+'-build')

def execute(project,*argv,name):
    command([SDK/'dotnet.exe',ART/f'bin/TruckRadio.{project}Checks/release/TruckRadio.{project}Checks.dll',*argv],name)

# Independent binary fixtures from TELEMETRY_PROTOCOL.md, not the C# test encoder.
def frame(x=123.25,z=-456.5,flags=5):
    data=bytearray(128);struct.pack_into('<IHHIIqq',data,0,0x31525254,1,128,1,4242,2,3)
    data[32:48]=uuid.UUID('00112233-4455-6677-8899-aabbccddeeff').bytes
    struct.pack_into('<HHHHI',data,48,1,61,1,9,flags);struct.pack_into('<ddqq',data,64,x,z,0,0)
    struct.pack_into('<Q',data,120,0x31444e4552525455);return data

if not args.resume_desktop:
    fixtures=RUN/'telemetry/fixtures';fixtures.mkdir(parents=True)
    for name,data in {'valid':frame(),'origin':frame(0,0),'paused':frame(flags=7),'stopped':frame(0,0,8),'truncated':frame()[:64]}.items():
        (fixtures/(name+'.bin')).write_bytes(data)
    for directory,project in [('telemetry','Telemetry'),('desktop','Desktop'),('application','Application')]:build(directory,project)
    execute('Telemetry',ROOT,RUN/'telemetry',name='telemetry')
else:build('desktop','Desktop')
execute('Desktop',ROOT,'http://127.0.0.1:1','--source-isolation-run',RUN,name='source-isolation')
execute('Application',ROOT,RUN/'application',name='application')
telemetry=json.loads((RUN/'telemetry/telemetry-results.json').read_text(encoding='utf-8-sig'))
desktop=json.loads((RUN/'source-isolation-suite.json').read_text(encoding='utf-8-sig'))
application=json.loads((RUN/'application/application-results.json').read_text(encoding='utf-8-sig'))
assert telemetry['passed'] and telemetry['concurrentUpdates']==100000 and desktop['passed'] and application['passed']
manifest=ROOT/'dist/TruckRadio-Transmit-Kazakhstan/manifest.json'
payload=json.loads(manifest.read_text(encoding='utf-8-sig'))['files']
assert len(payload)==53 and all(hashlib.sha256((manifest.parent/p['path']).read_bytes()).hexdigest()==p['sha256'] for p in payload)
subprocess.run(['git','-c','core.whitespace=cr-at-eol','diff','--check'],cwd=ROOT,check=True)
files=list((ROOT/'src/TruckRadio.Telemetry').glob('*.cs'))+[ROOT/'src/TruckRadio.Application/Telemetry.cs',ROOT/'src/TruckRadio.Desktop/RadioSession.cs',ROOT/'src/TruckRadio.Desktop/GameDiscovery.cs',ROOT/'tests/desktop/SourceIsolationChecks.cs']
result=dict(passed=True,asOf=datetime.now(timezone.utc).isoformat(),telemetryScenarios=telemetry['scenarios'],
            concurrentUpdates=telemetry['concurrentUpdates'],desktopChecks=len(desktop['checks']),applicationScenarios=application['scenarios'],
            liveGame=False,physicalAudio=False,gameFilesChanged=False,playerLaunched=False,existingPackageFilesUnchanged=53,
            productionBehaviorChanged=False,filesSha256={str(p.relative_to(ROOT)).replace('\\','/'):hashlib.sha256(p.read_bytes()).hexdigest() for p in files})
(RUN/'verification.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print(json.dumps({k:v for k,v in result.items() if k!='filesSha256'},ensure_ascii=False))
