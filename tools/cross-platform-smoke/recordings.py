"""Native session capture, local-only playback and log management over real SSH."""
import base64
import json
import os
import pwd
import subprocess
import time
from PIL import Image


def check(api, evidence, fixture, home):
    data = home / 'recording-data'; data.mkdir()
    directory = data / 'recordings'
    logs = data / 'logs' / 'terminal'
    process, log = api.launch_app(data, home, evidence / 'recordings.log')
    x = api.Xdo()

    def capture(name, window=None):
        path = evidence / name
        subprocess.run(['import', '-window', hex(window) if window else 'root', str(path)], check=True, timeout=10)
        return path

    def until(predicate, message, timeout=10):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if predicate(): return
            time.sleep(.1)
        raise AssertionError(message)

    def command(text):
        x.focus(main); x.type(main, text); x.key(main, 'Return'); time.sleep(.3)

    def manager():
        x.focus(main); x.key(main, 'ctrl+shift+q')
        window, _ = api.wait_window('Recordings and logs'); x.focus(window)
        return window

    def close_manager(window):
        x.focus(window); x.key(window, 'Escape'); api.wait_gone('Recordings and logs')

    def start(window, logging=False, cancel=False):
        x.focus(window); x.key(window, 'ctrl+shift+y' if logging else 'ctrl+shift+r')
        title = 'Start text logging' if logging else 'Start recording'
        confirm, _ = api.wait_window(title); x.focus(confirm)
        capture('text-log-consent.png' if logging else 'session-record-consent.png')
        if cancel: x.key(confirm, 'Escape')
        else: x.key(confirm, 'Tab'); x.key(confirm, 'Return')
        api.wait_gone(title); time.sleep(.3)

    def stop(window, logging=False):
        x.focus(window); x.key(window, 'ctrl+shift+y' if logging else 'ctrl+shift+r'); time.sleep(.4)

    def select(window, name):
        x.focus(window); x.key(window, 'ctrl+shift+f'); time.sleep(.2); x.key(window, 'ctrl+a'); x.type(window, name); time.sleep(.3)
        x.key(window, 'ctrl+a'); x.key(window, 'ctrl+c'); time.sleep(.15)
        copied = subprocess.run(['xsel', '--clipboard', '--output'], capture_output=True, text=True, check=True, timeout=3).stdout
        if copied != name: raise AssertionError('Recording filter did not accept requested text: ' + repr(copied) + ' expected ' + name)
        x.key(window, 'Tab'); x.key(window, 'Home'); time.sleep(.5)

    def export(window, path):
        x.key(window, 'ctrl+shift+e'); picker, _ = api.wait_window('Export recording or log')
        api.fill_file_picker_path(x, picker, path, 'alt+n'); api.accept_file_picker(x, picker, 'Export recording or log')
        until(path.exists, 'Recording/log export missing')

    def import_file(window, path):
        x.focus(window); x.key(window, 'ctrl+shift+i'); picker, _ = api.wait_window('Import recording')
        api.fill_file_picker_path(x, picker, path); api.accept_file_picker(x, picker, 'Import recording'); time.sleep(.5)

    def output(path):
        return b''.join(base64.b64decode(line.split(' ', 2)[2]) for line in path.read_text().splitlines() if line.startswith('o '))

    def red_pixels(path):
        return sum(1 for r, g, b in Image.open(path).convert('RGB').getdata() if r > 120 and g < 100 and b < 100)

    try:
        main, _ = api.wait_window('gdterm')
        for value in ('127.0.0.1', str(fixture[0]), pwd.getpwuid(os.getuid()).pw_name, str(fixture[3] / 'client_key')):
            x.key(main, 'ctrl+a'); x.type(main, value); x.key(main, 'Tab')
        x.key(main, 'Tab'); x.key(main, 'Tab'); x.key(main, 'Return')
        prompt, _ = api.wait_window('Verify host key', 18); x.focus(prompt); x.key(prompt, 'Tab'); x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Verify host key'); time.sleep(1)
        ready = home / 'recording-ready'; command('touch ' + str(ready)); until(ready.exists, 'Recording SSH not ready')
        if list(data.rglob('*.gtr')) or list(logs.glob('*.log')): raise AssertionError('Default terminal wrote capture without consent')
        window = manager(); capture('recordings-empty.png'); start(window, cancel=True)
        if list(data.rglob('*.gtr')): raise AssertionError('Cancelled capture wrote a recording')
        start(window)
        command("printf '\\033[31mREC_NATIVE_\\344\\270\\255\\346\\226\\207\\033[0m\\n'")
        # Keep the original SSH capture fixed while a second local terminal is active.
        x.focus(main); x.key(main, 'ctrl+shift+h'); time.sleep(.8)
        other_ready = home / 'recording-other-tab'; command('echo SECOND_CAPTURE_TAB; touch ' + str(other_ready)); until(other_ready.exists, 'Second capture tab did not run')
        x.focus(main); x.key(main, 'ctrl+shift+w'); prompt, _ = api.wait_window('Close active sessions')
        x.focus(prompt); x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Close active sessions')
        stop(window)
        recorded = list(directory.glob('*.gtr'))
        if len(recorded) != 1 or '# end ' not in recorded[0].read_text(): raise AssertionError('Recording stop did not finalize one file')
        if 'REC_NATIVE_中文'.encode() not in output(recorded[0]) or b'\x1b[31m' not in output(recorded[0]): raise AssertionError('Recorded ANSI/Chinese output did not roundtrip')
        if b'SECOND_CAPTURE_TAB' in output(recorded[0]): raise AssertionError('Recording source followed active tab')
        (evidence / 'native-session.gtr').write_bytes(recorded[0].read_bytes())
        select(window, recorded[0].stem)
        x.key(window, 'ctrl+shift+e'); picker, _ = api.wait_window('Export recording or log'); x.focus(picker); x.key(picker, 'Escape'); api.wait_gone('Export recording or log')
        export_path = home / 'recording-export.gtr'; export(window, export_path)
        if export_path.read_bytes() != recorded[0].read_bytes(): raise AssertionError('Recording export changed evidence')
        close_manager(window); window = manager(); select(window, recorded[0].stem)
        capture('recordings-real-selected.png'); x.key(window, 'Return'); time.sleep(.5); x.key(window, 'Return')
        capture('recordings-reopened-play.png')
        # Deterministic output pixels prove real VT replay; audit input must never execute.
        never = home / 'recording-NEVER-EXECUTE'
        local = home / 'playback.gtr'
        frames = [('o', 0, b'\x1b[2J\x1b[H\x1b[?25l\x1b[31m' + b'R' * 30),
                  ('i', 200, ('touch ' + str(never) + '\r').encode()),
                  ('o', 1500, b'\x1b[2J\x1b[H\x1b[32m' + b'G' * 30)]
        local.write_text('GTR1\n' + json.dumps({'v': 1, 'cols': 80, 'rows': 24}) + '\n' +
                         ''.join(f'{kind} {ms} {base64.b64encode(value).decode()}\n' for kind, ms, value in frames) + 'o broken invalid-frame\n# end 2026-12-01T00:00:00Z duration=2000 frames=3\n')
        x.key(window, 'ctrl+shift+f'); x.key(window, 'BackSpace'); import_file(window, local); select(window, 'playback_')
        before = red_pixels(capture('recordings-playback-before.png', window))
        if before < 100: raise AssertionError('Initial recorded VT red text is not rendered: ' + str(before))
        x.key(window, 'Return'); time.sleep(.25); x.key(window, 'Return'); time.sleep(1.8)
        paused = red_pixels(capture('recordings-playback-paused.png', window))
        if abs(paused - before) > 40: raise AssertionError('Paused recording advanced output')
        x.key(window, 'Return'); time.sleep(2)
        after = red_pixels(capture('recordings-playback-after.png', window))
        if after > 40: raise AssertionError('Playback did not advance to green final frame: ' + str(after))
        x.key(window, 'ctrl+Home'); time.sleep(.15); x.key(window, 'Return'); time.sleep(.2)
        if red_pixels(capture('recordings-playback-restart.png', window)) < 100: raise AssertionError('Restart did not reconstruct initial VT')
        x.key(window, 'ctrl+End'); time.sleep(.2)
        if red_pixels(capture('recordings-playback-seek.png', window)) > 40: raise AssertionError('End seek did not reconstruct final VT')
        # Change playback speed through native focus, then verify the actual VT output.
        x.key(window, 'Tab'); x.key(window, 'Tab'); x.key(window, 'Tab'); x.key(window, 'Alt_L+Down'); time.sleep(.2); x.key(window, 'End'); x.key(window, 'Return')
        x.key(window, 'ctrl+Home'); time.sleep(.6)
        if red_pixels(capture('recordings-speed-eight.png', window)) > 40: raise AssertionError('8x playback did not reach final output')
        x.key(window, 'Alt_L+Down'); time.sleep(.2); x.key(window, 'Home'); x.key(window, 'Return'); x.key(window, 'ctrl+Home'); time.sleep(.6)
        if red_pixels(capture('recordings-speed-half.png', window)) < 100: raise AssertionError('0.5x playback advanced too soon')
        x.key(window, 'ctrl+End')
        if never.exists(): raise AssertionError('Local recording playback executed an input frame')
        x.resize(window, 560, 480); capture('recordings-narrow.png'); x.resize(window, 960, 720)
        count = len(list(directory.glob('*.gtr')))
        invalid = home / 'invalid-recording.gtr'; invalid.write_text('GTR1\nnot-json\n'); import_file(window, invalid)
        if len(list(directory.glob('*.gtr'))) != count: raise AssertionError('Invalid recording was imported')
        capture('recordings-invalid-import.png')
        select(window, 'playback_'); imported = next(directory.glob('playback_*.gtr'))
        x.key(window, 'Delete'); prompt, _ = api.wait_window('Delete recording or log'); x.focus(prompt); x.key(prompt, 'Escape'); api.wait_gone('Delete recording or log')
        if not imported.exists(): raise AssertionError('Cancelled recording deletion removed evidence')
        x.focus(window); x.key(window, 'Delete'); prompt, _ = api.wait_window('Delete recording or log'); x.focus(prompt); x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Delete recording or log')
        until(lambda: not imported.exists(), 'Confirmed recording deletion did not remove file')
        start(window, logging=True); command("printf '\\033[32mLOG_'; sleep 0.2; printf 'CHUNKS\\033[0m\\n'"); stop(window, logging=True)
        paths = list(logs.glob('*.log'))
        if len(paths) != 1: raise AssertionError('Explicit text log was not written')
        text = paths[0].read_text()
        if '\x1b' in text or 'LOG_CHUNKS\n' not in text: raise AssertionError('Log fragmented lines/ANSI were not normalized: ' + repr(text))
        select(window, paths[0].stem); capture('recordings-log-preview.png'); log_export = home / 'log-export.log'; export(window, log_export)
        if paths[0].read_bytes() != log_export.read_bytes(): raise AssertionError('Log export lost data')
        # Lock must finalize and must not resume after unlock.
        start(window); locked_path = max(directory.glob('*.gtr'), key=lambda p: p.stat().st_mtime_ns)
        command('echo BEFORE_CAPTURE_LOCK'); x.focus(window); x.key(window, 'ctrl+shift+l'); api.wait_gone('Recordings and logs')
        until(lambda: '# end ' in locked_path.read_text(), 'Lock did not finalize recording')
        saved = locked_path.read_bytes(); api.unlock_workspace(data, evidence); command('echo AFTER_CAPTURE_LOCK')
        if locked_path.read_bytes() != saved: raise AssertionError('Unlock automatically resumed recording')
        window = manager(); start(window); disconnect_path = max(directory.glob('*.gtr'), key=lambda p: p.stat().st_mtime_ns)
        command('exit'); until(lambda: '# end ' in disconnect_path.read_text(), 'Natural disconnect did not finalize capture')
        capture('recordings-disconnected.png'); close_manager(window)
        # The same capture adapter also records a real local PTY.
        x.focus(main); x.key(main, 'ctrl+shift+h'); time.sleep(.8)
        local_ready = home / 'recording-local-ready'; command('touch ' + str(local_ready)); until(local_ready.exists, 'Local capture PTY not ready')
        window = manager(); start(window); local_path = max(directory.glob('*.gtr'), key=lambda p: p.stat().st_mtime_ns)
        command('echo LOCAL_CAPTURE_OUTPUT'); stop(window)
        if b'LOCAL_CAPTURE_OUTPUT' not in output(local_path): raise AssertionError('Local PTY output was not captured')
        close_manager(window); x.focus(main); x.key(main, 'ctrl+shift+w')
        prompt, _ = api.wait_window('Close active sessions'); x.focus(prompt); x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Close active sessions')
        # A persisted opt-in enables the same logger without a second prompt.
        config = {'connections': [{'id': 'capture-autolog', 'name': 'capture-autolog', 'protocol': 'SSH', 'host': '127.0.0.1',
                  'port': fixture[0], 'username': pwd.getpwuid(os.getuid()).pw_name, 'metadata': {'autoLog': 'true'}}]}
        (data / 'connections.json').write_text(json.dumps(config))
        x.focus(main); x.key(main, 'ctrl+shift+f'); x.type(main, 'capture-autolog')
        for _ in range(4): x.key(main, 'Tab')
        x.key(main, 'Home'); x.key(main, 'Return'); time.sleep(.5)
        for value in ('127.0.0.1', str(fixture[0]), pwd.getpwuid(os.getuid()).pw_name, str(fixture[3] / 'client_key')):
            x.key(main, 'ctrl+a'); x.type(main, value); x.key(main, 'Tab')
        x.key(main, 'Tab'); x.key(main, 'Tab'); x.key(main, 'Return'); time.sleep(1.2)
        auto_ready = home / 'capture-auto-ready'; command('touch ' + str(auto_ready)); until(auto_ready.exists, 'Opt-in SSH did not connect')
        auto_paths = list(logs.glob('capture-autolog_*.log'))
        if len(auto_paths) != 1: raise AssertionError('Persisted autoLog did not enable shared logger')
        command('echo AUTO_LOG_OUTPUT'); window = manager(); stop(window, logging=True)
        if 'AUTO_LOG_OUTPUT' not in auto_paths[0].read_text(): raise AssertionError('Automatic logger missed real SSH output')
        saved_log = auto_paths[0].read_bytes(); close_manager(window); command('echo AUTO_LOG_STOPPED')
        if auto_paths[0].read_bytes() != saved_log: raise AssertionError('Explicit stop did not override autoLog for current session')
        # Edit and reopen the actual setting; cancellation must preserve the persisted choice.
        x.focus(main); x.key(main, 'ctrl+shift+p'); settings, _ = api.wait_window('Terminal settings'); x.focus(settings)
        for _ in range(12): x.key(settings, 'Tab')
        x.key(settings, 'space'); x.key(settings, 'ctrl+s'); api.wait_gone('Terminal settings')
        persisted = json.loads((data / 'connections.json').read_text(encoding='utf-8-sig'))['connections'][0]
        if persisted['metadata']['autoLog'] != 'false': raise AssertionError('Auto-log checkbox did not persist false')
        x.focus(main); x.key(main, 'ctrl+shift+p'); settings, _ = api.wait_window('Terminal settings'); x.focus(settings)
        for _ in range(12): x.key(settings, 'Tab')
        x.key(settings, 'space'); x.key(settings, 'Escape'); api.wait_gone('Terminal settings')
        if json.loads((data / 'connections.json').read_text(encoding='utf-8-sig'))['connections'][0] != persisted: raise AssertionError('Cancelled auto-log setting changed disk')
        x.focus(main); x.key(main, 'ctrl+shift+Page_Up'); x.key(main, 'ctrl+shift+Page_Down')
        exited = home / 'capture-final-exit'; command('touch ' + str(exited) + '; exit'); until(exited.exists, 'Final SSH exit was not submitted'); time.sleep(.5)
        x.close_window(main); process.wait(timeout=10)
        if process.returncode: raise AssertionError('Recording workspace did not exit normally')
        return {'default_off_and_consent_cancel': True, 'real_ssh_ansi_utf8_recording': True, 'stop_finalizes_and_reopens': True,
                'native_import_export_delete_roundtrip': True, 'invalid_header_rejected': True, 'local_vt_pixels_pause_restart_seek': True,
                'recorded_input_never_executes': True, 'record_source_fixed_across_tabs': True, 'native_speed_half_and_eight': True, 'export_cancel_no_write': True, 'text_log_chunks_ansi_preview_export': True, 'lock_disconnect_finalize_no_resume': True,
                'local_pty_capture': True, 'persisted_auto_log_and_explicit_stop': True, 'auto_log_setting_save_cancel_roundtrip': True, 'narrow_window': [560, 480], 'exit_code': 0}
    except Exception:
        capture('recordings-failure.png'); raise
    finally:
        x.close()
        if process.poll() is None: process.terminate(); process.wait(timeout=10)
        log.close()
