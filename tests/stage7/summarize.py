"""Summarize recorded stage-7 evidence; does not execute the player or infer live acceptance."""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'lab/stage7-tests'


def read(path):
    return json.loads((ROOT / path).read_text(encoding='utf-8'))


def suite(name):
    base = 'lab/stage7-tests/' + name
    result = {}
    for phase in ['logs', 'load', 'memory', 'latency', 'recovery']:
        value = read(base + '/' + phase + '/results.json')
        assert value['passed'], phase
        result[phase] = dict(passed=True, checks=len(value.get('checks', [])), evidence=base + '/' + phase + '/results.json')
        if phase == 'load':
            first, last = value['resource'][0], value['resource'][-1]
            assert last['privateBytes'] <= 350 * 1024 * 1024
            assert last['privateBytes'] - first['privateBytes'] <= 50 * 1024 * 1024
            assert last['handles'] <= first['handles'] * 1.1
            assert last['threads'] <= first['threads'] * 1.1
            result[phase].update(switches=value['switches'], interruptions=value['httpBodyInterruptions'],
                                 before=first, after=last, resourceThresholdsPassed=True,
                                 scope='Local decoder stress; baseline after 25 selections, not an eight-hour ETS2 run')
        if phase == 'memory':
            assert value['samples'][-1]['alive'] <= 1
            result[phase]['retainedRetiredInputs'] = value['samples'][-1]['alive']
        if phase == 'latency':
            result[phase]['p95Milliseconds'] = {r['format']: r['p95Milliseconds'] for r in value['results']}
    return result


def main():
    result = dict(schemaVersion=1, runtimes={'10.0.14': suite('20261114-fixed'), '10.0.15': suite('20261114-runtime15')})
    public = read('lab/stage7-tests/20261114-public/public/results.json')
    result['publicObservation'] = dict(total=public['total'], decoded=sum(r['decoded'] for r in public['observations']),
                                      caveat='Failures include TLS/environment errors; not proof that the station is offline')
    soak = read('lab/stage4e-stability/runs/stage7-20261114-fixed/soak-results.json')
    assert soak['passed']
    assert soak['cpuPercent'] <= 2 and soak['privateBytes'] <= 350 * 1024 * 1024
    result['shortSoak'] = soak
    result.update(technicalChecksPassed=True, stage7Complete=False, portablePlayerRebuilt=False,
                  liveGameTested=False, fullNativeSbomComplete=False)
    (OUT / 'verification.json').write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(technicalChecksPassed=True, publicDecoded=result['publicObservation']['decoded'], stage7Complete=False)))


if __name__ == '__main__':
    main()
