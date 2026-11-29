"""Existing synthetic fixtures; evidence confined to this output trial."""
from pathlib import Path
import importlib.util
import sys
from http.server import ThreadingHTTPServer
ROOT=Path(__file__).resolve().parents[2]
spec=importlib.util.spec_from_file_location('output_fixtures',ROOT/'lab/stage1/fixture_server.py')
fixture=importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
fixture.LOG=(Path(sys.argv[1]) if len(sys.argv)>1 else ROOT/'lab/stage4b-output')/'fixture-requests.jsonl'
with ThreadingHTTPServer(('127.0.0.1',0),fixture.Handler) as server:
    print(f'http://127.0.0.1:{server.server_port}',flush=True)
    server.serve_forever()
