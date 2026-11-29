"""Isolated mutation packages; source catalog stays byte-for-byte unchanged."""
from copy import deepcopy
from pathlib import Path
import json
import sys
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tools/catalog-import'))
from catalog_import import current_bundle, encoded, digest, publish
LAB=ROOT/'lab/stage4c'

def prepare(output=None):
    global LAB
    if output is not None:LAB=Path(output)
    catalog,ledger,report=current_bundle(ROOT/'data/catalogs/ets2')
    cases=[]
    def case(name,edit,valid=False):
        c,l,r=deepcopy(catalog),deepcopy(ledger),deepcopy(report)
        edit(c,l,r)
        # Intentional invalid contracts bypass publish; hashes still valid for semantic mutations.
        target=LAB/'fixtures'/name
        payloads={'catalog.json':encoded(c),'identity-ledger.json':encoded(l),'import-report.json':encoded(r)}
        import hashlib
        hashes={k:hashlib.sha256(v).hexdigest() for k,v in payloads.items()}
        snapshot=digest(hashes);folder=target/'snapshots'/snapshot;folder.mkdir(parents=True,exist_ok=True)
        for k,v in payloads.items():(folder/k).write_bytes(v)
        (folder/'manifest.json').write_bytes(encoded({'schemaVersion':1,'sha256':hashes}))
        (target/'current.json').write_bytes(encoded({'schemaVersion':1,'snapshot':snapshot}))
        cases.append(dict(name=name,valid=valid,path=str(target)))
        return folder
    case('valid',lambda c,l,r:None,True)
    case('wrong-schema',lambda c,l,r:c.update(schemaVersion=2))
    case('unknown-field',lambda c,l,r:c.update(unexpected=True))
    case('missing-field',lambda c,l,r:c['cities'][0].pop('relativeRadius'))
    case('broken-city',lambda c,l,r:c['cities'][0].update(regionId='absent'))
    case('broken-stream',lambda c,l,r:c['streams'][0].update(stationId='absent'))
    case('duplicate-id',lambda c,l,r:c['stations'].append(deepcopy(c['stations'][0])))
    case('broken-ledger',lambda c,l,r:l['records'][0].update(fingerprint='0'*64))
    case('changed-raw',lambda c,l,r:c['stations'][0]['provenance']['raw'].update(name='changed'))
    case('enabled-profile',lambda c,l,r:c['mapProfiles'][0].update(enabled=True))
    case('false-merge',lambda c,l,r:c.update(originalMergedCityCount=0))
    case('false-active',lambda c,l,r:c['cityArrays'][0].update(activeInOriginal=not c['cityArrays'][0]['activeInOriginal']))
    case('false-disposition',lambda c,l,r:c['dispositions'][0].update(result='rejected'))
    case('bad-radius',lambda c,l,r:c['regions'][0].update(relativeRadius=0))
    case('changed-url',lambda c,l,r:c['streams'][0].update(normalizedUrl='https://example.com/other'))
    folder=case('hash-corrupt',lambda c,l,r:None)
    with (folder/'catalog.json').open('ab') as f:f.write(b'\n')
    case('duplicate-property',lambda c,l,r:None)
    (LAB/'fixtures/duplicate-property/current.json').write_text('{"schemaVersion":1,"schemaVersion":1,"snapshot":"'+'0'*64+'"}',encoding='utf8')
    case('traversal',lambda c,l,r:None)
    (LAB/'fixtures/traversal/current.json').write_bytes(encoded({'schemaVersion':1,'snapshot':'../outside'}))
    case('oversize-pointer',lambda c,l,r:None)
    (LAB/'fixtures/oversize-pointer/current.json').write_bytes(b' '*4097)
    (LAB/'package-cases.json').write_bytes(encoded(cases))

    c,l,r=deepcopy(catalog),deepcopy(ledger),deepcopy(report)
    sample=next(s for s in c['stations'] if s['kind']=='station' and s['playableCandidate'])
    sample_link=next(a for a in c['regionStations'] if a['stationId']==sample['id'])
    region=next(v for v in l['records'] if v['stationId']==sample['id'])['region']
    order=sum(a['regionId']==sample_link['regionId'] for a in c['regionStations'])
    stream0=next(s for s in c['streams'] if s['id']==sample['streamIds'][0])
    for i in range(15380-len(c['stations'])):
        sid='stress-station-'+str(i);stid='stress-stream-'+str(i); locator=f'stations/{region}/{order}'
        s=deepcopy(sample);s.update(id=sid,name=f'Нагрузочная станция {i:05d}',streamIds=[stid]);s['provenance']['locator']=locator;s['provenance']['raw']['name']=s['name']
        stream=deepcopy(stream0);stream.update(id=stid,stationId=sid)
        link=deepcopy(sample_link);link.update(stationId=sid,order=order)
        record=dict(stationId=sid,locator=locator,raw=deepcopy(s['provenance']['raw']),region=region,active=True)
        record['fingerprint']=digest({'region':region,'raw':record['raw']})
        c['stations'].append(s);c['streams'].append(stream);c['regionStations'].append(link);l['records'].append(record)
        c['dispositions'].append(dict(locator=locator,stationId=sid,result='imported',reason='synthetic stress fixture'));order+=1
    r.update(sourceStationEntries=15380)
    publish(LAB/'stress/data/catalogs/ets2',c,l,r)

if __name__=='__main__':prepare()
