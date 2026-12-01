"""Exercise the modern Telnet and serial device pages through real native input."""
import json
import ctypes
import ctypes.util
import os
import pathlib
import pty
import re
import select as io_select
import socket
import subprocess
import threading
import time
import tty


def check(api, evidence, home):
    data = home / "devices-data"
    data.mkdir()
    telnet = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    telnet.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    telnet.bind(("127.0.0.1", 0)); telnet.listen(1)
    telnet_port = telnet.getsockname()[1]
    master, slave = pty.openpty(); tty.setraw(master)
    serial_path = os.ttyname(slave)
    telnet_seen = threading.Event(); telnet_stop = threading.Event()

    def serve_telnet():
        try:
            client, _ = telnet.accept(); client.settimeout(.5)
            with client:
                client.sendall(b"device-ready\r\n")
                received = bytearray()
                while not telnet_stop.is_set():
                    try: value = client.recv(4096)
                    except socket.timeout: continue
                    if not value: break
                    received.extend(value)
                    if b"device-marker" in received: telnet_seen.set()
        except OSError:
            pass

    thread = threading.Thread(target=serve_telnet, daemon=True); thread.start()
    config = {"connections": [
        {"id": "device-telnet", "name": "device-telnet", "protocol": "Telnet", "host": "127.0.0.1", "port": telnet_port, "username": ""},
        {"id": "device-serial", "name": "device-serial", "protocol": "Serial", "serial": {
            "portName": serial_path, "baudRate": 9600, "dataBits": 8, "stopBits": "One", "parity": "None", "handshake": "None",
            "readTimeout": 500, "writeTimeout": 1000, "dtrEnable": False, "rtsEnable": False, "newLine": "\r\n"}}
    ]}
    (data / "connections.json").write_text(json.dumps(config), encoding="utf-8")
    process, log = api.launch_app(data, home, evidence / "devices.log")
    x = api.Xdo()
    xdo = ctypes.CDLL(ctypes.util.find_library("xdo") or "libxdo.so.3")
    xdo.xdo_move_mouse_relative_to_window.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int]
    xdo.xdo_move_mouse_relative_to_window.restype = ctypes.c_int
    xdo.xdo_click_window.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int]
    xdo.xdo_click_window.restype = ctypes.c_int

    def capture(name):
        subprocess.run(["import", "-window", "root", str(evidence / name)], check=True, timeout=10)

    def select(name):
        x.focus(main); x.key(main, "ctrl+shift+f"); x.type(main, name)
        for _ in range(4): x.key(main, "Tab")
        x.key(main, "Home")

    def saved():
        return json.loads((data / "connections.json").read_text(encoding="utf-8-sig"))

    def focus_terminal(window):
        click(window, 520, 260)
        focused = ctypes.c_ulong()
        x.lib.xdo_get_focused_window(x.handle, ctypes.byref(focused))
        with (evidence / "devices-input-focus.log").open("a") as stream:
            stream.write("window=%s focused=%s\n" % (hex(window), hex(focused.value)))

    def click(window, left, top):
        if xdo.xdo_move_mouse_relative_to_window(x.handle, window, left, top) != 0 or xdo.xdo_click_window(x.handle, 0, 1) != 0:
            raise RuntimeError("could not click device workspace")

    def close_session():
        x.focus(main); x.key(main, "ctrl+shift+w"); prompt, _ = api.wait_window("Close active sessions")
        x.focus(prompt); x.key(prompt, "Tab"); x.key(prompt, "Return"); api.wait_gone("Close active sessions")

    try:
        main, _ = api.wait_window("gdterm")
        # Use the public toolbar entry, then real keyboard submission and disk readback.
        x.focus(main); click(main, 255, 35); editor, _ = api.wait_window("New device connection"); x.focus(editor)
        before = (data / "connections.json").read_bytes()
        x.type(editor, "canceled-device"); x.key(editor, "Escape"); api.wait_gone("New device connection")
        if (data / "connections.json").read_bytes() != before:
            raise AssertionError("canceling new device configuration wrote data")
        click(main, 255, 35); editor, _ = api.wait_window("New device connection"); x.focus(editor)
        x.type(editor, "created-telnet"); x.key(editor, "ctrl+s"); time.sleep(.2)
        api.wait_window("New device connection")
        if (data / "connections.json").read_bytes() != before:
            raise AssertionError("invalid new device configuration wrote data")
        for _ in range(3): x.key(editor, "Tab")
        x.type(editor, "127.0.0.1"); x.key(editor, "Tab"); x.key(editor, "ctrl+a"); x.type(editor, str(telnet_port))
        x.key(editor, "ctrl+s"); api.wait_gone("New device connection")
        created = next(c for c in saved()["connections"] if c["name"] == "created-telnet")
        if created["protocol"] != "Telnet" or created["port"] != telnet_port:
            raise AssertionError("new Telnet form did not persist its endpoint")
        select("device-telnet")
        before = (data / "connections.json").read_bytes()
        x.key(main, "F2"); editor, _ = api.wait_window("Edit device connection"); x.focus(editor)
        capture("device-telnet-editor.png"); x.key(editor, "Escape"); api.wait_gone("Edit device connection")
        if (data / "connections.json").read_bytes() != before:
            raise AssertionError("canceling Telnet device edit changed persisted data")
        x.focus(main); x.key(main, "F2"); editor, _ = api.wait_window("Edit device connection"); x.focus(editor)
        x.key(editor, "Tab"); x.key(editor, "Tab"); x.key(editor, "Down"); x.key(editor, "ctrl+s")
        api.wait_gone("Edit device connection")
        edited = next(c for c in saved()["connections"] if c["id"] == "device-telnet")
        if edited["protocol"] != "Telnet":
            raise AssertionError("editing an existing device changed its protocol")
        x.focus(main); x.key(main, "Return"); time.sleep(.6); focus_terminal(main)
        x.type(main, "device-marker"); x.key(main, "Return")
        deadline = time.monotonic() + 8
        while not telnet_seen.is_set() and time.monotonic() < deadline: time.sleep(.1)
        if not telnet_seen.is_set(): raise AssertionError("Telnet device page did not send terminal input")
        capture("device-telnet-session.png")
        close_session()

        select("device-serial")
        serial_before = (data / "connections.json").read_bytes()
        x.key(main, "F2"); editor, _ = api.wait_window("Edit device connection"); x.focus(editor)
        capture("device-serial-editor.png"); x.key(editor, "Escape"); api.wait_gone("Edit device connection")
        if (data / "connections.json").read_bytes() != serial_before:
            raise AssertionError("canceling serial device edit changed persisted data")
        x.focus(main); x.key(main, "F2"); editor, _ = api.wait_window("Edit device connection"); x.focus(editor)
        x.key(editor, "ctrl+s"); api.wait_gone("Edit device connection")
        serial_saved = next(c for c in saved()["connections"] if c["id"] == "device-serial")["serial"]
        if serial_saved != config["connections"][1]["serial"]:
            raise AssertionError("saving the serial form changed untouched device settings")
        x.focus(main); x.key(main, "Return"); time.sleep(1.2)
        os.write(master, "serial-marker\r\n".encode())
        capture("device-serial-session.png")
        # The serial page must also send bytes back through the same shared terminal view.
        x.focus(main); x.type(main, "serial-input"); x.key(main, "Return")
        deadline = time.monotonic() + 5; sent = b""
        while time.monotonic() < deadline:
            ready, _, _ = io_select.select([master], [], [], .2)
            if ready: sent += os.read(master, 4096)
            if b"serial-input" in sent: break
        if b"serial-input" not in sent: raise AssertionError("serial device page did not write terminal input")
        x.key(main, "ctrl+shift+l"); time.sleep(.3); x.type(main, "locked-marker"); x.key(main, "Return")
        ready, _, _ = io_select.select([master], [], [], .3)
        if ready and b"locked-marker" in os.read(master, 4096): raise AssertionError("locked serial page accepted terminal input")
        x.key(main, "ctrl+a"); x.type(main, "DesktopSmoke!43859"); x.key(main, "Return"); time.sleep(.8)
        # Lock closes the device; re-open through the public tree to prove the port was released.
        x.key(main, "ctrl+shift+w"); select("device-serial"); x.key(main, "Return"); time.sleep(.8)
        focus_terminal(main); x.type(main, "reopened-serial"); x.key(main, "Return")
        sent = b""; deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            ready, _, _ = io_select.select([master], [], [], .2)
            if ready: sent += os.read(master, 4096)
            if b"reopened-serial" in sent: break
        if b"reopened-serial" not in sent: raise AssertionError("serial lock did not release the port for reopening")
        close_session()
        x.close_window(main); process.wait(timeout=10)
        if process.returncode != 0: raise AssertionError("device workspace did not exit normally")
        return {"telnet_editor_cancel_and_input": True, "serial_editor_cancel_and_input": True,
                "new_cancel_invalid_save": True, "existing_protocol_immutable": True, "serial_form_roundtrip": True,
                "serial_lock_blocks_input_and_releases_port": True,
                "real_serial_pty": True, "exit_code": process.returncode}
    except Exception:
        capture("devices-failure.png")
        raise
    finally:
        x.close(); telnet_stop.set(); telnet.close()
        try: os.close(master); os.close(slave)
        except OSError: pass
        if process.poll() is None: process.terminate(); process.wait(timeout=10)
        log.close()
