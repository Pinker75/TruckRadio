"""Offline validation of the deliberately small vocabulary used by our schemas.

Not a general JSON Schema implementation. Unknown keywords fail closed.
Cross-record integrity is checked separately in validate_catalog.
"""
import math
import re


class ValidationError(ValueError):
    pass


KEYS = {'$schema', '$id', '$defs', '$ref', 'title', 'description', 'type', 'const', 'enum',
        'properties', 'required', 'additionalProperties', 'items', 'minItems',
        'minLength', 'pattern', 'minimum', 'exclusiveMinimum'}


def check_schema(schema, root=None):
    root = schema if root is None else root
    if not isinstance(schema, dict) or set(schema) - KEYS:
        raise ValidationError('Unsupported schema vocabulary')
    if '$ref' in schema:
        ref = schema['$ref']
        if not ref.startswith('#/$defs/') or ref.count('/') != 2 or ref.split('/')[-1] not in root.get('$defs', {}):
            raise ValidationError('Unknown/nonlocal schema reference')
    for key in ('properties', '$defs'):
        for child in schema.get(key, {}).values():
            check_schema(child, root)
    for key in ('items', 'additionalProperties'):
        if isinstance(schema.get(key), dict):
            check_schema(schema[key], root)


def validate(value, schema, root=None, where='$'):
    if root is None:
        check_schema(schema)
    root = schema if root is None else root
    unknown = set(schema) - KEYS
    if unknown:
        raise ValidationError(f'Unsupported schema keywords: {unknown}')
    if '$ref' in schema:
        ref = schema['$ref']
        if not ref.startswith('#/$defs/') or ref.count('/') != 2:
            raise ValidationError('Only local definition refs supported')
        return validate(value, root['$defs'][ref.split('/')[-1]], root, where)
    def fail(message):
        raise ValidationError(f'{where}: {message}')
    def equal(left, right):
        if type(left) in (int, float) and type(right) in (int, float):
            return math.isfinite(left) and math.isfinite(right) and left == right
        return type(left) is type(right) and left == right
    if 'const' in schema and not equal(value, schema['const']):
        fail('Unexpected constant/version')
    if 'enum' in schema and not any(equal(value, x) for x in schema['enum']):
        fail('Value outside enum')
    kind = schema.get('type')
    kinds = kind if isinstance(kind, list) else [kind] if kind else []
    types = {'object': lambda v: isinstance(v, dict), 'array': lambda v: isinstance(v, list),
             'string': lambda v: isinstance(v, str), 'boolean': lambda v: type(v) is bool,
             'number': lambda v: type(v) in (int, float) and math.isfinite(v),
             'integer': lambda v: type(v) in (int, float) and math.isfinite(v) and int(v) == v,
             'null': lambda v: v is None}
    if any(k not in types for k in kinds):
        fail('Unknown type in schema')
    if kinds and not any(types[k](value) for k in kinds):
        fail(f'Expected {kinds}')
    if isinstance(value, dict):
        if set(schema.get('required', [])) - set(value):
            fail('Missing required properties')
        props = schema.get('properties', {})
        if schema.get('additionalProperties') is False and set(value) - set(props):
            fail('Unexpected properties')
        for key, child in value.items():
            if key in props:
                validate(child, props[key], root, where + '.' + key)
            elif isinstance(schema.get('additionalProperties'), dict):
                validate(child, schema['additionalProperties'], root, where + '.' + key)
    elif isinstance(value, list):
        if len(value) < schema.get('minItems', 0):
            fail('Too few items')
        if 'items' in schema:
            for i, child in enumerate(value):
                validate(child, schema['items'], root, f'{where}[{i}]')
    elif isinstance(value, str):
        if len(value) < schema.get('minLength', 0):
            fail('String too short')
        if 'pattern' in schema and not re.search(schema['pattern'], value):
            fail('Pattern mismatch')
    elif type(value) in (int, float):
        if not math.isfinite(value):
            fail('Nonfinite number')
        if 'minimum' in schema and value < schema['minimum']:
            fail('Below minimum')
        if 'exclusiveMinimum' in schema and value <= schema['exclusiveMinimum']:
            fail('Not above exclusive minimum')


def validate_catalog(catalog, schema):
    validate(catalog, schema)
    def index(key):
        rows = catalog[key]
        result = {r['id']: r for r in rows}
        if len(rows) != len(result):
            raise ValidationError('Duplicate ID in ' + key)
        return result
    regions, stations, streams, cities, arrays, profiles = [index(k) for k in
        ['regions', 'stations', 'streams', 'cities', 'cityArrays', 'mapProfiles']]
    for row in stations.values():
        if any(s not in streams or streams[s]['stationId'] != row['id'] for s in row['streamIds']):
            raise ValidationError('Station stream reference broken')
        if row['kind'] in ('separator', 'invalid') and row['playableCandidate']:
            raise ValidationError('Nonstation is playable')
        if row['kind'] == 'separator' and row['streamIds']:
            raise ValidationError('Separator has streams')
        if row['playableCandidate'] != any(streams[s]['status'] == 'candidate' for s in row['streamIds']):
            raise ValidationError('Playable flag disagrees with streams')
    for row in streams.values():
        if row['stationId'] not in stations or row['id'] not in stations[row['stationId']]['streamIds']:
            raise ValidationError('Orphan stream')
        if row['status'] == 'candidate' and not row['normalizedUrl']:
            raise ValidationError('Candidate stream has empty URL')
    pairs = set()
    memberships = {}
    for row in catalog['regionStations']:
        if row['regionId'] not in regions or row['stationId'] not in stations:
            raise ValidationError('RegionStation reference broken')
        pair = (row['regionId'], row['order'])
        if pair in pairs:
            raise ValidationError('Duplicate regional order')
        pairs.add(pair)
        memberships[row['stationId']] = memberships.get(row['stationId'], 0) + 1
    if set(memberships) != set(stations) or any(n != 1 for n in memberships.values()):
        raise ValidationError('Each imported entry needs exactly one regional membership')
    for region_id in regions:
        orders = sorted(order for rid, order in pairs if rid == region_id)
        if orders != list(range(len(orders))):
            raise ValidationError('Regional order is not continuous')
    for row in cities.values():
        if row['regionId'] not in regions or row['arrayId'] not in arrays:
            raise ValidationError('City reference broken')
        if row['id'] not in arrays[row['arrayId']]['cityIds']:
            raise ValidationError('City missing from its array')
    for row in arrays.values():
        if len(row['cityIds']) != len(set(row['cityIds'])) or any(c not in cities or cities[c]['arrayId'] != row['id'] for c in row['cityIds']):
            raise ValidationError('Array city reference broken')
    order = catalog['originalMergeOrder']
    if not order or len(order) != len(set(order)) or any(a not in arrays for a in order):
        raise ValidationError('Original merge references broken')
    if sum(len(arrays[a]['cityIds']) for a in order) != catalog['originalMergedCityCount']:
        raise ValidationError('Original merged count mismatch')
    if any(a['activeInOriginal'] != (a['id'] in order) for a in arrays.values()):
        raise ValidationError('Array active flag contradicts original merge order')
    for row in profiles.values():
        if row['verification'] != 'unverified' or row['enabled']:
            raise ValidationError('This importer cannot certify or enable map profiles')
        if any(a not in arrays for a in row['candidateArrayIds']):
            raise ValidationError('Profile source reference broken')
    dispositions = catalog['dispositions']
    if len(dispositions) != len(stations) or len({d['locator'] for d in dispositions}) != len(dispositions):
        raise ValidationError('Disposition count mismatch')
    if {d['stationId'] for d in dispositions} != set(stations):
        raise ValidationError('Disposition station reference broken')
