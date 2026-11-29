import base64,os,select,sys,termios,tty,zlib,subprocess,signal
token,tm,sc,pane=sys.argv[1:5]
fd=os.open('/dev/tty',os.O_RDWR)
saved=termios.tcgetattr(fd)
restore=None
incoming=bytearray()
def rawwrite(b):
    while b:
        n=os.write(fd,b)
        if not n: raise IOError('terminal closed')
        b=b[n:]
def wire(message):
    b=('\x1b]9;GDT1;'+token+';'+message+'\x07').encode('ascii')
    if tm:
        b=b'\x1bPtmux;'+b.replace(b'\x1b',b'\x1b\x1b')+b'\x1b\\'
    elif sc:
        b=b''.join(b'\x1bP'+b[i:i+128]+b'\x1b\\' for i in range(0,len(b),128))
    rawwrite(b)
def emit(k,*v):
    message=k+'|'+'|'.join(base64.b64encode(x if isinstance(x,bytes) else str(x).encode('utf-8')).decode('ascii') for x in v)
    wire(message)
def line():
    while len(incoming)<131072:
        end=incoming.find(b'\n')
        if end>=0:
            b=bytes(incoming[:end]).rstrip(b'\r')
            del incoming[:end+1]
            return b
        if not select.select([fd],[],[],300)[0]: raise IOError('input timeout')
        c=os.read(fd,8192)
        if not c: raise IOError('terminal closed')
        incoming.extend(c)
    raise IOError('input too long')
try:
    def interrupted(signum,frame): raise IOError('signal '+str(signum))
    for sig in (signal.SIGHUP,signal.SIGTERM,signal.SIGINT): signal.signal(sig,interrupted)
    if tm:
        cmd=['tmux','-S',tm.split(',')[0]]
        try:
            old=subprocess.check_output(cmd+['show','-wqv','-t',pane,'allow-passthrough']).strip()
            subprocess.check_call(cmd+['set','-wq','-t',pane,'allow-passthrough','on'])
            restore=cmd+(['set','-wq','-t',pane,'allow-passthrough',old.decode()] if old else ['set','-wuq','-t',pane,'allow-passthrough'])
        except (OSError,subprocess.CalledProcessError): pass
    tty.setraw(fd,termios.TCSANOW)
    emit('R')
    parts=[]
    while True:
        b=line()
        if b==b'.': break
        if b==b'X': raise IOError('cancelled')
        parts.append(b)
        if sum(map(len,parts))>262144: raise IOError('helper too large')
        emit('A')
    helper_source=zlib.decompress(base64.b64decode(b''.join(parts)),31)
    exec(compile(helper_source,'<gdterm>','exec'))
except BaseException as e:
    try: emit('E',str(e))
    except Exception: pass
finally:
    try: termios.tcsetattr(fd,termios.TCSANOW,saved)
    except Exception: pass
    try: emit('B')
    except Exception: pass
    if restore:
        try: subprocess.call(restore,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        except Exception: pass
    os.close(fd)
