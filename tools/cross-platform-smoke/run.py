#!/usr/bin/env python3
"""Validate the native terminal renderer and the real Avalonia SSH window under X11."""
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
            if current.value == window:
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

    @staticmethod
    def _check(result, action):
        if result != 0:
            raise RuntimeError("libxdo failed to " + action + " (code " + str(result) + ")")


def windows():
    result = subprocess.run(["xwininfo", "-root", "-tree"], text=True, capture_output=True, check=True)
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


def wait_gone(title_part, timeout=12):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if not any(title_part in title and "IsViewable" in subprocess.run(
                ["xwininfo", "-id", hex(window)], text=True, capture_output=True).stdout
                for window, title in windows()):
            return
        time.sleep(.1)
    raise TimeoutError("X11 window stayed open: " + title_part)


def launch_app(data_dir, home, log_path, *arguments):
    command = [DOTNET, str(ROOT / "desktop/Gdterm.Desktop/bin/Debug/net10.0/Gdterm.Desktop.dll"),
               "--data-dir", str(data_dir), "--language", "en", *arguments]
    log = log_path.open("wb")
    process = subprocess.Popen(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT)
    return process, log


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
        subprocess.run(["import", "-window", "root", str(evidence / "ssh-connected.png")], check=True, timeout=10)
        main, _ = wait_window("gdterm")
        xdo.close_window(main)
        process.wait(timeout=10)
        if process.returncode != 0:
            raise RuntimeError("SSH desktop exited with " + str(process.returncode))
        return {"window": title, "host_key_rejected_then_saved": True,
                "private_key_authentication": True, "remote_command_marker": str(marker),
                "remote_command_executed": marker.exists(), "known_hosts_written": True,
                "critical_command_cancelled": True, "input_resumed_after_cancel": True,
                "app_exit_code": process.returncode}
    except Exception:
        subprocess.run(["import", "-window", "root", str(evidence / "ssh-failure.png")], timeout=10, check=False)
        raise
    finally:
        marker.unlink(missing_ok=True)
        blocked.unlink(missing_ok=True)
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
    if len(sys.argv) == 3 and sys.argv[1] == "--evidence-dir":
        evidence = pathlib.Path(sys.argv[2]).resolve()
    elif len(sys.argv) == 1:
        evidence = ROOT / "cross-platform-smoke-evidence"
    else:
        raise RuntimeError("Usage: run.py [--evidence-dir PATH]")
    evidence.mkdir(parents=True, exist_ok=True)
    (evidence / "result.json").unlink(missing_ok=True)
    for command in ("openbox", "xwininfo", "import", "ssh-keygen"):
        if not shutil.which(command):
            raise RuntimeError("required command not found: " + command)
    wm_log = (evidence / "openbox.log").open("wb")
    window_manager = subprocess.Popen(["openbox", "--sm-disable"], stdout=wm_log, stderr=subprocess.STDOUT)
    try:
        time.sleep(.6)
        if window_manager.poll() is not None:
            raise RuntimeError("Openbox did not start; inspect " + str(evidence / "openbox.log"))
        with tempfile.TemporaryDirectory(prefix="gdterm-cross-platform-") as temp:
            folder = pathlib.Path(temp)
            home = folder / "home"
            (home / ".ssh").mkdir(parents=True)
            render = capture_renderer(evidence, home)
            ssh_folder = folder / "sshd"
            ssh_folder.mkdir()
            port, server, server_log = start_sshd(ssh_folder)
            fixture = (port, server, server_log, ssh_folder, ssh_folder / "sshd.log")
            try:
                ssh = connect_through_window(evidence, fixture, home)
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
            result = {"passed": True, "build_sha256": hashlib.sha256(dll.read_bytes()).hexdigest(),
                      "renderer": render, "ssh_window": ssh, "data_root_isolated": True,
                      "operating_system_ui_input": "X11 keyboard events through libxdo"}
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
