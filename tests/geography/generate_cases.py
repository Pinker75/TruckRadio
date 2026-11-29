"""Fixed, reviewable laboratory vectors. No real-game verification is implied."""
from copy import deepcopy
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
cases = []


def base(name):
    return {'id': name, 'position': {'x': 100, 'y': 10, 'z': 100},
            'regions': [{'id': 'a', 'relativeRadius': 1}, {'id': 'b', 'relativeRadius': 1}],
            'cities': [{'id': 'ca', 'gameName': 'towna', 'regionId': 'a', 'x': 100, 'z': 100,
                        'relativeRadius': 1, 'relativeWhitenoise': 1}],
            'stations': [{'id': 'a1', 'name': 'A1', 'regionId': 'a', 'relativeRadius': None, 'playable': True},
                         {'id': 'a2', 'name': 'A2', 'regionId': 'a', 'relativeRadius': None, 'playable': True},
                         {'id': 'b1', 'name': 'B1', 'regionId': 'b', 'relativeRadius': None, 'playable': True},
                         {'id': 'g1', 'name': 'G1', 'regionId': 'global', 'relativeRadius': None, 'playable': True}],
            'baseRadius': 7500, 'threshold': 0.15, 'currentRegion': None, 'lastRecommendedRegion': None,
            'favorites': {}, 'expectedDifference': None}


def add(name, change=None, difference=None):
    c = base(name)
    if change:
        change(c)
    c['expectedDifference'] = difference
    cases.append(c)
    return c


add('01-city-center')
add('02-only-x', lambda c: c['position'].update(x=3850))
add('03-only-z', lambda c: c['position'].update(z=3850))
add('04-diagonal-3-4-5', lambda c: c['position'].update(x=3100, z=4100))
add('05-radius-just-inside', lambda c: c['position'].update(x=7599.999))
add('06-radius-exactly', lambda c: c['position'].update(x=7600))
add('07-radius-just-outside', lambda c: c['position'].update(x=7600.001))
add('08-region-radius-double', lambda c: (c['regions'][0].update(relativeRadius=2), c['position'].update(x=7600)))
add('09-city-radius-half', lambda c: (c['cities'][0].update(relativeRadius=0.5), c['position'].update(x=1975)))
add('10-whitenoise-factor', lambda c: (c['cities'][0].update(relativeWhitenoise=1.5), c['position'].update(x=1975)))
add('11-all-factors', lambda c: (c['regions'][0].update(relativeRadius=2), c['cities'][0].update(relativeRadius=0.5, relativeWhitenoise=0.8), c['position'].update(x=3850)))

def threshold_case(c, delta=0):
    c['cities'][0].update(x=-2900 - delta)
    c['cities'].append({'id': 'cb', 'gameName': 'townb', 'regionId': 'b', 'x': 1975, 'z': 100, 'relativeRadius': 1, 'relativeWhitenoise': 1})
    c['currentRegion'] = 'a'

add('12-improvement-below-015', lambda c: threshold_case(c, -0.001))
add('13-improvement-exactly-015', threshold_case)
add('14-improvement-above-015', lambda c: threshold_case(c, 0.001))
add('15-last-region-suppresses-repeat', lambda c: (threshold_case(c, 100), c.update(lastRecommendedRegion='b')))
add('16-current-region-unavailable', lambda c: c.update(currentRegion='not-present'))

def equal_regions(c):
    c['cities'][0].update(x=-900)
    c['cities'].append({'id': 'cb', 'gameName': 'townb', 'regionId': 'b', 'x': 1100, 'z': 100, 'relativeRadius': 1, 'relativeWhitenoise': 1})

add('17-region-equal-q-later-wins', equal_regions)
add('18-region-tie-reversed-input', lambda c: (equal_regions(c), c['cities'].reverse()))
add('19-nearest-equal-distance-first-wins', equal_regions)
add('20-minimum-q-within-region', lambda c: (c['cities'][0].update(x=3100), c['cities'].append({'id': 'ca2', 'gameName': 'another', 'regionId': 'a', 'x': 3850, 'z': 100, 'relativeRadius': 2, 'relativeWhitenoise': 1})))
add('21-favorite-present', lambda c: c['favorites'].update(a='a2'))
add('22-favorite-missing', lambda c: c['favorites'].update(a='missing-id'))
add('23-global-station-visible', lambda c: c.update(currentRegion='global'))
add('24-station-radius-inside', lambda c: (c['stations'][0].update(relativeRadius=0.5), c['position'].update(x=1975)))
add('25-station-radius-exact', lambda c: (c['stations'][0].update(relativeRadius=0.5), c['position'].update(x=3850)),
    'Source auto-choice ignores the station visibility radius; target selects the first eligible station.')
add('26-station-radius-outside-favorite', lambda c: (c['stations'][1].update(relativeRadius=0.25), c['position'].update(x=3850), c['favorites'].update(a='a2')),
    'Source favorite can be selected while hidden by its station radius; target excludes it and chooses an eligible station.')
add('27-station-without-limit-is-not-radius-one', lambda c: (c['cities'][0].update(relativeRadius=2), c['position'].update(x=10100)))
add('28-all-stations-invalid', lambda c: [s.update(playable=False) for s in c['stations'] if s['regionId'] == 'a'],
    'Source selects a nonplayable entry; target returns no playable local station.')
add('29-empty-station-region', lambda c: c.update(stations=[s for s in c['stations'] if s['regionId'] != 'a']),
    'Source indexing an absent station array throws; target returns no playable local station.')
add('30-empty-city-set', lambda c: c.update(cities=[]),
    'Source accesses missing nearest-country properties; target returns a safe empty coverage result with manual global candidates.')
add('31-valid-world-origin', lambda c: (c['position'].update(x=0, y=0, z=0), c['cities'][0].update(x=0, z=0)),
    'Source treats X=Y=Z=0 as disconnected; target accepts finite coordinates. Session validity belongs to the future telemetry state machine.')
add('32-y-does-not-affect-distance', lambda c: c['position'].update(y=999999))
add('33-minimum-q-beats-physical-nearest', lambda c: (c['cities'][0].update(x=1100), c['cities'].append({'id': 'cb', 'gameName': 'townb', 'regionId': 'b', 'x': 2100, 'z': 100, 'relativeRadius': 4, 'relativeWhitenoise': 1})))
add('34-current-region-is-best', lambda c: c.update(currentRegion='a'))
add('35-both-cities-outside', lambda c: (c['cities'][0].update(x=20100), c['cities'].append({'id': 'cb', 'gameName': 'townb', 'regionId': 'b', 'x': 30100, 'z': 100, 'relativeRadius': 1, 'relativeWhitenoise': 1})))
add('36-explicit-station-radius-one', lambda c: (c['cities'][0].update(relativeRadius=2), c['position'].update(x=10100), c['stations'][0].update(relativeRadius=1)),
    'Source auto-choice ignores explicit station radius; target respects it. Missing radius is separately unrestricted.')

add('37-unknown-location-fallback', lambda c: (c['position'].update(x=50100, z=100100), c.update(locationLabel='unknown_mod_city')))
add('38-fallback-station-radius', lambda c: (c['position'].update(x=15100), c['stations'][0].update(relativeRadius=1)),
    'Nearest fallback preserves explicit station radius: target selects unrestricted station instead of hidden first entry.')
add('39-fallback-no-playable-station', lambda c: (c['position'].update(x=15100), [s.update(playable=False) for s in c['stations'] if s['regionId'] == 'a']),
    'Nearest fallback does not make invalid stations playable.')
add('40-fallback-current-region-held', lambda c: (c['position'].update(x=15100), c.update(currentRegion='a')))
add('41-covered-better-than-nearest-fallback', lambda c: (c['cities'][0].update(x=10100), c['cities'].append({'id': 'cb', 'gameName': 'townb', 'regionId': 'b', 'x': 12100, 'z': 100, 'relativeRadius': 4, 'relativeWhitenoise': 1})))
add('42-fallback-can-beat-noisy-covered-zone', lambda c: (c['cities'][0].update(x=8100), c['cities'].append({'id': 'cb', 'gameName': 'townb', 'regionId': 'b', 'x': 12100, 'z': 100, 'relativeRadius': 4, 'relativeWhitenoise': 5})))

reception = []
for q in [0, 0.3, 0.5, 0.8, (0.65 ** 0.5), 0.81, 1, 2]:
    for volume in [0, 0.4, 1]:
        for sample in [0, 0.45, 0.999]:
            reception.append({'id': f'reception-{len(reception)+1}', 'q': q, 'volume': volume,
                              'previousPlayerVolume': volume / 2, 'randomSample': sample, 'noiseEnabled': True})
for previous in [0, 1]:
    for sample in [0, 0.999]:
        reception.append({'id': f'reception-{len(reception)+1}', 'q': 2, 'volume': 0.4,
                          'previousPlayerVolume': previous, 'randomSample': sample, 'noiseEnabled': True})
reception.append({'id': 'noise-disabled-preserves-player', 'q': 2, 'volume': 0.4,
                  'previousPlayerVolume': 0.2, 'randomSample': 0.5, 'noiseEnabled': False})
path = ROOT / 'tests/geography/cases.json'
path.write_text(json.dumps({'schemaVersion': 1, 'cases': cases, 'receptionCases': reception}, ensure_ascii=False, indent=2) + '\n', encoding='utf8')
print(json.dumps({'goldenCases': len(cases), 'expectedDifferenceCases': sum(c['expectedDifference'] is not None for c in cases)}))
