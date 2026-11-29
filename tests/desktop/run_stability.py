"""Isolated stability runs. Live mode waits for Yuri; never changes system settings."""
import argparse,json,os,socket,subprocess,sys,uuid
from pathlib import Path
from datetime import datetime,timezone
from urllib.parse import urlsplit
ROOT=Path(__file__).resolve().parents[2];SDK=ROOT/'lab/stage1/.tools/dotnet'
p=argparse.ArgumentParser();p.add_argument('--mode',choices=['quick','soak','live'],default='quick');p.add_argument('--skip-build',action='store_true');args=p.parse_args()
RUN=ROOT/'lab/stage4e-stability/runs'/(datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ-')+uuid.uuid4().hex[:8]);RUN.mkdir(parents=True,exist_ok=False)
env=os.environ.copy()
for key in ['TRUCKRADIO_DIAGNOSTIC_DIR','TRUCKRADIO_STARTUP_ONLY','TRUCKRADIO_TEST_STATION']:env.pop(key,None)
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(RUN/'.cli-home'),APPDATA=str(RUN/'.appdata'),NUGET_PACKAGES=str(RUN/'.nuget'),
 DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',MSBUILDDISABLENODEREUSE='1',PYTHONUTF8='1')
def save(name,value):
 with (RUN/name).open('x',encoding='utf8') as f:json.dump(value,f,ensure_ascii=False,indent=2);f.write('\n')
def run(argv,name,timeout):
 with (RUN/(name+'-stdout.log')).open('xb') as stdout,(RUN/(name+'-stderr.log')).open('xb') as stderr:
  child=subprocess.Popen([str(a) for a in argv],cwd=ROOT,env=env,stdout=stdout,stderr=stderr,creationflags=subprocess.CREATE_NO_WINDOW)
  save(name+'-started.json',dict(pid=child.pid,at=datetime.now(timezone.utc).isoformat()))
  timedout=False
  try:code=child.wait(timeout=timeout)
  except subprocess.TimeoutExpired:timedout=True;child.kill();code=child.wait(timeout=10)
  save(name+'-finished.json',dict(pid=child.pid,exitCode=code,timedOut=timedout,at=datetime.now(timezone.utc).isoformat()))
 if code or timedout:
  print((RUN/(name+'-stdout.log')).read_text(encoding='utf8',errors='replace'));print((RUN/(name+'-stderr.log')).read_text(encoding='utf8',errors='replace'));raise SystemExit(code or 1)
 print('PASS '+name,flush=True)
print('Evidence: '+str(RUN),flush=True);save('mode.json',dict(mode=args.mode,physicalAudio=args.mode=='live',powerOrDisplaySettingsChangedByRunner=False))
if not args.skip_build:run([SDK/'dotnet.exe','build',ROOT/'tests/desktop/TruckRadio.DesktopChecks.csproj','-c','Release','--configfile',ROOT/'tests/geography/NuGet.Config','-v','minimal','-p:UseSharedCompilation=false','-nodeReuse:false'],'build',90)
with (RUN/'server-stderr.log').open('xb') as stderr:
 server=subprocess.Popen([sys.executable,'-X','utf8',ROOT/'tests/output/fixture_server.py',RUN],cwd=ROOT,env=env,stdout=subprocess.PIPE,stderr=stderr,text=True,encoding='utf8',creationflags=subprocess.CREATE_NO_WINDOW)
 origin=None
 try:
  origin=server.stdout.readline().strip();assert origin.startswith('http://127.0.0.1:')
  run([SDK/'dotnet.exe',ROOT/'tests/desktop/bin/Release/net10.0-windows/TruckRadio.DesktopChecks.dll',ROOT,origin,'--stability-'+args.mode,RUN],'checks',120 if args.mode=='quick' else 700 if args.mode=='soak' else 7200)
 finally:
  server.terminate();server.wait(timeout=10)
  if origin:
   with socket.socket() as probe:assert probe.connect_ex(('127.0.0.1',urlsplit(origin).port))!=0
save('runner-result.json',dict(passed=True,fixtureStopped=True,mode=args.mode))
