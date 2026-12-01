#!/usr/bin/env python3
"""Extract a release archive and run its actual apphost without a global .NET runtime."""
import argparse
import ctypes
import ctypes.util
import importlib.util
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import time

import package


def close_window(window):
    # X11 WM_DELETE_WINDOW, the same request sent by a window manager close button.
    class Message(ctypes.Structure):
        _fields_ = [('type', ctypes.c_int), ('serial', ctypes.c_ulong), ('send_event', ctypes.c_int),
                    ('display', ctypes.c_void_p), ('window', ctypes.c_ulong), ('message_type', ctypes.c_ulong),
                    ('format', ctypes.c_int), ('data', ctypes.c_long * 5)]
    class Event(ctypes.Union):
        _fields_ = [('message', Message), ('pad', ctypes.c_long * 24)]
    x11 = ctypes.CDLL(ctypes.util.find_library('X11'))
    x11.XOpenDisplay.argtypes = [ctypes.c_char_p]; x11.XOpenDisplay.restype = ctypes.c_void_p
    x11.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]; x11.XInternAtom.restype = ctypes.c_ulong
    x11.XSendEvent.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_long, ctypes.POINTER(Event)]
    x11.XCloseDisplay.argtypes = [ctypes.c_void_p]
    display = x11.XOpenDisplay(None)
    if not display:
        raise RuntimeError('Cannot open X11 display for window close.')
    try:
        event = Event()
        event.message = Message(33, 0, 1, display, window, x11.XInternAtom(display, b'WM_PROTOCOLS', 0), 32,
                                (ctypes.c_long * 5)(x11.XInternAtom(display, b'WM_DELETE_WINDOW', 0), 0, 0, 0, 0))
        if not x11.XSendEvent(display, window, 0, 0, ctypes.byref(event)):
            raise RuntimeError('X11 close request was rejected.')
    finally:
        x11.XCloseDisplay(display)


def native_linux(root, evidence, env):
    # Reuse the existing real X11 driver, not a second automation framework.
    spec = importlib.util.spec_from_file_location('gdterm_native_smoke', package.ROOT / 'tools/cross-platform-smoke/run.py')
    native = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(native)
    from PIL import Image
    wm_log = (evidence / 'openbox.log').open('wb')
    wm = subprocess.Popen(['openbox', '--sm-disable'], stdout=wm_log, stderr=subprocess.STDOUT)
    xdo = None
    child = None
    menu_pid = None
    installer = root / 'install-desktop.sh'
    entry = Path(env['XDG_DATA_HOME']) / 'applications/gdterm.desktop'
    try:
        time.sleep(.5)
        if wm.poll() is not None:
            raise RuntimeError('Openbox failed to start.')
        with (evidence / 'portal.log').open('wb') as log:
            subprocess.run(['dbus-send', '--session', '--print-reply', '--reply-timeout=45000',
                            '--dest=org.freedesktop.portal.Desktop', '/org/freedesktop/portal/desktop',
                            'org.freedesktop.DBus.Introspectable.Introspect'], check=True, timeout=50, stdout=log, stderr=subprocess.STDOUT)
        xdo = native.Xdo()
        with (evidence / 'native-apphost.log').open('wb') as log:
            child = subprocess.Popen([str(root / 'gdterm'), '--ui-smoke', '--data-dir', str(evidence / 'render-data'), '--language', 'en'],
                                     cwd=evidence, env=env, stdout=log, stderr=subprocess.STDOUT)
            window, _ = native.wait_window('VT rendering smoke', timeout=20)
            xdo.focus(window)
            screenshot = evidence / 'packaged-terminal.png'
            subprocess.run(['import', '-window', hex(window), str(screenshot)], check=True, timeout=10)
            with Image.open(screenshot).convert('RGB') as image:
                count = sum(n for n, pixel in image.getcolors(image.width * image.height) if pixel == (17, 211, 103))
            if count < 40:
                raise AssertionError('Packaged apphost did not paint its terminal marker.')
            close_window(window)
            if child.wait(timeout=15) != 0:
                raise AssertionError('Packaged apphost closed with an error.')
            child = None
        subprocess.run([str(installer), '--install'], env=env, check=True, capture_output=True, timeout=10)
        (evidence / 'installed-menu.desktop').write_bytes(entry.read_bytes())
        if shutil.which('desktop-file-validate'):
            validation = subprocess.run(['desktop-file-validate', str(entry)], capture_output=True, text=True, timeout=10)
            (evidence / 'desktop-file-validation.log').write_text(validation.stdout + validation.stderr, encoding='utf-8')
            validation.check_returncode()
        with (evidence / 'native-menu.log').open('wb') as log:
            subprocess.run(['gtk-launch', 'gdterm'], env=env, cwd=evidence, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=15)
            window, _ = native.wait_window('gdterm', timeout=20)
            prop = subprocess.run(['xprop', '-id', hex(window), '_NET_WM_PID'], text=True, capture_output=True, check=True, timeout=5).stdout
            menu_pid = int(re.search(r'=\s*(\d+)', prop).group(1))
            # Do not put the test password or its newly created vault in the evidence artifact.
            data = Path(env['XDG_DATA_HOME']) / 'gdterm'
            native.unlock_workspace(data, evidence)
            subprocess.run(['import', '-window', hex(window), str(evidence / 'packaged-workspace.png')], check=True, timeout=10)
            close_window(window)
            native.wait_gone('gdterm', timeout=15, window_id=window)
            deadline = time.monotonic() + 10
            while time.monotonic() < deadline:
                status = Path('/proc') / str(menu_pid) / 'stat'
                try:
                    if status.read_text().rsplit(')', 1)[1].strip().startswith('Z'):
                        break
                except FileNotFoundError:
                    break
                time.sleep(.05)
            else:
                raise AssertionError('The menu application retained its process after closing.')
            menu_pid = None
        subprocess.run([str(installer), '--uninstall'], env=env, check=True, capture_output=True, timeout=10)
        if entry.exists() or not (data / 'gdterm.kdbx').exists():
            raise AssertionError('Menu removal deleted data or retained the menu entry.')
        return {'direct_window_painted': True, 'marker_pixels': count, 'direct_exit_code': 0,
                'installed_desktop_entry_launched': True, 'menu_process_exited': True, 'default_user_data_created': True, 'uninstall_preserved_data': True,
                'backend': 'Linux X11 / Xvfb + Openbox; actual OS input and screenshots'}
    finally:
        if child is not None and child.poll() is None:
            child.kill(); child.wait(timeout=10)
        if menu_pid is not None:
            try:
                os.kill(menu_pid, 15)
            except ProcessLookupError:
                pass
        if xdo:
            xdo.close()
        wm.terminate()
        try:
            wm.wait(timeout=5)
        except subprocess.TimeoutExpired:
            wm.kill(); wm.wait(timeout=5)
        wm_log.close()


def run(packages, rid, evidence, native):
    evidence.mkdir(parents=True, exist_ok=True)
    system = {'linux': 'linux', 'darwin': 'osx', 'win32': 'win'}.get(sys.platform)
    arch = {'amd64': 'x64', 'x86_64': 'x64', 'aarch64': 'arm64', 'arm64': 'arm64'}.get(platform.machine().lower())
    if rid != system + '-' + str(arch):
        raise ValueError('Actual startup requires the matching host RID.')
    archives = list(packages.glob('*-' + rid + ('.zip' if system == 'win' else '.tar.gz')))
    if len(archives) != 1:
        raise ValueError('Expected exactly one archive for ' + rid)
    archive = archives[0]
    expected = archive.with_name(archive.name + '.sha256').read_text(encoding='utf-8').strip()
    if expected != package.digest(archive) + '  ' + archive.name:
        raise ValueError('Archive checksum mismatch.')
    with tempfile.TemporaryDirectory(prefix='gdterm-distribution-') as temp:
        temp = Path(temp)
        # These path characters exercise both the apphost and Linux desktop Exec escaping.
        special = '解压 space % $ apostrophe\'' + (' "quotes" `tick` back\\slash' if os.name != 'nt' else '')
        root = package.extract(archive, temp / special)
        manifest = package.verify(root)
        result = {'passed': False, 'rid': rid, 'version': manifest['version'], 'archive': archive.name,
                  'archive_sha256': package.digest(archive), 'files_verified': len(manifest['files']),
                  'self_contained': True, 'special_path_extraction': True, 'inventory_and_permissions': True}
        isolated_home = temp / 'home'
        isolated_home.mkdir()
        env = {**os.environ, 'DOTNET_ROOT': str(temp / 'no-global-dotnet'), 'DOTNET_MULTILEVEL_LOOKUP': '0',
               'HOME': str(isolated_home), 'XDG_DATA_HOME': str(isolated_home / 'share'), 'XDG_CONFIG_HOME': str(isolated_home / 'config')}
        command = root / manifest['executable']
        if system == 'linux':
            command = root / 'gdterm'
        check = subprocess.run([str(command), '--distribution-unknown-option'], cwd=temp, env=env, text=True, capture_output=True, timeout=30)
        (evidence / 'cli-contract.log').write_text(check.stdout + check.stderr, encoding='utf-8')
        if check.returncode != 2 or 'Unknown argument: --distribution-unknown-option' not in check.stderr:
            raise AssertionError('Extracted self-contained apphost failed its real CLI contract: ' + str(check.returncode))
        result['apphost_exit_code'] = check.returncode
        result['global_dotnet_root_absent'] = True
        if system == 'osx':
            subprocess.run(['plutil', '-lint', str(root / 'Contents/Info.plist')], check=True, capture_output=True, timeout=10)
            result['native_plist_validation'] = True
        if native:
            if system != 'linux':
                raise ValueError('--native currently verifies Linux X11 only.')
            result['native'] = native_linux(root, evidence, env)
        result['passed'] = True
        return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--packages', type=Path, required=True)
    parser.add_argument('--rid', choices=package.RIDS, required=True)
    parser.add_argument('--evidence-dir', type=Path, required=True)
    parser.add_argument('--native', action='store_true')
    args = parser.parse_args()
    result = {'passed': False, 'rid': args.rid}
    try:
        result = run(args.packages.resolve(), args.rid, args.evidence_dir.resolve(), args.native)
    except Exception as error:
        result['error'] = str(error)
        raise
    finally:
        args.evidence_dir.mkdir(parents=True, exist_ok=True)
        (args.evidence_dir / 'result.json').write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
        print(json.dumps(result, ensure_ascii=False))
