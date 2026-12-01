"""Real route editing, tunneled SSH and current-session directory/command workflows."""
import hashlib
import json
import os
import pwd
import subprocess
import time


def check(api, evidence, fixture, home):
    data=home/'route-data';data.mkdir()
    user=pwd.getpwuid(os.getuid()).pw_name;port=fixture[0]
    (data/'connections.json').write_text(json.dumps({'connections':[{'id':'route-ssh','name':'route-ssh','protocol':'SSH','host':'127.0.0.1','port':port,'username':user}]}))
    source=home/'directory-upload';(source/'nested').mkdir(parents=True)
    (source/'nested/data.bin').write_bytes(bytes(range(256))*411)
    (source/'empty').mkdir();(source/'text.txt').write_text('directory transfer\n'*300)
    remote=home/'route-remote';remote.mkdir();downloads=home/'route-downloads';downloads.mkdir();outputs=home/'route-output';outputs.mkdir()
    process,log=api.launch_app(data,home,evidence/'routes.log');x=api.Xdo()
    def capture(name):subprocess.run(['import','-window','root',str(evidence/name)],check=True,timeout=10)
    def wait(check,message,seconds=25):
        deadline=time.monotonic()+seconds
        while time.monotonic()<deadline:
            if check():return
            if process.poll() is not None:raise AssertionError('Desktop exited: '+message)
            time.sleep(.1)
        raise AssertionError(message)
    def fill(w,v):x.key(w,'ctrl+a');x.type(w,str(v))
    def route_editor():
        x.focus(main);x.key(main,'F2');editor,_=api.wait_window('Edit Connection');x.focus(editor);x.key(editor,'ctrl+shift+r')
        route,_=api.wait_window('SSH routing');x.focus(route);return editor,route
    def hop(route,host):
        x.key(route,'ctrl+shift+n');w,_=api.wait_window('Jump host');x.focus(w)
        x.type(w,host);x.key(w,'Tab');fill(w,port);x.key(w,'Tab');x.type(w,user)
        x.key(w,'Tab');x.key(w,'Down');x.key(w,'ctrl+s');api.wait_gone('Jump host');x.focus(route)
    def saved():return json.loads((data/'connections.json').read_text(encoding='utf-8-sig'))['connections'][0]
    def confirm():
        w,_=api.wait_window('Confirm current remote location',30);x.focus(w);capture('route-transfer-confirmation.png')
        x.key(w,'Tab');x.key(w,'Return');api.wait_gone('Confirm current remote location')
    def picker(w,path):
        # Cancel once, then select a real directory through the OS chooser.
        x.key(w,'ctrl+shift+o');p,_=api.wait_window('Choose directory');x.focus(p);x.key(p,'Escape');api.wait_gone('Choose directory')
        x.focus(w);x.key(w,'ctrl+shift+o');p,_=api.wait_window('Choose directory');x.focus(p)
        api.fill_file_picker_path(x,p,path)
        capture('route-directory-picker.png')
        api.accept_file_picker(x,p,'Choose directory')
        x.focus(w);x.key(w,'ctrl+l');x.key(w,'ctrl+c');time.sleep(.2)
        picked=subprocess.run(['xsel','--clipboard','--output'],capture_output=True,text=True,check=True,timeout=3).stdout
        if picked!=str(path):raise AssertionError('Native chooser did not return the selected directory: '+repr(picked))
    try:
        main,_=api.wait_window('gdterm');x.focus(main);x.key(main,'ctrl+shift+k');w,_=api.wait_window('Credentials');x.focus(w);x.key(w,'ctrl+shift+n')
        e,_=api.wait_window('New credential');x.focus(e);x.type(e,'route-key');x.key(e,'Tab');x.type(e,user)
        x.key(e,'Tab');x.key(e,'Down');x.key(e,'Tab');x.type(e,str(fixture[3]/'client_key'))
        for _ in range(3):x.key(e,'Tab')
        x.type(e,'127.0.0.1');x.key(e,'Tab');fill(e,port);x.key(e,'Return');api.wait_gone('New credential')
        x.focus(w);x.key(w,'Escape');api.wait_gone('Credentials');x.focus(main);x.key(main,'ctrl+shift+f');x.type(main,'route-ssh')
        for _ in range(4):x.key(main,'Tab')
        x.key(main,'Home');editor,route=route_editor();x.key(route,'space');hop(route,'127.0.0.1');hop(route,'localhost')
        x.key(route,'alt+Up');x.key(route,'Tab');x.key(route,'Home');x.key(route,'Down');x.key(route,'Tab');x.type(route,'proxy.invalid');x.key(route,'Tab');fill(route,8080);x.key(route,'Tab');x.type(route,'proxy-user');x.key(route,'Tab');x.type(route,'proxy-native-test-value');capture('route-editor.png');x.key(route,'ctrl+s');api.wait_gone('SSH routing');x.focus(editor);x.key(editor,'ctrl+s');api.wait_gone('Edit Connection')
        initial=saved();hops=initial['jumpChain']['hops']
        if not initial['proxy']['password'].startswith('gdp1:') or 'proxy-native-test-value' in (data/'connections.json').read_text():raise AssertionError('Native proxy password did not use authenticated encryption')
        runner=api.ROOT/'tools/zmodem-smoke/bin/Debug/net10.0/ZmodemSmoke.dll'
        subprocess.run([api.DOTNET,str(runner),'--proxy-secret-fixture','check',str(data/'connections.json'),'DesktopSmoke!43859'],check=True,timeout=30,stdout=subprocess.PIPE)
        if len(hops)!=2 or not all(h['credentialRefId'] for h in hops):raise AssertionError('Jump credential references did not persist')
        # Hosts are protected on disk; ordering is checked through the real reopened editor.
        editor,route=route_editor()
        for _ in range(6):x.key(route,'Tab')
        x.key(route,'Home');x.key(route,'F2');h,_=api.wait_window('Jump host');x.focus(h);x.key(h,'ctrl+a');x.key(h,'ctrl+c');time.sleep(.2)
        if subprocess.run(['xsel','--clipboard','--output'],capture_output=True,text=True,check=True,timeout=3).stdout!='localhost':raise AssertionError('Jump order was not preserved')
        x.key(h,'Escape');api.wait_gone('Jump host');x.focus(route);x.key(route,'ctrl+shift+n');h,_=api.wait_window('Jump host');x.focus(h);x.type(h,'cancelled.invalid');x.key(h,'Escape');api.wait_gone('Jump host')
        x.focus(route);x.key(route,'Escape');api.wait_gone('SSH routing');x.focus(editor);x.key(editor,'Escape');api.wait_gone('Edit Connection')
        if saved()!=initial:raise AssertionError('Canceled nested route edit changed saved configuration')
        # Clear the deliberately unreachable proxy through the real editor.
        if initial['proxy']['kind']!='Http' or initial['proxy']['port']!=8080:raise AssertionError('Proxy configuration did not persist')
        editor,route=route_editor()
        for _ in range(7):x.key(route,'Tab')
        x.key(route,'Up');x.key(route,'ctrl+s');api.wait_gone('SSH routing');x.focus(editor);x.key(editor,'ctrl+s');api.wait_gone('Edit Connection')
        if saved().get('proxy',{}).get('kind','None')!='None':raise AssertionError('Explicit direct proxy selection did not clear old configuration')
        # Authenticate target and both hops using the vault, then exercise the shell.
        x.focus(main);x.key(main,'Return');time.sleep(.5)
        for _ in range(6):x.key(main,'Tab')
        x.key(main,'Return')
        for _ in range(2):
            p,_=api.wait_window('Verify host key',25);x.focus(p);x.key(p,'Tab');x.key(p,'Tab');x.key(p,'Return')
            # The next hop may open an identically titled prompt immediately.
            # Wait for this window, not for every host-key prompt to disappear.
            api.wait_gone('Verify host key',window_id=p)
        marker=home/'route-authenticated';time.sleep(1);x.focus(main);x.type(main,'printf routed > '+str(marker));x.key(main,'Return');wait(marker.exists,'Saved automatic two-hop route did not authenticate')
        x.key(main,'ctrl+alt+u');w,_=api.wait_window('Upload to current SSH host');x.focus(w);fill(w,remote);picker(w,source)
        capture('route-upload.png');x.key(w,'ctrl+s');api.wait_gone('Upload to current SSH host');confirm()
        target=remote/source.name/'nested/data.bin';wait(lambda:target.exists() and target.read_bytes()==(source/'nested/data.bin').read_bytes(),'Current-session directory upload mismatch')
        wait(lambda:(remote/source.name/'empty').is_dir(),'Directory upload lost empty directory');time.sleep(.7)
        x.focus(main);x.key(main,'ctrl+alt+d');w,_=api.wait_window('Download files or a directory');x.focus(w);x.type(w,str(remote/source.name));picker(w,downloads)
        x.key(w,'ctrl+s');api.wait_gone('Download files or a directory');confirm()
        downloaded=downloads/source.name/'nested/data.bin';wait(lambda:downloaded.exists() and downloaded.read_bytes()==target.read_bytes(),'Current-session directory download mismatch');time.sleep(.7)
        # Save more than a screen of stdout+stderr, preserving nonzero exit status.
        x.focus(main);x.key(main,'ctrl+alt+e');w,_=api.wait_window('Save complete command output');x.focus(w)
        command="python3 -c \"import sys; sys.stdout.write('output-line\\n'*6000); sys.stdout.flush(); sys.stderr.write('stderr-marker\\n'); sys.exit(7)\""
        x.type(w,command);picker(w,outputs);capture('route-command.png');x.key(w,'ctrl+s');api.wait_gone('Save complete command output');confirm()
        wait(lambda:len(list(outputs.glob('command-*.log')))==1,'Full command output did not publish',40)
        content=next(outputs.glob('command-*.log')).read_text()
        if content!='output-line\n'*6000+'stderr-marker\n':raise AssertionError('Command output was truncated or omitted stderr')
        time.sleep(.8);capture('route-command-result.png')
        # Cancel the final location confirmation: no remote side effect may run.
        blocked=home/'route-blocked';x.focus(main);x.key(main,'ctrl+alt+e');w,_=api.wait_window('Save complete command output');x.focus(w);x.type(w,'touch '+str(blocked));picker(w,outputs);x.key(w,'ctrl+s');api.wait_gone('Save complete command output')
        p,_=api.wait_window('Confirm current remote location',30);x.focus(p);x.key(p,'Escape');api.wait_gone('Confirm current remote location');time.sleep(.8)
        if blocked.exists():raise AssertionError('Canceled command still executed')
        x.focus(main);x.key(main,'ctrl+alt+d');w,_=api.wait_window('Download files or a directory');x.focus(w);x.key(w,'ctrl+shift+l');api.wait_gone('Download files or a directory');api.unlock_workspace(data,evidence)
        x.focus(main);x.close_window(main);p,_=api.wait_window('Close active sessions');x.focus(p);x.key(p,'Tab');x.key(p,'Return');process.wait(timeout=10)
        return {'two_saved_jump_hops_authenticated':True,'nested_route_cancel_did_not_write':True,'directory_upload_download_bytes_match':True,'native_picker_cancel_and_selected_paths':True,'proxy_save_clear_and_hop_order':True,'empty_directory_preserved':True,'full_stdout_stderr_saved':True,'canceled_command_did_not_execute':True,'lock_closed_transfer_editor':True,'exit_code':process.returncode}
    except Exception:
        capture('routes-failure.png');raise
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
