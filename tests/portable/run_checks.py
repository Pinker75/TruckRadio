"""Test a relocated package with its own runtime; no game, stream or physical audio."""
import argparse
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

ROOT=Path(__file__).resolve().parents[2]
SDK=ROOT/'lab/stage1/.tools/dotnet'
parser=argparse.ArgumentParser();parser.add_argument('package',type=Path);parser.add_argument('run',type=Path)
args=parser.parse_args();package=args.package.resolve();run=args.run.resolve()
assert package.is_relative_to(ROOT/'dist') and run.is_relative_to(ROOT/'lab/portable-build') and not run.exists()
run.mkdir(parents=True)
relocated=run/'Радио с пробелами'
shutil.copytree(package,relocated)
manifest=json.loads((package/'manifest.json').read_text(encoding='utf-8'))
for row in manifest['files']:
    with (relocated/row['path']).open('rb') as source:
        assert hashlib.file_digest(source,'sha256').hexdigest()==row['sha256'],row['path']
env=os.environ.copy()
env.update(DOTNET_ROOT=str(SDK),DOTNET_CLI_HOME=str(run/'.cli-home'),APPDATA=str(run/'.appdata'),
           NUGET_PACKAGES=str(ROOT/'lab/portable-build/.nuget'),DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false')
isolated=env.copy()
isolated.update(DOTNET_ROOT=str(run/'absent-dotnet'),DOTNET_ROOT_X64=str(run/'absent-dotnet'),
                DOTNET_MULTILEVEL_LOOKUP='0',PATH=os.environ['WINDIR']+'/System32',
                LOCALAPPDATA=str(run/'.localappdata'))
for key in ['TRUCKRADIO_DIAGNOSTIC_DIR','TRUCKRADIO_STARTUP_ONLY','VLC_PLUGIN_PATH']:
    isolated.pop(key,None)
isolated['TRUCKRADIO_STARTUP_ONLY']='1'
map_profile=manifest.get('mapProfile')
if manifest.get('singleFile'):
    assert not list(relocated.glob('*.dll')), 'Loose root DLLs remain'
    assert len(list(relocated.glob('*.exe')))==1
    shell=ctypes.WinDLL('shell32')
    shell.ExtractIconExW.argtypes=[wintypes.LPCWSTR,ctypes.c_int,ctypes.c_void_p,ctypes.c_void_p,wintypes.UINT]
    assert shell.ExtractIconExW(str(relocated/'TruckRadio.exe'),-1,None,None,0)>0,'EXE icon is missing'
    cache=run/'.bundle-cache'
    isolated['DOTNET_BUNDLE_EXTRACT_BASE_DIR']=str(cache)
    smoke=run/'lab/stage4c-crash/runs/smoke';smoke.mkdir(parents=True)
    isolated['TRUCKRADIO_DIAGNOSTIC_DIR']=str(smoke)
    with (run/'smoke.log').open('w',encoding='utf-8') as log:
        subprocess.run([str(relocated/'TruckRadio.exe'),'--root',str(relocated),'--smoke'],
                       cwd=run,env=isolated,stdout=log,stderr=subprocess.STDOUT,check=True,timeout=60)
    result=json.loads((smoke/'scenario-result.json').read_text())
    assert result['passed'] and result['nativeVerified'] and not result['audioDeviceUsed'],result
    if map_profile:
        map_root=relocated/'data/map-profiles'
        snapshot=json.loads((map_root/'current.json').read_bytes())['snapshot']
        assert snapshot==map_profile['snapshot']
        folder=map_root/'snapshots'/snapshot
        map_manifest=(folder/'manifest.json').read_bytes()
        assert hashlib.sha256(map_manifest).hexdigest()==snapshot
        for name, expected in json.loads(map_manifest)['sha256'].items():
            assert hashlib.sha256((folder/name).read_bytes()).hexdigest()==expected
        projection=json.loads((folder/'projection.json').read_bytes())
        assert projection['profileId']==map_profile['id']
        assert result['preparedProfileLoaded'] and result['geographyCityCount']==len(projection['coverageCities']),result
        assert result['stationCount']==len(projection['stations']),result
        assert result['playableStations']==sum(s['playableCandidate'] for s in projection['stations']),result
        geography_check=f"Packaged executable loads {map_profile['id']} with {result['geographyCityCount']} emitting points"
    else:
        assert result['geographyCityCount']==2117 and result['centralAsiaEmittingCenters']==40 and result['kazakhstanEmittingCenters']==61 and result['kyrgyzstanEmittingCenters']==6,result
        if (relocated/'data/geography/ets2-quper-russia-coordinates-v1.json').exists():
            assert result['russiaCoordinatesVerified'],result
        geography_check='Packaged executable loads 2117 centers, including 61 Kazakhstan, 6 Kyrgyzstan and 40 Central Asia centers'
    assert result['receptionProfileVerified'],result
    assert result['darkOnlyVerified'] and result['runtimeVersion']==manifest['runtime'],result
    assert result['nativeRuntimePaths'] and all(Path(p).is_relative_to(cache) for p in result['nativeRuntimePaths']),result
    probe_result=dict(runtime=result['nativeRuntimePaths'],checks=[
        'Single EXE; no loose DLLs in root', 'Catalog and geography loaded in single-file app',
        'Original PCM and packaged native decoder verified without audio device',
        'Runtime extracted from bundle with absent DOTNET_ROOT',
        geography_check,
        'Packaged executable starts dark-only on its declared runtime',
        'Packaged executable contains the approved stereo-to-mono and cutoff profile'])
else:
    art=run/'artifacts'
    with (run/'probe-build.log').open('w',encoding='utf-8') as log:
        subprocess.run([str(SDK/'dotnet.exe'),'build',str(ROOT/'tests/portable/PackageProbe.csproj'),'-c','Release',
                        '--artifacts-path',str(art),'--configfile',str(ROOT/'tools/portable/NuGet.Config'),
                        '-r','win-x64','--self-contained','true','-p:RuntimeFrameworkVersion='+manifest['runtime'],
                        '-p:PackageDirectory='+str(package),'-p:UseSharedCompilation=false','-nodeReuse:false'],
                       cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT,check=True,timeout=180)
    probe=next((art/'bin/PackageProbe').glob('*/TruckRadio.DesktopChecks.exe')).parent
    temporary=[]
    try:
        for suffix in ['.exe','.dll','.deps.json','.runtimeconfig.json']:
            name='TruckRadio.DesktopChecks'+suffix;target=relocated/name
            assert not target.exists()
            shutil.copy2(probe/name,target);temporary.append(target)
        # Reuse exactly the self-contained runtime configuration of the tested product.
        shutil.copy2(relocated/'TruckRadio.runtimeconfig.json',relocated/'TruckRadio.DesktopChecks.runtimeconfig.json')
        with (run/'probe.log').open('w',encoding='utf-8') as log:
            subprocess.run([str(relocated/'TruckRadio.DesktopChecks.exe'),str(relocated),str(run)],
                           cwd=run,env=isolated,stdout=log,stderr=subprocess.STDOUT,check=True,timeout=60)
    finally:
        for target in temporary:target.unlink()
    probe_result=json.loads((run/'probe.json').read_text())
    assert Path(probe_result['runtime']).resolve()==relocated.resolve(),probe_result

# Exercise the actual no-arguments GUI entry point and close only the test-owned window.
diagnostics=run/'lab/stage4c-crash/runs/portable';diagnostics.mkdir(parents=True)
isolated['TRUCKRADIO_DIAGNOSTIC_DIR']=str(diagnostics)
process=subprocess.Popen([str(relocated/'TruckRadio.exe')],cwd=run,env=isolated)
user32=ctypes.WinDLL('user32',use_last_error=True)
user32.GetWindowThreadProcessId.argtypes=[wintypes.HWND,ctypes.POINTER(wintypes.DWORD)]
user32.IsWindowVisible.argtypes=[wintypes.HWND]
user32.PostMessageW.argtypes=[wintypes.HWND,wintypes.UINT,wintypes.WPARAM,wintypes.LPARAM]
windows=[]
callback_type=ctypes.WINFUNCTYPE(wintypes.BOOL,wintypes.HWND,wintypes.LPARAM)
@callback_type
def window_callback(handle,_):
    pid=wintypes.DWORD();user32.GetWindowThreadProcessId(handle,ctypes.byref(pid))
    if pid.value==process.pid and user32.IsWindowVisible(handle):windows.append(handle)
    return True
user32.EnumWindows.argtypes=[callback_type,wintypes.LPARAM]
deadline=time.monotonic()+30
while time.monotonic()<deadline and process.poll() is None:
    windows.clear();user32.EnumWindows(window_callback,0)
    if windows and (diagnostics/'events.jsonl').exists():
        events=[json.loads(line) for line in (diagnostics/'events.jsonl').read_text(encoding='utf-8').splitlines()]
        expected_event='coverage-profile-ready' if map_profile else 'window-loaded'
        if any(e['kind']==expected_event for e in events):break
    time.sleep(.2)
assert windows and process.poll() is None,'GUI did not open; see diagnostics'
time.sleep(2)
for handle in windows:user32.PostMessageW(handle,0x0010,0,0) # WM_CLOSE, no forced termination
assert process.wait(timeout=30)==0
events=[json.loads(line) for line in (diagnostics/'events.jsonl').read_text(encoding='utf-8').splitlines()]
assert not any(e['kind'].startswith('unhandled') or e['kind']=='audio-factory-requested' for e in events)
if map_profile:
    assert any(e['kind']=='coverage-profile-ready' for e in events), 'Normal startup did not load the prepared map profile'
for row in manifest['files']:
    with (relocated/row['path']).open('rb') as source:
        assert hashlib.file_digest(source,'sha256').hexdigest()==row['sha256'],row['path']
result=dict(passed=True,filesVerified=len(manifest['files']),checks=probe_result['checks'],
    noArgumentGuiLaunch=True,gracefulExit=True,runtime=probe_result['runtime'],
    singleFile=manifest.get('singleFile',False),missingDotnetRoot=True,restrictedPath=True,cleanWindowsTested=False,physicalAudio=False,liveGame=False)
(run/'verification.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print(json.dumps(result,ensure_ascii=False))
