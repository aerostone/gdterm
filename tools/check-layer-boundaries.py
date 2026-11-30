#!/usr/bin/env python3
"""Keep shared business modules independent of desktop UI and Windows credentials."""
from pathlib import Path
import re
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
NS = {"m": "http://schemas.microsoft.com/developer/msbuild/2003"}


def scan(root):
    errors = []
    modules = ("Core", "Connections", "Security", "Logging", "Tunnel", "Sftp", "KeePass", "Tools", "Application")
    forbidden = re.compile(r"\b(?:System\.Windows\.Forms|System\.Drawing(?:\.|\b)|Avalonia(?:\.|\b)|AntdUI(?:\.|\b)|Gdterm\.UI(?:\.|\b))")
    for name in modules:
        directory = root / "src" / ("Gdterm." + name)
        project = directory / ("Gdterm." + name + ".csproj")
        if not project.exists():
            errors.append(str(project.relative_to(root)) + ": shared project missing")
            continue
        tree = ET.parse(project)
        refs = tree.findall(".//m:Reference", NS) + tree.findall(".//m:ProjectReference", NS) + tree.findall(".//m:PackageReference", NS)
        for ref in refs:
            include = ref.attrib.get("Include", "")
            if forbidden.search(include):
                errors.append(str(project.relative_to(root)) + ": UI reference " + include)
        for source in directory.rglob("*.cs"):
            if any(part in ("obj", "bin") for part in source.relative_to(directory).parts):
                continue
            for number, line in enumerate(source.read_text(encoding="utf-8-sig").splitlines(), 1):
                stripped = line.strip()
                if stripped.startswith(("//", "*", "///")):
                    continue
                if forbidden.search(line) or re.search(r'\[\s*(?:System\.Runtime\.InteropServices\.)?DllImport(?:Attribute)?\s*\(\s*"(?:advapi32|user32)', line):
                    errors.append(f"{source.relative_to(root)}:{number}: platform/UI dependency")
    return errors


def self_test():
    with tempfile.TemporaryDirectory(prefix="gdterm-layers-") as folder:
        root = Path(folder)
        modules = ("Core", "Connections", "Security", "Logging", "Tunnel", "Sftp", "KeePass", "Tools", "Application")
        for name in modules:
            directory = root / "src" / ("Gdterm." + name)
            directory.mkdir(parents=True)
            (directory / ("Gdterm." + name + ".csproj")).write_text(
                '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"/>', encoding="utf-8")
        if scan(root):
            raise AssertionError("valid business modules were rejected")
        source = root / "src/Gdterm.Application/Fixture.cs"
        project = source.parent / "Gdterm.Application.csproj"
        for dependency in ("System.Windows.Forms", "System.Drawing", "Avalonia.Controls", "AntdUI", "Gdterm.UI.Services"):
            source.write_text("using " + dependency + ";", encoding="utf-8")
            if len(scan(root)) != 1:
                raise AssertionError("source dependency escaped: " + dependency)
        source.write_text('[DllImport("advapi32.dll")] static extern void Call();', encoding="utf-8")
        if len(scan(root)) != 1:
            raise AssertionError("Windows credential API escaped")
        source.write_text("namespace Business { class Fixture {} }", encoding="utf-8")
        for reference in ('Reference Include="System.Windows.Forms"', 'Reference Include="System.Drawing"',
                          'ProjectReference Include="..\\Gdterm.UI\\Gdterm.UI.csproj"'):
            project.write_text('<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><ItemGroup><' +
                               reference + '/></ItemGroup></Project>', encoding="utf-8")
            if len(scan(root)) != 1:
                raise AssertionError("project dependency escaped: " + reference)
        print("layer boundary detector: valid fixture and 9 forbidden dependency fixtures passed")


def check():
    if "--self-test" in sys.argv[1:]:
        self_test()
    errors = scan(ROOT)
    for error in errors:
        print(error)
    print(f"layer boundaries: {len(errors)} error(s), 9 business modules")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(check())
