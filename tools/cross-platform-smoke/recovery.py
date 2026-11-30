"""Restore a real legacy weak-password KDBX via native input, then reopen it."""
import hashlib
import subprocess
import time


def check(api,evidence,home):
    data=home/'recovery-data';data.mkdir();vault=data/'gdterm.kdbx'
    runner=api.ROOT/'tools/zmodem-smoke/bin/Debug/net10.0/ZmodemSmoke.dll'
    subprocess.run([api.DOTNET,str(runner),'--vault-interop','write-weak',str(vault)],check=True,timeout=30,stdout=subprocess.PIPE)
    before=hashlib.sha256(vault.read_bytes()).hexdigest()
    process,log=api.launch_app(data,home,evidence/'recovery.log',auto_unlock=False);x=api.Xdo()
    try:
        main,_=api.wait_window('gdterm');x.focus(main);x.type(main,'wrong');x.key(main,'Return');time.sleep(1)
        if (data/'master-password.ini').exists() or hashlib.sha256(vault.read_bytes()).hexdigest()!=before:
            raise AssertionError('Wrong recovery password changed the existing vault/configuration')
        subprocess.run(['import','-window','root',str(evidence/'recovery-rejected.png')],check=True,timeout=10)
        x.type(main,'old');x.key(main,'Return')
        deadline=time.monotonic()+12
        while not (data/'master-password.ini').exists() and time.monotonic()<deadline:time.sleep(.1)
        if not (data/'master-password.ini').exists():raise AssertionError('Verified old weak password did not recover configuration')
        if hashlib.sha256(vault.read_bytes()).hexdigest()!=before:raise AssertionError('Recovery rewrote the existing credential database')
        time.sleep(.5);subprocess.run(['import','-window','root',str(evidence/'recovery-opened.png')],check=True,timeout=10)
        x.close_window(main);process.wait(timeout=10)
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
    process,log=api.launch_app(data,home,evidence/'recovery-reopened.log',password='old');x=api.Xdo()
    try:
        main,_=api.wait_window('gdterm');x.focus(main);x.key(main,'ctrl+shift+k');w,_=api.wait_window('Credentials');x.focus(w)
        subprocess.run(['import','-window','root',str(evidence/'recovery-credentials.png')],check=True,timeout=10)
        x.key(w,'Escape');api.wait_gone('Credentials');x.close_window(main);process.wait(timeout=10)
        return {'wrong_password_did_not_write':True,'verified_weak_password_recovered':True,'original_kdbx_unchanged':True,'restarted_with_recovered_password':True,'exit_code':process.returncode}
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
