"""Reuse stage-1 fixture routes while writing all new evidence only to stage4a."""
from pathlib import Path
import importlib.util
import json
import time
import sys
from http.server import ThreadingHTTPServer

ROOT=Path(__file__).resolve().parents[2]
LAB=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/'lab/stage4a'
assert LAB.is_relative_to(ROOT/'lab')
spec=importlib.util.spec_from_file_location('stage1_fixtures',ROOT/'lab/stage1/fixture_server.py')
fixture=importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
fixture.LOG=LAB/'fixture-requests.jsonl'
class Handler(fixture.Handler):
    def do_GET(self):
        if self.path=='/body-stall':
            with fixture.LOCK,fixture.LOG.open('a',encoding='utf8') as f:
                f.write(json.dumps(dict(time=time.time(),path='/body-stall',client=self.client_address[0]))+'\n')
            self.send_response(200)
            self.send_header('Content-Type','audio/mpeg')
            self.send_header('Content-Length','1000000')
            self.end_headers()
            self.wfile.flush()
            time.sleep(20)
            self.close_connection=True
            return
        super().do_GET()
with ThreadingHTTPServer(('127.0.0.1',0),Handler) as server:
    print(f'http://127.0.0.1:{server.server_port}',flush=True)
    server.serve_forever()
