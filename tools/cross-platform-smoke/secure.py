"""Real native input and isolated SSH/SFTP checks for the secure workspace."""
import json
import os
import pathlib
import pwd
import subprocess
import time


def check(api, evidence, fixture, home):
    data = home / "secure-data"
    data.mkdir()
    port, _, _, ssh_folder, _ = fixture
    user = pwd.getpwuid(os.getuid()).pw_name
    (data / "connections.json").write_text(json.dumps({"connections": [{
        "id": "secure-fixture", "name": "secure-fixture", "protocol": "SSH", "host": "127.0.0.1",
        "port": port, "username": user, "groupPath": ""}]}))
    remote = home / "remote-files"
    downloads = home / "downloads"
    remote.mkdir(); downloads.mkdir()
    local = home / "uploaded.bin"
    local.write_bytes(bytes(range(256)) * 97 + "中文 binary".encode())
    before = home / "before-lock"
    blocked = home / "blocked-lock"
    after = home / "after-unlock"
    process, log = api.launch_app(data, home, evidence / "secure-workspace.log")
    xdo = api.Xdo()

    def wait(check, description, seconds=15):
        until = time.monotonic() + seconds
        while time.monotonic() < until:
            if check():
                return
            if process.poll() is not None:
                raise AssertionError("desktop exited: " + description)
            time.sleep(.1)
        raise AssertionError(description)

    def capture(name):
        subprocess.run(["import", "-window", "root", str(evidence / name)], check=True, timeout=10)

    def input_dialog(title, text):
        dialog, _ = api.wait_window(title)
        xdo.focus(dialog); xdo.key(dialog, "ctrl+a"); xdo.type(dialog, text)
        xdo.key(dialog, "Tab"); xdo.key(dialog, "Tab"); xdo.key(dialog, "Return")
        api.wait_gone(title)

    def open_input_dialog(owner, shortcut, title):
        # A remote mutation can become visible before Refresh has completed and
        # Run has reenabled actions. Modal close can also precede X11 refocus.
        # This shortcut only opens an input dialog: retrying cannot mutate files.
        until = time.monotonic() + 15
        while time.monotonic() < until:
            xdo.focus(owner); xdo.key(owner, shortcut)
            try:
                return api.wait_window(title, timeout=.5)
            except TimeoutError:
                if process.poll() is not None:
                    raise AssertionError("desktop exited before input dialog: " + title)
        raise AssertionError("SFTP action did not become available: " + title)

    try:
        main, _ = api.wait_window("gdterm")
        xdo.focus(main)
        xdo.key(main, "ctrl+shift+k")
        credentials, _ = api.wait_window("Credentials")
        xdo.focus(credentials); xdo.key(credentials, "ctrl+shift+n")
        editor, _ = api.wait_window("New credential")
        xdo.focus(editor)
        xdo.type(editor, "secure-key")
        xdo.key(editor, "Tab"); xdo.type(editor, user)
        xdo.key(editor, "Tab"); xdo.key(editor, "Down")
        xdo.key(editor, "Tab"); xdo.type(editor, str(ssh_folder / "client_key"))
        for _ in range(3):
            xdo.key(editor, "Tab")
        xdo.type(editor, "127.0.0.1")
        xdo.key(editor, "Tab"); xdo.key(editor, "ctrl+a"); xdo.type(editor, str(port))
        capture("secure-key-editor.png")
        xdo.key(editor, "Return")
        api.wait_gone("New credential")
        capture("secure-credentials.png")
        xdo.key(credentials, "Escape"); api.wait_gone("Credentials")
        # Resolve the saved key from the real vault, without entering a key path.
        xdo.focus(main)
        for value in ("127.0.0.1", str(port), user):
            xdo.key(main, "ctrl+a"); xdo.type(main, value); xdo.key(main, "Tab")
        for _ in range(3):
            xdo.key(main, "Tab")
        xdo.key(main, "Return")
        prompt, _ = api.wait_window("Verify host key", 18)
        xdo.focus(prompt); xdo.key(prompt, "Tab"); xdo.key(prompt, "Tab"); xdo.key(prompt, "Return")
        api.wait_gone("Verify host key")
        time.sleep(.8)
        xdo.type(main, "printf before > " + str(before)); xdo.key(main, "Return")
        wait(before.exists, "vault key did not authenticate the real SSH session")
        xdo.key(main, "ctrl+shift+l"); time.sleep(.4)
        capture("secure-locked.png")
        xdo.type(main, "touch " + str(blocked)); xdo.key(main, "Return"); time.sleep(.5)
        if blocked.exists():
            raise AssertionError("locked workspace sent input to the host")
        xdo.key(main, "ctrl+shift+n"); time.sleep(.2)
        if any("New Connection" in title for _, title in api.windows()):
            raise AssertionError("locked workspace opened a sensitive dialog")
        xdo.type(main, "DesktopSmoke!43859"); xdo.key(main, "Return"); time.sleep(1)
        xdo.type(main, "printf after > " + str(after)); xdo.key(main, "Return")
        wait(after.exists, "unlock did not restore the existing SSH session")
        # Select the stored connection and open the SFTP page over the same vault rules.
        xdo.key(main, "ctrl+shift+f"); xdo.type(main, "secure-fixture")
        for _ in range(4):
            xdo.key(main, "Tab")
        xdo.key(main, "Home"); xdo.key(main, "ctrl+shift+o")
        sftp, _ = api.wait_window("SFTP · secure-fixture")
        xdo.focus(sftp)
        for _ in range(3):
            xdo.key(sftp, "Tab")
        xdo.key(sftp, "Return"); time.sleep(1.5)
        xdo.key(sftp, "ctrl+shift+f"); xdo.type(sftp, str(remote)); xdo.key(sftp, "Return"); time.sleep(.5)
        xdo.key(sftp, "ctrl+shift+u")
        picker, _ = api.wait_window("upload")
        api.fill_file_picker_path(xdo, picker, local); api.accept_file_picker(xdo, picker, "upload")
        wait(lambda: (remote / local.name).exists() and (remote / local.name).read_bytes() == local.read_bytes(), "native SFTP upload bytes mismatch")
        time.sleep(.4)
        xdo.key(sftp, "ctrl+shift+f"); xdo.key(sftp, "Tab"); xdo.key(sftp, "Home")
        xdo.key(sftp, "ctrl+shift+d")
        picker, _ = api.wait_window("download")
        api.fill_file_picker_path(xdo, picker, downloads / local.name, "alt+n"); api.accept_file_picker(xdo, picker, "download")
        wait(lambda: (downloads / local.name).exists() and (downloads / local.name).read_bytes() == local.read_bytes(), "native SFTP download bytes mismatch")
        xdo.key(sftp, "ctrl+shift+m"); input_dialog("Permissions", "600")
        wait(lambda: ((remote / local.name).stat().st_mode & 0o777) == 0o600, "SFTP chmod did not apply")
        xdo.key(sftp, "ctrl+shift+f"); xdo.key(sftp, "Tab"); xdo.key(sftp, "Home"); xdo.key(sftp, "F2")
        input_dialog("Rename", "renamed.bin")
        wait(lambda: (remote / "renamed.bin").exists(), "SFTP rename did not persist")
        open_input_dialog(sftp, "ctrl+shift+n", "New folder"); input_dialog("New folder", "native-directory")
        wait(lambda: (remote / "native-directory").is_dir(), "SFTP mkdir did not persist")
        capture("secure-sftp.png")
        xdo.key(sftp, "ctrl+shift+f"); xdo.key(sftp, "Tab"); xdo.key(sftp, "Home"); xdo.key(sftp, "Delete")
        prompt, _ = api.wait_window("Delete")
        xdo.focus(prompt); xdo.key(prompt, "Escape"); api.wait_gone("Delete")
        if not (remote / "native-directory").exists():
            raise AssertionError("cancelling SFTP delete removed the directory")
        xdo.focus(sftp); xdo.key(sftp, "Delete")
        prompt, _ = api.wait_window("Delete")
        xdo.focus(prompt); xdo.key(prompt, "Tab"); xdo.key(prompt, "Return"); api.wait_gone("Delete")
        wait(lambda: not (remote / "native-directory").exists(), "SFTP delete confirmation did not remove the directory")
        # Lock from the SFTP window. Its connection and all owned dialogs must close.
        xdo.key(sftp, "ctrl+shift+l"); api.wait_gone("SFTP · secure-fixture")
        xdo.focus(main); xdo.type(main, "DesktopSmoke!43859"); xdo.key(main, "Return"); time.sleep(1)
        xdo.close_window(main)
        prompt, _ = api.wait_window("Close active sessions")
        xdo.focus(prompt); xdo.key(prompt, "Tab"); xdo.key(prompt, "Return")
        process.wait(timeout=10)
        if process.returncode != 0:
            raise AssertionError("secure workspace did not exit normally")
        return {"native_key_credential_saved_and_used": True, "locked_input_blocked": True,
                "unlock_preserved_ssh_session": True, "sftp_native_upload_download_bytes_match": True,
                "sftp_chmod_rename_mkdir_delete_cancel_confirm": True, "lock_closed_sftp": True, "exit_code": process.returncode}
    except Exception:
        capture("secure-workspace-failure.png")
        raise
    finally:
        xdo.close()
        if process.poll() is None:
            process.terminate(); process.wait(timeout=10)
        log.close()
