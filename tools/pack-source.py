#!/usr/bin/env python3
"""Archive the build's source snapshot, not an unrelated clean Git HEAD."""
import argparse
import hashlib
import json
import subprocess
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TREES = {'src', 'desktop', 'tools', 'licenses', 'lib', 'vendor', 'third_party', 'config'}
ROOT_FILES = {'gdterm.sln', 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md',
              'appveyor.yml', '.gitignore', '.gitattributes'}
EXTRA = {'docs/BUILD.md', 'docs/LICENSING.md', 'docs/CROSS-PLATFORM.md',
         '.github/workflows/ci.yml', '.codestable/tools/ui-coverage-registry.txt',
         '.codestable/tools/ui-ux-lint-baseline.txt'}
OMIT = {'bin', 'obj', '__pycache__', '.git', 'data', 'logs'}
PRIVATE_SUFFIXES = {'.pfx', '.p12', '.kdbx', '.key', '.pem', '.user', '.suo'}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def source_files(root):
    # Git includes this turn's new, non-ignored implementation files. Generated
    # version sources are read from disk, so a dirty build is not mislabeled HEAD.
    result = subprocess.run(['git', '-C', str(root), 'ls-files', '--cached',
                             '--others', '--exclude-standard', '-z'],
                            capture_output=True)
    paths = (result.stdout.decode().split('\0') if result.returncode == 0
             else [str(p.relative_to(root)).replace('\\', '/') for p in root.rglob('*') if p.is_file()])
    selected = {}
    for name in sorted(set(paths)):
        p = Path(name)
        if not name or p.is_absolute() or '..' in p.parts:
            continue
        if name not in ROOT_FILES | EXTRA and p.parts[0] not in TREES:
            continue
        if any(part.lower() in OMIT for part in p.parts[:-1]):
            continue
        if p.name == '.env' or p.name.startswith('.env.') or p.suffix.lower() in PRIVATE_SUFFIXES:
            continue
        source = root / p
        if not source.is_file():
            continue  # A tracked file removed in the build's working tree.
        if source.is_symlink() or root.resolve() not in source.resolve().parents:
            raise ValueError('Source archive refuses external/symlink input: ' + name)
        selected[name] = source.read_bytes()
    for required in ('LICENSE', 'NOTICE', 'gdterm.sln', 'docs/LICENSING.md',
                     'licenses/upstream/KeePass-2.30-Source.zip'):
        if required not in selected:
            raise ValueError('Missing corresponding source input: ' + required)
    upstream = json.loads(selected['licenses/upstream/sources.json'])
    for row in upstream:
        name = 'licenses/upstream/' + row['file']
        if digest(selected[name]) != row['sha256']:
            raise ValueError('Upstream source checksum mismatch: ' + name)
    return selected


def pack(root, output):
    files = source_files(root)
    output.mkdir(parents=True, exist_ok=True)
    archive = output / 'SOURCE-CODE.zip'
    with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED) as z:
        for name, data in files.items():
            info = zipfile.ZipInfo('gdterm-source/' + name, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o100644 << 16
            z.writestr(info, data)
    revision = subprocess.run(['git', '-C', str(root), 'rev-parse', 'HEAD'],
                              capture_output=True, text=True)
    metadata = {'schema': 1, 'git_head': revision.stdout.strip() if revision.returncode == 0 else None,
                'snapshot': 'working-tree', 'archive': archive.name,
                'archive_sha256': digest(archive.read_bytes()),
                'files': {name: digest(data) for name, data in files.items()}}
    (output / 'SOURCE-INFO.json').write_text(json.dumps(metadata, indent=2) + '\n', encoding='utf-8')
    return metadata


def check(root, output):
    info = json.loads((output / 'SOURCE-INFO.json').read_text(encoding='utf-8'))
    archive = output / 'SOURCE-CODE.zip'
    if digest(archive.read_bytes()) != info['archive_sha256']:
        raise ValueError('Source archive checksum mismatch')
    expected = {name: digest(data) for name, data in source_files(root).items()}
    if info['files'] != expected:
        raise ValueError('Source archive does not match the current build source snapshot')
    with zipfile.ZipFile(archive) as z:
        actual = {name.removeprefix('gdterm-source/'): digest(z.read(name)) for name in z.namelist()}
    if actual != expected:
        raise ValueError('Source archive contents are incomplete or changed')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    try:
        (check if args.check else pack)(ROOT, args.output.resolve())
        print('Source snapshot verified' if args.check else 'Source snapshot packaged')
    except (OSError, ValueError, KeyError, zipfile.BadZipFile) as exc:
        parser.exit(1, str(exc) + '\n')
