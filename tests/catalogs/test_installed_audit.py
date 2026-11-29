"""Synthetic archive tests only; never writes into game or mod folders."""
import io
import json
from pathlib import Path
import struct
import sys
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'audit'))
import inspect_installed_ets2 as audit


class InstalledAuditTests(unittest.TestCase):
    def test_archive_signatures(self):
        self.assertEqual(audit.signature(b'PK\x03\x04'), 'zip-candidate')
        self.assertEqual(audit.signature(b'SCS#' + struct.pack('<H', 2)), 'HashFS-2')
        self.assertEqual(audit.signature(b'SCS#' + struct.pack('<H', 1)), 'HashFS-1')
        self.assertEqual(audit.signature(b'AEM!'), 'opaque-41454d21')

    def test_comment_fields_do_not_become_versions_or_cities(self):
        text = '''/* package_version: "wrong" */
package_version: "2.84"
compatible_versions[]: "1.61.*"
// city_data : city.fake { }
/*
city_data : city.fake2 { }
*/
city_data : city.real { }
'''
        self.assertEqual(audit.manifest_fields(text)['package_version'], '2.84')
        self.assertEqual(audit.city_fields(text)['unitIds'], ['city.real'])

    def test_manifest_does_not_collect_author_or_contact(self):
        fields = audit.manifest_fields('author: "Example"\ncontact: "private"\ndisplay_name: "Map // not a comment"\npackage_version: "1.0"')
        self.assertEqual(fields, {'display_name': 'Map // not a comment', 'package_version': '1.0'})

    def test_label_offsets_are_not_absolute_coordinates(self):
        fields = audit.city_fields('city_data: city.test {\ncountry: denmark\nmap_x_offsets[]: -12\nmap_y_offsets[]: 5\ncity_name: "Test"\n}')
        self.assertTrue(fields['hasMapLabelOffsets'])
        self.assertEqual(fields['absoluteCoordinateFieldCandidates'], [])

    def test_plain_and_binary_text(self):
        self.assertEqual(audit.text_view(b'SiiNunit\n{}'), 'SiiNunit\n{}')
        self.assertIsNone(audit.text_view(b'\x00\x01binary'))
        self.assertIsNone(audit.text_view(b'\xff\xfe'))

    def test_virtual_archive_paths_are_not_host_paths(self):
        self.assertEqual(audit.virtual_path('def\\city\\town.sii'), 'def/city/town.sii')
        for path in ['../profile.sii', '/absolute', 'D:/absolute', 'def/../profile', 'def//city/town']:
            self.assertIsNone(audit.virtual_path(path))

    def test_encrypted_entry_is_not_opened(self):
        class NeverOpen:
            def open(self, *args):
                raise AssertionError('Encrypted entry was opened')
        info = zipfile.ZipInfo('manifest.sii')
        info.flag_bits = 1
        info.file_size = 50
        self.assertEqual(audit.safe_read(NeverOpen(), info, 100), (None, 'encrypted-entry', 100))

    def test_oversize_entry_is_not_opened(self):
        class NeverOpen:
            def open(self, *args):
                raise AssertionError('Oversize entry was opened')
        info = zipfile.ZipInfo('def/city/town.sii')
        info.file_size = audit.MAX_TEXT + 1
        self.assertEqual(audit.safe_read(NeverOpen(), info, info.file_size)[1], 'text-size-budget')

    def test_safe_zip_read_does_not_extract_files(self):
        memory = io.BytesIO()
        with zipfile.ZipFile(memory, 'w', compression=zipfile.ZIP_DEFLATED) as archive:
            archive.writestr('manifest.sii', b'package_version: "1.0"')
        with zipfile.ZipFile(io.BytesIO(memory.getvalue()), 'r') as archive:
            payload, status, budget = audit.safe_read(archive, archive.infolist()[0], 100)
            self.assertEqual(status, 'read')
            self.assertEqual(payload, b'package_version: "1.0"')
            self.assertEqual(budget, 100 - len(payload))


if __name__ == '__main__':
    result = unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(InstalledAuditTests))
    evidence = {'passed': result.wasSuccessful(), 'testsRun': result.testsRun, 'failures': len(result.failures),
                'errors': len(result.errors), 'testGameFilesWritten': False}
    out = ROOT / 'lab/stage2c'
    out.mkdir(parents=True, exist_ok=True)
    (out / 'audit-tests.json').write_text(json.dumps(evidence, indent=2) + '\n', encoding='utf8')
    raise SystemExit(0 if result.wasSuccessful() else 1)
