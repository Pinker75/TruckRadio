"""Loopback-only real truncated HTTP bodies; no machine network settings changed."""
import importlib.util
import json
import socket
import sys
import time
from pathlib import Path
from http.server import ThreadingHTTPServer

ROOT = Path(__file__).resolve().parents[2]
RUN = Path(sys.argv[1]).resolve()
assert RUN.is_relative_to(ROOT / 'lab/stage7-tests')
spec = importlib.util.spec_from_file_location('stage7_fixtures', ROOT / 'lab/stage1/fixture_server.py')
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
fixture.LOG = RUN / 'fixture-requests.jsonl'


class Handler(fixture.Handler):
    def do_GET(self):
        if self.path != '/stage7/drop':
            return super().do_GET()
        with fixture.LOCK, fixture.LOG.open('a', encoding='utf-8') as log:
            log.write(json.dumps(dict(path=self.path, truncated=True)) + '\n')
        body = (fixture.MEDIA / 'low.mp3').read_bytes()[:32768]
        self.send_response(200)
        self.send_header('Content-Type', 'audio/mpeg')
        self.send_header('Content-Length', str(len(body) + 1000000))
        self.end_headers()
        self.wfile.write(body)
        self.wfile.flush()
        time.sleep(.08)
        self.close_connection = True
        self.connection.shutdown(socket.SHUT_RDWR)


with ThreadingHTTPServer(('127.0.0.1', 0), Handler) as server:
    print(f'http://127.0.0.1:{server.server_port}', flush=True)
    server.serve_forever()
