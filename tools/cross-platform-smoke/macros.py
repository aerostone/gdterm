"""Native macro management and real SSH input; no product automation hooks."""
import json
import os
import pwd
import subprocess
import time


def check(api, evidence, fixture, home):
    data = home / 'macro-data'; data.mkdir()
    directory = data / 'macros'; directory.mkdir()
    process, log = api.launch_app(data, home, evidence / 'macros.log')
    x = api.Xdo()

    def capture(name):
        subprocess.run(['import', '-window', 'root', str(evidence / name)], check=True, timeout=10)

    def until(predicate, message, timeout=8):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if predicate(): return
            time.sleep(.1)
        raise AssertionError(message)

    def open_manager(index=None):
        x.focus(main); x.key(main, 'ctrl+shift+m')
        owner, _ = api.wait_window('Macro manager'); x.focus(owner)
        if index is not None:
            x.key(owner, 'Home')
            for _ in range(index): x.key(owner, 'Down')
        return owner

    def close_manager(owner):
        x.focus(owner); x.key(owner, 'Escape'); api.wait_gone('Macro manager')

    def connect(new=False):
        x.focus(main)
        if new: x.key(main, 'ctrl+shift+t'); time.sleep(.4)
        for value in ('127.0.0.1', str(fixture[0]), pwd.getpwuid(os.getuid()).pw_name, str(fixture[3] / 'client_key')):
            x.key(main, 'ctrl+a'); x.type(main, value); x.key(main, 'Tab')
        x.key(main, 'Tab'); x.key(main, 'Tab'); x.key(main, 'Return')
        if not new:
            prompt, _ = api.wait_window('Verify host key', 18); x.focus(prompt)
            x.key(prompt, 'Tab'); x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Verify host key')
        time.sleep(1.2)
        x.focus(main)

    def command(text):
        x.focus(main); x.type(main, text); x.key(main, 'Return')

    def start(owner):
        x.focus(owner); x.key(owner, 'ctrl+shift+r')
        confirm, _ = api.wait_window('Start recording'); x.focus(confirm)
        capture('macro-record-consent.png')
        x.key(confirm, 'Tab'); x.key(confirm, 'Return'); api.wait_gone('Start recording')

    def stop_save(owner, name):
        x.focus(owner); x.key(owner, 'ctrl+shift+r'); x.key(owner, 'ctrl+shift+f'); x.type(owner, name); x.key(owner, 'ctrl+s')
        path = directory / (name + '.json')
        until(path.exists, 'Recorded macro was not saved')
        return path

    def write_macro(name, steps):
        path = directory / (name + '.json')
        path.write_text(json.dumps({'version': 1, 'duration': sum(s['delay'] for s in steps), 'steps': steps}))
        return path

    def step(text, delay=0): return {'delay': delay, 'type': 0, 'input': text}

    def export(owner, path):
        x.key(owner, 'ctrl+shift+e'); picker, _ = api.wait_window('Export macro'); x.focus(picker)
        api.fill_file_picker_path(x, picker, path, 'alt+n'); api.accept_file_picker(x, picker, 'Export macro')
        until(path.exists, 'Macro export file missing')

    def import_file(owner, path):
        x.focus(owner); x.key(owner, 'ctrl+shift+i'); picker, _ = api.wait_window('Load macro file')
        api.fill_file_picker_path(x, picker, path); api.accept_file_picker(x, picker, 'Load macro file')
        time.sleep(.3)

    try:
        main, _ = api.wait_window('gdterm'); connect()
        ready = home / 'macro-ready'; command('touch ' + str(ready)); until(ready.exists, 'Macro SSH not connected')
        identity = home / 'macro-identity-first'
        command('export GDT_MACRO_TAB=first; printf "$GDT_MACRO_TAB" > ' + str(identity))
        until(lambda: identity.exists() and identity.read_text() == 'first', 'First SSH identity not initialized')
        owner = open_manager(); capture('macro-empty.png')
        x.key(owner, 'ctrl+shift+r'); confirm, _ = api.wait_window('Start recording'); x.focus(confirm); x.key(confirm, 'Escape'); api.wait_gone('Start recording')
        if list(directory.glob('*.json')): raise AssertionError('Cancelling recording wrote a macro')
        start(owner)
        # Actual keyboard, a control key, arrow escape, and OS clipboard paste.
        x.focus(main); x.type(main, 'discard'); x.key(main, 'ctrl+u')
        x.type(main, 'q'); x.key(main, 'Left'); x.key(main, 'Right'); x.key(main, 'ctrl+u')
        marker = home / 'macro-recorded'
        pasted = "printf '[]{}' >> " + str(marker)
        subprocess.run(['xsel', '--clipboard', '--input'], input=pasted, text=True, check=True, timeout=5)
        x.key(main, 'ctrl+shift+v'); time.sleep(.4); x.key(main, 'Return')
        path = stop_save(owner, 'native')
        (evidence / 'macro-recording.json').write_bytes(path.read_bytes())
        if not marker.exists():
            close_manager(owner); capture('macro-terminal-after-paste.png'); owner = open_manager()
        until(marker.exists, 'Recorded paste did not execute')
        saved = json.loads(path.read_text(encoding='utf-8-sig')); text = ''.join(s.get('input') or '' for s in saved['steps'])
        if saved['version'] != 1 or '\x15' not in text or '\x1b[D' not in text or pasted not in text or '\r' not in text:
            raise AssertionError('Actual keyboard/control/paste missing from macro: ' + repr(text))
        capture('macro-saved.png'); x.resize(owner, 520, 420); capture('macro-narrow.png'); x.resize(owner, 760, 560)
        close_manager(owner); owner = open_manager(0)
        # Speed selection through native focus and persistence after reopening.
        x.key(owner, 'ctrl+shift+f'); x.key(owner, 'Tab'); x.key(owner, 'End')
        close_manager(owner); owner = open_manager(0); x.key(owner, 'Return')
        until(lambda: marker.read_text() == '[]{}[]{}', 'Reopened macro did not replay actual recorded input', 18)
        time.sleep(.3); close_manager(owner); owner = open_manager(0)
        exported = home / 'imported.json'; export(owner, exported)
        if json.loads(exported.read_text()) != saved: raise AssertionError('Macro export changed recording')
        import_file(owner, exported)
        until(lambda: (directory / 'imported.json').exists(), 'Macro import missing')
        if json.loads((directory / 'imported.json').read_text()) != saved: raise AssertionError('Macro import changed recording')
        raw = (directory / 'imported.json').read_bytes()
        import_file(owner, exported); confirm, _ = api.wait_window('Load macro'); x.focus(confirm); x.key(confirm, 'Escape'); api.wait_gone('Load macro')
        if (directory / 'imported.json').read_bytes() != raw: raise AssertionError('Cancelled overwrite changed file')
        replacement = {'version': 1, 'duration': 50, 'steps': [step('echo imported-only\r', 50)]}
        exported.write_text(json.dumps(replacement)); import_file(owner, exported)
        confirm, _ = api.wait_window('Load macro'); x.focus(confirm); x.key(confirm, 'Tab'); x.key(confirm, 'Return'); api.wait_gone('Load macro')
        until(lambda: json.loads((directory / 'imported.json').read_text()) == replacement, 'Confirmed macro overwrite did not replace content')
        # Invalid import is rejected without copying to the macro directory.
        bad = home / 'invalid.json'; bad.write_text('{"version":1,"steps":[42]}'); import_file(owner, bad)
        if (directory / 'invalid.json').exists(): raise AssertionError('Invalid macro was imported')
        close_manager(owner); owner = open_manager(0)
        x.key(owner, 'Delete'); confirm, _ = api.wait_window('Delete macro'); x.focus(confirm); x.key(confirm, 'Escape'); api.wait_gone('Delete macro')
        if not (directory / 'imported.json').exists(): raise AssertionError('Cancelled delete removed macro')
        x.focus(owner); x.key(owner, 'Delete'); confirm, _ = api.wait_window('Delete macro'); x.focus(confirm); x.key(confirm, 'Tab'); x.key(confirm, 'Return'); api.wait_gone('Delete macro')
        until(lambda: not (directory / 'imported.json').exists(), 'Confirmed macro delete did not remove file')
        close_manager(owner)
        # Critical safety gate: command is harmless echo text, never actual rm.
        blocked = home / 'macro-blocked'
        danger = write_macro('aaa-danger', [step('echo rm -rf / > ' + str(blocked) + '\r')])
        owner = open_manager(0); x.key(owner, 'Return'); confirm, title = api.wait_window('Critical')
        if 'Confirmation 1 of 3' not in title: raise AssertionError('Macro bypassed shared critical gate')
        x.focus(confirm); capture('macro-danger-cancel.png'); x.key(confirm, 'Escape'); api.wait_gone('Critical'); time.sleep(.3)
        if blocked.exists(): raise AssertionError('Denied macro executed')
        close_manager(owner); danger.unlink()
        # Start on first tab, switch while recording: second tab input must stay out.
        connect(new=True)
        identity2 = home / 'macro-identity-second'
        command('export GDT_MACRO_TAB=second; printf "$GDT_MACRO_TAB" > ' + str(identity2))
        until(lambda: identity2.exists() and identity2.read_text() == 'second', 'Second SSH identity not initialized')
        x.key(main, 'ctrl+shift+Page_Up'); owner = open_manager(); start(owner)
        x.focus(main); x.key(main, 'ctrl+shift+Page_Down'); x.type(main, 'echo second-only'); x.key(main, 'Return')
        x.key(main, 'ctrl+shift+Page_Up'); x.type(main, 'echo first-only'); x.key(main, 'Return')
        fixed = stop_save(owner, 'source-fixed'); recorded = ''.join(s.get('input') or '' for s in json.loads(fixed.read_text())['steps'])
        if 'first-only' not in recorded or 'second-only' in recorded: raise AssertionError('Recording source followed selected tab')
        close_manager(owner)
        # Replay target captured at start: switching tabs cannot redirect delayed input.
        switched = home / 'macro-target'; delayed = write_macro('aaa-delay', [step('printf "$GDT_MACRO_TAB" > ' + str(switched) + '\r', 2200)])
        owner = open_manager(0); x.key(owner, 'Return'); x.focus(main); x.key(main, 'ctrl+shift+Page_Down')
        until(lambda: switched.exists() and switched.read_text() in ('first', 'second'), 'Delayed target macro did not write a session identity')
        if switched.read_text() != 'first': raise AssertionError('Replay switched destination with tab: ' + repr(switched.read_text()))
        time.sleep(.3); close_manager(owner); delayed.unlink()
        # Cancel in delay: no subsequent remote input.
        canceled = home / 'macro-canceled'; delayed = write_macro('aaa-cancel', [step('touch ' + str(canceled) + '\r', 1800)])
        owner = open_manager(0); x.key(owner, 'Return'); time.sleep(.2); x.key(owner, 'ctrl+shift+x'); time.sleep(2)
        if canceled.exists(): raise AssertionError('Cancelled macro sent delayed input')
        close_manager(owner); delayed.unlink()
        # Lock cancels pending replay and closes its window.
        locked = home / 'macro-locked'; delayed = write_macro('aaa-lock', [step('touch ' + str(locked) + '\r', 1800)])
        owner = open_manager(0); x.key(owner, 'Return'); x.key(owner, 'ctrl+shift+l'); api.wait_gone('Macro manager'); time.sleep(2)
        if locked.exists(): raise AssertionError('Locked macro sent delayed input')
        api.unlock_workspace(data, evidence); delayed.unlink()
        # Lock also discards unsaved recording instead of restoring it after unlock.
        owner = open_manager(); start(owner); x.focus(main); x.type(main, 'unsaved'); x.key(main, 'ctrl+c')
        x.focus(owner); x.key(owner, 'ctrl+shift+l'); api.wait_gone('Macro manager'); api.unlock_workspace(data, evidence)
        owner = open_manager(); x.key(owner, 'ctrl+shift+f'); x.type(owner, 'must-not-save'); x.key(owner, 'ctrl+s'); time.sleep(.3)
        if (directory / 'must-not-save.json').exists(): raise AssertionError('Lock preserved unsaved macro')
        capture('macro-unlocked.png'); close_manager(owner)
        # Natural remote disconnect cancels delayed replay.
        disconnected = home / 'macro-disconnected'; delayed = write_macro('aaa-disconnect', [step('exit\r'), step('touch ' + str(disconnected) + '\r', 1800)])
        owner = open_manager(0); x.key(owner, 'Return'); time.sleep(2.5)
        if disconnected.exists(): raise AssertionError('Disconnected macro sent delayed input')
        capture('macro-disconnected.png'); close_manager(owner); delayed.unlink()
        x.close_window(main); confirm, _ = api.wait_window('Close active sessions'); x.focus(confirm); x.key(confirm, 'Tab'); x.key(confirm, 'Return'); process.wait(timeout=10)
        if process.returncode: raise AssertionError('Macro workspace did not exit normally')
        return {'keyboard_control_arrow_clipboard_recorded': True, 'save_reopen_replay_remote_effect': True,
                'native_import_export_roundtrip': True, 'record_consent_cancel_no_write': True, 'overwrite_cancel_and_confirm': True, 'invalid_import_rejected': True,
                'delete_cancel_and_confirm': True, 'critical_macro_denied_zero_send': True, 'recording_source_fixed_across_tabs': True,
                'replay_target_fixed_across_tabs': True, 'cancel_lock_disconnect_stop_delayed_input': True,
                'lock_discards_unsaved_recording': True, 'narrow_window': [520, 420], 'exit_code': 0}
    except Exception:
        capture('macros-failure.png'); raise
    finally:
        x.close()
        if process.poll() is None: process.terminate(); process.wait(timeout=10)
        log.close()
