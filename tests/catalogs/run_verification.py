"""Run tests and save evidence; exit nonzero on any failure."""
import json
from pathlib import Path
import sys
import time
import unittest

root = Path(__file__).resolve().parents[2]
start = time.perf_counter()
suite = unittest.defaultTestLoader.discover(str(root / 'tests/catalogs'), pattern='test_*.py')
result = unittest.TextTestRunner(verbosity=2).run(suite)
evidence = {'testsRun': result.testsRun, 'failures': len(result.failures), 'errors': len(result.errors),
            'skipped': len(result.skipped), 'passed': result.wasSuccessful(),
            'elapsedSeconds': round(time.perf_counter() - start, 3),
            'scope': 'Restricted importer, identity reconciliation, validation, atomic publication and pinned ETS2 data',
            'liveGameTested': False, 'radioStreamsProbed': False, 'geographyCompatibilityVerified': False}
out = root / 'lab/stage2'
out.mkdir(parents=True, exist_ok=True)
(out / 'verification.json').write_text(json.dumps(evidence, ensure_ascii=False, indent=2) + '\n', encoding='utf8')
print(json.dumps(evidence, ensure_ascii=False))
sys.exit(0 if result.wasSuccessful() else 1)
