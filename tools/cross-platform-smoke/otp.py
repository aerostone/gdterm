"""Native OTP management, encrypted persistence, HOTP and lock lifecycle."""
import hashlib
import hmac
import json
import struct
import subprocess
import time

SECRET = 'GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ'


def hotp(counter):
    digest = hmac.new(b'12345678901234567890', struct.pack('>Q', counter), 'sha1').digest()
    offset = digest[-1] & 15
    return str((int.from_bytes(digest[offset:offset+4], 'big') & 0x7fffffff) % 1000000).zfill(6)


def check(api, evidence, home):
    data = home / 'otp-data'; data.mkdir()
    path = data / 'otp-entries.json'
    process, log = api.launch_app(data, home, evidence / 'otp.log')
    x = api.Xdo()
    runner = api.ROOT / 'tools/zmodem-smoke/bin/Debug/net10.0/ZmodemSmoke.dll'

    def capture(name):
        subprocess.run(['import', '-window', 'root', str(evidence / name)], check=True, timeout=10)

    def clipboard():
        return subprocess.run(['xsel', '--clipboard', '--output'], capture_output=True, text=True, check=True, timeout=10).stdout

    def copy(owner):
        x.focus(owner); x.key(owner, 'ctrl+shift+c'); time.sleep(.15); return clipboard()

    def read():
        return json.loads(path.read_text(encoding='utf-8-sig'))['entries'] if path.exists() else []

    def add(owner, text, issuer=None, account=None):
        x.focus(owner); x.key(owner, 'ctrl+shift+n')
        editor, _ = api.wait_window('Add OTP entry'); x.focus(editor); x.type(editor, text)
        if issuer is not None:
            x.key(editor, 'Tab'); x.type(editor, issuer); x.key(editor, 'Tab'); x.type(editor, account)
        return editor

    def delete(owner, confirm):
        x.focus(owner); x.key(owner, 'ctrl+shift+f'); x.key(owner, 'Tab'); x.key(owner, 'Home'); x.key(owner, 'Delete')
        dialog, _ = api.wait_window('Delete'); x.focus(dialog)
        if confirm: x.key(dialog, 'Tab'); x.key(dialog, 'Return')
        else: x.key(dialog, 'Escape')
        api.wait_gone('Delete'); time.sleep(.2)

    try:
        main, _ = api.wait_window('gdterm'); x.focus(main); x.key(main, 'ctrl+shift+g')
        owner, _ = api.wait_window('OTP dynamic codes'); x.focus(owner); capture('otp-empty.png')
        editor = add(owner, SECRET, 'Cancel', 'cancel'); x.key(editor, 'Escape'); api.wait_gone('Add OTP entry')
        if path.exists(): raise AssertionError('OTP cancel wrote a file')
        editor = add(owner, 'INVALID!', 'Bad', 'bad'); x.key(editor, 'Return'); time.sleep(.3)
        api.wait_window('Add OTP entry')
        if path.exists(): raise AssertionError('Invalid OTP wrote a file')
        capture('otp-invalid.png'); x.key(editor, 'Escape'); api.wait_gone('Add OTP entry')
        editor = add(owner, 'otpauth://totp/Native:totp?secret=' + SECRET)
        x.key(editor, 'Return'); api.wait_gone('Add OTP entry')
        if len(read()) != 1 or not read()[0]['secret'].startswith('gdo2:') or SECRET in path.read_text():
            raise AssertionError('Native OTP save did not encrypt the secret')
        # TOTP must change across a real period boundary, without disk re-encryption.
        raw = path.read_bytes(); initial = copy(owner)
        counter = int(time.time()) // 30
        if initial not in {hotp(counter-1), hotp(counter), hotp(counter+1)}: raise AssertionError('Copied TOTP differs from independent HMAC result')
        deadline = time.monotonic() + 33
        while int(time.time()) // 30 == counter and time.monotonic() < deadline: time.sleep(.2)
        current = copy(owner)
        if current == initial or current not in {hotp(int(time.time())//30), hotp(int(time.time())//30-1)}:
            raise AssertionError('OTP timer did not refresh the current TOTP')
        if path.read_bytes() != raw: raise AssertionError('OTP timer rewrote encrypted storage')
        editor = add(owner, 'otpauth://hotp/Native:hotp?secret=' + SECRET + '&counter=4294967297')
        x.key(editor, 'Return'); api.wait_gone('Add OTP entry')
        if copy(owner) != hotp(4294967297): raise AssertionError('Native HOTP lost its 64 bit counter')
        raw = path.read_bytes(); x.key(owner, 'ctrl+shift+h'); dialog, _ = api.wait_window('Next code'); x.focus(dialog); x.key(dialog, 'Escape'); api.wait_gone('Next code')
        if path.read_bytes() != raw: raise AssertionError('Cancelling HOTP advance changed data')
        x.focus(owner); x.key(owner, 'ctrl+shift+h'); dialog, _ = api.wait_window('Next code'); x.focus(dialog); x.key(dialog, 'Tab'); x.key(dialog, 'Return'); api.wait_gone('Next code')
        if copy(owner) != hotp(4294967298) or read()[1]['counter'] != 4294967298: raise AssertionError('HOTP advance not persisted')
        x.resize(owner, 440, 360); capture('otp-narrow.png'); x.resize(owner, 720, 500)
        x.key(owner, 'ctrl+shift+f'); x.type(owner, 'totp'); x.key(owner, 'Tab'); x.key(owner, 'Home')
        raw = path.read_bytes(); delete(owner, False)
        if path.read_bytes() != raw: raise AssertionError('Cancelling OTP deletion changed data')
        delete(owner, True)
        if len(read()) != 1 or read()[0]['account'] != 'hotp': raise AssertionError('OTP delete removed wrong entry')
        editor = add(owner, SECRET, 'Locked', 'blocked'); raw = path.read_bytes(); x.key(editor, 'ctrl+shift+l')
        api.wait_gone('Add OTP entry'); api.wait_gone('OTP dynamic codes')
        if path.read_bytes() != raw: raise AssertionError('Lock committed an unfinished OTP form')
        x.focus(main); x.type(main, 'DesktopSmoke!43859'); x.key(main, 'Return'); time.sleep(.8)
        x.key(main, 'ctrl+shift+g'); owner, _ = api.wait_window('OTP dynamic codes')
        if copy(owner) != hotp(4294967298): raise AssertionError('Unlock did not reload current HOTP')
        capture('otp-unlocked.png'); x.key(owner, 'Escape'); api.wait_gone('OTP dynamic codes'); x.close_window(main); process.wait(timeout=10)
        if process.returncode: raise AssertionError('OTP workspace failed to exit normally')
    except Exception:
        capture('otp-failure.png'); raise
    finally:
        x.close()
        if process.poll() is None: process.terminate(); process.wait(timeout=10)
        log.close()
    process, log = api.launch_app(data, home, evidence / 'otp-reopened.log'); x = api.Xdo()
    try:
        main, _ = api.wait_window('gdterm'); x.focus(main); x.key(main, 'ctrl+shift+g'); owner, _ = api.wait_window('OTP dynamic codes')
        if copy(owner) != hotp(4294967298): raise AssertionError('Restart reset HOTP or lost the encrypted secret')
        subprocess.run([api.DOTNET, str(runner), '--otp-fixture', 'check', str(path), 'DesktopSmoke!43859'], check=True, stdout=subprocess.PIPE, timeout=30)
        capture('otp-reopened.png'); x.key(owner, 'Escape'); api.wait_gone('OTP dynamic codes'); x.close_window(main); process.wait(timeout=10)
        if process.returncode: raise AssertionError('Reopened OTP workspace failed to exit')
        return {'add_cancel_no_write': True, 'invalid_input_keeps_form': True, 'authenticated_secret_persistence': True,
                'independent_totp_and_period_refresh': True, 'hotp_64bit_copy_and_advance': True, 'advance_cancel_no_write': True,
                'delete_cancel_and_confirm': True, 'lock_closes_editor_and_manager': True, 'unlock_and_restart_preserve_hotp': True, 'exit_code': 0}
    finally:
        x.close()
        if process.poll() is None: process.terminate(); process.wait(timeout=10)
        log.close()
