"""Extract only the pinned future runtime for test processes, without publishing the player."""
import hashlib
import json
from pathlib import Path
import shutil
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
lock = json.loads((ROOT / 'tools/portable/runtime-lock.json').read_text())
version = lock['runtime']
target = ROOT / 'lab/stage7-tests' / ('runtime-' + version)
assert not target.exists(), 'Use the existing runtime; do not overwrite it'
target.mkdir(parents=True)
shutil.copy2(ROOT / 'lab/stage1/.tools/dotnet/dotnet.exe', target / 'dotnet.exe')
for row in lock['packages'][:2]:
    archive = ROOT / 'lab/portable-build/packages' / row['file']
    with archive.open('rb') as data:
        assert hashlib.file_digest(data, 'sha256').hexdigest() == row['sha256']
    framework = 'Microsoft.NETCore.App' if row['file'].startswith('microsoft.netcore.') else 'Microsoft.WindowsDesktop.App'
    with ZipFile(archive) as source:
        for name in source.namelist():
            if name.endswith('/'):
                continue
            for prefix in ['runtimes/win-x64/native/', 'runtimes/win-x64/lib/net10.0/']:
                if not name.startswith(prefix):
                    continue
                destination = target / 'shared' / framework / version / name.removeprefix(prefix)
                assert destination.resolve().is_relative_to(target.resolve())
                destination.parent.mkdir(parents=True, exist_ok=True)
                destination.write_bytes(source.read(name))
                if name.endswith('/hostfxr.dll'):
                    host = target / 'host/fxr' / version / 'hostfxr.dll'
                    host.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(destination, host)
print(target)
