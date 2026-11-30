"""Exercise workflow dialogs through real keyboard events and persisted files."""
import json
import pathlib
import os
import pwd
import subprocess
import time


def check(api, evidence, fixture, home):
    data = home / 'workflow-data'; data.mkdir()
    config = {'connections': [{'id':'workflow-ssh','name':'workflow-ssh','protocol':'SSH','host':'127.0.0.1','port':fixture[0],'username':pwd.getpwuid(os.getuid()).pw_name,'groupPath':''}]}
    (data/'connections.json').write_text(json.dumps(config))
    os.environ['GDTERM_TEST_TERMINAL_TRACE']='1'
    try:process, log = api.launch_app(data, home, evidence/'workflows.log')
    finally:os.environ.pop('GDTERM_TEST_TERMINAL_TRACE',None)
    x = api.Xdo()
    def capture(name):
        subprocess.run(['import','-window','root',str(evidence/name)],check=True,timeout=10)
    def until(check, message):
        deadline=time.monotonic()+5
        while time.monotonic()<deadline:
            if check():return
            time.sleep(.05)
        raise AssertionError(message)
    def fill(window, value):
        x.key(window,'ctrl+a');x.type(window,value)
    try:
        main,_=api.wait_window('gdterm');x.focus(main)
        # Select the saved connection, then edit the actual persisted TerminalProfile.
        x.key(main,'ctrl+shift+f');x.type(main,'workflow-ssh')
        for _ in range(4): x.key(main,'Tab')
        x.key(main,'Home');x.key(main,'ctrl+shift+p')
        settings,_=api.wait_window('Terminal settings');x.focus(settings)
        fill(settings,'xterm-256color');x.key(settings,'Tab');fill(settings,'utf-8')
        x.key(settings,'Tab');fill(settings,'DejaVu Sans Mono')
        x.key(settings,'Tab');fill(settings,'18')
        x.key(settings,'Tab');fill(settings,'20000')
        capture('workflow-terminal-settings.png')
        x.key(settings,'Return');api.wait_gone('Terminal settings')
        saved=json.loads((data/'connections.json').read_text(encoding="utf-8-sig"))['connections'][0]
        profile=json.loads(saved['metadata']['terminalProfile'])
        if profile['fontSize']!=18 or profile['scrollbackLines']!=20000:
            raise AssertionError('Native terminal settings did not round-trip: '+repr(profile))
        x.focus(main);x.key(main,'ctrl+shift+p');settings,_=api.wait_window('Terminal settings');x.focus(settings)
        fill(settings,'cancelled-term');x.key(settings,'Escape');api.wait_gone('Terminal settings')
        if json.loads((data/'connections.json').read_text(encoding="utf-8-sig"))['connections'][0]!=saved:
            raise AssertionError('Cancel changed the saved profile')
        x.focus(main);x.key(main,'ctrl+shift+j');scripts,_=api.wait_window('Login Scripts');x.focus(scripts)
        x.key(scripts,'ctrl+shift+n');editor,_=api.wait_window('New script');x.focus(editor)
        x.type(editor,'native-script');x.key(editor,'Tab');x.type(editor,'native description')
        # Connection, enabled, then Add step.
        x.key(editor,'Tab');x.key(editor,'Down');x.key(editor,'Tab');x.key(editor,'Tab')
        x.key(editor,'Return');step,_=api.wait_window('Script step');x.focus(step)
        x.key(step,'Tab');x.type(step,"printf '\\nworkflow-marker\\n'; printf workflow-marker > "+str(home/'script-ran'))
        x.key(step,'Tab');fill(step,'2500')
        capture('workflow-step-editor.png')
        x.key(step,'ctrl+s');api.wait_gone('Script step')
        x.focus(editor);x.key(editor,'ctrl+shift+n');step,_=api.wait_window('Script step');x.focus(step)
        x.key(step,'Home');x.key(step,'Down');x.key(step,'Down');x.key(step,'Tab');x.key(step,'Tab');fill(step,'100')
        x.key(step,'ctrl+s');api.wait_gone('Script step')
        x.focus(editor);x.key(editor,'alt+Up')
        capture('workflow-script-editor.png')
        # Move away from toolbar's Add step before activating the default save.
        x.key(editor,'ctrl+s')
        api.wait_gone('New script')
        rows=json.loads((data/'config/logon-scripts.json').read_text(encoding="utf-8-sig"))
        if not isinstance(rows,list): rows=rows['scripts']
        if len(rows)!=1 or rows[0]['name']!='native-script' or len(rows[0]['steps'])!=2 or rows[0]['steps'][0]['type']!='Delay' or rows[0]['connectionId']!='workflow-ssh':
            raise AssertionError('Native script did not persist: '+repr(rows))
        # Create then cancel another script; existing rows must remain byte-for-byte equivalent.
        x.focus(scripts);x.key(scripts,'ctrl+shift+n');editor,_=api.wait_window('New script');x.focus(editor)
        x.type(editor,'cancelled-script');x.key(editor,'Escape');api.wait_gone('New script')
        unchanged=json.loads((data/'config/logon-scripts.json').read_text(encoding='utf-8-sig'))
        if (unchanged if isinstance(unchanged,list) else unchanged['scripts'])!=rows:raise AssertionError('Script cancel changed saved data')
        # Reopen, edit, toggle twice and cancel deletion through the real list actions.
        x.focus(scripts);x.key(scripts,'Escape');api.wait_gone('Login Scripts')
        x.focus(main);x.key(main,'ctrl+shift+j');scripts,_=api.wait_window('Login Scripts');x.focus(scripts)
        for _ in range(4):x.key(scripts,'Tab')
        x.key(scripts,'Home');x.key(scripts,'F2');editor,_=api.wait_window('Edit script');x.focus(editor)
        fill(editor,'native-script-edited');x.key(editor,'ctrl+s');api.wait_gone('Edit script')
        x.focus(scripts);x.key(scripts,'Home');x.key(scripts,'space')
        def saved_scripts():
            value=json.loads((data/'config/logon-scripts.json').read_text(encoding='utf-8-sig'))
            return value if isinstance(value,list) else value['scripts']
        until(lambda:not saved_scripts()[0]['enabled'],'Script disable did not persist')
        x.key(scripts,'Home');x.key(scripts,'space')
        until(lambda:saved_scripts()[0]['enabled'] and saved_scripts()[0]['name']=='native-script-edited','Script edit/re-enable did not persist')
        x.key(scripts,'Home');x.key(scripts,'Delete');confirm,_=api.wait_window('Delete');x.focus(confirm);x.key(confirm,'Escape');api.wait_gone('Delete')
        if len(saved_scripts())!=1:raise AssertionError('Canceled script deletion changed data')
        capture('workflow-scripts.png');x.focus(scripts);x.key(scripts,'Escape');api.wait_gone('Login Scripts')
        x.focus(main);x.key(main,'ctrl+shift+u');tools,_=api.wait_window('Toolbox');x.focus(tools);capture('workflow-tools.png')
        # Native network tool actions execute the shared services and leave copyable output.
        x.key(tools,'ctrl+3');fill(tools,'localhost');x.key(tools,'Tab');x.key(tools,'Return');time.sleep(.7)
        x.key(tools,'ctrl+3');fill(tools,'127.0.0.1/32')
        for _ in range(3):x.key(tools,'Tab')
        x.key(tools,'Return');time.sleep(.3)
        x.key(tools,'ctrl+2');fill(tools,'127.0.0.1');x.key(tools,'Tab');fill(tools,str(fixture[0]));x.key(tools,'Tab');fill(tools,str(fixture[0]))
        x.key(tools,'Tab');x.key(tools,'Return');time.sleep(.7)
        x.key(tools,'ctrl+3')
        for _ in range(11):x.key(tools,'Tab')
        x.key(tools,'ctrl+a');x.key(tools,'ctrl+c');time.sleep(.2)
        copied=''
        until=time.monotonic()+4
        while not copied and time.monotonic()<until:
            copied=subprocess.run(['xsel','--clipboard','--output'],capture_output=True,text=True,check=True,timeout=3).stdout
            if not copied:x.key(tools,'ctrl+c');time.sleep(.25)
        (evidence/'workflow-tools-output.txt').write_text(copied)
        if '127.0.0.1' not in copied or 'OPEN' not in copied or '/32' not in copied:
            raise AssertionError('Native DNS/subnet/port results missing from clipboard output: '+repr(copied))
        capture('workflow-tools-results.png')
        # A canceled privileged operation must not reach the shared executor.
        x.key(tools,'ctrl+4');x.key(tools,'Tab');x.key(tools,'Tab');x.key(tools,'Return')
        confirm,_=api.wait_window('Confirm system change');x.focus(confirm);capture('workflow-system-confirmation.png');x.key(confirm,'Escape');api.wait_gone('Confirm system change')
        x.focus(tools);x.key(tools,'Escape');api.wait_gone('Toolbox')
        # Open the configured SSH session, use its actual private key and check the saved script ran.
        x.focus(main);x.key(main,'ctrl+shift+f');x.key(main,'Tab');x.key(main,'Tab');x.key(main,'Tab');x.key(main,'Tab');x.key(main,'Home');x.key(main,'Return')
        # The new SSH pane starts in the host field: host, port, user, key, browse, secret, Connect.
        time.sleep(.4)
        for _ in range(3):x.key(main,'Tab')
        x.type(main,str(fixture[3]/'client_key'))
        for _ in range(3):x.key(main,'Tab')
        x.key(main,'Return')
        prompt,_=api.wait_window('Verify host key',18);x.focus(prompt);x.key(prompt,'Tab');x.key(prompt,'Tab');x.key(prompt,'Return');api.wait_gone('Verify host key')
        until=time.monotonic()+15
        while not (home/'script-ran').exists() and time.monotonic()<until:time.sleep(.1)
        if not (home/'script-ran').exists():raise AssertionError('Newly saved and associated script did not execute over SSH')
        # A remote side effect can arrive before the shell's display bytes. Each
        # window is intentionally a stable snapshot; wait for actual UI content.
        deadline=time.monotonic()+15
        while True:
            x.focus(main);x.key(main,'ctrl+shift+b');buffer,_=api.wait_window('Terminal buffer snapshot');x.focus(buffer)
            for _ in range(8):x.key(buffer,'Tab')
            x.key(buffer,'ctrl+a');x.key(buffer,'ctrl+c');time.sleep(.2)
            snapshot=subprocess.run(['xsel','--clipboard','--output'],capture_output=True,text=True,check=True,timeout=3).stdout
            if 'workflow-marker' in snapshot:break
            if time.monotonic()>=deadline:
                raise AssertionError('Terminal did not display the script output: '+repr(snapshot))
            x.key(buffer,'Escape');api.wait_gone('Terminal buffer snapshot');time.sleep(.15)
        x.key(buffer,'Escape');api.wait_gone('Terminal buffer snapshot')
        x.focus(main);x.key(main,'ctrl+shift+b');buffer,_=api.wait_window('Terminal buffer snapshot');x.focus(buffer)
        x.type(buffer,'workflow-marker');x.key(buffer,'Return');time.sleep(.4);capture('workflow-buffer.png')
        # Text and HTML travel through native save dialogs, then verify their real files.
        for html in (False,True):
            x.focus(buffer);x.key(buffer,'ctrl+shift+s' if html else 'ctrl+s');picker,_=api.wait_window('Export');x.focus(picker)
            destination=home/('buffer.html' if html else 'buffer.txt')
            api.fill_file_picker_path(x,picker,destination,'alt+n');api.accept_file_picker(x,picker,'Export')
            until=time.monotonic()+5
            while not destination.exists() and time.monotonic()<until:time.sleep(.1)
            content=destination.read_text(encoding='utf-8-sig')
            (evidence/destination.name).write_text(content)
            if 'workflow-marker' not in content or (html and '<html' not in content):raise AssertionError('Native terminal export missing actual history')
            x.focus(buffer)
        # Locking from a sensitive child closes it and gates the still-open session.
        x.key(buffer,'ctrl+shift+l');api.wait_gone('Terminal buffer snapshot')
        api.unlock_workspace(data,evidence)
        x.focus(main);x.key(main,'ctrl+shift+j');scripts,_=api.wait_window('Login Scripts');x.focus(scripts)
        for _ in range(4):x.key(scripts,'Tab')
        x.key(scripts,'Home');x.key(scripts,'Delete');confirm,_=api.wait_window('Delete');x.focus(confirm);x.key(confirm,'Tab');x.key(confirm,'Return');api.wait_gone('Delete')
        if saved_scripts():raise AssertionError('Confirmed script deletion did not persist')
        x.focus(scripts);x.key(scripts,'Escape');api.wait_gone('Login Scripts')
        x.focus(main);x.close_window(main)
        prompt,_=api.wait_window('Close active sessions');x.focus(prompt);x.key(prompt,'Tab');x.key(prompt,'Return');process.wait(timeout=10)
        return {'settings_saved_and_canceled':True,'script_step_created_and_saved':True,'native_dns_subnet_port_scan':True,'saved_script_executed_over_ssh':True,'terminal_buffer_search_and_text_html_exports':True,'script_edit_toggle_delete_cancel_confirm':True,'system_change_canceled':True,'sensitive_window_closed_on_lock':True,'exit_code':process.returncode}
    except Exception:
        capture('workflows-failure.png');raise
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
