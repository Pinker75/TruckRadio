"""Exercise installer only in synthetic game trees, and render real settings windows."""
import argparse,os,subprocess
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
p=argparse.ArgumentParser();p.add_argument('run',type=Path);args=p.parse_args()
run=args.run.resolve();assert run.is_relative_to(ROOT/'lab/portable-settings') and not run.exists()
run.mkdir(parents=True)
sdk=ROOT/'lab/stage1/.tools/dotnet'
env=os.environ.copy();env.update(DOTNET_ROOT=str(sdk),DOTNET_CLI_HOME=str(run/'.cli-home'),APPDATA=str(run/'.appdata'),
 NUGET_PACKAGES=str(run/'.nuget'),DOTNET_GENERATE_ASPNET_CERTIFICATE='false',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false')
with (run/'build.log').open('w',encoding='utf-8') as log:
 subprocess.run([str(sdk/'dotnet.exe'),'build',str(ROOT/'tests/portable/ConnectionChecks.csproj'),'-c','Release',
  '--artifacts-path',str(run/'artifacts'),'--configfile',str(ROOT/'tests/geography/NuGet.Config'),
  '-p:UseSharedCompilation=false','-nodeReuse:false'],cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,check=True,timeout=180)
env['TRUCKRADIO_TEST_JUNCTION']=str(run/'results/junction')
subprocess.run([str(Path(os.environ['WINDIR'])/'System32/WindowsPowerShell/v1.0/powershell.exe'),'-NoProfile','-Command',
 "$ErrorActionPreference='Stop'; $fixtureRoot=$env:TRUCKRADIO_TEST_JUNCTION; New-Item -ItemType Directory -Path (Join-Path $fixtureRoot 'game/bin/win_x64'),(Join-Path $fixtureRoot 'target') -Force | Out-Null; New-Item -ItemType Junction -Path (Join-Path $fixtureRoot 'game/bin/win_x64/plugins') -Target (Join-Path $fixtureRoot 'target') | Out-Null"],
 env=env,stdout=subprocess.DEVNULL,check=True,timeout=15)
with (run/'checks.log').open('w',encoding='utf-8') as log:
 result=subprocess.run([str(sdk/'dotnet.exe'),str(run/'artifacts/bin/ConnectionChecks/release/TruckRadio.DesktopChecks.dll'),str(ROOT),str(run/'results')],cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=60)
print((run/'checks.log').read_text(encoding='utf-8'))
raise SystemExit(result.returncode)
