#!/usr/bin/env python3
"""Collect reviewed licenses from actual NuGet restores; reject incomplete packages."""
import argparse
import hashlib
import importlib.util
import json
import shutil
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LEGAL = ('license', 'licence', 'notice', 'copying', 'copyright', 'authors')
# The SHA-pinned FreeRDP 2.11.7 source archive contains this one 0-byte
# Debian packaging placeholder. Preserve the original; real licenses stay mandatory.
FREERDP_EMPTY_PLACEHOLDER = 'licenses/FreeRDP/packaging/deb/freerdp-nightly/copyright'
DOCUMENTS = {'LICENSE': 'LICENSE', 'NOTICE': 'NOTICE',
             'THIRD-PARTY-NOTICES.md': 'THIRD-PARTY-NOTICES.md',
             'docs/LICENSING.md': 'LICENSING.md'}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def legal_files(folder):
    return sorted(p for p in folder.rglob('*') if p.is_file()
                  and any(word in p.name.lower() for word in LEGAL)
                  and p.suffix.lower() not in ('.dll', '.exe', '.pdb', '.xml'))


def put(files, relative, data, allow_empty=False):
    name = Path(relative)
    if name.is_absolute() or '..' in name.parts or (not data.strip() and not (allow_empty and data == b'')):
        raise ValueError('Invalid or empty license: ' + str(relative))
    files[name.as_posix()] = data


def inventory(root, asset_paths, profile, runtime_folder=None, freerdp=None):
    catalog = json.loads((root / 'licenses/dependencies.json').read_text(encoding='utf-8'))
    pins = json.loads((root / 'licenses/text-hashes.json').read_text(encoding='utf-8'))
    files, rows, packages, package_roots = {}, [], {}, []
    for name, expected in pins.items():
        if digest((root / 'licenses/third-party' / name).read_bytes()) != expected:
            raise ValueError('Reviewed license text changed: ' + name)
    for source, destination in DOCUMENTS.items():
        put(files, destination, (root / source).read_bytes())
    for asset in asset_paths:
        data = json.loads(asset.read_text(encoding='utf-8-sig'))
        package_roots.extend(Path(p) for p in data['packageFolders'])
        for name, lib in data['libraries'].items():
            if lib.get('type') == 'package':
                packages[name] = lib['path']
    if not packages:
        raise ValueError('No restored dependency graph; run restore first')
    for identity, path in sorted(packages.items()):
        if identity not in catalog['packages']:
            raise ValueError('Unreviewed dependency/version: ' + identity)
        rule = catalog['packages'][identity]
        package = next((p / path for p in package_roots if (p / path).is_dir()), None)
        if package is None:
            raise ValueError('Restored package missing: ' + identity)
        nuspec = next(package.glob('*.nuspec'))
        nodes = {n.tag.rsplit('}', 1)[-1]: n for n in ET.parse(nuspec).iter()}
        license_node = nodes.get('license')
        if (license_node is not None and license_node.get('type') == 'expression'
                and license_node.text != rule['license']):
            raise ValueError('License expression changed: ' + identity)
        prefix = 'licenses/nuget/' + identity + '/'
        sources = legal_files(package)
        primary = [p for p in sources if any(w in p.name.lower() for w in ('license', 'licence', 'copying'))]
        texts = []
        for p in sources:
            name = prefix + p.relative_to(package).as_posix()
            put(files, name, p.read_bytes())
            texts.append(name)
        if not primary:
            fallback = rule.get('fallback')
            if not fallback:
                raise ValueError('No complete license text: ' + identity)
            name = prefix + 'LICENSE.txt'
            put(files, name, (root / 'licenses/third-party' / fallback).read_bytes())
            texts.append(name)
        # Keep original authors/copyright/source metadata alongside the full text.
        put(files, prefix + nuspec.name, nuspec.read_bytes())
        rows.append({'component': identity, 'license': rule['license'],
                     'copyright': nodes['copyright'].text if 'copyright' in nodes else None,
                     'repository': rule.get('repository', {}), 'license_files': texts})
    if profile == 'classic':
        if 'KeePassLib/2.30.0' not in packages:
            raise ValueError('Classic package graph does not include KeePassLib')
        for row in catalog['native']:
            texts = []
            for filename in row['files']:
                name = 'licenses/native/' + row['name'] + '/' + filename
                put(files, name, (root / 'licenses/third-party' / filename).read_bytes())
                texts.append(name)
            rows.append({'component': row['name'] + '/' + row['version'],
                         'license': row['license'], 'source': row['source'], 'license_files': texts})
    if runtime_folder:
        primary = runtime_folder / 'LICENSE.TXT'
        notices = runtime_folder / 'THIRD-PARTY-NOTICES.TXT'
        for p in (primary, notices):
            put(files, 'licenses/dotnet-runtime/' + p.name, p.read_bytes())
        rows.append({'component': '.NET runtime/' + runtime_folder.name,
                     'license': 'MIT AND bundled third-party terms',
                     'license_files': ['licenses/dotnet-runtime/LICENSE.TXT',
                                       'licenses/dotnet-runtime/THIRD-PARTY-NOTICES.TXT']})
    if freerdp:
        if not (freerdp / 'LICENSE.FreeRDP.txt').is_file() or not (freerdp / 'licenses/OpenSSL').is_dir():
            raise ValueError('FreeRDP requires its LICENSE and licenses/OpenSSL from the actual build')
        if not (freerdp / 'NOTICE.gdterm.txt').is_file():
            raise ValueError('FreeRDP modification notice missing; rebuild with tools/build-freerdp.ps1')
        sources = legal_files(freerdp)
        if not legal_files(freerdp / 'licenses/OpenSSL'):
            raise ValueError('OpenSSL license directory is empty')
        texts = []
        for p in sources:
            relative = p.relative_to(freerdp).as_posix()
            name = 'licenses/native/FreeRDP/' + relative
            put(files, name, p.read_bytes(), allow_empty=relative == FREERDP_EMPTY_PLACEHOLDER)
            texts.append(name)
        rows.append({'component': 'FreeRDP (bundled engine; see original notices)', 'license': 'Apache-2.0 AND bundled terms',
                     'license_files': texts})
    return files, rows


def source_module(root):
    spec = importlib.util.spec_from_file_location('gdterm_pack_source', root / 'tools/pack-source.py')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def execute(root, output, assets, profile, check=False, runtime_folder=None, freerdp=None):
    files, rows = inventory(root, assets, profile, runtime_folder, freerdp)
    manifest = {'schema': 1, 'profile': profile, 'scope': 'restored dependency graph (includes unused platform assets)',
                'components': rows, 'files': {name: digest(data) for name, data in sorted(files.items())}}
    if check:
        actual = json.loads((output / 'licenses/manifest.json').read_text(encoding='utf-8'))
        if actual != manifest:
            raise ValueError('License manifest differs from the reviewed build dependencies')
        for name, expected in manifest['files'].items():
            if digest((output / name).read_bytes()) != expected:
                raise ValueError('Missing/changed distributed license: ' + name)
        source_module(root).check(root, output)
    else:
        output.mkdir(parents=True, exist_ok=True)
        # Only replace the generated license subtree; application data is untouched.
        target = output / 'licenses'
        if target.exists():
            shutil.rmtree(target)
        for name, data in files.items():
            dest = output / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(data)
        (target / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
        source_module(root).pack(root, output)
    return len(rows), len(files)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--profile', choices=['classic', 'desktop'], required=True)
    parser.add_argument('--assets', type=Path, action='append', default=[])
    parser.add_argument('--runtime-folder', type=Path)
    parser.add_argument('--runtime', help='RID of self-contained publish; version read from runtimeconfig')
    parser.add_argument('--freerdp', type=Path)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    try:
        output = args.output.resolve()
        # Refuse a packaging typo that would overwrite repository licenses.
        if output == ROOT or output in ROOT.parents:
            raise ValueError('Output must be a distribution directory, not the repository')
        if ROOT in output.parents and output.relative_to(ROOT).parts[0] in {'src', 'tools', 'licenses', 'lib', 'vendor', 'third_party', 'config'}:
            raise ValueError('Output must not overwrite source or license inputs')
        if ROOT in output.parents:
            relative = output.relative_to(ROOT)
            if relative.parts[0] == 'desktop' and not any(p in {'bin', 'obj'} for p in relative.parts):
                raise ValueError('Desktop output must be under bin/obj or outside the source tree')
        assets = args.assets or (list((ROOT / 'src').glob('*/obj/project.assets.json')) if args.profile == 'classic' else [])
        runtime = args.runtime_folder
        if args.runtime:
            config = json.loads((output / 'Gdterm.Desktop.runtimeconfig.json').read_text(encoding='utf-8'))
            version = next(f['version'] for f in config['runtimeOptions']['includedFrameworks'] if f['name'] == 'Microsoft.NETCore.App')
            roots = [Path(p) for a in assets for p in json.loads(a.read_text(encoding='utf-8-sig'))['packageFolders']]
            runtime = next((p / ('microsoft.netcore.app.runtime.' + args.runtime) / version for p in roots
                            if (p / ('microsoft.netcore.app.runtime.' + args.runtime) / version).is_dir()), None)
            if runtime is None:
                raise ValueError('Self-contained runtime license package not found')
        freerdp = args.freerdp
        if not freerdp:
            freerdp = next((p.parent for p in output.rglob('wfreerdp.exe')), None)
        count, texts = execute(ROOT, output, assets, args.profile, args.check, runtime, freerdp)
        print('Licenses {}: {} components, {} files; source snapshot verified'.format('verified' if args.check else 'packaged', count, texts))
    except (OSError, ValueError, KeyError, StopIteration, ET.ParseError) as exc:
        parser.exit(1, str(exc) + '\n')


if __name__ == '__main__':
    main()
