"""Exercise the documented one-file rollback on a disposable lab copy, never on a game."""
import hashlib
import json
from pathlib import Path
import sys

ROOT=Path(__file__).resolve().parents[2]
RUN=(ROOT/'lab/stage6-source-isolation'/sys.argv[1]).resolve()
assert RUN.parent==ROOT/'lab/stage6-source-isolation' and RUN.is_dir()
fixture=RUN/'rollback-copy';fixture.mkdir(exist_ok=False)
plugins=fixture/'synthetic-game/bin/win_x64/plugins';plugins.mkdir(parents=True)
target=plugins/'TruckRadio.TelemetryBridge.dll'
expected='9fb001499e8d2cb6d739a65423e1a4a39067e8c85a14455b912dd1db248ab308'
source=ROOT/'dist/TruckRadio-Transmit-Kazakhstan/Подключение телеметрии ETS2/TruckRadio.TelemetryBridge.dll'
assert hashlib.sha256(source.read_bytes()).hexdigest()==expected
(plugins/'other-plugin.dll').write_bytes(b'INERT TEST FIXTURE, NEVER LOADED')
(fixture/'synthetic-game/config.txt').write_text('synthetic unchanged preferences\n',encoding='utf-8')

def snapshot():
    return {str(p.relative_to(fixture/'synthetic-game')):hashlib.sha256(p.read_bytes()).hexdigest()
            for p in (fixture/'synthetic-game').rglob('*') if p.is_file()}

def rollback_copy():
    # Only this newly created laboratory file can be removed by this script.
    assert target.resolve().is_relative_to(fixture.resolve()) and target.parent==plugins
    if not target.exists():return 'already-absent'
    if hashlib.sha256(target.read_bytes()).hexdigest()!=expected:raise ValueError('Foreign DLL; leave unchanged')
    target.unlink()
    return 'removed-own-verified-copy'

before=snapshot();target.write_bytes(source.read_bytes());backup=fixture/'verified-bridge-backup.bin';backup.write_bytes(target.read_bytes())
assert hashlib.sha256(backup.read_bytes()).hexdigest()==expected
assert rollback_copy()=='removed-own-verified-copy' and snapshot()==before
assert rollback_copy()=='already-absent' and snapshot()==before
target.write_bytes(b'INERT FOREIGN DLL FIXTURE, NEVER LOADED');foreign=snapshot()
try:rollback_copy()
except ValueError:pass
else:raise AssertionError('Foreign fixture was not rejected')
assert snapshot()==foreign and hashlib.sha256(backup.read_bytes()).hexdigest()==expected
result=dict(passed=True,scenarios=3,verifiedBridgeSha256=expected,baselineRestored=True,
            foreignFilesPreserved=True,backupPreserved=True,realGameAccessed=False,realGameStarted=False,
            actualInstalledPluginRemoved=False)
(RUN/'rollback-copy-results.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
print(json.dumps(result))
