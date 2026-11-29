import csv
from copy import deepcopy
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools/catalog-import'))
import catalog_import as imp
from contracts import ValidationError, validate, validate_catalog
from js_data import DataError, read


def fixture(stations=None, cities=None):
    stations = stations if stations is not None else {'test': [
        {'name': 'First', 'url': 'https://radio.example/first'},
        {'name': 'Second', 'url': 'https://radio.example/second'}]}
    cities = cities if cities is not None else [{'gameName': 'town', 'realName': 'Town', 'country': 'test', 'x': '0', 'y': '0', 'z': '0'}]
    city_text = 'var country_properties={test:{name:"Test",relative_radius:1}};\nvar city_properties={town:{relative_radius:1.5,relative_whitenoise:0.8}};\nvar cities=' + json.dumps(cities) + ';\n'
    return city_text, 'var stations=' + json.dumps(stations) + ';'


def changed_decision(old, locator, raw, region='test', action='reuse'):
    record = next(r for r in old['records'] if r['locator'] == locator)
    return {'schemaVersion': 1, 'decisions': [{'newLocator': locator, 'newFingerprint': imp.digest({'region': region, 'raw': raw}),
                                            'action': action, 'previousId': record['stationId'] if action == 'reuse' else None,
                                            'previousFingerprint': record['fingerprint'] if action == 'reuse' else None}]}


class ParserTests(unittest.TestCase):
    def test_literals_comments_escapes_and_trailing_commas(self):
        result = read('/* ignored var stations={bad:call()} */ var stations={test:[{name:"a\\u0042\\x43", url:"https://example/a//b",},],}; // x')
        self.assertEqual(result['declarations']['stations']['test'][0]['name'], 'aBC')

    def test_original_array_survives_concat(self):
        r = read('var cities=[1];var cities_more=[2];cities=cities.concat(cities_more);')
        self.assertEqual(r['declarations']['cities'], [1])
        self.assertEqual(r['environment']['cities'], [1, 2])

    def test_reject_execution_forms(self):
        attacks = ['var stations=process.exit();', 'var stations={x:require("fs")};',
                   'var stations={x:(function(){return 1})()};', 'var stations={...other};',
                   'var stations={[key]:1};', 'var stations={};fetch("https://example");',
                   'var stations=`template`;', 'var stations={x:NaN};',
                   'var stations={x:1e999};', 'var stations={__proto__: {x:1}};',
                   'var stations={x:1,x:2};', 'var unknown={};',
                   'var stations={}var cities=[];', '/* unclosed']
        for text in attacks:
            with self.subTest(text=text), self.assertRaises(DataError):
                read(text)

    def test_reject_nested_bomb(self):
        with self.assertRaises(DataError):
            read('var stations=' + '[' * 70 + '0' + ']' * 70 + ';')

    def test_reject_unpaired_surrogate(self):
        with self.assertRaises(DataError):
            read('var stations={x:"\\uD800"};')

    def test_reject_recursive_repeated_and_unknown_merge(self):
        for suffix in ['cities=cities.concat(cities);', 'cities=cities.concat(cities_nope);',
                       'cities=cities.concat(cities_more);cities=cities.concat(cities_more);']:
            with self.subTest(suffix=suffix), self.assertRaises(DataError):
                read('var cities=[];var cities_more=[];' + suffix)


class ImportTests(unittest.TestCase):
    def setUp(self):
        self.city, self.station = fixture()
        self.catalog, self.ledger, self.report = imp.compile_catalog(self.city, self.station)

    def test_repeat_is_byte_identical(self):
        fresh = imp.compile_catalog(self.city, self.station, previous=self.ledger)
        self.assertEqual(imp.encoded((self.catalog, self.ledger, self.report)), imp.encoded(fresh))

    def test_reorder_preserves_ids(self):
        source = read(self.station)['declarations']['stations']
        source['test'].reverse()
        c, _, _ = imp.compile_catalog(self.city, 'var stations=' + json.dumps(source), previous=self.ledger)
        self.assertEqual([s['id'] for s in c['stations']], list(reversed([s['id'] for s in self.catalog['stations']])))

    def test_name_and_url_update_requires_explicit_mapping(self):
        source = read(self.station)['declarations']['stations']
        source['test'][0] = {'name': 'Renamed', 'url': 'https://radio.example/new-address'}
        text = 'var stations=' + json.dumps(source)
        with self.assertRaisesRegex(ValidationError, 'Explicit identity'):
            imp.compile_catalog(self.city, text, previous=self.ledger)
        decision = changed_decision(self.ledger, 'stations/test/0', source['test'][0])
        c, _, _ = imp.compile_catalog(self.city, text, previous=self.ledger, reconciliation=decision)
        favorite_ids = [self.catalog['stations'][0]['id']]
        self.assertEqual(c['stations'][0]['id'], favorite_ids[0])
        self.assertEqual(c['stations'][0]['streamIds'], self.catalog['stations'][0]['streamIds'])
        self.assertTrue(set(favorite_ids).issubset(s['id'] for s in c['stations']))

    def test_stale_reconciliation_cannot_reuse_identity(self):
        decision = changed_decision(self.ledger, 'stations/test/0', {'name': 'wrong', 'url': 'https://example/wrong'})
        with self.assertRaises(ValidationError):
            imp.compile_catalog(self.city, self.station, previous=self.ledger, reconciliation=decision)

    def test_stale_previous_fingerprint_rejected(self):
        source = read(self.station)['declarations']['stations']
        decision = changed_decision(self.ledger, 'stations/test/0', source['test'][0])
        decision['decisions'][0]['previousFingerprint'] = '0' * 64
        with self.assertRaises(ValidationError):
            imp.compile_catalog(self.city, self.station, previous=self.ledger, reconciliation=decision)

    def test_unknown_reconciliation_locator_rejected(self):
        decision = changed_decision(self.ledger, 'stations/test/0', {})
        decision['decisions'][0]['newLocator'] = 'stations/test/99'
        with self.assertRaises(ValidationError):
            imp.compile_catalog(self.city, self.station, previous=self.ledger, reconciliation=decision)

    def test_same_url_is_not_station_identity(self):
        c, _, _ = imp.compile_catalog(*fixture({'test': [{'name': 'A', 'url': 'https://radio.example/shared'}, {'name': 'B', 'url': 'https://radio.example/shared'}]}))
        self.assertEqual(len({s['id'] for s in c['stations']}), 2)
        self.assertEqual(len({s['id'] for s in c['streams']}), 2)

    def test_removed_identity_retained_as_tombstone(self):
        source = read(self.station)['declarations']['stations']
        source['test'].pop()
        c, ledger, report = imp.compile_catalog(self.city, 'var stations=' + json.dumps(source), previous=self.ledger)
        self.assertEqual(len(c['stations']), 1)
        self.assertEqual(len(ledger['records']), 2)
        self.assertEqual(len(report['removedIdentityIds']), 1)

    def test_new_station_needs_explicit_new_decision(self):
        source = read(self.station)['declarations']['stations']
        raw = {'name': 'New station', 'url': 'https://radio.example/new'}
        source['test'].append(raw)
        text = 'var stations=' + json.dumps(source)
        with self.assertRaises(ValidationError):
            imp.compile_catalog(self.city, text, previous=self.ledger)
        decision = {'schemaVersion': 1, 'decisions': [{'newLocator': 'stations/test/2', 'newFingerprint': imp.digest({'region': 'test', 'raw': raw}), 'action': 'new', 'previousId': None, 'previousFingerprint': None}]}
        c, _, _ = imp.compile_catalog(self.city, text, previous=self.ledger, reconciliation=decision)
        self.assertEqual(c['stations'][:2], self.catalog['stations'])
        self.assertEqual(len(c['stations']), 3)

    def test_known_separator_and_unknown_empty(self):
        c, _, r = imp.compile_catalog(*fixture({'halloween': [{'name': 'Less scary stations follow...', 'url': ''}, {'name': 'Broken station', 'url': ''}]}))
        self.assertEqual([s['kind'] for s in c['stations']], ['separator', 'invalid'])
        self.assertEqual(c['streams'], [])
        self.assertEqual(r['stationResults'], {'separator': 1, 'rejected': 1})

    def test_whitespace_normalized_with_warning(self):
        c, _, _ = imp.compile_catalog(*fixture({'test': [{'name': 'Trim', 'url': ' https://radio.example/live '}]}))
        self.assertEqual(c['streams'][0]['normalizedUrl'], 'https://radio.example/live')
        self.assertEqual(c['streams'][0]['originalUrl'], ' https://radio.example/live ')
        self.assertIn('url-trimmed', c['streams'][0]['diagnostics'])

    def test_url_rejections(self):
        for url in ['', 'file:///private', 'javascript:alert(1)', 'https://user:password@radio.example/',
                    'http://127.0.0.1:8000/', 'http://192.168.1.1/', 'http://[::1]/',
                    'http://localhost/', 'https://radio.example/a#fragment', 'https://radio.example:99999/',
                    'https://radio.example/a b', 'https://radio.example/a\\b']:
            with self.subTest(url=url):
                self.assertIsNone(imp.url_candidate(url)[0])

    def test_city_zero_coordinates_are_preserved(self):
        self.assertEqual(self.catalog['cities'][0]['x'], 0)
        self.assertEqual(self.catalog['cities'][0]['relativeRadius'], 1.5)
        self.assertEqual(self.catalog['cities'][0]['relativeWhitenoise'], 0.8)

    def test_city_types_are_not_coerced_from_booleans(self):
        for key, value in [('country', 5), ('gameName', ''), ('x', True)]:
            cities = [{'gameName': 'town', 'realName': 'Town', 'country': 'test', 'x': '0', 'y': '0', 'z': '0'}]
            cities[0][key] = value
            with self.subTest(key=key), self.assertRaises(DataError):
                imp.compile_catalog(*fixture(cities=cities))

    def test_schema_numeric_equality_does_not_treat_boolean_as_number(self):
        validate(1.0, {'type': 'integer', 'const': 1})
        with self.assertRaises(ValidationError):
            validate(True, {'const': 1})

    def test_nonfinite_and_nonpositive_city_values_rejected(self):
        for field, value in [('x', 'NaN'), ('z', 'Infinity'), ('y', '1e999')]:
            cities = [{'gameName': 'town', 'realName': 'Town', 'country': 'test', 'x': '0', 'y': '0', 'z': '0'}]
            cities[0][field] = value
            with self.subTest(field=field), self.assertRaises(ValidationError):
                imp.compile_catalog(*fixture(cities=cities))
        for field in ['relative_radius', 'relative_whitenoise']:
            city = self.city.replace('relative_radius:1.5', 'relative_radius:0') if field == 'relative_radius' else self.city.replace('relative_whitenoise:0.8', 'relative_whitenoise:0')
            with self.subTest(field=field), self.assertRaises(ValidationError):
                imp.compile_catalog(city, self.station)

    def test_unknown_fields_are_not_silently_lost(self):
        with self.assertRaises(DataError):
            imp.compile_catalog(*fixture({'test': [{'name': 'N', 'url': 'https://example/', 'executable': 'oops'}]}))

    def test_profiles_disabled_and_invalid_refs_rejected(self):
        self.assertTrue(all(not p['enabled'] and p['verification'] == 'unverified' for p in self.catalog['mapProfiles']))
        c = deepcopy(self.catalog)
        c['mapProfiles'][0]['enabled'] = True
        with self.assertRaises(ValidationError):
            validate_catalog(c, imp.schema('catalog'))
        c = deepcopy(self.catalog)
        c['cities'][0]['regionId'] = 'missing'
        with self.assertRaises(ValidationError):
            validate_catalog(c, imp.schema('catalog'))

    def test_missing_membership_and_duplicate_ids_rejected(self):
        for change in ['membership', 'duplicate', 'bad-version']:
            c = deepcopy(self.catalog)
            if change == 'membership': c['regionStations'].pop()
            elif change == 'duplicate': c['stations'].append(c['stations'][0])
            else: c['schemaVersion'] = 999
            with self.subTest(change=change), self.assertRaises(ValidationError):
                validate_catalog(c, imp.schema('catalog'))

    def test_unknown_schema_keyword_fails_closed(self):
        s = imp.schema('catalog')
        s['$defs']['Station']['unsupportedKeyword'] = True
        with self.assertRaises(ValidationError):
            validate(self.catalog, s)

    def test_ledger_catalog_disagreement_rejected(self):
        ledger = deepcopy(self.ledger)
        ledger['records'][0]['raw']['name'] = 'Tampered'
        with self.assertRaises(ValidationError):
            imp.validate_bundle(self.catalog, ledger)

    def test_candidate_file_url_cannot_pass_bundle_validation(self):
        c = deepcopy(self.catalog)
        c['streams'][0]['originalUrl'] = c['streams'][0]['normalizedUrl'] = 'file:///bad'
        with self.assertRaises(ValidationError):
            imp.validate_bundle(c, self.ledger)

    def test_stream_and_disposition_must_match_provenance(self):
        for field in ['stream', 'disposition', 'order']:
            c = deepcopy(self.catalog)
            if field == 'stream':
                c['streams'][0]['originalUrl'] = c['streams'][0]['normalizedUrl'] = 'https://different.example/live'
            elif field == 'disposition':
                c['dispositions'][0]['result'] = 'rejected'
            else:
                c['regionStations'][0]['stationId'], c['regionStations'][1]['stationId'] = c['regionStations'][1]['stationId'], c['regionStations'][0]['stationId']
            with self.subTest(field=field), self.assertRaises(ValidationError):
                imp.validate_bundle(c, self.ledger)


class PublicationTests(unittest.TestCase):
    def setUp(self):
        base = ROOT / 'lab/stage2/test-work'
        base.mkdir(parents=True, exist_ok=True)
        assert base.resolve().is_relative_to(ROOT)
        self.temp = tempfile.TemporaryDirectory(dir=base)
        self.addCleanup(self.temp.cleanup)
        self.out = Path(self.temp.name)
        self.bundle = imp.compile_catalog(*fixture())
        self.snapshot = imp.publish(self.out, *self.bundle)

    def test_valid_roundtrip_and_deterministic_snapshot(self):
        self.assertEqual(imp.current_bundle(self.out), self.bundle)
        self.assertEqual(imp.publish(self.out, *self.bundle), self.snapshot)

    def test_invalid_catalog_does_not_replace_good_pointer(self):
        before = (self.out / 'current.json').read_bytes()
        c, l, r = deepcopy(self.bundle)
        c['cities'][0]['x'] = float('nan')
        with self.assertRaises(ValidationError): imp.publish(self.out, c, l, r)
        self.assertEqual((self.out / 'current.json').read_bytes(), before)
        self.assertEqual(imp.current_bundle(self.out), self.bundle)

    def test_pointer_replace_failure_preserves_previous(self):
        before = (self.out / 'current.json').read_bytes()
        c, l, r = deepcopy(self.bundle)
        c['catalogVersion'] = 'changed-candidate'
        with patch.object(imp.os, 'replace', side_effect=OSError('simulated interrupted replace')):
            with self.assertRaises(OSError): imp.publish(self.out, c, l, r)
        self.assertEqual((self.out / 'current.json').read_bytes(), before)
        self.assertEqual(imp.current_bundle(self.out), self.bundle)

    def test_write_failure_preserves_previous(self):
        before = (self.out / 'current.json').read_bytes()
        c, l, r = deepcopy(self.bundle)
        c['catalogVersion'] = 'incomplete-candidate'
        with patch.object(imp.os, 'fsync', side_effect=OSError('simulated disk failure')):
            with self.assertRaises(OSError): imp.publish(self.out, c, l, r)
        self.assertEqual((self.out / 'current.json').read_bytes(), before)
        self.assertEqual(imp.current_bundle(self.out), self.bundle)

    def test_corrupt_snapshot_is_rejected(self):
        file = self.out / 'snapshots' / self.snapshot / 'catalog.json'
        file.write_text('{}', encoding='utf8')
        with self.assertRaises(ValidationError): imp.current_bundle(self.out)
        with self.assertRaises(ValidationError): imp.publish(self.out, *self.bundle)

    def test_pointer_traversal_rejected(self):
        (self.out / 'current.json').write_text('{"schemaVersion":1,"snapshot":"../../outside"}', encoding='utf8')
        with self.assertRaises(ValidationError): imp.current_bundle(self.out)

    def test_boolean_is_not_pointer_version(self):
        (self.out / 'current.json').write_bytes(imp.encoded({'schemaVersion': True, 'snapshot': self.snapshot}))
        with self.assertRaises(ValidationError): imp.current_bundle(self.out)

    def test_nonfinite_json_and_duplicate_keys_rejected(self):
        p = self.out / 'bad.json'
        for text in ['{"x":NaN}', '{"x":1,"x":2}']:
            p.write_text(text, encoding='utf8')
            with self.assertRaises(ValidationError): imp.load(p)


class PinnedCatalogTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.catalog, cls.ledger, cls.report = imp.current_bundle(ROOT / 'data/catalogs/ets2')

    def test_all_2111_entries_accounted(self):
        self.assertEqual(self.report['sourceStationEntries'], 2111)
        self.assertEqual(self.report['stationResults'], {'imported': 2109, 'separator': 1, 'rejected': 1})
        self.assertEqual(len(self.catalog['dispositions']), 2111)
        self.assertEqual(len({s['id'] for s in self.catalog['stations']}), 2111)

    def test_original_arrays_match_independent_audit(self):
        audit = imp.load(ROOT / 'references/ets2-geography-source-inventory.json')
        by_name = {a['variable']: a for a in self.catalog['cityArrays']}
        self.assertEqual(len(by_name), 57)
        for a in audit['arrays']:
            self.assertEqual(len(by_name[a['name']]['cityIds']), a['count'])
            self.assertEqual(by_name[a['name']]['activeInOriginal'], a['activeInOriginal'])
        self.assertEqual(self.report['originalMergedCities'], 2068)
        self.assertEqual(self.report['duplicateGameNamesRetained'], 192)
        self.assertEqual(len(self.catalog['legacyCityProperties']), 552)

    def test_invalid_station_retained_with_raw_url(self):
        station = next(s for s in self.catalog['stations'] if s['provenance']['locator'] == 'stations/malta/20')
        self.assertEqual(station['name'], 'RTK103')
        self.assertEqual(station['kind'], 'invalid')
        self.assertEqual(station['provenance']['raw']['url'], 'https://s2.radio.co/s955b1ced9/listen#.mp3')

    def test_missing_station_regions_exist(self):
        regions = {r['legacyKey']: r for r in self.catalog['regions']}
        for key in ['christmas', 'liecht']:
            self.assertIn(key, regions)
            self.assertFalse(regions[key]['hasStationList'])

    def test_source_hashes_and_profiles(self):
        for source in self.catalog['sources']:
            self.assertEqual(source['sha256'], imp.PINNED[source['path']])
        self.assertEqual(len(self.catalog['mapProfiles']), 2)
        self.assertTrue(all(not p['enabled'] for p in self.catalog['mapProfiles']))
        self.assertEqual(len(self.catalog['mapProfiles'][0]['mapDlcs']), 10)


if __name__ == '__main__':
    unittest.main()
