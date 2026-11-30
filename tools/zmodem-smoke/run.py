#!/usr/bin/env python3
"""Real lrzsz and three isolated SSH endpoints. No system SSH configuration changes."""
import os
import pathlib
import pwd
import shutil
import socket
import subprocess
import tempfile
import time

ROOT = pathlib.Path(__file__).resolve().parents[2]
DOTNET = os.environ.get('GDT_DOTNET') or shutil.which('dotnet') or str(pathlib.Path.home() / 'dotnet/dotnet')
SZ = os.environ.get('GDT_SZ') or shutil.which('sz')
SSHD = shutil.which('sshd') or '/usr/sbin/sshd'


def main():
    if not SZ:
        raise RuntimeError('Install lrzsz or set GDT_SZ to the real sz executable')
    os.environ.setdefault('GDT_SZ', SZ)
    if shutil.which('screen'):
        os.environ.setdefault('GDT_SCREEN', shutil.which('screen'))
    framework = os.environ.get('GDT_FRAMEWORK', 'net8.0')
    if framework not in ('net8.0', 'net10.0'):
        raise ValueError('GDT_FRAMEWORK must be net8.0 or net10.0')
    build = [DOTNET, 'build', str(ROOT / 'tools/zmodem-smoke/ZmodemSmoke.csproj'), '-f', framework, '--nologo', '-v:q']
    if os.environ.get('GDT_NUGET_SOURCE'):
        build += ['--source', os.environ['GDT_NUGET_SOURCE']]
    subprocess.run(build, check=True)
    dll = str(ROOT / 'tools/zmodem-smoke/bin/Debug' / framework / 'ZmodemSmoke.dll')
    subprocess.run([DOTNET, dll, SZ], check=True, timeout=60)
    subprocess.run([DOTNET, dll, SZ, '-o'], check=True, timeout=60)  # CRC16 sender
    with tempfile.TemporaryDirectory(prefix='gdterm-zmodem-ssh-') as temp:
        folder = pathlib.Path(temp)
        folder.chmod(0o755)
        for name, binaries in [('python-only', {'sh': shutil.which('sh'), 'python3': shutil.which('python3')}),
                               ('sz-only', {'sh': shutil.which('sh'), 'sz': SZ}),
                               ('no-sender', {'sh': shutil.which('sh')})]:
            bindir = folder / name
            bindir.mkdir()
            for command, binary in binaries.items():
                (bindir / command).symlink_to(os.path.abspath(binary))
        os.mkfifo(folder / 'fifo.file')
        (folder / 'unreadable.file').write_bytes(b'not readable')
        (folder / 'unreadable.file').chmod(0)
        with (folder / 'oversized.file').open('wb') as large:
            large.truncate(4 * 1024 ** 3)  # sparse: size limit, no 4 GiB allocation
        for name in ('host_key', 'client_key'):
            subprocess.run(['ssh-keygen', '-q', '-t', 'ed25519', '-N', '', '-f', str(folder / name)], check=True)
        ports = []
        for _ in range(3):
            with socket.socket() as sock:
                sock.bind(('127.0.0.1', 0))
                ports.append(sock.getsockname()[1])
        known = folder / 'openssh_known_hosts'
        hostkey = ' '.join((folder / 'host_key.pub').read_text().split()[:2])
        known.write_text(''.join(f'[127.0.0.1]:{port} {hostkey}\n' for port in ports))
        prefix = ['sudo', '-n'] if os.environ.get('GDT_SSHD_SUDO') == '1' else []
        servers = []
        try:
            for number, port in enumerate(ports):
                config = folder / f'sshd-{number}.conf'
                pid = folder / f'sshd-{number}.pid'
                config.write_text(f'''ListenAddress 127.0.0.1
Port {port}
HostKey {folder / 'host_key'}
PidFile {pid}
AuthorizedKeysFile {folder / 'client_key.pub'}
PasswordAuthentication no
ChallengeResponseAuthentication no
UsePAM no
StrictModes no
AllowUsers {pwd.getpwuid(os.getuid()).pw_name}
PermitRootLogin prohibit-password
PermitTTY yes
LogLevel ERROR
''')
                log = (folder / f'sshd-{number}.log').open('w+')
                process = subprocess.Popen(prefix + [SSHD, '-D', '-e', '-f', str(config)], stdout=log, stderr=log)
                servers.append((process, pid, log))
                for _ in range(100):
                    if process.poll() is not None:
                        log.seek(0)
                        raise RuntimeError(log.read())
                    try:
                        with socket.create_connection(('127.0.0.1', port), timeout=.1):
                            break
                    except OSError:
                        time.sleep(.05)
                else:
                    raise TimeoutError('isolated sshd did not listen')
            subprocess.run([DOTNET, dll, 'ssh', SZ, temp] + list(map(str, ports)), check=True, timeout=480)
        except Exception:
            for _, _, log in servers:
                log.flush(); log.seek(0)
                print(log.read(), flush=True)
            raise
        finally:
            tmux = os.environ.get('GDT_TMUX') or shutil.which('tmux')
            if tmux:
                subprocess.run([tmux, '-L', 'gdterm-' + folder.name, 'kill-server'],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
            for process, pid, log in servers:
                if prefix and pid.exists():
                    subprocess.run(prefix + ['kill', '-TERM', pid.read_text().strip()], check=False)
                else:
                    process.terminate()
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    process.kill(); process.wait(timeout=5)
                log.close()
    print('PASS isolated SSH fixtures stopped; temporary keys removed', flush=True)


if __name__ == '__main__':
    main()
