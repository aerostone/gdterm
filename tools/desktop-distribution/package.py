#!/usr/bin/env python3
"""Wrap an already licensed self-contained publish in a native desktop container."""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import plistlib
import re
import shutil
import stat
import struct
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
RIDS = tuple(system + '-' + arch for system in ('win', 'linux', 'osx') for arch in ('x64', 'arm64'))
MANIFEST = 'DISTRIBUTION.json'


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def safe_name(name):
    p = PurePosixPath(name)
    if not name or '\\' in name or '\n' in name or '\r' in name or p.is_absolute() or any(x in ('', '.', '..') for x in name.split('/')) or ':' in name:
        raise ValueError('Unsafe package path: ' + name)
    return p


def validate_publish(publish, rid):
    system = rid.split('-')[0]
    host = 'Gdterm.Desktop' + ('.exe' if system == 'win' else '')
    runtime = {'win': 'coreclr.dll', 'linux': 'libcoreclr.so', 'osx': 'libcoreclr.dylib'}[system]
    required = (host, runtime, 'Gdterm.Desktop.dll', 'Gdterm.Desktop.runtimeconfig.json', 'Gdterm.Desktop.deps.json',
                'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md', 'LICENSING.md', 'licenses/manifest.json', 'SOURCE-CODE.zip', 'SOURCE-INFO.json')
    for name in required:
        if not (publish / name).is_file() or (publish / name).stat().st_size == 0:
            raise ValueError('Incomplete publish: ' + name)
    for path in publish.rglob('*'):
        safe_name(path.relative_to(publish).as_posix())
        if path.is_symlink():
            raise ValueError('Publish contains a symlink: ' + str(path))
        if path.relative_to(publish).parts[0].lower() in ('data', 'logs'):
            raise ValueError('Publish contains user data: ' + str(path))
        if not path.is_dir() and not path.is_file():
            raise ValueError('Non-regular publish input: ' + str(path))
    config = json.loads((publish / 'Gdterm.Desktop.runtimeconfig.json').read_text(encoding='utf-8'))
    if not any(f.get('name') == 'Microsoft.NETCore.App' for f in config.get('runtimeOptions', {}).get('includedFrameworks', [])):
        raise ValueError('Publish must be self-contained.')
    deps = json.loads((publish / 'Gdterm.Desktop.deps.json').read_text(encoding='utf-8'))
    if not deps.get('runtimeTarget', {}).get('name', '').endswith('/' + rid):
        raise ValueError('Publish RID does not match ' + rid)
    licenses = json.loads((publish / 'licenses/manifest.json').read_text(encoding='utf-8'))
    if licenses.get('profile') != 'desktop' or not licenses.get('files'):
        raise ValueError('Missing desktop license inventory.')
    for name, expected in licenses['files'].items():
        if digest(publish / str(safe_name(name))) != expected:
            raise ValueError('Changed distributed license: ' + name)
    source = json.loads((publish / 'SOURCE-INFO.json').read_text(encoding='utf-8'))
    if source.get('archive') != 'SOURCE-CODE.zip' or digest(publish / 'SOURCE-CODE.zip') != source.get('archive_sha256'):
        raise ValueError('Changed corresponding source archive.')
    with zipfile.ZipFile(publish / 'SOURCE-CODE.zip') as archive:
        actual = {name.removeprefix('gdterm-source/'): hashlib.sha256(archive.read(name)).hexdigest() for name in archive.namelist()}
    if not actual or actual != source.get('files'):
        raise ValueError('Incomplete corresponding source inventory.')
    return host


def build(publish, rid, version, output):
    publish, output = Path(publish).resolve(), Path(output).resolve()
    if rid not in RIDS or not re.fullmatch(r'(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)', version):
        raise ValueError('Expected a supported RID and a numeric major.minor.patch version.')
    if output == publish or publish in output.parents:
        raise ValueError('Output cannot be inside the publish input.')
    host = validate_publish(publish, rid)
    output.mkdir(parents=True, exist_ok=True)
    stem = 'gdterm-' + version + '-' + rid
    archive_path = output / (stem + ('.zip' if rid.startswith('win-') else '.tar.gz'))
    checksum_path = archive_path.with_name(archive_path.name + '.sha256')
    if archive_path.exists() or checksum_path.exists():
        raise FileExistsError('Distribution already exists: ' + str(archive_path))
    with tempfile.TemporaryDirectory(prefix='.gdterm-package-', dir=output) as temp:
        staging = Path(temp)
        root = staging / ('gdterm.app' if rid.startswith('osx-') else stem)
        relative_payload = 'Contents/MacOS' if rid.startswith('osx-') else ('app' if rid.startswith('linux-') else '.')
        payload = root / relative_payload
        shutil.copytree(publish, payload)
        (payload / host).chmod(0o755)
        if rid.startswith('osx-'):
            resources = root / 'Contents/Resources'
            resources.mkdir()
            png = (ROOT / 'src/Gdterm.UI/Resources/gdterm_256.png').read_bytes()
            (resources / 'gdterm.icns').write_bytes(b'icns' + struct.pack('>I', len(png) + 16) + b'ic08' + struct.pack('>I', len(png) + 8) + png)
            info = {'CFBundleIdentifier': 'io.github.aerostone.gdterm', 'CFBundleName': 'gdterm', 'CFBundleDisplayName': 'gdterm',
                    'CFBundleExecutable': host, 'CFBundlePackageType': 'APPL', 'CFBundleIconFile': 'gdterm.icns',
                    'CFBundleShortVersionString': version, 'CFBundleVersion': version, 'NSHighResolutionCapable': True}
            (root / 'Contents/Info.plist').write_bytes(plistlib.dumps(info))
        elif rid.startswith('linux-'):
            shutil.copyfile(HERE / 'linux-launcher.sh', root / 'gdterm')
            shutil.copyfile(HERE / 'install-desktop.sh', root / 'install-desktop.sh')
            (root / 'gdterm').chmod(0o755)
            (root / 'install-desktop.sh').chmod(0o755)
            shutil.copyfile(ROOT / 'src/Gdterm.UI/Resources/gdterm_256.png', root / 'gdterm.png')
        executable = str((payload / host).relative_to(root).as_posix())
        executables = {executable}
        if rid.startswith('linux-'):
            executables.update(('gdterm', 'install-desktop.sh'))
        files = {}
        for path in sorted(root.rglob('*')):
            if path.is_file():
                name = path.relative_to(root).as_posix()
                mode = 0o755 if name in executables or (path.stat().st_mode & 0o111) else 0o644
                files[name] = {'sha256': digest(path), 'size': path.stat().st_size, 'mode': mode}
        manifest = {'schema': 1, 'rid': rid, 'version': version, 'self_contained': True, 'payload': relative_payload,
                    'executable': executable, 'files': files}
        (root / MANIFEST).write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
        archive_temp = staging / archive_path.name
        if archive_path.suffix == '.zip':
            with zipfile.ZipFile(archive_temp, 'w', zipfile.ZIP_DEFLATED) as archive:
                for path in sorted(root.rglob('*')):
                    if not path.is_file():
                        continue
                    name = path.relative_to(root).as_posix()
                    mode = files.get(name, {}).get('mode', 0o644)
                    info = zipfile.ZipInfo(root.name + '/' + name, (2026, 1, 1, 0, 0, 0))
                    info.create_system = 3
                    info.external_attr = (stat.S_IFREG | mode) << 16
                    info.compress_type = zipfile.ZIP_DEFLATED
                    archive.writestr(info, path.read_bytes())
        else:
            def metadata(info):
                info.uid = info.gid = info.mtime = 0
                info.uname = info.gname = ''
                name = PurePosixPath(info.name).relative_to(root.name).as_posix()
                info.mode = files.get(name, {}).get('mode', 0o755 if info.isdir() else 0o644)
                return info
            with tarfile.open(archive_temp, 'w:gz') as archive:
                archive.add(root, arcname=root.name, filter=metadata)
        checksum_temp = staging / checksum_path.name
        checksum_temp.write_text(digest(archive_temp) + '  ' + archive_path.name + '\n', encoding='utf-8')
        # Both links are no-clobber and remain on the destination filesystem.
        os.link(archive_temp, archive_path)
        try:
            os.link(checksum_temp, checksum_path)
        except OSError:
            archive_path.unlink()
            raise
    return archive_path


def extract(archive_path, destination):
    archive_path, destination = Path(archive_path), Path(destination)
    if destination.exists():
        raise FileExistsError('Extraction destination already exists: ' + str(destination))
    if archive_path.suffix == '.zip':
        with zipfile.ZipFile(archive_path) as archive:
            names = [str(safe_name(info.filename)) for info in archive.infolist()]
            if any(stat.S_ISLNK(info.external_attr >> 16) for info in archive.infolist()):
                raise ValueError('Archive symlinks are not supported.')
            if len(names) != len(set(names)) or len({n.split('/')[0] for n in names}) != 1:
                raise ValueError('Expected one unique package root.')
            archive.extractall(destination)
            if os.name != 'nt':
                for info in archive.infolist():
                    (destination / info.filename).chmod((info.external_attr >> 16) & 0o777)
    else:
        with tarfile.open(archive_path, 'r:gz') as archive:
            names = [str(safe_name(info.name)) for info in archive.getmembers()]
            if any(not (info.isfile() or info.isdir()) for info in archive.getmembers()):
                raise ValueError('Archive links/devices are not supported.')
            if len(names) != len(set(names)) or len({n.split('/')[0] for n in names}) != 1:
                raise ValueError('Expected one unique package root.')
            archive.extractall(destination, filter='data')
    return destination / names[0].split('/')[0]


def verify(root):
    root = Path(root)
    m = json.loads((root / MANIFEST).read_text(encoding='utf-8'))
    if m.get('schema') != 1 or m.get('rid') not in RIDS or m.get('self_contained') is not True:
        raise ValueError('Invalid distribution metadata.')
    expected_payload = 'Contents/MacOS' if m['rid'].startswith('osx-') else ('app' if m['rid'].startswith('linux-') else '.')
    expected_host = 'Gdterm.Desktop' + ('.exe' if m['rid'].startswith('win-') else '')
    if m['payload'] != expected_payload or m['executable'] != (PurePosixPath(expected_payload) / expected_host).as_posix():
        raise ValueError('Invalid distribution executable path.')
    actual = {p.relative_to(root).as_posix() for p in root.rglob('*') if p.is_file()}
    if actual != set(m['files']) | {MANIFEST}:
        raise ValueError('Distribution inventory differs.')
    for name, expected in m['files'].items():
        p = root / str(safe_name(name))
        if p.is_symlink() or digest(p) != expected['sha256'] or p.stat().st_size != expected['size']:
            raise ValueError('Distribution hash mismatch: ' + name)
        if os.name != 'nt' and stat.S_IMODE(p.stat().st_mode) != expected['mode']:
            raise ValueError('Distribution permission mismatch: ' + name)
    validate_publish(root / m['payload'], m['rid'])
    return m


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--publish', type=Path, required=True)
    parser.add_argument('--rid', choices=RIDS, required=True)
    parser.add_argument('--version', required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    try:
        print(build(args.publish, args.rid, args.version, args.output))
    except (OSError, ValueError, KeyError, zipfile.BadZipFile) as error:
        parser.exit(1, str(error) + '\n')
