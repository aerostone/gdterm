"""Authenticated SOCKS5 -> isolated SSH, using the real encrypted connection store."""
import json
import os
import pwd
import select
import socket
import socketserver
import subprocess
import threading


def check(api, evidence, fixture, home):
    target_port = fixture[0]
    secret = 'proxy-native-test-value'
    observed = []
    failures = []

    def read(stream, length):
        result = b''
        while len(result) < length:
            chunk = stream.recv(length - len(result))
            if not chunk:
                raise EOFError('SOCKS5 peer closed before completing its request')
            result += chunk
        return result

    class Handler(socketserver.BaseRequestHandler):
        def handle(self):
            try:
                self.request.settimeout(15)
                version, count = read(self.request, 2)
                methods = read(self.request, count)
                if version != 5 or 2 not in methods:
                    raise AssertionError('SSH client did not offer SOCKS5 password authentication')
                self.request.sendall(b'\x05\x02')
                version, size = read(self.request, 2)
                user = read(self.request, size)
                password = read(self.request, read(self.request, 1)[0])
                if version != 1 or user != b'proxy-user' or password != secret.encode():
                    self.request.sendall(b'\x01\x01')
                    raise AssertionError('Encrypted-store proxy authentication did not supply the original secret')
                self.request.sendall(b'\x01\x00')
                version, command, reserved, kind = read(self.request, 4)
                if (version, command, reserved) != (5, 1, 0):
                    raise AssertionError('Invalid SOCKS5 connect request')
                if kind == 1:
                    host = socket.inet_ntoa(read(self.request, 4))
                elif kind == 3:
                    host = read(self.request, read(self.request, 1)[0]).decode('ascii')
                else:
                    raise AssertionError('Unexpected SOCKS5 target address type')
                port = int.from_bytes(read(self.request, 2), 'big')
                if host != '127.0.0.1' or port != target_port:
                    raise AssertionError('Proxy fixture must connect only to the isolated local SSH listener')
                with socket.create_connection((host, port), timeout=10) as remote:
                    self.request.sendall(b'\x05\x00\x00\x01\x7f\x00\x00\x01\x00\x00')
                    observed.append(True)
                    peers = [self.request, remote]
                    while True:
                        readable, _, _ = select.select(peers, [], [], 15)
                        if not readable:
                            raise TimeoutError('SOCKS5 SSH relay stalled')
                        for peer in readable:
                            chunk = peer.recv(65536)
                            if not chunk:
                                return
                            (remote if peer is self.request else self.request).sendall(chunk)
            except Exception as ex:
                failures.append(type(ex).__name__ + ': ' + str(ex))

    with socketserver.TCPServer(('127.0.0.1', 0), Handler) as server:
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        try:
            path = home / 'proxy-auth-connections.json'
            path.write_text(json.dumps({'connections': [{'id': 'proxy-auth', 'name': 'proxy-auth', 'protocol': 'SSH',
                'host': '127.0.0.1', 'port': target_port, 'username': pwd.getpwuid(os.getuid()).pw_name,
                'proxy': {'kind': 'Socks5', 'host': '127.0.0.1', 'port': server.server_address[1],
                          'username': 'proxy-user', 'password': secret}}]}))
            runner = api.ROOT / 'tools/zmodem-smoke/bin/Debug/net10.0/ZmodemSmoke.dll'
            args = [api.DOTNET, str(runner), '--proxy-secret-fixture']
            subprocess.run(args + ['upgrade', str(path), 'ProxyFixture!43859'], check=True, timeout=30, stdout=subprocess.PIPE)
            if secret in path.read_text() or not json.loads(path.read_text(encoding='utf-8-sig'))['connections'][0]['proxy']['password'].startswith('gdp1:'):
                raise AssertionError('Proxy SSH regression did not use encrypted credentials')
            subprocess.run(args + ['ssh', str(path), 'ProxyFixture!43859', str(fixture[3])], check=True, timeout=30, stdout=subprocess.PIPE)
        finally:
            server.shutdown()
            worker.join(timeout=20)
        if worker.is_alive() or failures or observed != [True]:
            raise AssertionError('Authenticated proxy fixture failed: ' + repr(failures))
    return {'encrypted_store_loaded': True, 'socks5_password_authentication': True,
            'verified_ssh_host_key': True, 'real_remote_command': True, 'exit_code': 0}
