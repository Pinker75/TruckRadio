"""Offline ETS2 data import. Python standard library only; never executes JS."""
import argparse
from collections import Counter, defaultdict
from copy import deepcopy
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import tempfile
from urllib.parse import urlsplit
import uuid

from contracts import ValidationError, validate, validate_catalog
from js_data import DataError, read

ROOT = Path(__file__).resolve().parents[2]
SCHEMAS = ROOT / 'data/schemas'
COMMIT = '58596d4dcc2eca65694ece5cd22300f18f3d8cda'
CITY_FILE = 'cities/cities-ets2.js'
STATION_FILE = 'stations/stations-europe.js'
PINNED = {CITY_FILE: 'b4a213ce2e2eb21ab9eda2ee49611fbbcb2ddaded464c0cef37b6965142f1568',
          STATION_FILE: '9d344a475577dd0bfed4cd536385b9ed286b8da3a59784575fd1db75a4614669'}
DLCS = ['Going East!', 'Scandinavia', 'Vive la France!', 'Italia', 'Beyond the Baltic Sea',
        'Road to the Black Sea', 'Iberia', 'West Balkans', 'Greece', 'Nordic Horizons']


def encoded(value):
    return (json.dumps(value, ensure_ascii=False, sort_keys=True, indent=2, allow_nan=False) + '\n').encode('utf-8')


def digest(value):
    return hashlib.sha256(encoded(value)).hexdigest()


def load(path):
    def bad_constant(value):
        raise ValidationError('Nonfinite JSON constant ' + value)
    def pairs(values):
        result = {}
        for k, v in values:
            if k in result:
                raise ValidationError('Duplicate JSON property: ' + k)
            result[k] = v
        return result
    return json.loads(Path(path).read_text(encoding='utf-8'), parse_constant=bad_constant, object_pairs_hook=pairs)


def schema(name):
    return load(SCHEMAS / (name + '.schema.json'))


def ident(kind, value):
    return kind + ':' + str(uuid.uuid5(uuid.NAMESPACE_URL, 'truckradio/ets2/' + kind + '/' + value))


def url_candidate(raw):
    diagnostics = []
    if not isinstance(raw, str):
        return None, ['url-not-string']
    normalized = raw.strip()
    if raw != normalized:
        diagnostics.append('url-trimmed')
    try:
        if not normalized or re.search(r'[\s\x00-\x1f\x7f\\]', normalized):
            raise ValueError('empty/whitespace/control/backslash')
        parts = urlsplit(normalized)
        if parts.scheme.lower() not in ('http', 'https') or not parts.hostname or parts.username is not None or parts.password is not None or parts.fragment:
            raise ValueError('unsupported scheme, authority, credentials or fragment')
        if parts.port is not None and not 1 <= parts.port <= 65535:
            raise ValueError('invalid port')
        host = parts.hostname.encode('idna').decode('ascii')
        try:
            address = ipaddress.ip_address(host)
        except ValueError:
            if host.lower() == 'localhost' or host.lower().endswith('.localhost'):
                raise ValueError('loopback host')
            if any(not label or len(label) > 63 or not re.fullmatch(r'[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?', label) for label in host.rstrip('.').split('.')):
                raise ValueError('invalid DNS label')
        else:
            if not address.is_global or address.is_multicast:
                raise ValueError('nonglobal IP literal')
        return normalized, diagnostics
    except (ValueError, UnicodeError):
        return None, diagnostics + ['url-rejected']


def assign_ids(source_rows, previous=None, reconciliation=None):
    previous = previous or {'schemaVersion': 1, 'records': []}
    reconciliation = reconciliation or {'schemaVersion': 1, 'decisions': []}
    validate(previous, schema('identity-ledger'))
    validate(reconciliation, schema('reconciliation'))
    old = {r['stationId']: r for r in previous['records']}
    if len(old) != len(previous['records']):
        raise ValidationError('Repeated identity ledger ID')
    for record in old.values():
        if record['fingerprint'] != digest({'region': record['region'], 'raw': record['raw']}):
            raise ValidationError('Ledger fingerprint does not match raw data')
    decisions = {d['newLocator']: d for d in reconciliation['decisions']}
    if len(decisions) != len(reconciliation['decisions']):
        raise ValidationError('Repeated reconciliation locator')
    if set(decisions) - {r['locator'] for r in source_rows}:
        raise ValidationError('Reconciliation has unknown new locator')
    by_fingerprint = defaultdict(list)
    for record in old.values():
        if record['active']:
            by_fingerprint[record['fingerprint']].append(record)
    assignments, used = {}, set()
    # Reserve explicit decisions first, so row order cannot steal a reconciled ID.
    for row in source_rows:
        d = decisions.get(row['locator'])
        if not d:
            continue
        if d['newFingerprint'] != row['fingerprint']:
            raise ValidationError('Stale new fingerprint in reconciliation')
        if d['action'] == 'reuse':
            prior = old.get(d['previousId'])
            if prior is None or d['previousFingerprint'] != prior['fingerprint'] or prior['stationId'] in used:
                raise ValidationError('Stale or repeated previous identity')
            assignments[row['locator']] = prior['stationId']
            used.add(prior['stationId'])
        elif d['previousId'] is not None or d['previousFingerprint'] is not None:
            raise ValidationError('new action must not name previous identity')
    for row in source_rows:
        loc = row['locator']
        if loc in assignments:
            continue
        d = decisions.get(loc)
        candidates = [r for r in by_fingerprint[row['fingerprint']] if r['stationId'] not in used]
        same_locator = [r for r in candidates if r['locator'] == loc]
        if d and d['action'] == 'new':
            candidates = []
        elif len(candidates) > 1 and len(same_locator) == 1:
            candidates = same_locator
        if len(candidates) == 1:
            station_id = candidates[0]['stationId']
        elif candidates or (old and not d):
            raise ValidationError('Explicit identity decision required for ' + loc + ' fingerprint=' + row['fingerprint'])
        else:
            suffix = 0
            station_id = ident('station', loc + '/' + row['fingerprint'])
            while station_id in old or station_id in used:
                suffix += 1
                station_id = ident('station', loc + '/' + row['fingerprint'] + '/' + str(suffix))
        used.add(station_id)
        assignments[loc] = station_id
    records = {sid: {**deepcopy(r), 'active': False} for sid, r in old.items()}
    for row in source_rows:
        sid = assignments[row['locator']]
        records[sid] = {'stationId': sid, 'locator': row['locator'], 'fingerprint': row['fingerprint'],
                        'active': True, 'region': row['region'], 'raw': row['raw']}
    ledger = {'schemaVersion': 1, 'records': sorted(records.values(), key=lambda r: r['stationId'])}
    validate(ledger, schema('identity-ledger'))
    return assignments, ledger


def compile_catalog(city_text, station_text, previous=None, reconciliation=None, mod_snapshot_hash=None, candidate_arrays=None):
    city_doc, station_doc = read(city_text), read(station_text)
    declarations = city_doc['declarations']
    if set(station_doc['declarations']) != {'stations'} or station_doc['merges']:
        raise DataError('Station input must contain only the stations declaration')
    if 'stations' in declarations or not all(k in declarations for k in ('cities', 'country_properties', 'city_properties')):
        raise DataError('Missing or inappropriate city declarations')
    country_props, city_props = declarations['country_properties'], declarations['city_properties']
    station_groups = station_doc['declarations']['stations']
    if not isinstance(station_groups, dict) or not isinstance(country_props, dict) or not isinstance(city_props, dict):
        raise DataError('Expected dictionaries')
    source_rows = []
    for region, group in station_groups.items():
        if not isinstance(group, list):
            raise DataError('Station region must be an array')
        for i, raw in enumerate(group):
            if not isinstance(raw, dict) or set(raw) - {'name', 'url', 'logo', 'relative_radius'}:
                raise DataError('Unknown station shape')
            locator = 'stations/' + region + '/' + str(i)
            source_rows.append({'locator': locator, 'region': region, 'order': i, 'raw': raw,
                                'fingerprint': digest({'region': region, 'raw': raw})})
    assignments, ledger = assign_ids(source_rows, previous, reconciliation)
    diagnostics = []
    def diagnostic(code, loc, message):
        diagnostics.append({'code': code, 'locator': loc, 'message': message})
    def prov(file, variable, loc, raw):
        return {'file': file, 'variable': variable, 'locator': loc, 'raw': raw}
    all_arrays = {k: a for k, a in declarations.items() if k == 'cities' or k.startswith('cities_')}
    if not all(isinstance(a, list) for a in all_arrays.values()):
        raise DataError('City declarations must be arrays')
    region_keys = set(country_props) | set(station_groups)
    for array in all_arrays.values():
        for c in array:
            if not isinstance(c, dict) or set(c) != {'gameName', 'realName', 'country', 'x', 'y', 'z'}:
                raise DataError('Unknown city shape')
            if any(not isinstance(c[k], str) or not c[k].strip() for k in ('gameName', 'realName', 'country')):
                raise DataError('City identifiers and names must be nonempty strings')
            if any(type(c[k]) not in (str, int, float) for k in ('x', 'y', 'z')):
                raise DataError('City coordinates must be numbers or numeric strings')
            region_keys.add(c['country'].lower())
    regions = []
    for key in sorted(region_keys):
        raw = country_props.get(key, {})
        if set(raw) - {'name', 'name_english', 'code', 'relative_radius'}:
            raise DataError('Unknown region properties')
        regions.append({'id': 'ets2:region:' + key, 'legacyKey': key,
                        'name': raw.get('name_english') or raw.get('name') or key,
                        'relativeRadius': raw.get('relative_radius', 1), 'hasStationList': key in station_groups,
                        'provenance': prov(CITY_FILE, 'country_properties', 'country_properties/' + key, raw)})
        if key not in country_props:
            diagnostic('missing-region-properties', key, 'Region retained with radius=1 and legacy key as name')
        if key not in station_groups:
            diagnostic('no-station-list', key, 'Region is valid with an empty station list')
    stations, streams, links, dispositions = [], [], [], []
    for row in source_rows:
        raw, loc = row['raw'], row['locator']
        sid = assignments[loc]
        name, raw_url = raw.get('name', ''), raw.get('url', '')
        # This exact source annotation is reviewed. Other empty URLs are rejected, not guessed as separators.
        separator = row['region'] == 'halloween' and name == 'Less scary stations follow...' and raw_url == ''
        normalized, issues = url_candidate(raw_url)
        if not isinstance(name, str):
            raise DataError('Station name must be a string')
        kind = 'separator' if separator else 'station' if normalized and name.strip() else 'invalid'
        stream_ids = []
        if not separator and raw_url:
            stream_id = ident('stream', sid)
            stream_ids.append(stream_id)
            streams.append({'id': stream_id, 'stationId': sid, 'originalUrl': raw_url,
                            'normalizedUrl': normalized if kind == 'station' else None,
                            'status': 'candidate' if kind == 'station' else 'rejected', 'diagnostics': issues})
        stations.append({'id': sid, 'name': name, 'kind': kind, 'playableCandidate': kind == 'station',
                         'streamIds': stream_ids, 'provenance': prov(STATION_FILE, 'stations', loc, raw)})
        links.append({'regionId': 'ets2:region:' + row['region'], 'stationId': sid, 'order': row['order'],
                      'relativeRadius': raw.get('relative_radius', 1)})
        result = 'separator' if separator else 'imported' if kind == 'station' else 'rejected'
        reason = 'reviewed-source-divider' if separator else 'http-url-candidate-not-live-tested' if kind == 'station' else 'empty-name-or-invalid-url'
        dispositions.append({'locator': loc, 'stationId': sid, 'result': result, 'reason': reason})
        for issue in ([] if separator else issues):
            diagnostic(issue, loc, 'URL normalization/structural check; no network request')
    cities, array_rows = [], []
    for variable, raw_cities in all_arrays.items():
        array_id = 'ets2:array:' + variable
        ids = []
        for i, raw in enumerate(raw_cities):
            loc = variable + '/' + str(i)
            props = city_props.get(raw['gameName'], {})
            if set(props) - {'relative_radius', 'relative_whitenoise'}:
                raise DataError('Unknown city properties')
            cid = ident('city', loc + '/' + digest(raw))
            ids.append(cid)
            cities.append({'id': cid, 'gameName': raw['gameName'], 'name': raw['realName'],
                           'arrayId': array_id, 'regionId': 'ets2:region:' + raw['country'].lower(),
                           **{k: float(raw[k]) for k in ('x', 'y', 'z')},
                           'relativeRadius': props.get('relative_radius', 1),
                           'relativeWhitenoise': props.get('relative_whitenoise', 1),
                           'provenance': prov(CITY_FILE, variable, loc, raw)})
        array_rows.append({'id': array_id, 'variable': variable, 'sourceLine': city_doc['lines'][variable],
                           'activeInOriginal': variable == 'cities' or variable in city_doc['merges'], 'cityIds': ids})
    merge_variables = ['cities', *city_doc['merges']]
    duplicates = Counter(c['gameName'] for v in merge_variables for c in all_arrays[v])
    for name, count in sorted(duplicates.items()):
        if count > 1:
            diagnostic('duplicate-gameName-retained', name, str(count) + ' variants retained; profile selection unresolved')
    profiles = []
    for key, name, arrays in [('dlc', 'ETS2 1.61 + released map DLCs as of 2026-11-07', []),
                              ('quper-260', 'ETS2 1.61 + DLC + Quper 260-component candidate', candidate_arrays or [])]:
        profiles.append({'id': 'ets2:profile:' + key, 'game': 'ets2', 'gameVersion': '1.61', 'name': name,
                         'verification': 'unverified', 'enabled': False,
                         # Family candidates from the static audit, NOT an active selection.
                         'candidateArrayIds': ['ets2:array:' + a for a in arrays], 'mapDlcs': DLCS,
                         'modSnapshotSha256': mod_snapshot_hash if key == 'quper-260' else None,
                         'limitations': ['No verified control points; no live-game verification',
                                         'Family candidates only; no verified selection, priorities or automatic activation',
                                         'See ETS2_GEOGRAPHY_AUDIT.md for missing families, version labels and ambiguous matches']})
    sources = [{'path': f, 'sha256': hashlib.sha256(t.encode('utf-8')).hexdigest(), 'license': 'MPL-2.0'}
               for f, t in [(CITY_FILE, city_text), (STATION_FILE, station_text)]]
    catalog = {'schemaVersion': 1, 'catalogVersion': digest(sources)[:16], 'game': 'ets2', 'upstreamCommit': COMMIT,
               'sources': sources, 'licenseNotice': 'MPL-2.0 data derivatives; original notices and full license in NOTICES.md and upstream-LICENSE.md',
               'regions': regions, 'stations': stations, 'streams': streams, 'regionStations': links,
               'cities': cities, 'cityArrays': array_rows, 'mapProfiles': profiles, 'legacyCityProperties': city_props,
               'originalMergeOrder': ['ets2:array:' + v for v in merge_variables],
               'originalMergedCityCount': sum(len(all_arrays[v]) for v in merge_variables),
               'dispositions': dispositions, 'diagnostics': diagnostics}
    validate_catalog(catalog, schema('catalog'))
    report = {'schemaVersion': 1, 'sourceStationEntries': len(source_rows),
              'stationResults': dict(Counter(d['result'] for d in dispositions)), 'streams': len(streams),
              'declaredCities': len(cities), 'cityArrays': len(array_rows),
              'originalMergedCities': catalog['originalMergedCityCount'],
              'duplicateGameNamesRetained': sum(n > 1 for n in duplicates.values()),
              'diagnosticCounts': dict(Counter(d['code'] for d in diagnostics)),
              'verifiedProfiles': 0, 'removedIdentityIds': [r['stationId'] for r in ledger['records'] if not r['active']]}
    return catalog, ledger, report


def validate_bundle(catalog, ledger):
    validate_catalog(catalog, schema('catalog'))
    validate(ledger, schema('identity-ledger'))
    active = [r for r in ledger['records'] if r['active']]
    if len({r['stationId'] for r in ledger['records']}) != len(ledger['records']):
        raise ValidationError('Duplicate ledger ID')
    if len(active) != len(catalog['stations']) or {r['stationId'] for r in active} != {s['id'] for s in catalog['stations']}:
        raise ValidationError('Catalog and ledger disagree')
    by_id = {r['stationId']: r for r in active}
    if len({r['locator'] for r in active}) != len(active):
        raise ValidationError('Duplicate active ledger locator')
    for station in catalog['stations']:
        r = by_id[station['id']]
        if station['provenance']['raw'] != r['raw'] or station['provenance']['locator'] != r['locator'] or r['fingerprint'] != digest({'region': r['region'], 'raw': r['raw']}):
            raise ValidationError('Ledger provenance mismatch')
    for stream in catalog['streams']:
        normalized, _ = url_candidate(stream['originalUrl'])
        if stream['status'] == 'candidate' and stream['normalizedUrl'] != normalized:
            raise ValidationError('Invalid normalized candidate URL')
        if stream['status'] == 'rejected' and stream['normalizedUrl'] is not None:
            raise ValidationError('Rejected URL has a playable normalized value')
        if stream['originalUrl'] != by_id[stream['stationId']]['raw'].get('url'):
            raise ValidationError('Stream does not match raw source URL')
    for link in catalog['regionStations']:
        record = by_id[link['stationId']]
        if link['regionId'] != 'ets2:region:' + record['region'] or record['locator'] != 'stations/' + record['region'] + '/' + str(link['order']):
            raise ValidationError('Regional order does not match source locator')
    stations = {s['id']: s for s in catalog['stations']}
    for d in catalog['dispositions']:
        station = stations[d['stationId']]
        expected = {'station': 'imported', 'separator': 'separator', 'invalid': 'rejected'}[station['kind']]
        if d['result'] != expected or d['locator'] != station['provenance']['locator']:
            raise ValidationError('Disposition does not match imported source')


def current_bundle(output):
    pointer = output / 'current.json'
    if not pointer.exists():
        return None
    p = load(pointer)
    if set(p) != {'schemaVersion', 'snapshot'} or type(p['schemaVersion']) is not int or p['schemaVersion'] != 1 or not re.fullmatch('[0-9a-f]{64}', p['snapshot']):
        raise ValidationError('Invalid current pointer')
    directory = output / 'snapshots' / p['snapshot']
    manifest = load(directory / 'manifest.json')
    if set(manifest) != {'schemaVersion', 'sha256'} or type(manifest['schemaVersion']) is not int or manifest['schemaVersion'] != 1 or set(manifest['sha256']) != {'catalog.json', 'identity-ledger.json', 'import-report.json'}:
        raise ValidationError('Invalid snapshot manifest')
    if digest(manifest['sha256']) != p['snapshot']:
        raise ValidationError('Snapshot digest mismatch')
    for name, expected in manifest['sha256'].items():
        if hashlib.sha256((directory / name).read_bytes()).hexdigest() != expected:
            raise ValidationError('Snapshot content hash mismatch')
    catalog, ledger = load(directory / 'catalog.json'), load(directory / 'identity-ledger.json')
    validate_bundle(catalog, ledger)
    return catalog, ledger, load(directory / 'import-report.json')


def publish(output, catalog, ledger, report):
    # Everything (including identity ledger) is committed by ONE atomic pointer replacement.
    validate_bundle(catalog, ledger)
    payloads = {'catalog.json': encoded(catalog), 'identity-ledger.json': encoded(ledger), 'import-report.json': encoded(report)}
    hashes = {k: hashlib.sha256(v).hexdigest() for k, v in payloads.items()}
    snapshot = digest(hashes)
    output.mkdir(parents=True, exist_ok=True)
    directory = output / 'snapshots' / snapshot
    if not directory.exists():
        directory.mkdir(parents=True)
        for name, content in payloads.items():
            with (directory / name).open('xb') as f:
                f.write(content)
                f.flush()
                os.fsync(f.fileno())
        with (directory / 'manifest.json').open('xb') as f:
            f.write(encoded({'schemaVersion': 1, 'sha256': hashes}))
            f.flush()
            os.fsync(f.fileno())
    # Also verify an already existing directory; do not trust its content-addressed name.
    for name, content in payloads.items():
        if (directory / name).read_bytes() != content:
            raise ValidationError('Existing snapshot differs; current is not replaced')
    if load(directory / 'manifest.json') != {'schemaVersion': 1, 'sha256': hashes}:
        raise ValidationError('Existing manifest differs')
    fd, temporary = tempfile.mkstemp(prefix='current-', suffix='.tmp', dir=output)
    try:
        with os.fdopen(fd, 'wb') as f:
            f.write(encoded({'schemaVersion': 1, 'snapshot': snapshot}))
            f.flush()
            os.fsync(f.fileno())
        os.replace(temporary, output / 'current.json')
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
    return snapshot


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'data/catalogs/ets2')
    parser.add_argument('--reconciliation', type=Path)
    parser.add_argument('--verify', action='store_true')
    args = parser.parse_args()
    args.output = args.output.resolve()
    if not args.output.is_relative_to(ROOT / 'data/catalogs'):
        raise ValidationError('CLI output must be inside project data/catalogs')
    if args.verify:
        bundle = current_bundle(args.output)
        if bundle is None:
            raise ValidationError('No current bundle')
        print(json.dumps({'valid': True, 'report': bundle[2]}, ensure_ascii=False))
        return
    source = ROOT / 'source/ets2-local-radio/web'
    texts = {}
    for name, expected in PINNED.items():
        raw = (source / name).read_bytes()
        if hashlib.sha256(raw).hexdigest() != expected:
            raise DataError('Pinned source changed: ' + name)
        texts[name] = raw.decode('utf-8')
    before = current_bundle(args.output)
    decisions = load(args.reconciliation) if args.reconciliation else None
    mod_hash = hashlib.sha256((ROOT / 'references/quper-mega-boosty-map-161.txt').read_bytes()).hexdigest()
    comparison = load(ROOT / 'references/quper-260-geography-comparison.json')
    candidates = sorted({a for row in comparison['rows'] if row['status'] in ('CANDIDATE', 'VERSION_LABEL_MISMATCH')
                         for a in row['candidateArrays']})
    catalog, ledger, report = compile_catalog(texts[CITY_FILE], texts[STATION_FILE],
                                             previous=before[1] if before else None,
                                             reconciliation=decisions, mod_snapshot_hash=mod_hash, candidate_arrays=candidates)
    if report['sourceStationEntries'] != 2111 or report['originalMergedCities'] != 2068 or report['duplicateGameNamesRetained'] != 192:
        raise ValidationError('Pinned baseline counts differ')
    snapshot = publish(args.output, catalog, ledger, report)
    print(json.dumps({'snapshot': snapshot, 'report': report}, ensure_ascii=False))


if __name__ == '__main__':
    try:
        main()
    except (ValueError, OSError, KeyError, TypeError) as exc:
        raise SystemExit('Import rejected: ' + str(exc))
