"""Offline localization checks; no game, network audio or portable package build."""
import os
from pathlib import Path
import subprocess
import sys

root = Path(__file__).resolve().parents[2]
run = Path(sys.argv[1]).resolve()
if not run.is_relative_to(root / 'lab/localization') or run.exists():
    raise ValueError('Choose a new directory inside lab/localization')
run.mkdir(parents=True)
sdk = root / 'lab/stage1/.tools/dotnet'
env = os.environ.copy()
env.update(DOTNET_ROOT=str(sdk), DOTNET_CLI_HOME=str(run / '.cli-home'),
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
           DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', PYTHONUTF8='1')
artifacts = run / 'artifacts'
with (run / 'build.log').open('w', encoding='utf-8') as log:
    subprocess.run([str(sdk / 'dotnet.exe'), 'build', str(root / 'tests/localization/LocalizationChecks.csproj'),
                    '-c', 'Release', '--artifacts-path', str(artifacts), '--configfile',
                    str(root / 'tests/geography/NuGet.Config'), '-p:UseSharedCompilation=false', '-nodeReuse:false', '-m:1'],
                   cwd=root, env=env, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=180)
with (run / 'checks.log').open('w', encoding='utf-8') as log:
    result = subprocess.run([str(sdk / 'dotnet.exe'),
                             str(artifacts / 'bin/LocalizationChecks/release/TruckRadio.DesktopChecks.dll'),
                             str(root), str(run / 'results')], cwd=root, env=env,
                            stdout=log, stderr=subprocess.STDOUT, timeout=90)
print((run / 'checks.log').read_text(encoding='utf-8'))
sys.exit(result.returncode)
