"""Gdterm session file operations, Python 3.3+ standard library.

Executed in the loader's globals; protocol I/O is exclusively emit/line.
All remote names are literal. Command mode is explicitly a shell command.
"""
import hashlib,pwd,socket,stat,time,signal,tempfile,fcntl,contextlib

class Stopped(Exception): pass
keep=True
child=None
hash_tick=time.monotonic()

def read():
    global keep
    a=line().decode('ascii').split('|')
    if a[0] in ('X','P'):
        keep=a[0]=='P'
        raise Stopped('paused' if keep else 'cancelled')
    return a[0],[base64.b64decode(v).decode('utf-8') for v in a[1:]]

def expect(kind):
    k,v=read()
    if k!=kind: raise IOError('expected '+kind+', got '+k)
    return v

def safe(path,create=False):
    if path=='~' or path.startswith('~/'):
        home=pwd.getpwnam(os.environ.get('SUDO_USER','') or pwd.getpwuid(os.getuid()).pw_name).pw_dir
        path=home+path[1:]
    path=os.path.abspath(os.path.expanduser(path))
    current='/'
    for part in path.split('/')[1:]:
        current=os.path.join(current,part)
        if os.path.lexists(current):
            if stat.S_ISLNK(os.lstat(current).st_mode): raise IOError('symbolic link rejected: '+current)
        elif create: os.mkdir(current,0o700)
    return path

def relative(name):
    if not name or name.startswith('/') or '\\' in name or any(x in ('','.','..') for x in name.split('/')):
        raise IOError('unsafe relative path')
    if len(name.split('/'))>128: raise IOError('directory too deep')
    return name

def digest(f,count=None):
    global hash_tick
    h=hashlib.sha256();f.seek(0)
    while count is None or count>0:
        b=f.read(65536 if count is None else min(65536,count))
        if not b:
            if count: raise IOError('source shortened')
            break
        h.update(b)
        if count is not None: count-=len(b)
        if time.monotonic()-hash_tick>1:
            hash_tick=time.monotonic();emit('W')
            if b'\n' in incoming or select.select([fd],[],[],0)[0]:
                read();raise IOError('unexpected input during hash')
    return h.hexdigest()

def regular(path,write=False):
    safe(path)
    flags=(os.O_RDWR|os.O_CREAT if write else os.O_RDONLY)|os.O_NONBLOCK|getattr(os,'O_NOFOLLOW',0)
    f=os.fdopen(os.open(path,flags,0o600),'r+b' if write else 'rb')
    info=os.fstat(f.fileno())
    if not stat.S_ISREG(info.st_mode) or (write and (info.st_nlink!=1 or info.st_uid!=os.geteuid())):
        f.close();raise IOError('not a regular file: '+path)
    return f

@contextlib.contextmanager
def staging(path):
    with regular(path,True) as f:
        fcntl.flock(f,fcntl.LOCK_EX|fcntl.LOCK_NB)
        try: yield f
        except Stopped:
            # Delete only our locked inode, before releasing the lock.
            if not keep: os.unlink(path)
            raise

def publish(temp,target):
    stem,ext=os.path.splitext(target)
    for n in range(10001):
        dest=target if n==0 else stem+' ('+str(n)+')'+ext
        try:
            os.link(temp,dest)
            os.unlink(temp)
            return dest
        except FileExistsError: continue
    raise IOError('too many name collisions')

def elevated(tool,*args,**kwargs):
    # Leave sudoers in control of each concrete file operation. Never elevate
    # the loader, a shell or an interpreter fed through the terminal.
    return subprocess.check_output(['/usr/bin/sudo','-n','--','/usr/bin/'+tool]+list(args),
                                   stdin=kwargs.get('stdin',subprocess.DEVNULL),
                                   stderr=subprocess.PIPE).decode('utf-8').rstrip('\n')

def checked_target(path):
    path=os.path.abspath(os.path.expanduser(path))
    if elevated('realpath','-e','--',path)!=path: raise IOError('symbolic link rejected: '+path)
    return path

def sudo_publish(f,target):
    directory=checked_target(os.path.dirname(target))
    temp=elevated('mktemp','--',os.path.join(directory,'.gdterm-XXXXXXXX'))
    try:
        f.seek(0)
        subprocess.check_call(['/usr/bin/sudo','-n','--','/usr/bin/tee','--',temp],
                              stdin=f,stdout=subprocess.DEVNULL)
        stem,ext=os.path.splitext(target)
        for n in range(10001):
            name=target if not n else stem+' ('+str(n)+')'+ext
            try: elevated('ln','-T','--',temp,name);return name
            except subprocess.CalledProcessError:
                if subprocess.call(['/usr/bin/sudo','-n','--','/usr/bin/test','-e',name]): raise
        raise IOError('too many collisions')
    finally: elevated('rm','--',temp)

def upload(root,privileged=False):
    root=checked_target(root) if privileged else safe(root)
    if not privileged and not os.path.isdir(root): raise IOError('target directory unavailable')
    emit('T',root)
    count=0
    while True:
        k,v=read();count+=1
        if count>100000: raise IOError('too many files')
        if k=='Q': return
        name=relative(v[0]);target=os.path.join(root,name)
        if k=='M':
            if privileged:
                checked_target(os.path.dirname(target));elevated('mkdir','-p','-m','700','--',target);checked_target(target)
            else: safe(target,True)
            emit('A');continue
        if k!='F' or len(v)!=3: raise IOError('invalid file request')
        size=int(v[1]);sha=v[2]
        if size<0 or size>9223372036854775807 or len(sha)!=64: raise IOError('invalid file metadata')
        if privileged: checked_target(os.path.dirname(target))
        else: safe(os.path.dirname(target),True);safe(target)
        if not privileged and os.path.isfile(target):
            with regular(target) as f:
                if os.fstat(f.fileno()).st_size==size and digest(f)==sha:
                    emit('K',target);continue
        key=hashlib.sha256(target.encode('utf-8')).hexdigest()[:32]
        stage=os.path.dirname(target)
        if privileged:
            stage=os.path.join(tempfile.gettempdir(),'.gdterm-'+str(os.getuid()))
            try: os.mkdir(stage,0o700)
            except FileExistsError: pass
            s=os.lstat(stage)
            if not stat.S_ISDIR(s.st_mode) or s.st_uid!=os.getuid() or s.st_mode&0o077:
                raise IOError('unsafe staging directory')
        partial=os.path.join(stage,'.gdterm-'+key+'.part')
        with staging(partial) as f:
            n=os.fstat(f.fileno()).st_size
            if n>size: f.truncate(0);n=0
            emit('O',n,digest(f,n))
            offset=int(expect('O')[0])
            if offset not in (0,n): raise IOError('invalid resume offset')
            f.truncate(offset);f.seek(offset)
            while offset<size:
                v=expect('D');b=base64.b64decode(v[0])
                if not b or len(b)>49152 or offset+len(b)>size: raise IOError('invalid data block')
                f.write(b);offset+=len(b);emit('A',offset)
            expect('V');f.flush();os.fsync(f.fileno())
            if digest(f)!=sha: raise IOError('SHA-256 mismatch')
            if privileged:
                dest=sudo_publish(f,target)
                os.unlink(partial)
            else: dest=publish(partial,target)
        emit('K',dest)

def entries(path,name,depth=0):
    if depth>128: raise IOError('directory too deep')
    safe(path);s=os.lstat(path)
    if stat.S_ISDIR(s.st_mode):
        yield 'M',path,name
        for item in sorted(os.listdir(path)):
            for entry in entries(os.path.join(path,item),name+'/'+item,depth+1): yield entry
    elif stat.S_ISREG(s.st_mode): yield 'F',path,name
    else: raise IOError('special file rejected: '+path)

def sudo_entries(path,name,depth=0):
    if depth>128: raise IOError('directory too deep')
    checked_target(path)
    rows=elevated('find','-P',path,'-maxdepth','1','-printf',r'%y\0%f\0').split('\0')[:-1]
    if len(rows)<2 or len(rows)%2: raise IOError('invalid directory listing')
    kind=rows[0]
    if kind=='f': yield 'F',path,name
    elif kind=='d':
        yield 'M',path,name
        for item in sorted(rows[3::2]):
            for entry in sudo_entries(os.path.join(path,item),name+'/'+item,depth+1): yield entry
    else: raise IOError('special file rejected: '+path)

def download(path,privileged=False):
    path=checked_target(path) if privileged else safe(path);count=0
    listing=(sudo_entries if privileged else entries)(path,os.path.basename(path))
    for kind,source,name in listing:
        count+=1
        if count>100000: raise IOError('too many files')
        relative(name)
        if kind=='M': emit('M',name);expect('A');continue
        with tempfile.TemporaryFile() if privileged else regular(source) as f:
            if privileged:
                subprocess.check_call(['/usr/bin/sudo','-n','--','/usr/bin/cat','--',source],stdout=f,stdin=subprocess.DEVNULL)
                f.flush()
            before=os.fstat(f.fileno());size=before.st_size;sha=digest(f)
            emit('F',name,size,sha,source)
            k,v=read()
            if k=='K': continue
            if k!='O': raise IOError('expected resume offset')
            offset=int(v[0])
            if not 0<=offset<=size: raise IOError('invalid resume offset')
            if digest(f,offset)!=v[1]: offset=0
            emit('O',offset);f.seek(offset)
            while offset<size:
                b=f.read(min(1536 if tm or sc else 49152,size-offset))
                if not b: raise IOError('source changed')
                emit('D',base64.b64encode(b));offset+=len(b)
                if int(expect('A')[0])!=offset: raise IOError('invalid acknowledgement')
            after=os.fstat(f.fileno())
            if (before.st_size,before.st_mtime_ns)!=(after.st_size,after.st_mtime_ns): raise IOError('source changed')
            emit('V',digest(f));expect('K')
    emit('Q')

def command(text):
    global child
    # Never connect the command's stdin to the transfer protocol.
    child=subprocess.Popen(['/bin/sh','-c',text],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,start_new_session=True)
    h=hashlib.sha256();n=0
    while True:
        if b'\n' in incoming: read();raise IOError('unexpected input during command')
        ready=select.select([child.stdout,fd],[],[],1)[0]
        if fd in ready: read();raise IOError('unexpected input during command')
        if child.stdout not in ready: continue
        b=os.read(child.stdout.fileno(),1536 if tm or sc else 24576)
        if not b: break
        h.update(b);n+=len(b);emit('D',base64.b64encode(b));expect('A')
    # A command may close stdout before exiting. Keep servicing cancellation
    # instead of blocking in wait() with the terminal still in protocol mode.
    while child.poll() is None:
        if b'\n' in incoming or select.select([fd],[],[],1)[0]:
            read();raise IOError('unexpected input while command exits')
        emit('W')
    code=child.wait();child=None;emit('V',n,h.hexdigest(),code)
    expect('K')

def stop_child():
    global child
    if child is None: return
    try: os.killpg(child.pid,signal.SIGTERM)
    except OSError: pass
    try: child.wait(timeout=2)
    except subprocess.TimeoutExpired:
        try: os.killpg(child.pid,signal.SIGKILL)
        except OSError: pass
        child.wait()
    child=None

try:
    emit('H',socket.gethostname(),pwd.getpwuid(os.geteuid()).pw_name,os.getcwd(),os.geteuid(), 'tmux' if tm else 'screen' if sc else 'shell')
    kind,values=read()
    if kind in ('U','SU'): upload(values[0],kind=='SU')
    elif kind in ('G','SG'): download(values[0],kind=='SG')
    elif kind=='C': command(values[0])
    else: raise IOError('unknown operation')
    emit('Z')
except Stopped as e:
    stop_child();emit('S',str(e))
except BaseException as e:
    stop_child();emit('E',str(e))
finally: stop_child()
