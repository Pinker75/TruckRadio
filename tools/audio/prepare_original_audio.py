"""Prepare fixed original Local Radio effects with the existing local FFmpeg; no network."""
import hashlib
import json
from pathlib import Path
import subprocess

ROOT=Path(__file__).resolve().parents[2]
DIRECTORY=ROOT/'data/audio/local-radio'
FFMPEG=next((ROOT/'lab/stage1/.tools/ffmpeg').rglob('ffmpeg.exe'))
SOURCES={'whitestatic':'3676a8cd70685e7840c7e7d3d2111301ea868f5e',
         'radio_switch':'4115d9faf1b60ca71d951901dad33423fd7b4246'}
files={}
for name,blob in SOURCES.items():
    source=DIRECTORY/(name+'.mp3');data=source.read_bytes()
    assert hashlib.sha1(('blob '+str(len(data))+'\0').encode()+data).hexdigest()==blob
    target=DIRECTORY/(name+'.pcm')
    subprocess.run([str(FFMPEG),'-hide_banner','-loglevel','error','-nostdin','-i',str(source),
                    '-vn','-ac','2','-ar','48000','-c:a','pcm_s16le','-f','s16le','-y',str(target)],check=True)
    size=target.stat().st_size;assert 0<size<=128*1024*1024 and size%4==0
    with target.open('rb') as stream:digest=hashlib.file_digest(stream,'sha256').hexdigest()
    files[name]={'file':target.name,'bytes':size,'sha256':digest,'sourceGitBlob':blob,
                 'sourceSha256':hashlib.sha256(data).hexdigest()}
manifest={'schemaVersion':1,'sampleRate':48000,'channels':2,'format':'s16le','files':files}
(DIRECTORY/'prepared.json').write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
print(json.dumps({'prepared':True,'bytes':sum(f['bytes'] for f in files.values()),'files':files}))
