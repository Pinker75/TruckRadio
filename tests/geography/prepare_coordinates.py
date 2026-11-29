"""Source-integrity candidates, deliberately NOT verified game/map control points."""
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools/catalog-import'))
from catalog_import import current_bundle, load

catalog, _, _ = current_bundle(ROOT / 'data/catalogs/ets2')
arrays = {a['variable']: a for a in catalog['cityArrays']}
cities = {c['id']: c for c in catalog['cities']}
independent = {a['name']: a for a in load(ROOT / 'references/ets2-geography-source-inventory.json')['arrays']}
points = []
selections = {
    'ets2:profile:dlc': [('cities_fr', 0), ('cities_fr', 1), ('cities_btbs', 0), ('cities_btbs', 1),
                         ('cities_balkan_e', 0), ('cities_balkan_e', 1), ('cities_italy_map', 0),
                         ('cities_italy_map', 1), ('cities', 0), ('cities', 1)],
    'ets2:profile:quper-260': [(name, 0) for name in ['cities_rusmap', 'cities_pm283', 'cities_pm_me',
        'cities_volga', 'cities_altai', 'cities_sibir', 'cities_kz', 'cities_trans_siberian', 'cities_beyond', 'cities_ural']]
}
for profile, selection in selections.items():
    for number, (variable, index) in enumerate(selection, 1):
        row = cities[arrays[variable]['cityIds'][index]]
        sample = independent[variable]['samples'][index]
        assert row['gameName'] == sample['gameName'] and row['x'] == sample['x'] and row['z'] == sample['z']
        points.append({'id': profile + '/candidate-' + str(number), 'profileId': profile, 'arrayId': arrays[variable]['id'],
                       'cityId': row['id'], 'gameName': row['gameName'], 'x': row['x'], 'z': row['z'],
                       'sourceDeclarationLine': independent[variable]['startLine'], 'sourceIndex': index,
                       'source': 'Pinned upstream city array, cross-checked with independent Node audit',
                       'gameVersionCompatibilityVerified': False, 'profileVerified': False})
(ROOT / 'tests/geography/coordinate-candidates.json').write_text(json.dumps({'schemaVersion': 1, 'points': points,
    'limitations': '10 candidates per profile only check source integrity and center arithmetic. They DO NOT satisfy the verified game/map control-point acceptance criterion.'},
    ensure_ascii=False, indent=2) + '\n', encoding='utf8')
print(json.dumps({'sourceCoordinateCandidates': len(points), 'verifiedGameControlPoints': 0}))
