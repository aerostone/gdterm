"""Change a recovered real vault password through native input, then restart."""
import hashlib
import subprocess
import time


def check(api,evidence,home):
    data=home/'password-data';data.mkdir();vault=data/'gdterm.kdbx'
    runner=api.ROOT/'tools/zmodem-smoke/bin/Debug/net10.0/ZmodemSmoke.dll'
    subprocess.run([api.DOTNET,str(runner),'--vault-interop','write-weak',str(vault)],check=True,timeout=30,stdout=subprocess.PIPE)
    subprocess.run([api.DOTNET,str(runner),'--proxy-secret-fixture','write',str(data/'connections.json'),'old'],check=True,timeout=30,stdout=subprocess.PIPE)
    subprocess.run([api.DOTNET,str(runner),'--otp-fixture','write',str(data/'otp-entries.json'),'old'],check=True,timeout=30,stdout=subprocess.PIPE)
    new='NativeChanged!73593'
    process,log=api.launch_app(data,home,evidence/'password.log',password='old');x=api.Xdo()
    def capture(name):subprocess.run(['import','-window','root',str(evidence/name)],check=True,timeout=10)
    def digest():return {p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in (vault,data/'master-password.ini',data/'connections.json',data/'otp-entries.json')}
    def editor():
        x.focus(credentials);x.key(credentials,'ctrl+shift+m');w,_=api.wait_window('Change Master Password');x.focus(w);return w
    def fields(w,current,replacement,confirmation):
        x.type(w,current);x.key(w,'Tab');x.type(w,replacement);x.key(w,'Tab');x.type(w,confirmation)
    try:
        main,_=api.wait_window('gdterm');x.focus(main);x.key(main,'ctrl+shift+k');credentials,_=api.wait_window('Credentials')
        before=digest();w=editor();fields(w,'old',new,new);capture('password-fields.png');x.key(w,'Escape');api.wait_gone('Change Master Password')
        if digest()!=before:raise AssertionError('Canceling the password form changed persisted data')
        w=editor();fields(w,'old','weak','weak');x.key(w,'Return');time.sleep(.5)
        api.wait_window('Change Master Password')
        if digest()!=before:raise AssertionError('Weak password rewrote the vault before validation')
        capture('password-weak.png');x.key(w,'Escape');api.wait_gone('Change Master Password')
        w=editor();fields(w,'wrong',new,new);x.key(w,'Return');time.sleep(1)
        api.wait_window('Change Master Password')
        if digest()!=before:raise AssertionError('Incorrect current password modified data')
        x.key(w,'Escape');api.wait_gone('Change Master Password')
        w=editor();fields(w,'old',new,new);x.key(w,'Return');api.wait_gone('Change Master Password',timeout=15)
        if digest()==before:raise AssertionError('Password form closed without committing the change')
        subprocess.run([api.DOTNET,str(runner),'--proxy-secret-fixture','check',str(data/'connections.json'),new],check=True,timeout=30,stdout=subprocess.PIPE)
        subprocess.run([api.DOTNET,str(runner),'--otp-fixture','check',str(data/'otp-entries.json'),new],check=True,timeout=30,stdout=subprocess.PIPE)
        x.focus(credentials);x.key(credentials,'Escape');api.wait_gone('Credentials');x.focus(main)
        # The old password must fail against the actual lock screen.
        x.key(main,'ctrl+shift+l');time.sleep(.3);x.type(main,'old');x.key(main,'Return');time.sleep(.7)
        capture('password-old-rejected.png');x.key(main,'ctrl+shift+k');time.sleep(.2)
        if any(title=='Credentials' for _,title in api.windows()):raise AssertionError('Old password still unlocked the workspace after change')
        x.type(main,new);x.key(main,'Return');time.sleep(.8)
        x.key(main,'ctrl+shift+k');credentials,_=api.wait_window('Credentials');capture('password-new-unlocked.png')
        x.focus(credentials);x.key(credentials,'ctrl+shift+m');w,_=api.wait_window('Change Master Password');x.focus(w)
        fields(w,new,'OtherChanged!47859','OtherChanged!47859');x.key(w,'ctrl+shift+l');api.wait_gone('Change Master Password');api.wait_gone('Credentials')
        x.focus(main);x.type(main,new);x.key(main,'Return');time.sleep(.8)
        x.close_window(main);process.wait(timeout=10)
        if process.returncode:raise AssertionError('Password workspace exited with errors')
    except Exception:
        capture('password-failure.png');raise
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
    process,log=api.launch_app(data,home,evidence/'password-reopened.log',password=new);x=api.Xdo()
    try:
        main,_=api.wait_window('gdterm');x.focus(main);x.key(main,'ctrl+shift+k');w,_=api.wait_window('Credentials');x.focus(w)
        capture('password-reopened-credentials.png');x.key(w,'Escape');api.wait_gone('Credentials');x.close_window(main);process.wait(timeout=10)
        if process.returncode:raise AssertionError('Reopening with the changed password failed')
        return {'masked_fields_mounted':True,'cancel_no_write':True,'weak_password_no_write':True,'wrong_password_no_write':True,
                'successful_change_awaited':True,'old_password_rejected':True,'new_password_unlocked':True,
                'lock_closed_sensitive_form':True,'restart_with_new_password':True,'proxy_secret_survived_password_change':True,'otp_survived_password_change':True,'exit_code':process.returncode}
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
