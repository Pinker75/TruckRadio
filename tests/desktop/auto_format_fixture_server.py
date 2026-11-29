"""Synthetic format/cancellation cases; no public networking."""
from pathlib import Path
from http.server import ThreadingHTTPServer
import importlib.util,json,sys,time,urllib.parse
ROOT=Path(__file__).resolve().parents[2]
spec=importlib.util.spec_from_file_location('auto_format_fixtures',ROOT/'lab/stage1/fixture_server.py')
fixture=importlib.util.module_from_spec(spec);spec.loader.exec_module(fixture)
fixture.LOG=Path(sys.argv[1])/'fixture-requests.jsonl'
class Handler(fixture.Handler):
 counter_requests=0
 def do_GET(self):
  path=urllib.parse.urlsplit(self.path).path
  if not path.startswith('/auto/'):return super().do_GET()
  with fixture.LOCK,fixture.LOG.open('a',encoding='utf8') as out:out.write(json.dumps(dict(time=time.time(),path=path,client=self.client_address[0]))+'\n')
  kind='application/octet-stream'
  if path=='/auto/pls':data=b'[playlist]\nFile1=/stream/aac-lc\nNumberOfEntries=1\n';kind='text/plain'
  elif path=='/auto/m3u':data=b'#EXTM3U\n/stream/mp3\n';kind='text/plain'
  elif path=='/auto/unlabelled-hls':data=(fixture.MEDIA/'ts/index.m3u8').read_bytes().replace(b'seg',b'/ts/seg')
  elif path in ('/auto/hls-counter','/auto/hls-discontinuity','/auto/hls-counter-change','/auto/hls-counter-invalid'):
   kind='application/vnd.apple.mpegurl'
   data=(fixture.MEDIA/'ts/index.m3u8').read_bytes().replace(b'seg',b'/ts/seg')
   counter=b'37'
   if path=='/auto/hls-counter-change':
    Handler.counter_requests+=1;counter=str(Handler.counter_requests).encode()
    entries=data.splitlines();first=next(i for i,line in enumerate(entries) if line.startswith(b'#EXTINF:'))
    data=b'\n'.join(line for line in entries[:first+2] if not line.startswith(b'#EXT-X-PLAYLIST-TYPE:'))+b'\n'
   if path=='/auto/hls-counter-invalid':counter=b'-1'
   data=data.replace(b'#EXTM3U',b'#EXTM3U\n#EXT-X-DISCONTINUITY-SEQUENCE:'+counter)
   if path=='/auto/hls-discontinuity':data=data.replace(b'#EXTM3U',b'#EXTM3U\n#EXT-X-DISCONTINUITY')
  elif path=='/auto/mislabelled-aac':data=(fixture.MEDIA/'lc.aac').read_bytes();kind='audio/mpeg'
  elif path=='/auto/ogg':data=b'OggS'+b'\0'*1024
  elif path=='/auto/html':data=b'<!DOCTYPE html><html>synthetic unavailable page</html>';kind='text/html'
  elif path=='/auto/unknown':data=b'\0'*65536
  elif path=='/auto/header-stall':
   time.sleep(12);self.close_connection=True;return
  elif path in ('/auto/body-stall','/auto/prefix-stall'):
   self.send_response(200);self.send_header('Content-Type','audio/mpeg');self.send_header('Connection','close');self.end_headers();
   if path=='/auto/prefix-stall':self.wfile.write(b'\0'*512)
   self.wfile.flush();time.sleep(12);self.close_connection=True;return
  else:self.send_error(404);return
  self.send_response(200);self.send_header('Content-Type',kind);self.send_header('Content-Length',str(len(data)));self.end_headers()
  try:self.wfile.write(data)
  except (BrokenPipeError,ConnectionResetError,ConnectionAbortedError):pass
with ThreadingHTTPServer(('127.0.0.1',0),Handler) as server:
 print(f'http://127.0.0.1:{server.server_port}',flush=True);server.serve_forever()
