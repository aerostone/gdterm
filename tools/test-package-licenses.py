#!/usr/bin/env python3
"""Distribution regressions: omissions and stale sources must fail packaging."""
import importlib.util
import json
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('package_licenses', ROOT / 'tools/package-licenses.py')
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class DistributionTests(unittest.TestCase):
    def test_git_checkout_preserves_pinned_license_bytes(self):
        with tempfile.TemporaryDirectory() as folder:
            repo = Path(folder)
            shutil.copytree(ROOT / 'licenses', repo / 'licenses')
            if (ROOT / '.gitattributes').exists():
                shutil.copyfile(ROOT / '.gitattributes', repo / '.gitattributes')
            def git(*args):
                return subprocess.run(['git', '-C', str(repo), *args], check=True,
                                      stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            git('init')
            git('config', 'core.autocrlf', 'true')
            git('add', '.')
            shutil.rmtree(repo / 'licenses')
            git('checkout-index', '--all', '--force')
            pins = json.loads((repo / 'licenses/text-hashes.json').read_text())
            for name, expected in pins.items():
                self.assertEqual(package.digest((repo / 'licenses/third-party' / name).read_bytes()),
                                 expected, name)

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.root = self.base / 'repo'
        self.root.mkdir()
        for name in ['LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md', 'gdterm.sln',
                     'docs/LICENSING.md', 'tools/pack-source.py']:
            dest = self.root / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / name, dest)
        shutil.copytree(ROOT / 'licenses', self.root / 'licenses')
        self.cache = self.base / 'cache'
        self.pkg = self.cache / 'ssh.net/2026.0.0'
        self.pkg.mkdir(parents=True)
        (self.pkg / 'ssh.net.nuspec').write_text('<package><metadata><license type="expression">MIT</license><copyright>Renci</copyright></metadata></package>')
        (self.pkg / 'THIRD-PARTY-NOTICES.txt').write_text('Required transitive attribution\n')
        self.assets = self.base / 'project.assets.json'
        self.data = {'packageFolders': {str(self.cache): {}}, 'libraries': {
            'SSH.NET/2026.0.0': {'type': 'package', 'path': 'ssh.net/2026.0.0'}}}
        self.save_assets()
        self.out = self.base / 'dist'

    def save_assets(self):
        self.assets.write_text(json.dumps(self.data))

    def run_package(self, check=False, **kwargs):
        return package.execute(self.root, self.out, [self.assets], 'desktop', check, **kwargs)

    def test_distribution_contains_original_notices_and_matching_source(self):
        self.run_package()
        self.run_package(check=True)
        self.assertEqual((self.out / 'licenses/nuget/SSH.NET/2026.0.0/THIRD-PARTY-NOTICES.txt').read_text(),
                         'Required transitive attribution\n')
        with zipfile.ZipFile(self.out / 'SOURCE-CODE.zip') as z:
            self.assertIn('gdterm-source/licenses/upstream/KeePass-2.30-Source.zip', z.namelist())

    def test_missing_third_party_notice_fails(self):
        self.run_package()
        (self.out / 'licenses/nuget/SSH.NET/2026.0.0/THIRD-PARTY-NOTICES.txt').unlink()
        with self.assertRaises(OSError):
            self.run_package(check=True)

    def test_changed_license_fails(self):
        self.run_package()
        (self.out / 'LICENSE').write_text('GPL')
        with self.assertRaisesRegex(ValueError, 'Missing/changed'):
            self.run_package(check=True)

    def test_new_dependency_version_requires_review(self):
        self.data['libraries']['SSH.NET/999.0.0'] = {'type': 'package', 'path': 'ssh.net/2026.0.0'}
        self.save_assets()
        with self.assertRaisesRegex(ValueError, 'Unreviewed dependency/version'):
            self.run_package()

    def test_upstream_license_change_fails(self):
        p = self.pkg / 'ssh.net.nuspec'
        p.write_text(p.read_text().replace('>MIT<', '>GPL-3.0-only<'))
        with self.assertRaisesRegex(ValueError, 'License expression changed'):
            self.run_package()

    def test_runtime_original_notices_required(self):
        runtime = self.base / 'runtime/10.0.15'
        runtime.mkdir(parents=True)
        (runtime / 'LICENSE.TXT').write_bytes((ROOT / 'licenses/third-party/dotnet.txt').read_bytes())
        with self.assertRaises(OSError):
            self.run_package(runtime_folder=runtime)
        (runtime / 'THIRD-PARTY-NOTICES.TXT').write_text('Runtime third-party notices')
        self.run_package(runtime_folder=runtime)
        self.run_package(check=True, runtime_folder=runtime)

    def test_current_sources_not_git_head(self):
        (self.root / 'src').mkdir()
        source = self.root / 'src/NewFeature.cs'
        source.write_text('// actual local build source\n')
        self.run_package()
        source.write_text('// changed after packaging\n')
        with self.assertRaisesRegex(ValueError, 'source snapshot'):
            self.run_package(check=True)

    def test_corrupt_source_archive_fails(self):
        self.run_package()
        with (self.out / 'SOURCE-CODE.zip').open('ab') as f:
            f.write(b'corrupt')
        with self.assertRaisesRegex(ValueError, 'Source archive checksum'):
            self.run_package(check=True)

    def test_private_runtime_data_excluded(self):
        secrets = self.root / 'src/data'
        secrets.mkdir(parents=True)
        (secrets / 'credentials.json').write_text('not for distribution')
        self.run_package()
        with zipfile.ZipFile(self.out / 'SOURCE-CODE.zip') as z:
            self.assertFalse(any('credentials.json' in n for n in z.namelist()))

    def test_freerdp_requires_actual_openssl_licenses(self):
        engine = self.base / 'freerdp'
        engine.mkdir()
        (engine / 'LICENSE.FreeRDP.txt').write_text('Apache-2.0')
        with self.assertRaisesRegex(ValueError, 'OpenSSL'):
            self.run_package(freerdp=engine)

    def test_freerdp_keeps_nested_upstream_notices(self):
        engine = self.base / 'freerdp'
        (engine / 'licenses/OpenSSL').mkdir(parents=True)
        (engine / 'LICENSE.FreeRDP.txt').write_text('FreeRDP original license')
        (engine / 'NOTICE.gdterm.txt').write_text('gdterm modifications')
        (engine / 'licenses/OpenSSL/LICENSE.txt').write_text('OpenSSL original license')
        (engine / 'licenses/FreeRDP/codec').mkdir(parents=True)
        (engine / 'licenses/FreeRDP/codec/COPYING').write_text('codec attribution')
        self.run_package(freerdp=engine)
        self.run_package(check=True, freerdp=engine)
        path = self.out / 'licenses/native/FreeRDP/licenses/FreeRDP/codec/COPYING'
        self.assertEqual(path.read_text(), 'codec attribution')

    def test_freerdp_preserves_verified_empty_upstream_placeholder(self):
        engine = self.base / 'freerdp'
        (engine / 'licenses/OpenSSL').mkdir(parents=True)
        (engine / 'LICENSE.FreeRDP.txt').write_text('FreeRDP original license')
        (engine / 'NOTICE.gdterm.txt').write_text('gdterm modifications')
        (engine / 'licenses/OpenSSL/LICENSE.txt').write_text('OpenSSL original license')
        placeholder = Path('licenses/FreeRDP/packaging/deb/freerdp-nightly/copyright')
        (engine / placeholder).parent.mkdir(parents=True)
        (engine / placeholder).write_bytes(b'')
        self.run_package(freerdp=engine)
        self.run_package(check=True, freerdp=engine)
        self.assertEqual((self.out / 'licenses/native/FreeRDP' / placeholder).read_bytes(), b'')
        # The upstream placeholder exception must not allow a missing real license.
        (engine / 'LICENSE.FreeRDP.txt').write_bytes(b'')
        with self.assertRaisesRegex(ValueError, 'Invalid or empty license'):
            self.run_package(freerdp=engine)

    def test_unknown_empty_native_notice_still_fails(self):
        engine = self.base / 'freerdp'
        (engine / 'licenses/OpenSSL').mkdir(parents=True)
        (engine / 'LICENSE.FreeRDP.txt').write_text('FreeRDP original license')
        (engine / 'NOTICE.gdterm.txt').write_text('gdterm modifications')
        (engine / 'licenses/OpenSSL/LICENSE.txt').write_text('OpenSSL original license')
        (engine / 'licenses/OpenSSL/COPYING').write_bytes(b'')
        with self.assertRaisesRegex(ValueError, 'Invalid or empty license'):
            self.run_package(freerdp=engine)


if __name__ == '__main__':
    unittest.main(verbosity=2)
