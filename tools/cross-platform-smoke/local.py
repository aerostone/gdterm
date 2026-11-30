"""Exercise a real local PTY through the native workspace and shared terminal input."""
import os
import subprocess
import time


def check(api,evidence,home):
    data=home/'local-data';data.mkdir();pidfile=home/'local-pid';after=home/'local-after';blocked=home/'local-blocked'
    process,log=api.launch_app(data,home,evidence/'local.log');x=api.Xdo()
    def capture(name):subprocess.run(['import','-window','root',str(evidence/name)],check=True,timeout=10)
    def wait(predicate,message,seconds=15):
        deadline=time.monotonic()+seconds
        while time.monotonic()<deadline:
            if predicate():return
            if process.poll() is not None:raise AssertionError('Desktop exited: '+message)
            time.sleep(.1)
        raise AssertionError(message)
    def command(text):x.type(main,text);x.key(main,'Return')
    try:
        main,_=api.wait_window('gdterm');x.focus(main);x.key(main,'ctrl+shift+h');time.sleep(.8)
        command("printf '%s' $$ > "+str(pidfile)+"; test -t 0 && test -t 1 && printf 'local-%s\\r\\n' marker")
        wait(pidfile.exists,'Local PTY did not execute a command');pid=int(pidfile.read_text())
        time.sleep(.3);capture('local-connected.png')
        # A genuine rendered snapshot must contain output in addition to echoed input.
        x.key(main,'ctrl+shift+b');w,_=api.wait_window('Terminal buffer snapshot');x.focus(w);x.key(w,'ctrl+s')
        p,_=api.wait_window('Export');x.focus(p);x.key(p,'Escape');api.wait_gone('Export')
        target=evidence/'local-buffer.txt';x.focus(w);x.key(w,'ctrl+s');p,_=api.wait_window('Export')
        api.fill_file_picker_path(x,p,target,'alt+n');api.accept_file_picker(x,p,'Export')
        wait(target.exists,'Local buffer export did not save')
        if 'local-marker' not in target.read_text():raise AssertionError('Local terminal rendered no real command output')
        x.focus(w);x.key(w,'Escape');api.wait_gone('Terminal buffer snapshot');x.focus(main)
        # Resize changes the actual slave terminal geometry, not just the canvas.
        size1=home/'local-size1';size2=home/'local-size2'
        command('stty size > '+str(size1));wait(size1.exists,'Initial local terminal size not available')
        x.resize(main,960,600);command('stty size > '+str(size2));wait(size2.exists,'Resized local terminal did not execute')
        if size1.read_text()==size2.read_text():raise AssertionError('Window resize did not reach the local PTY')
        capture('local-resized.png')
        x.key(main,'ctrl+shift+l');time.sleep(.3);command('touch '+str(blocked));time.sleep(.3)
        if blocked.exists():raise AssertionError('Locked workspace sent input to the local shell')
        x.type(main,'DesktopSmoke!43859');x.key(main,'Return');time.sleep(.8)
        command("printf '%s' $$ > "+str(after));wait(after.exists,'Unlock did not resume the local PTY')
        if int(after.read_text())!=pid:raise AssertionError('Unlock replaced the original local process')
        # Both cancel and accept use the same active-session close contract as SSH.
        x.key(main,'ctrl+shift+w');p,_=api.wait_window('Close active sessions');x.focus(p);x.key(p,'Escape');api.wait_gone('Close active sessions')
        x.focus(main);command('printf continued > '+str(home/'local-continued'));wait((home/'local-continued').exists,'Canceling tab close destroyed the local process')
        x.key(main,'ctrl+shift+w');p,_=api.wait_window('Close active sessions');x.focus(p);x.key(p,'Tab');x.key(p,'Return');api.wait_gone('Close active sessions')
        wait(lambda:not os.path.exists('/proc/'+str(pid)),'Closing the local tab left its shell running')
        x.focus(main);x.close_window(main);process.wait(timeout=10)
        if process.returncode:raise AssertionError('Local workspace failed to exit normally')
        return {'real_tty_command_and_buffer':True,'native_export_cancel_then_save':True,'window_resize_reached_pty':True,
                'locked_input_blocked':True,'unlock_preserved_local_pid':True,'close_cancel_preserved_shell':True,
                'close_confirm_terminated_shell':True,'exit_code':process.returncode}
    except Exception:
        capture('local-failure.png');raise
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
