"""Native pickers must not publish data after the real security service locks."""
import json
import pathlib
import subprocess
import time


def check(api,evidence,home):
    data=home/'picker-lock-data';data.mkdir();bridge=home/'lock-bridge';bridge.mkdir()
    connection={'id':'lock-target','name':'lock-target','protocol':'SSH','host':'127.0.0.1','port':22,'username':'test'}
    (data/'connections.json').write_text(json.dumps({'connections':[connection]}))
    source=home/'lock-import.json';source.write_text(json.dumps({'connections':[dict(connection,id='import-blocked',name='import-blocked')]}))
    target=home/'lock-export.json'
    host=api.ROOT/'tools/desktop-contracts/bin/Debug/net10.0/DesktopContracts.dll'
    log=(evidence/'picker-lock.log').open('wb')
    process=subprocess.Popen([api.DOTNET,str(host),str(bridge),'--data-dir',str(data),'--language','en'],cwd=api.ROOT,stdout=log,stderr=subprocess.STDOUT)
    x=api.Xdo()
    def wait(predicate,message):
        deadline=time.monotonic()+15
        while time.monotonic()<deadline:
            if predicate():return
            if process.poll() is not None:raise AssertionError('Desktop lock host exited: '+message)
            time.sleep(.1)
        raise AssertionError(message)
    def lock():
        (bridge/'locked').unlink(missing_ok=True);(bridge/'lock').write_text('lock')
        wait(lambda:(bridge/'locked').exists(),'Real workspace lock did not occur')
    def unlock():
        x.focus(main);x.type(main,'DesktopSmoke!43859');x.key(main,'Return');time.sleep(.8)
    def choose(title,path):
        p,_=api.wait_window(title);api.fill_file_picker_path(x,p,path,'alt+n' if 'Export' in title else 'ctrl+l');api.accept_file_picker(x,p,title)
    try:
        api.unlock_workspace(data,evidence);main,_=api.wait_window('gdterm');x.focus(main)
        # OS modality prevents keyboard locking the owner; the host invokes the
        # same security service that the idle timer uses, with the picker open.
        x.key(main,'ctrl+shift+e');api.wait_window('Export connections');lock();choose('Export connections',target)
        time.sleep(.3)
        if target.exists():raise AssertionError('Export wrote a file after locking during its native picker')
        unlock();before=(data/'connections.json').read_bytes()
        x.key(main,'ctrl+shift+i');api.wait_window('Import connections');lock();choose('Import connections',source)
        time.sleep(.3)
        if (data/'connections.json').read_bytes()!=before:raise AssertionError('Import wrote after locking during its native picker')
        if any('Confirm connection import' in title for _,title in api.windows()):raise AssertionError('Locked import continued to confirmation')
        unlock();x.key(main,'ctrl+shift+f');x.type(main,'lock-target')
        for _ in range(4):x.key(main,'Tab')
        x.key(main,'Home');x.key(main,'Delete');api.wait_window('Delete connection');lock();api.wait_gone('Delete connection')
        if (data/'connections.json').read_bytes()!=before:raise AssertionError('Locking during delete confirmation removed data')
        subprocess.run(['import','-window','root',str(evidence/'picker-locked.png')],check=True,timeout=10)
        unlock();x.close_window(main);process.wait(timeout=10)
        if process.returncode:raise AssertionError('Desktop lock host exited with errors')
        return {'export_picker_lock_no_write':True,'import_picker_lock_no_write':True,'delete_confirmation_lock_no_write':True,'exit_code':process.returncode}
    except Exception:
        subprocess.run(['import','-window','root',str(evidence/'picker-lock-failure.png')],check=True,timeout=10);raise
    finally:
        x.close()
        if process.poll() is None:process.terminate();process.wait(timeout=10)
        log.close()
