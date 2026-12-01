#!/usr/bin/env python3
"""Distribution contracts: complete payload, safe archives, native launchers."""
import hashlib
import ctypes.util
import json
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import tarfile
import unittest
import time
import zipfile

import package


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class DistributionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.publish = self.root / 'publish'
        self.publish.mkdir()

    def fixture(self, rid='linux-x64'):
        system = rid.split('-')[0]
        native = {'win': 'coreclr.dll', 'linux': 'libcoreclr.so', 'osx': 'libcoreclr.dylib'}[system]
        host = 'Gdterm.Desktop' + ('.exe' if system == 'win' else '')
        for name in (host, native, 'Gdterm.Desktop.dll', 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md', 'LICENSING.md'):
            (self.publish / name).write_text('fixture ' + name, encoding='utf-8')
        (self.publish / 'Gdterm.Desktop.runtimeconfig.json').write_text(json.dumps({
            'runtimeOptions': {'includedFrameworks': [{'name': 'Microsoft.NETCore.App', 'version': '10.0.0'}]}}))
        (self.publish / 'Gdterm.Desktop.deps.json').write_text(json.dumps({'runtimeTarget': {'name': '.NETCoreApp,Version=v10.0/' + rid}}))
        (self.publish / 'licenses').mkdir()
        (self.publish / 'licenses/manifest.json').write_text(json.dumps({'schema': 1, 'profile': 'desktop', 'files': {'LICENSE': sha(self.publish / 'LICENSE')}}))
        with zipfile.ZipFile(self.publish / 'SOURCE-CODE.zip', 'w') as z:
            z.writestr('gdterm-source/LICENSE', 'fixture source')
        (self.publish / 'SOURCE-INFO.json').write_text(json.dumps({'archive': 'SOURCE-CODE.zip', 'archive_sha256': sha(self.publish / 'SOURCE-CODE.zip'), 'files': {'LICENSE': hashlib.sha256(b'fixture source').hexdigest()}}))
        return self.publish / host

    def build(self, rid='linux-x64'):
        archive = package.build(self.publish, rid, '0.1.42', self.root / 'output')
        root = package.extract(archive, self.root / ('extracted-' + rid))
        return archive, root, package.verify(root)

    def test_all_platform_containers_and_payload(self):
        for rid in package.RIDS:
            with self.subTest(rid=rid), tempfile.TemporaryDirectory() as temp:
                previous = self.publish
                self.publish = Path(temp)
                self.fixture(rid)
                _, root, manifest = self.build(rid)
                self.assertEqual(manifest['rid'], rid)
                self.assertEqual(manifest['version'], '0.1.42')
                self.assertTrue((root / manifest['payload'] / 'SOURCE-CODE.zip').is_file())
                if rid.startswith('osx-'):
                    info = plistlib.loads((root / 'Contents/Info.plist').read_bytes())
                    self.assertEqual(info['CFBundleExecutable'], 'Gdterm.Desktop')
                    self.assertEqual(info['CFBundleShortVersionString'], '0.1.42')
                    self.assertEqual((root / 'Contents/Resources/gdterm.icns').read_bytes()[:4], b'icns')
                self.publish = previous

    def test_requires_self_contained_payload_and_matching_rid(self):
        self.fixture()
        with self.assertRaisesRegex(ValueError, 'RID'):
            package.build(self.publish, 'linux-arm64', '0.1.42', self.root / 'out')
        (self.publish / 'libcoreclr.so').unlink()
        with self.assertRaisesRegex(ValueError, 'libcoreclr'):
            package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')

    def test_framework_dependent_publish_is_rejected(self):
        self.fixture()
        (self.publish / 'Gdterm.Desktop.runtimeconfig.json').write_text('{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App"}}}')
        with self.assertRaisesRegex(ValueError, 'self-contained'):
            package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')

    def test_missing_or_tampered_license_and_source_rejected(self):
        self.fixture()
        (self.publish / 'LICENSE').write_text('changed')
        with self.assertRaisesRegex(ValueError, 'license'):
            package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')
        (self.publish / 'LICENSE').write_text('fixture LICENSE')
        (self.publish / 'SOURCE-CODE.zip').write_bytes(b'corrupt')
        with self.assertRaisesRegex(ValueError, 'source'):
            package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')

    def test_data_and_symlinks_rejected(self):
        self.fixture()
        (self.publish / 'data').mkdir()
        with self.assertRaisesRegex(ValueError, 'data'):
            package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')
        (self.publish / 'data').rmdir()
        if os.name != 'nt':
            (self.publish / 'alias').symlink_to(self.publish / 'LICENSE')
            with self.assertRaisesRegex(ValueError, 'symlink'):
                package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')

    def test_invalid_version_rid_and_nested_output_rejected(self):
        self.fixture()
        for rid, version, out in [('linux-x64', '../evil', self.root / 'out'), ('unknown', '0.1.42', self.root / 'out'), ('linux-x64', '0.1.42', self.publish / 'out')]:
            with self.subTest(rid=rid, version=version), self.assertRaises(ValueError):
                package.build(self.publish, rid, version, out)

    def test_no_overwrite_and_checksum(self):
        self.fixture()
        archive, _, _ = self.build()
        original = archive.read_bytes()
        self.assertEqual(archive.with_name(archive.name + '.sha256').read_text().split()[0], sha(archive))
        with self.assertRaises(FileExistsError):
            package.build(self.publish, 'linux-x64', '0.1.42', archive.parent)
        self.assertEqual(archive.read_bytes(), original)

    def test_manifest_tamper_and_extra_files_rejected(self):
        self.fixture()
        _, root, m = self.build()
        p = root / m['payload'] / 'Gdterm.Desktop.dll'
        p.write_text('changed')
        with self.assertRaisesRegex(ValueError, 'hash'):
            package.verify(root)
        p.write_text('fixture Gdterm.Desktop.dll')
        (root / 'unexpected').write_text('extra')
        with self.assertRaisesRegex(ValueError, 'inventory'):
            package.verify(root)

    def test_archive_traversal_rejected(self):
        bad = self.root / 'bad.zip'
        with zipfile.ZipFile(bad, 'w') as z:
            z.writestr('../outside', 'no')
        with self.assertRaises(ValueError):
            package.extract(bad, self.root / 'unpack')
        self.assertFalse((self.root / 'outside').exists())

    def test_tar_traversal_and_symlink_rejected(self):
        for name, link in (('../outside', False), ('root/link', True)):
            with self.subTest(name=name):
                bad = self.root / 'bad.tar.gz'
                with tarfile.open(bad, 'w:gz') as archive:
                    info = tarfile.TarInfo(name)
                    if link:
                        info.type = tarfile.SYMTYPE
                        info.linkname = '../../outside'
                    archive.addfile(info)
                with self.assertRaises(ValueError):
                    package.extract(bad, self.root / 'bad-unpack')
        self.assertFalse((self.root / 'outside').exists())

    @unittest.skipIf(os.name == 'nt', 'Unix executable permission contract')
    def test_lost_execution_permission_rejected(self):
        self.fixture()
        _, root, m = self.build()
        (root / m['executable']).chmod(0o644)
        with self.assertRaisesRegex(ValueError, 'permission'):
            package.verify(root)

    @unittest.skipIf(os.name == 'nt', 'POSIX launcher and menu script')
    def test_launcher_arguments_and_menu_lifecycle_in_special_path(self):
        host = self.fixture()
        host.write_text('#!/bin/sh\nprintf "%s\\0" "$#" "$@" > "$GDT_CAPTURE"\n')
        archive = package.build(self.publish, 'linux-x64', '0.1.42', self.root / 'out')
        root = package.extract(archive, self.root / '目录 space "quote" $dollar `tick` %slash\\ apostrophe\'')
        self.assertTrue(os.access(root / 'gdterm', os.X_OK))
        capture = self.root / 'captured'
        data = self.root / 'user data'
        data.mkdir()
        (data / 'keep').write_text('credentials remain')
        env = dict(os.environ, GDT_CAPTURE=str(capture), XDG_DATA_HOME=str(data))
        subprocess.run([str(root / 'gdterm'), '--data-dir', 'a b', 'literal $`%'], env=env, cwd='/', check=True)
        self.assertEqual(capture.read_bytes(), b'3\0--data-dir\0a b\0literal $`%\0')
        menu = data / 'applications/gdterm.desktop'
        installer = root / 'install-desktop.sh'
        for _ in range(2):
            subprocess.run([str(installer), '--install'], env=env, check=True, capture_output=True)
        self.assertIn('Type=Application', menu.read_text())
        self.assertIn('%%slash', menu.read_text())
        if sys.platform == 'linux' and ctypes.util.find_library('gio-2.0'):
            capture.unlink()
            validation = subprocess.run([sys.executable, str(package.HERE / 'menu_validation.py'), str(menu), '--launch'],
                                        env=env, capture_output=True, text=True, timeout=10)
            self.assertEqual(validation.returncode, 0, validation.stderr)
            deadline = time.monotonic() + 5
            while not capture.exists() and time.monotonic() < deadline:
                time.sleep(.02)
            self.assertEqual(capture.read_bytes(), b'0\0')
        owned = menu.read_bytes()
        menu.write_text('[Desktop Entry]\nName=Other app\n')
        for action in ('--install', '--uninstall'):
            self.assertNotEqual(subprocess.run([str(installer), action], env=env, capture_output=True).returncode, 0)
        menu.write_bytes(owned)
        for _ in range(2):
            subprocess.run([str(installer), '--uninstall'], env=env, check=True, capture_output=True)
        self.assertFalse(menu.exists())
        self.assertEqual((data / 'keep').read_text(), 'credentials remain')
        self.assertTrue((root / 'gdterm').exists())
        self.assertNotEqual(subprocess.run([str(installer), '--install'], env=dict(env, XDG_DATA_HOME='relative'), capture_output=True).returncode, 0)


if __name__ == '__main__':
    unittest.main(verbosity=2)
