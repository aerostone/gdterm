"""Real native macro input on a local shell, TCP Telnet, and a serial PTY."""
import json
import base64
import os
import pty
import re
import select
import socket
import subprocess
import threading
import time
import tty


def check(api, evidence, home):
    data = home / 'terminal-macro-data'; data.mkdir()
    directory = data / 'macros'; directory.mkdir()
    listener = socket.socket(); listener.bind(('127.0.0.1', 0)); listener.listen(4); listener.settimeout(.2)
    master, slave = pty.openpty(); tty.setraw(slave)
    received = {'telnet': bytearray(), 'serial': bytearray()}
    clients = []; stop = threading.Event()

    def serve():
        while not stop.is_set():
            try: client, _ = listener.accept()
            except socket.timeout: continue
            except OSError: return
            clients.append(client); client.settimeout(.2)
            try:
                client.sendall(b'terminal-macro-ready\r\n')
                while not stop.is_set():
                    try: value = client.recv(4096)
                    except socket.timeout: continue
                    if not value: break
                    received['telnet'].extend(value)
            except OSError: pass
            finally: client.close()

    def serial_reader():
        while not stop.is_set():
            try:
                if select.select([master], [], [], .2)[0]:
                    value = os.read(master, 4096)
                    if not value: return
                    received['serial'].extend(value)
            except OSError: return

    threads = [threading.Thread(target=serve, daemon=True), threading.Thread(target=serial_reader, daemon=True)]
    for thread in threads: thread.start()
    (data / 'connections.json').write_text(json.dumps({'connections': [
        {'id': 'macro-telnet', 'name': 'macro-telnet', 'protocol': 'Telnet', 'host': '127.0.0.1', 'port': listener.getsockname()[1]},
        {'id': 'macro-serial', 'name': 'macro-serial', 'protocol': 'Serial', 'serial': {
            'portName': os.ttyname(slave), 'baudRate': 9600, 'dataBits': 8, 'stopBits': 'One',
            'parity': 'None', 'handshake': 'None', 'readTimeout': 100, 'writeTimeout': 1000,
            'dtrEnable': False, 'rtsEnable': False, 'newLine': '\r\n'}}]}))
    process, log = api.launch_app(data, home, evidence / 'terminal-macros.log')
    x = api.Xdo()

    def capture(name):
        subprocess.run(['import', '-window', 'root', str(evidence / name)], check=True, timeout=10)

    def until(predicate, message, seconds=10):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            if predicate(): return
            if process.poll() is not None: raise AssertionError('Application exited: ' + message)
            time.sleep(.05)
        raise AssertionError(message)

    def focus_terminal():
        # StartRecording and device Connect explicitly focus the terminal. The
        # owned macro window stays above its owner under Openbox; clicking at an
        # owner's coordinate would hit that window instead of the terminal.
        x.focus(main)

    def manager():
        x.focus(main); x.key(main, 'ctrl+shift+m')
        window, _ = api.wait_window('Macro manager'); x.focus(window)
        return window

    def close_manager(window):
        x.focus(window); x.key(window, 'Escape'); api.wait_gone('Macro manager')

    def toggle_capture(starting):
        x.focus(main); x.key(main, 'ctrl+shift+q')
        window, _ = api.wait_window('Recordings and logs'); x.focus(window); x.key(window, 'ctrl+shift+r')
        if starting:
            prompt, _ = api.wait_window('Start recording'); x.focus(prompt)
            x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Start recording')
        x.focus(window); x.key(window, 'Escape'); api.wait_gone('Recordings and logs')

    def start(window):
        x.focus(window); x.key(window, 'ctrl+shift+r')
        prompt, _ = api.wait_window('Start recording'); x.focus(prompt)
        x.key(prompt, 'Tab'); x.key(prompt, 'Return'); api.wait_gone('Start recording')

    def save(window, name):
        x.focus(window); x.key(window, 'ctrl+shift+r'); x.key(window, 'ctrl+shift+f')
        x.type(window, name); x.key(window, 'ctrl+s')
        path = directory / (name + '.json'); until(path.exists, 'Macro not saved: ' + name)
        return path

    def write_macro(name, text, delay=0, first=None):
        path = directory / (name + '.json')
        steps = ([{'delay': 0, 'type': 0, 'input': first}] if first else [])
        steps.append({'delay': delay, 'type': 0, 'input': text})
        path.write_text(json.dumps({'version': 1, 'steps': steps}))
        return path

    def replay_file(name, text, delay=0, first=None):
        path = write_macro('aaa-' + name, text, delay, first)
        window = manager(); x.key(window, 'Home'); x.key(window, 'Return')
        return window, path

    def delayed_replay(kind, purpose, text):
        ready = home / ('replay-ready-' + kind + '-' + purpose)
        marker = ready.name
        first = 'printf ready > ' + str(ready) if kind == 'local' else marker
        window, path = replay_file(kind + '-' + purpose, text + '\r', 6000, first + '\r')
        until(lambda: ready.exists() if kind == 'local' else marker.encode() in received[kind],
              'Native replay never started before ' + purpose + ' on ' + kind)
        return window, path

    def open_device(kind):
        x.focus(main); x.key(main, 'ctrl+shift+f'); x.type(main, 'macro-' + kind)
        for _ in range(4): x.key(main, 'Tab')
        x.key(main, 'Home'); x.key(main, 'Return'); time.sleep(.7); focus_terminal()
        if kind == 'telnet': until(lambda: len(clients) > 0, 'Telnet client not connected')
        x.type(main, 'ready-' + kind); x.key(main, 'Return')
        until(lambda: ('ready-' + kind).encode() in received[kind], 'Device terminal did not receive real keyboard input')

    results = {}
    try:
        main, _ = api.wait_window('gdterm'); x.focus(main); x.key(main, 'ctrl+shift+h'); time.sleep(.6)
        ready = home / 'macro-local-ready'; x.type(main, 'printf ready > ' + str(ready)); x.key(main, 'Return')
        until(ready.exists, 'Local PTY did not start')
        for kind in ('local', 'telnet', 'serial'):
            if kind != 'local': open_device(kind)
            marker = home / ('macro-' + kind + '-effect')
            text = 'printf ' + kind + ' >> ' + str(marker) if kind == 'local' else 'macro-payload-' + kind
            owner = manager(); start(owner); focus_terminal()
            if kind == 'telnet':
                replies = len(re.findall(rb'\x1b\[\d+;\d+R', received[kind]))
                clients[-1].sendall(b'\x1b[6n')
                until(lambda: len(re.findall(rb'\x1b\[\d+;\d+R', received[kind])) > replies,
                      'Shared terminal did not answer a real cursor position query')
            # Use both real control input and OS clipboard, just like SSH macros.
            x.type(main, 'discard'); x.key(main, 'ctrl+u')
            subprocess.run(['xsel', '--clipboard', '--input'], input=text, text=True, check=True, timeout=5)
            x.key(main, 'ctrl+shift+v')
            if kind == 'local': time.sleep(.2)
            else: until(lambda: text.encode() in received[kind], 'Recorded device paste was not delivered')
            x.key(main, 'Return')
            if kind == 'local': until(lambda: marker.exists() and marker.read_text() == kind, 'Local recorded command did not execute')
            else: until(lambda: (text + '\r').encode() in received[kind], 'Recorded device Enter was not delivered')
            path = save(owner, kind)
            (evidence / ('macro-recorded-' + kind + '.json')).write_bytes(path.read_bytes())
            contents = json.loads(path.read_text())
            recorded = ''.join(step.get('input') or '' for step in contents['steps'])
            if contents['version'] != 1 or text not in recorded or '\x15' not in recorded or '\r' not in recorded:
                raise AssertionError(kind + ' macro missed successful keyboard/control/paste: ' + repr(recorded))
            if re.search(r'\x1b\[\d+;\d+R', recorded):
                raise AssertionError('Automatic protocol reply leaked into user macro')
            close_manager(owner)
            if kind == 'local': toggle_capture(True)
            # Reopen and execute the actual saved recording, including the control
            # key, timing and pasted payload. Do not substitute a generated macro.
            window = manager(); x.key(window, 'Home')
            for _ in range(sorted(p.stem for p in directory.glob('*.json')).index(kind)):
                x.key(window, 'Down')
            x.key(window, 'Return')
            if kind == 'local': until(lambda: marker.read_text() == kind * 2, 'Local macro replay did not execute')
            else: until(lambda: received[kind].count(text.encode()) == 2, 'Device macro replay was not received exactly once')
            capture('macro-' + kind + '-replayed.png'); close_manager(window)
            if kind == 'local':
                toggle_capture(False)
                recordings = list((data / 'recordings').glob('*.gtr'))
                if len(recordings) != 1: raise AssertionError('Macro capture did not produce one session recording')
                (evidence / 'macro-replay-session.gtr').write_bytes(recordings[0].read_bytes())
                content = recordings[0].read_text()
                inputs = [base64.b64decode(line.split(' ', 2)[2]) for line in content.splitlines() if line.startswith('i ')]
                # Modern bash enables bracketed paste, unlike some older local
                # shells. Compare actual recorded steps, including their wrappers,
                # rather than assuming the pasted text is adjacent to Enter.
                remaining = iter(inputs)
                audited = all(any(frame == step['input'].encode() for frame in remaining)
                              for step in contents['steps'] if step['type'] == 0)
                if not audited or '# end ' not in content:
                    raise AssertionError('Successful native macro replay was missing from session input audit')
            denied = home / ('macro-' + kind + '-denied')
            danger = 'echo rm -rf /' + (' > ' + str(denied) if kind == 'local' else '')
            window, fixture_path = replay_file(kind + '-danger', danger + '\r')
            prompt, _ = api.wait_window('Critical'); x.focus(prompt); x.key(prompt, 'Escape'); api.wait_gone('Critical')
            if denied.exists() or (kind != 'local' and b'echo rm -rf /' in received[kind]):
                raise AssertionError('Denied dangerous macro sent input')
            close_manager(window); fixture_path.unlink()
            # Input attempted during a delayed replay must never interleave.
            blocked = home / ('macro-' + kind + '-blocked')
            bad = 'printf forbidden > ' + str(blocked) if kind == 'local' else 'forbidden-' + kind
            window, fixture_path = delayed_replay(kind, 'cancel', bad)
            cancel_started = time.monotonic()
            if kind == 'telnet':
                replies = len(re.findall(rb'\x1b\[\d+;\d+R', received[kind]))
                clients[-1].sendall(b'\x1b[6n')
                until(lambda: len(re.findall(rb'\x1b\[\d+;\d+R', received[kind])) > replies,
                      'Macro replay blocked an automatic terminal protocol reply')
            focus_terminal(); x.type(main, 'interleaved-input'); x.key(main, 'Return')
            x.focus(window); x.key(window, 'ctrl+shift+x')
            cancel_latency = time.monotonic() - cancel_started
            if cancel_latency >= 5.5: raise AssertionError('Native cancellation exceeded the fixture delay budget')
            time.sleep(6.2)
            if blocked.exists() or (kind != 'local' and (bad.encode() in received[kind] or b'interleaved-input' in received[kind])):
                raise AssertionError('Cancelled macro or manual input reached ' + kind + '; cancel latency=' + str(cancel_latency))
            # A local shell must also have no leftover interleaved partial command.
            if kind == 'local':
                focus_terminal(); x.type(main, 'printf intact >> ' + str(marker)); x.key(main, 'Return')
                until(lambda: marker.read_text() == kind * 2 + 'intact', 'Replay allowed stray manual input into local shell')
            close_manager(window); fixture_path.unlink()
            window, fixture_path = delayed_replay(kind, 'lock', bad)
            x.focus(window); x.key(window, 'ctrl+shift+l'); api.wait_gone('Macro manager')
            api.unlock_workspace(data, evidence); time.sleep(6.2)
            if blocked.exists() or (kind != 'local' and bad.encode() in received[kind]):
                raise AssertionError('Lock/unlock revived delayed input on ' + kind)
            fixture_path.unlink()
            # Lock discarded the old recording and does not auto-record new input.
            if kind != 'local':
                # Device locks release the transport. Reopen using the real tree.
                open_device(kind)
            owner = manager(); start(owner); focus_terminal(); x.type(main, 'unsaved-input'); x.key(main, 'ctrl+u')
            x.focus(owner); x.key(owner, 'ctrl+shift+l'); api.wait_gone('Macro manager'); api.unlock_workspace(data, evidence)
            if kind != 'local': open_device(kind)
            owner = manager(); x.key(owner, 'ctrl+shift+f'); x.type(owner, 'unsaved-' + kind); x.key(owner, 'ctrl+s')
            if (directory / ('unsaved-' + kind + '.json')).exists(): raise AssertionError('Lock retained old input recording')
            close_manager(owner)
            results[kind] = {'real_record_save_reopen': True, 'real_replay_effect_or_bytes': True,
                             'dangerous_macro_denied': True, 'manual_input_blocked_during_replay': True,
                             'cancel_and_lock_stop_delayed_input': True, 'lock_discards_unsaved_recording': True,
                             'native_cancel_latency_seconds': round(cancel_latency, 3), 'fixture_delay_seconds': 6}
        # A peer disconnect during replay cannot redirect its remaining input to
        # the newly connected Telnet session, even with the same saved config.
        open_device('telnet')
        window, path = replay_file('disconnect', 'after-disconnect\r', 4000, 'disconnect-replay-ready\r')
        until(lambda: b'disconnect-replay-ready' in received['telnet'], 'Replay did not start before peer disconnect')
        active = clients[-1]; active.shutdown(socket.SHUT_RDWR); active.close()
        time.sleep(.4); close_manager(window); open_device('telnet'); time.sleep(4.2)
        if b'after-disconnect' in received['telnet']: raise AssertionError('Replay survived peer disconnect and reconnect')
        path.unlink(); results['disconnect_reconnect_does_not_retarget'] = True
        owner = manager(); start(owner); focus_terminal(); x.type(main, 'fixed-telnet-source'); x.key(main, 'Return')
        until(lambda: b'fixed-telnet-source' in received['telnet'], 'Fixed source Telnet input was not received')
        x.key(main, 'ctrl+shift+h'); time.sleep(.7)
        other = home / 'macro-other-protocol'; x.type(main, 'printf other-local-only > ' + str(other)); x.key(main, 'Return')
        until(other.exists, 'Other protocol local terminal did not execute')
        path = save(owner, 'cross-protocol-source')
        inputs = ''.join(step.get('input') or '' for step in json.loads(path.read_text())['steps'])
        if 'fixed-telnet-source' not in inputs or 'other-local-only' in inputs:
            raise AssertionError('Recording followed a tab switch between protocols')
        close_manager(owner); results['record_source_fixed_across_protocol_tabs'] = True
        results['protocol_replies_excluded_from_macro_and_live_during_replay'] = True
        results['native_macro_replay_captured_as_session_input'] = True
        x.close_window(main); prompt, _ = api.wait_window('Close active sessions'); x.focus(prompt)
        x.key(prompt, 'Tab'); x.key(prompt, 'Return'); process.wait(timeout=10)
        if process.returncode: raise AssertionError('Terminal macro workspace failed to exit')
        return {**results, 'serial_coverage': 'Unix PTY; no physical serial hardware claim', 'exit_code': process.returncode}
    except Exception:
        (evidence / 'terminal-macro-received.json').write_text(json.dumps({key: bytes(value).hex() for key, value in received.items()}, indent=2))
        capture('terminal-macros-failure.png'); raise
    finally:
        stop.set(); listener.close()
        for client in clients:
            try: client.close()
            except OSError: pass
        os.close(master); os.close(slave)
        for thread in threads: thread.join(timeout=2)
        x.close()
        if process.poll() is None: process.terminate(); process.wait(timeout=10)
        log.close()
