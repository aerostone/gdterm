#!/usr/bin/env python3
"""Validate the native terminal renderer and the real Avalonia SSH window under X11."""
import argparse
import ctypes
import ctypes.util
import hashlib
import json
import os
import pathlib
import pwd
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import uuid

from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parents[2]
DOTNET = os.environ.get("GDT_DOTNET") or shutil.which("dotnet") or str(pathlib.Path.home() / "dotnet/dotnet")
SSHD = shutil.which("sshd") or "/usr/sbin/sshd"


class Xdo:
    def __init__(self):
        library = ctypes.util.find_library("xdo") or "libxdo.so.3"
        self.lib = ctypes.CDLL(library)
        self.lib.xdo_new.argtypes = [ctypes.c_char_p]
        self.lib.xdo_new.restype = ctypes.c_void_p
        self.lib.xdo_free.argtypes = [ctypes.c_void_p]
        self.lib.xdo_activate_window.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        self.lib.xdo_activate_window.restype = ctypes.c_int
        self.lib.xdo_get_focused_window.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ulong)]
        self.lib.xdo_get_focused_window.restype = ctypes.c_int
        self.lib.xdo_set_window_size.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int, ctypes.c_int]
        self.lib.xdo_set_window_size.restype = ctypes.c_int
        self.lib.xdo_enter_text_window.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_char_p, ctypes.c_uint]
        self.lib.xdo_enter_text_window.restype = ctypes.c_int
        self.lib.xdo_send_keysequence_window.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_char_p, ctypes.c_uint]
        self.lib.xdo_send_keysequence_window.restype = ctypes.c_int
        self.handle = self.lib.xdo_new(None)
        if not self.handle:
            raise RuntimeError("libxdo could not connect to DISPLAY")

    def close(self):
        if self.handle:
            self.lib.xdo_free(self.handle)
            self.handle = None

    def focus(self, window):
        self._check(self.lib.xdo_activate_window(self.handle, window), "activate window")
        deadline = time.monotonic() + 5
        current = ctypes.c_ulong()
        while time.monotonic() < deadline:
            self._check(self.lib.xdo_get_focused_window(self.handle, ctypes.byref(current)), "read focus")
            # GTK file pickers can focus an internal X11 child instead of the top-level.
            descendants = subprocess.run(["xwininfo", "-id", hex(window), "-tree"], text=True, capture_output=True).stdout
            if current.value == window or re.search(r"^\s+" + re.escape(hex(current.value)) + r"\s", descendants, re.MULTILINE):
                # Mapping/activation precedes Avalonia's first layout and control focus.
                time.sleep(.6)
                return
            time.sleep(.05)
        raise TimeoutError("window did not receive keyboard focus: " + hex(window))

    def type(self, window, value):
        self._check(self.lib.xdo_enter_text_window(self.handle, 0, value.encode("ascii"), 8000), "type text")

    def key(self, window, sequence):
        self._check(self.lib.xdo_send_keysequence_window(self.handle, 0, sequence.encode("ascii"), 40000), sequence)

    def close_window(self, window):
        self.focus(window)
        self.key(window, "Alt_L+F4")

    def resize(self, window, width, height):
        self._check(self.lib.xdo_set_window_size(self.handle, window, width, height, 0), "resize window")
        time.sleep(.4)

    @staticmethod
    def _check(result, action):
        if result != 0:
            raise RuntimeError("libxdo failed to " + action + " (code " + str(result) + ")")


def windows():
    for attempt in range(3):
        result = subprocess.run(["xwininfo", "-root", "-tree"], text=True, capture_output=True)
        if result.returncode == 0:
            break
        # A dialog can disappear while xwininfo traverses its children. Retry only
        # this X11 race; a dead display or any other failure still fails the smoke.
        if not re.search(r"Bad\s*(?:Window|Drawable)", result.stderr, re.IGNORECASE) or attempt == 2:
            raise RuntimeError("X11 window enumeration failed: " + result.stderr.strip())
        time.sleep(.05)
    found = []
    for line in result.stdout.splitlines():
        match = re.match(r"\s+(0x[0-9a-fA-F]+)\s+\"([^\"]*)\"", line)
        if match:
            found.append((int(match.group(1), 16), match.group(2)))
    return found


def wait_window(title_part, timeout=12):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        for window, title in windows():
            if title_part in title and "IsViewable" in subprocess.run(
                    ["xwininfo", "-id", hex(window)], text=True, capture_output=True).stdout:
                return window, title
        time.sleep(.1)
    raise TimeoutError("X11 window did not appear: " + title_part + "; found " + repr(windows()))


def wait_gone(title_part, timeout=12, window_id=None):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if not any((window_id is None or window == window_id) and title_part in title and "IsViewable" in subprocess.run(
                ["xwininfo", "-id", hex(window)], text=True, capture_output=True).stdout
                for window, title in windows()):
            return
        time.sleep(.1)
    raise TimeoutError("X11 window stayed open: " + title_part)


def fill_file_picker_path(xdo, window, path, shortcut="ctrl+l"):
    # Some portal versions remap the chooser before its entry accepts events.
    # Verify the actual edited text through the OS clipboard before submitting.
    for attempt in range(4):
        sentinel = "gdterm-picker-unfilled-" + uuid.uuid4().hex
        subprocess.run(["xsel", "--clipboard", "--input"], input=sentinel, text=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=True, timeout=3)
        xdo.focus(window)
        xdo.key(window, shortcut)
        time.sleep(.3)
        xdo.key(window, "ctrl+a")
        xdo.type(window, str(path))
        xdo.key(window, "ctrl+a")
        xdo.key(window, "ctrl+c")
        time.sleep(.2)
        copied = subprocess.run(["xsel", "--clipboard", "--output"], text=True,
                                capture_output=True, check=True, timeout=3).stdout
        # GTK may leave CLIPBOARD owned by the sentinel while an autocomplete
        # popup is open. PRIMARY still exposes the actual selected entry text.
        selected = subprocess.run(["xsel", "--primary", "--output"], text=True,
                                  capture_output=True, check=True, timeout=3).stdout
        # GTK canonicalizes folder entries by appending a directory separator.
        if any(value == str(path) or (pathlib.Path(path).is_dir() and value.rstrip("/") == str(path).rstrip("/"))
               for value in (copied, selected)):
            xdo.key(window, "End")
            return
        time.sleep(.5)
    raise AssertionError("native picker path entry did not accept the requested text; clipboard=" + repr(copied))


def accept_file_picker(xdo, window, title):
    # Portal backends label this action Open, Select or Save; their mnemonic is
    # not portable. Enter accepts the path, with a second activation if GTK's
    # asynchronous path completion consumed the first one.
    for attempt in range(3):
        xdo.key(window, "Return")
        try:
            wait_gone(title, timeout=2)
            return
        except TimeoutError:
            if attempt == 2:
                raise


def launch_app(data_dir, home, log_path, *arguments, password="DesktopSmoke!43859", auto_unlock=True):
    command = [DOTNET, str(ROOT / "desktop/Gdterm.Desktop/bin/Debug/net10.0/Gdterm.Desktop.dll"),
               "--data-dir", str(data_dir), "--language", "en", *arguments]
    log = log_path.open("wb")
    process = subprocess.Popen(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT,
                               env={**os.environ, "HISTFILE": str(home / ".bash_history")})
    if "--ui-smoke" not in arguments and auto_unlock:
        try:
            unlock_workspace(data_dir, log_path.parent, password)
        except Exception:
            process.terminate()
            process.wait(timeout=10)
            log.close()
            raise
    return process, log


def unlock_workspace(data, evidence, password="DesktopSmoke!43859"):
    window, _ = wait_window("gdterm", 20)
    xdo = Xdo()
    xdo.focus(window)
    time.sleep(.6)
    first = not (data / "master-password.ini").exists() and not (data / "gdterm.kdbx").exists()
    subprocess.run(["import", "-window", "root", str(evidence / (data.name + "-locked.png"))], check=True, timeout=10)
    xdo.type(window, password)
    if first:
        xdo.key(window, "Tab")
        xdo.type(window, password)
    xdo.key(window, "Return")
    deadline = time.monotonic() + 12
    while time.monotonic() < deadline:
        if (data / "master-password.ini").exists() and (data / "gdterm.kdbx").exists():
            time.sleep(.7)
            return
        time.sleep(.1)
    raise AssertionError("native setup/unlock did not persist its vault and password configuration")


def capture_renderer(evidence, home):
    data = home / "render-data"
    process, log = launch_app(data, home, evidence / "renderer.log", "--ui-smoke")
    try:
        window, title = wait_window("VT rendering smoke")
        screenshot = evidence / "cross-platform-terminal.png"
        deadline = time.monotonic() + 10
        marker_ready = False
        while time.monotonic() < deadline:
            subprocess.run(["import", "-window", "root", str(screenshot)], check=True, timeout=10)
            with Image.open(screenshot).convert("RGB") as frame:
                colors = frame.getcolors(maxcolors=frame.width * frame.height)
                marker_ready = colors is not None and any(
                    color == (17, 211, 103) and count >= 40 for count, color in colors)
            if marker_ready:
                break
            if process.poll() is not None:
                raise RuntimeError("renderer exited before its first frame: " + str(process.returncode))
            time.sleep(.2)
        if not marker_ready:
            raise TimeoutError("terminal renderer did not paint the reference cell within 10 seconds")
        with Image.open(screenshot).convert("RGB") as image:
            pixels = image.load()
            green = [(x, y) for y in range(image.height) for x in range(image.width)
                     if pixels[x, y][1] > 160 and pixels[x, y][0] < 50 and pixels[x, y][2] < 145]
            if len(green) < 40:
                raise AssertionError("rendered reference cell was not visible (green marker pixels=" + str(len(green)) + ")")
            gx0, gy0 = min(x for x, _ in green), min(y for _, y in green)
            gx1, gy1 = max(x for x, _ in green), max(y for _, y in green)
            marker_width, marker_height = gx1 - gx0 + 1, gy1 - gy0 + 1
            if not (5 <= marker_width <= 30 and 10 <= marker_height <= 40):
                raise AssertionError("reference cell has implausible dimensions: %sx%s" % (marker_width, marker_height))
            red_pixels = orange_pixels = cursor_pixels = 0
            cursor_points = []
            for y in range(image.height):
                for x in range(image.width):
                    r, g, b = pixels[x, y]
                    if r > 120 and g < 150 and b < 150 and r > g * 1.4:
                        red_pixels += 1
                    if r > 150 and 65 < g < 210 and b < 80 and r > g:
                        orange_pixels += 1
                    if gx0 - 2 <= x <= gx1 + 2 and gy1 <= y <= gy1 + marker_height + 2 and \
                            abs(r - 117) <= 4 and abs(g - 123) <= 4 and abs(b - 129) <= 4:
                        cursor_pixels += 1
                        cursor_points.append((x, y))
            if red_pixels < 12 or orange_pixels < 12:
                raise AssertionError("truecolor/indexed text missing: red=%d orange=%d" % (red_pixels, orange_pixels))
            if cursor_pixels < 20:
                raise AssertionError("block cursor was not rendered in the expected cell below the marker")
            cx = sum(x for x, _ in cursor_points) / len(cursor_points)
            cy = sum(y for _, y in cursor_points) / len(cursor_points)
            mx, my = (gx0 + gx1) / 2, (gy0 + gy1) / 2
            if abs(cx - mx) > 2 or abs((cy - my) - marker_height) > max(3, marker_height * .2):
                raise AssertionError("cursor cell does not align to terminal model: marker=%s cursor=%s cell=%s" %
                                     ((mx, my), (cx, cy), (marker_width, marker_height)))
            result = {"window": title, "screenshot": str(screenshot), "image_size": image.size,
                      "green_marker_pixels": len(green), "marker_bounds": [gx0, gy0, gx1, gy1],
                      "cursor_pixels": cursor_pixels, "cursor_centroid": [cx, cy],
                      "red_truecolor_pixels": red_pixels, "orange_256color_pixels": orange_pixels}
        window, _ = wait_window("VT rendering smoke")
        xdo = Xdo()
        try:
            xdo.focus(window)
            colors = {"rgba": (13, 151, 243), "png": (235, 51, 197), "sixel": (51, 204, 51),
                      "replacement": (241, 133, 19), "alpha": (120, 40, 80)}
            def image_frame(name, expected):
                path = evidence / ("terminal-images-" + name + ".png")
                deadline = time.monotonic() + 8
                while True:
                    if process.poll() is not None:
                        raise RuntimeError("Renderer exited during image scene %s: exit=%s; inspect renderer.log" % (name, process.returncode))
                    subprocess.run(["import", "-window", hex(window), str(path)], check=True, timeout=10)
                    with Image.open(path).convert("RGB") as frame:
                        points = {key: [(x, y) for y in range(frame.height) for x in range(frame.width)
                                        if frame.getpixel((x, y)) == color] for key, color in colors.items()}
                    counts = {key: len(value) for key, value in points.items()}
                    if all((counts[key] >= 100 if visible else counts[key] == 0) for key, visible in expected.items()):
                        return counts, {key: [min(y for _, y in value), max(y for _, y in value)] for key, value in points.items() if value}
                    if time.monotonic() >= deadline:
                        raise AssertionError("Terminal image pixels did not reach %s: actual=%s expected=%s" % (name, counts, expected))
                    time.sleep(.15)
            xdo.key(window, "1")
            initial, bounds = image_frame("formats", {"rgba": True, "png": True, "sixel": True, "alpha": True})
            xdo.key(window, "2")
            _, scrolled = image_frame("scrolled", {"rgba": True, "png": True, "sixel": True})
            # Wait for the actual pixel location to change, not merely for a new capture.
            deadline = time.monotonic() + 5
            while scrolled["rgba"] == bounds["rgba"] and time.monotonic() < deadline:
                time.sleep(.1); _, scrolled = image_frame("scrolled", {"rgba": True, "png": True, "sixel": True})
            displacement = bounds["rgba"][0] - scrolled["rgba"][0]
            if abs(displacement - 2 * marker_height) > 2:
                raise AssertionError("Image did not scroll by two terminal cells: " + str(displacement))
            xdo.key(window, "3")
            deadline = time.monotonic() + 5
            while True:
                _, restored = image_frame("restored", {"rgba": True, "png": True, "sixel": True})
                if restored == bounds: break
                if time.monotonic() >= deadline: raise AssertionError("Viewport history did not restore the image position")
                time.sleep(.1)
            xdo.key(window, "4")
            image_frame("replaced", {"rgba": False, "replacement": True, "png": True, "sixel": True})
            xdo.key(window, "5")
            image_frame("delete-id", {"replacement": False, "png": True, "sixel": True})
            xdo.key(window, "6")
            image_frame("delete-all", {key: False for key in colors})
            xdo.key(window, "7")
            image_frame("invalid-png-recovery", {"rgba": True, "png": False, "sixel": False})
            xdo.key(window, "8")
            capped, _ = image_frame("cache-cap", {"rgba": False, "png": True})
            xdo.key(window, "9")
            repeated, _ = image_frame("repeat-placement", {"rgba": False, "png": True, "replacement": True})
            # Replacing the last placement many times must preserve the other 23 images.
            if not .90 < repeated["png"] / capped["png"] < .99:
                raise AssertionError("Repeated placement evicted unrelated images: " + str((capped, repeated)))
            xdo.key(window, "a")
            image_frame("reset", {key: False for key in colors})
            xdo.key(window, "b")
            image_frame("disposed", {key: False for key in colors})
            result["terminal_images"] = {"format_pixels": initial, "scroll_displacement": displacement,
                                         "viewport_restore": True, "replacement": True, "delete_id": True,
                                         "delete_all": True, "invalid_png_recovery": True, "background_output": True,
                                         "cache_cap_pixels": capped, "repeat_placement_pixels": repeated,
                                         "playback_reset": True, "disposed_output_ignored": True}
            xdo.close_window(window)
        finally:
            xdo.close()
        process.wait(timeout=8)
        if process.returncode != 0:
            raise RuntimeError("renderer exited with " + str(process.returncode))
        return result
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)
        log.close()


def start_sshd(folder):
    user = pwd.getpwuid(os.getuid()).pw_name
    folder.chmod(0o755)
    for name in ("host_key", "client_key"):
        subprocess.run(["ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", str(folder / name)], check=True)
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    config = folder / "sshd_config"
    config.write_text("""ListenAddress 127.0.0.1
Port {port}
HostKey {host_key}
PidFile {pid_file}
AuthorizedKeysFile {authorized_keys}
PasswordAuthentication no
KbdInteractiveAuthentication no
PubkeyAuthentication yes
UsePAM no
StrictModes no
AllowUsers {user}
AllowTcpForwarding yes
PermitRootLogin prohibit-password
PermitTTY yes
PrintMotd no
Subsystem sftp internal-sftp
LogLevel VERBOSE
""".format(port=port, host_key=folder / "host_key", pid_file=folder / "sshd.pid",
           authorized_keys=folder / "client_key.pub", user=user))
    server_log = (folder / "sshd.log").open("wb")
    prefix = ["sudo", "-n"] if os.environ.get("GDT_SSHD_SUDO") == "1" else []
    process = subprocess.Popen(prefix + [SSHD, "-D", "-e", "-f", str(config)], stdout=server_log, stderr=subprocess.STDOUT)
    try:
        for _ in range(120):
            if process.poll() is not None:
                raise RuntimeError("isolated sshd exited before listening")
            try:
                with socket.create_connection(("127.0.0.1", port), timeout=.1):
                    break
            except OSError:
                time.sleep(.05)
        else:
            raise TimeoutError("isolated sshd did not listen")
    except Exception:
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=5)
        server_log.flush()
        server_log.close()
        raise
    return port, process, server_log


def check_workspace(evidence, home):
    data = home / "workspace-data"
    process, log = launch_app(data, home, evidence / "workspace.log")
    xdo = Xdo()
    config = data / "connections.json"
    try:
        main, _ = wait_window("gdterm", 15)
        xdo.focus(main)
        xdo.key(main, "ctrl+shift+n")
        editor, _ = wait_window("New Connection")
        xdo.focus(editor)
        xdo.key(editor, "Return")
        time.sleep(.2)
        wait_window("New Connection")
        if config.exists():
            raise AssertionError("invalid empty form wrote connection data")
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-validation.png")], check=True, timeout=10)
        for value in ("workspace-test", "127.0.0.1", "2222", "workspace-user", "team/lab"):
            xdo.key(editor, "ctrl+a")
            xdo.type(editor, value)
            if value != "team/lab":
                xdo.key(editor, "Tab")
        xdo.key(editor, "Return")
        wait_gone("New Connection")
        rows = json.loads(config.read_text(encoding="utf-8-sig"))["connections"]
        if len(rows) != 1 or rows[0]["name"] != "workspace-test" or rows[0]["groupPath"] != "team/lab" or rows[0]["port"] != 2222:
            raise AssertionError("native editor did not persist its actual fields")
        # Use the actual native file picker, then cancel the import preview.
        candidate = data / "candidate.json"
        candidate_rows = json.loads(config.read_text(encoding="utf-8-sig"))
        candidate_rows["connections"][0]["id"] = "import-candidate-id"
        candidate_name = "import-candidate-" + "long-label-" * 12
        candidate_rows["connections"][0]["name"] = candidate_name
        candidate.write_text(json.dumps(candidate_rows))
        before_import = config.read_bytes()
        xdo.key(main, "ctrl+shift+i")
        picker, _ = wait_window("Import connections")
        fill_file_picker_path(xdo, picker, candidate)
        accept_file_picker(xdo, picker, "Import connections")
        time.sleep(.6)
        preview, _ = wait_window("Confirm connection import")
        xdo.focus(preview)
        xdo.key(preview, "Escape")
        wait_gone("Confirm connection import")
        if config.read_bytes() != before_import:
            raise AssertionError("cancelling import preview modified connection data")
        xdo.key(main, "ctrl+shift+i")
        picker, _ = wait_window("Import connections")
        fill_file_picker_path(xdo, picker, candidate)
        accept_file_picker(xdo, picker, "Import connections")
        time.sleep(.6)
        preview, _ = wait_window("Confirm connection import")
        xdo.focus(preview)
        xdo.key(preview, "Tab")
        xdo.key(preview, "Return")
        wait_gone("Confirm connection import")
        after_import = json.loads(config.read_text(encoding="utf-8-sig"))["connections"]
        if len(after_import) != 2 or not any(row["name"] == candidate_name for row in after_import):
            raise AssertionError("confirming import preview did not merge its actual rows")
        before = config.read_bytes()
        xdo.key(main, "F2")
        editor, _ = wait_window("Edit Connection")
        xdo.focus(editor)
        xdo.key(editor, "ctrl+a")
        xdo.type(editor, "cancelled-change")
        xdo.key(editor, "Escape")
        wait_gone("Edit Connection")
        if config.read_bytes() != before:
            raise AssertionError("cancelling connection edit changed disk data")
        xdo.key(main, "F2")
        editor, _ = wait_window("Edit Connection")
        xdo.focus(editor)
        xdo.key(editor, "ctrl+a")
        xdo.type(editor, "workspace-edited")
        xdo.key(editor, "Return")
        wait_gone("Edit Connection")
        rows = json.loads(config.read_text(encoding="utf-8-sig"))["connections"]
        if rows[0]["name"] != "workspace-edited" or rows[0]["id"] == "":
            raise AssertionError("edit submit did not preserve connection identity")
        before_export = config.read_bytes()
        xdo.key(main, "ctrl+shift+e")
        picker, _ = wait_window("Export connections")
        xdo.focus(picker)
        xdo.key(picker, "Escape")
        wait_gone("Export connections")
        if config.read_bytes() != before_export:
            raise AssertionError("cancelling export changed the connection store")
        exported = data / "exported-connections.json"
        xdo.key(main, "ctrl+shift+e")
        picker, _ = wait_window("Export connections")
        fill_file_picker_path(xdo, picker, exported, "alt+n")
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-export-picker.png")], check=True, timeout=10)
        accept_file_picker(xdo, picker, "Export connections")
        deadline = time.monotonic() + 5
        while not exported.exists() and time.monotonic() < deadline:
            time.sleep(.1)
        exported_rows = json.loads(exported.read_text(encoding="utf-8-sig"))["connections"]
        if len(exported_rows) != 2 or '"password"' in exported.read_text(encoding="utf-8-sig") or config.read_bytes() != before_export:
            raise AssertionError("native export lost rows, included a password or changed the store")
        xdo.focus(main)
        xdo.key(main, "Return")
        wait_window("gdterm · 2")
        xdo.key(main, "ctrl+shift+t")
        wait_window("gdterm · 3")
        xdo.key(main, "ctrl+shift+w")
        wait_window("gdterm · 2")
        xdo.key(main, "ctrl+shift+f")
        xdo.type(main, "no-match-unique")
        time.sleep(.3)
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-empty-search.png")], check=True, timeout=10)
        xdo.key(main, "ctrl+a")
        xdo.key(main, "BackSpace")
        time.sleep(.3)
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-populated.png")], check=True, timeout=10)
        xdo.resize(main, 780, 460)
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-minimum.png")], check=True, timeout=10)
        xdo.key(main, "ctrl+shift+Page_Up")
        xdo.key(main, "ctrl+shift+Page_Down")
        time.sleep(.3)
        for _ in range(6):
            xdo.key(main, "Tab")
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-minimum-actions.png")], check=True, timeout=10)
        xdo.close_window(main)
        process.wait(timeout=10)
        if process.returncode != 0:
            raise AssertionError("workspace did not close normally")
        process, log2 = launch_app(data, home, evidence / "workspace-reopened.log")
        log.close()
        log = log2
        main, _ = wait_window("gdterm", 15)
        xdo.focus(main)
        xdo.key(main, "ctrl+shift+f")
        xdo.type(main, "workspace-edited")
        time.sleep(.3)
        # Reach the real TreeView through the normal focus order, select the group and its child.
        for _ in range(4):
            xdo.key(main, "Tab")
        xdo.key(main, "Home")
        xdo.key(main, "Right")
        xdo.key(main, "Down")
        xdo.key(main, "Right")
        xdo.key(main, "Down")
        xdo.key(main, "F2")
        editor, _ = wait_window("Edit Connection")
        xdo.focus(editor)
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-reopened-editor.png")], check=True, timeout=10)
        xdo.key(editor, "Escape")
        wait_gone("Edit Connection")
        before_delete = config.read_bytes()
        xdo.key(main, "Delete")
        prompt, _ = wait_window("Delete connection")
        xdo.focus(prompt)
        xdo.key(prompt, "Escape")
        wait_gone("Delete connection")
        if config.read_bytes() != before_delete:
            raise AssertionError("cancelling delete changed connection data")
        xdo.key(main, "Delete")
        prompt, _ = wait_window("Delete connection")
        xdo.focus(prompt)
        xdo.key(prompt, "Tab")
        xdo.key(prompt, "Return")
        wait_gone("Delete connection")
        remaining = json.loads(config.read_text(encoding="utf-8-sig"))["connections"]
        if len(remaining) != 1 or remaining[0]["name"] != candidate_name:
            raise AssertionError("confirmed delete did not remove only the selected row")
        xdo.close_window(main)
        process.wait(timeout=10)
        if process.returncode != 0:
            raise AssertionError("reopened workspace did not close normally")
        return {"invalid_form_not_saved": True, "create_persisted": True, "cancel_unchanged": True, "import_preview_cancel_unchanged": True, "import_preview_confirm_merged": True, "edit_persisted": True,
                "saved_connection_opened_tab": True, "three_tabs_then_close": True,
                "reopened_editor_from_tree": True, "export_cancel_unchanged": True, "export_readback": True,
                "delete_cancel_unchanged": True, "delete_confirm_removed_only_selected": True, "app_exit_code": process.returncode}
    except Exception:
        subprocess.run(["import", "-window", "root", str(evidence / "workspace-failure.png")], timeout=10, check=False)
        raise
    finally:
        xdo.close()
        if process.poll() is None:
            process.kill()
            process.wait(timeout=5)
        log.close()


def connect_through_window(evidence, fixture, home):
    data = home / "ssh-data"
    log_path = evidence / "ssh-window.log"
    process, log = launch_app(data, home, log_path)
    xdo = Xdo()
    port, sshd, sshd_log, ssh_folder, sshd_log_path = fixture
    marker = pathlib.Path(tempfile.gettempdir()) / ("gdterm-ui-" + uuid.uuid4().hex)
    blocked = marker.with_suffix(".blocked")
    try:
        main, title = wait_window("gdterm", 15)
        xdo.focus(main)
        # The first mapped frame can precede Avalonia's initial TextBox focus.
        time.sleep(.6)
        xdo.type(main, "127.0.0.1")
        xdo.key(main, "Tab")
        xdo.key(main, "ctrl+a")
        xdo.type(main, str(port))
        xdo.key(main, "Tab")
        xdo.type(main, pwd.getpwuid(os.getuid()).pw_name)
        xdo.key(main, "Tab")
        xdo.type(main, str(ssh_folder / "client_key"))
        xdo.key(main, "Tab")  # browse key button
        xdo.key(main, "Tab")  # password/passphrase
        xdo.key(main, "Tab")  # connect
        xdo.key(main, "Return")
        subprocess.run(["import", "-window", "root", str(evidence / "ssh-before-hostkey.png")], check=True, timeout=10)

        host_prompt, _ = wait_window("Verify host key", 18)
        xdo.focus(host_prompt)
        xdo.key(host_prompt, "Escape")
        wait_gone("Verify host key", 12)
        if (data / "config" / "known_hosts").exists() or "Accepted publickey" in sshd_log_path.read_text():
            raise AssertionError("rejected key was persisted or allowed authentication")
        time.sleep(.4)
        if not any("gdterm" in item[1] for item in windows()):
            raise AssertionError("rejecting an unknown host key closed the SSH window")

        main, title = wait_window("gdterm")
        xdo.focus(main)
        for _ in range(6):
            xdo.key(main, "Tab")
        xdo.key(main, "Return")
        host_prompt, _ = wait_window("Verify host key", 18)
        xdo.focus(host_prompt)
        xdo.key(host_prompt, "Tab")
        xdo.key(host_prompt, "Tab")
        xdo.key(host_prompt, "Return")  # Trust and save

        known_hosts = data / "config" / "known_hosts"
        deadline = time.monotonic() + 18
        while time.monotonic() < deadline and (not known_hosts.exists() or not marker.exists()):
            if process.poll() is not None:
                raise RuntimeError("SSH desktop exited during connect: " + str(process.returncode))
            main, _ = wait_window("gdterm", .5)
            xdo.focus(main)
            xdo.type(main, "touch " + str(marker))
            xdo.key(main, "Return")
            time.sleep(.5)
        if not known_hosts.exists() or "127.0.0.1" not in known_hosts.read_text():
            raise AssertionError("trusted SSH host key was not written to isolated application data")
        if not marker.exists():
            raise AssertionError("SSH terminal did not execute the test command on the isolated server")

        # This only echoes text even if the gate regresses; it cannot delete anything.
        xdo.type(main, "echo rm -rf / > " + str(blocked))
        xdo.key(main, "Return")
        confirm, confirm_title = wait_window("Critical", 10)
        if "Confirmation 1 of 3" not in confirm_title:
            raise AssertionError("critical command did not use the shared three-confirmation policy: " + confirm_title)
        xdo.focus(confirm)
        xdo.key(confirm, "Escape")
        wait_gone("Critical")
        xdo.focus(main)
        xdo.type(main, "echo resumed > " + str(marker))
        xdo.key(main, "Return")
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and marker.read_text().strip() != "resumed":
            time.sleep(.1)
        if blocked.exists() or marker.read_text().strip() != "resumed":
            raise AssertionError("cancelled command executed or terminal input did not resume")
        # Connect a second independent SSH tab, then close it and prove the first remains usable.
        second = marker.with_suffix(".second")
        xdo.key(main, "ctrl+shift+t")
        wait_window("gdterm · 2")
        time.sleep(.4)
        for index, value in enumerate(("127.0.0.1", str(port), pwd.getpwuid(os.getuid()).pw_name, str(ssh_folder / "client_key"))):
            xdo.key(main, "ctrl+a")
            xdo.type(main, value)
            xdo.key(main, "Tab")
        xdo.key(main, "Tab")
        xdo.key(main, "Tab")
        xdo.key(main, "Return")
        deadline = time.monotonic() + 18
        while time.monotonic() < deadline and not second.exists():
            time.sleep(.5)
            xdo.type(main, "touch " + str(second))
            xdo.key(main, "Return")
        if not second.exists():
            raise AssertionError("second SSH tab could not execute an independent command")
        xdo.key(main, "ctrl+shift+Page_Up")
        time.sleep(.3)
        xdo.type(main, "echo first-still-open > " + str(marker))
        xdo.key(main, "Return")
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and marker.read_text().strip() != "first-still-open":
            time.sleep(.1)
        if marker.read_text().strip() != "first-still-open":
            raise AssertionError("switching SSH tabs lost the first connection")
        xdo.key(main, "ctrl+shift+Page_Down")
        xdo.key(main, "ctrl+shift+w")
        close_prompt, _ = wait_window("Close active sessions")
        xdo.focus(close_prompt)
        xdo.key(close_prompt, "Escape")
        wait_gone("Close active sessions")
        wait_window("gdterm · 2")
        xdo.key(main, "ctrl+shift+w")
        close_prompt, _ = wait_window("Close active sessions")
        xdo.focus(close_prompt)
        xdo.key(close_prompt, "Tab")
        xdo.key(close_prompt, "Return")
        wait_gone("Close active sessions")
        wait_window("gdterm · 1")
        time.sleep(.3)
        xdo.type(main, "echo survived-tab-close > " + str(marker))
        xdo.key(main, "Return")
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and marker.read_text().strip() != "survived-tab-close":
            time.sleep(.1)
        if marker.read_text().strip() != "survived-tab-close":
            raise AssertionError("closing the second tab also disconnected the first")
        second.unlink()
        subprocess.run(["import", "-window", "root", str(evidence / "ssh-connected.png")], check=True, timeout=10)
        main, _ = wait_window("gdterm")
        # A real active session must ask before closing the whole workspace.
        xdo.close_window(main)
        close_prompt, _ = wait_window("Close active sessions")
        xdo.focus(close_prompt)
        xdo.key(close_prompt, "Escape")
        wait_gone("Close active sessions")
        if process.poll() is not None:
            raise AssertionError("cancelling workspace close terminated the active session")
        xdo.close_window(main)
        close_prompt, _ = wait_window("Close active sessions")
        xdo.focus(close_prompt)
        xdo.key(close_prompt, "Tab")
        xdo.key(close_prompt, "Return")
        process.wait(timeout=10)
        if process.returncode != 0:
            raise RuntimeError("SSH desktop exited with " + str(process.returncode))
        return {"window": title, "host_key_rejected_then_saved": True,
                "private_key_authentication": True, "remote_command_marker": str(marker),
                "remote_command_executed": marker.exists(), "known_hosts_written": True,
                "critical_command_cancelled": True, "input_resumed_after_cancel": True, "two_independent_ssh_tabs": True,
                "cancel_tab_close_preserved_session": True, "first_session_survived_second_close": True,
                "app_exit_code": process.returncode}
    except Exception:
        subprocess.run(["import", "-window", "root", str(evidence / "ssh-failure.png")], timeout=10, check=False)
        raise
    finally:
        marker.unlink(missing_ok=True)
        blocked.unlink(missing_ok=True)
        marker.with_suffix(".second").unlink(missing_ok=True)
        xdo.close()
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)
        log.close()


def check_logon_script(evidence, fixture, home):
    """Exercise the production saved-connection -> shared workflow -> SSH send path."""
    data = home / "script-data"
    (data / "config").mkdir(parents=True)
    port, _, _, ssh_folder, _ = fixture
    marker = pathlib.Path(tempfile.gettempdir()) / ("gdterm-logon-" + uuid.uuid4().hex)
    (data / "connections.json").write_text(json.dumps({"connections": [{
        "id": "logon-fixture", "name": "logon-fixture", "protocol": "SSH", "host": "127.0.0.1",
        "port": port, "username": pwd.getpwuid(os.getuid()).pw_name, "groupPath": ""}]}))
    (data / "config/logon-scripts.json").write_text(json.dumps({"scripts": [{
        "id": "script-fixture", "name": "script-fixture", "enabled": True, "connectionId": "logon-fixture",
        "steps": [{"type": "Send", "value": "printf shared-script-ok > " + str(marker), "timeout": 1000}]}]}))
    process, log = launch_app(data, home, evidence / "logon-script.log")
    xdo = Xdo()
    try:
        main, _ = wait_window("gdterm", 15)
        xdo.focus(main)
        time.sleep(.6)
        xdo.key(main, "ctrl+shift+f")
        xdo.type(main, "logon-fixture")
        for _ in range(4):
            xdo.key(main, "Tab")
        xdo.key(main, "Home")
        xdo.key(main, "Return")
        wait_window("gdterm · 2")
        # Opening a saved connection focuses its host; credentials remain ephemeral.
        for _ in range(3):
            xdo.key(main, "Tab")
        xdo.type(main, str(ssh_folder / "client_key"))
        for _ in range(3):
            xdo.key(main, "Tab")
        xdo.key(main, "Return")
        prompt, _ = wait_window("Verify host key", 18)
        xdo.focus(prompt)
        xdo.key(prompt, "Tab")
        xdo.key(prompt, "Tab")
        xdo.key(prompt, "Return")
        deadline = time.monotonic() + 18
        while not marker.exists() and time.monotonic() < deadline:
            if process.poll() is not None:
                raise AssertionError("desktop exited before the automatic logon script")
            time.sleep(.1)
        if not marker.exists() or marker.read_text() != "shared-script-ok":
            raise AssertionError("saved-connection logon script did not reach the real SSH server")
        subprocess.run(["import", "-window", "root", str(evidence / "logon-script-connected.png")], check=True, timeout=10)
        xdo.close_window(main)
        prompt, _ = wait_window("Close active sessions")
        xdo.focus(prompt)
        xdo.key(prompt, "Tab")
        xdo.key(prompt, "Return")
        process.wait(timeout=10)
        if process.returncode != 0:
            raise AssertionError("logon script desktop did not exit normally")
        return {"saved_connection_loaded_script": True, "automatic_remote_marker_verified": True,
                "app_exit_code": process.returncode}
    except Exception:
        subprocess.run(["import", "-window", "root", str(evidence / "logon-script-failure.png")], timeout=10, check=False)
        raise
    finally:
        marker.unlink(missing_ok=True)
        xdo.close()
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)
        log.close()


def main():
    if not os.environ.get("DISPLAY"):
        raise RuntimeError("DISPLAY is required; run under xvfb-run")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence-dir", type=pathlib.Path, default=ROOT / "cross-platform-smoke-evidence")
    parser.add_argument("--suite", choices=("all", "secure", "workflows", "routes", "recovery", "local", "devices", "locks", "password", "otp", "macros", "terminal-macros", "recordings"), default="all")
    options = parser.parse_args()
    evidence = options.evidence_dir.resolve()
    evidence.mkdir(parents=True, exist_ok=True)
    (evidence / "result.json").unlink(missing_ok=True)
    for command in ("openbox", "xwininfo", "import", "ssh-keygen", "dbus-send", "xsel"):
        if not shutil.which(command):
            raise RuntimeError("required command not found: " + command)
    wm_log = (evidence / "openbox.log").open("wb")
    window_manager = subprocess.Popen(["openbox", "--sm-disable"], stdout=wm_log, stderr=subprocess.STDOUT)
    try:
        time.sleep(.6)
        if window_manager.poll() is not None:
            raise RuntimeError("Openbox did not start; inspect " + str(evidence / "openbox.log"))
        # The isolated bus must inherit DISPLAY. Wait for the real portal to finish
        # cold activation before applying the shorter per-window interaction deadlines.
        with (evidence / "portal.log").open("wb") as portal_log:
            subprocess.run(["dbus-send", "--session", "--print-reply", "--reply-timeout=45000",
                            "--dest=org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop",
                            "org.freedesktop.DBus.Introspectable.Introspect"],
                           check=True, timeout=50, stdout=portal_log, stderr=subprocess.STDOUT)
        with tempfile.TemporaryDirectory(prefix="gdterm-cross-platform-") as temp:
            folder = pathlib.Path(temp)
            home = folder / "home"
            (home / ".ssh").mkdir(parents=True)
            render = capture_renderer(evidence, home) if options.suite == "all" else None
            workspace = check_workspace(evidence, home) if options.suite == "all" else None
            ssh_folder = folder / "sshd"
            ssh_folder.mkdir()
            port, server, server_log = start_sshd(ssh_folder)
            fixture = (port, server, server_log, ssh_folder, ssh_folder / "sshd.log")
            try:
                ssh = connect_through_window(evidence, fixture, home) if options.suite == "all" else None
                logon = check_logon_script(evidence, fixture, home) if options.suite == "all" else None
                import secure
                secure_result = secure.check(sys.modules[__name__], evidence, fixture, home) if options.suite in ("all", "secure") else None
                import workflows
                import recovery
                recovery_result = recovery.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "recovery") else None
                import routes
                route_result = routes.check(sys.modules[__name__], evidence, fixture, home) if options.suite in ("all", "routes") else None
                import proxy
                proxy_result = proxy.check(sys.modules[__name__], evidence, fixture, home) if options.suite in ("all", "routes") else None
                workflows_result = workflows.check(sys.modules[__name__], evidence, fixture, home) if options.suite in ("all", "workflows") else None
                import local
                local_result = local.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "local") else None
                import devices
                devices_result = devices.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "devices") else None
                import locks
                lock_result = locks.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "locks") else None
                import otp
                otp_result = otp.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "otp") else None
                import password
                password_result = password.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "password") else None
                import recordings
                recording_result = recordings.check(sys.modules[__name__], evidence, fixture, home) if options.suite in ("all", "recordings") else None
                import macros
                macro_result = macros.check(sys.modules[__name__], evidence, fixture, home) if options.suite in ("all", "macros") else None
                import terminal_macros
                terminal_macro_result = terminal_macros.check(sys.modules[__name__], evidence, home) if options.suite in ("all", "macros", "terminal-macros") else None
            except Exception:
                server_log.flush()
                diagnostic = fixture[4].read_text(errors="replace") if fixture[4].exists() else ""
                (evidence / "sshd-diagnostic.log").write_text(diagnostic)
                raise
            finally:
                if server.poll() is None:
                    server.terminate()
                    try:
                        server.wait(timeout=8)
                    except subprocess.TimeoutExpired:
                        server.kill()
                        server.wait(timeout=5)
                server_log.close()
            dll = ROOT / "desktop/Gdterm.Desktop/bin/Debug/net10.0/Gdterm.Desktop.dll"
            result = {"passed": True, "suite": options.suite, "build_sha256": hashlib.sha256(dll.read_bytes()).hexdigest(),
                      "build_artifacts_sha256": {name: hashlib.sha256((dll.parent / name).read_bytes()).hexdigest()
                                                 for name in ("Gdterm.Desktop.dll", "Gdterm.Shared.dll", "Gdterm.Platform.dll")},
                      "renderer": render, "workspace": workspace, "ssh_window": ssh, "logon_script": logon, "secure_workspace": secure_result, "session_workflows": workflows_result, "route_transfer": route_result, "proxy_authentication": proxy_result, "legacy_recovery": recovery_result, "local_pty": local_result, "device_terminals": devices_result, "picker_lock": lock_result, "password_change": password_result, "otp_management": otp_result, "macro_workspace": macro_result, "session_recordings": recording_result, "data_root_isolated": True,
                      "terminal_macro_parity": terminal_macro_result, "operating_system_ui_input": "X11 keyboard events through libxdo"}
            (evidence / "result.json").write_text(json.dumps(result, indent=2) + "\n")
            print(json.dumps(result, ensure_ascii=False, indent=2), flush=True)
    finally:
        if window_manager.poll() is None:
            window_manager.terminate()
            try:
                window_manager.wait(timeout=5)
            except subprocess.TimeoutExpired:
                window_manager.kill()
                window_manager.wait(timeout=5)
        wm_log.close()
    print("PASS cross-platform native SSH and terminal smoke", flush=True)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print("FAIL cross-platform native smoke: " + str(error), file=sys.stderr, flush=True)
        raise
