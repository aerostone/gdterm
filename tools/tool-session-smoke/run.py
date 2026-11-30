#!/usr/bin/env python3
"""Run shared remote tools against an isolated sshd and sandboxed system paths."""
import pathlib
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools/cross-platform-smoke'))
import run as native


def main():
    with tempfile.TemporaryDirectory(prefix='gdterm-tool-session-') as temp:
        folder = pathlib.Path(temp)
        port, server, log = native.start_sshd(folder)
        try:
            subprocess.run([native.DOTNET, 'run', '--project', str(ROOT / 'tools/zmodem-smoke'),
                            '-f', 'net10.0', '--', '--tools-integration', str(folder), str(port)],
                           cwd=ROOT, check=True, timeout=180)
        except Exception:
            log.flush()
            print((folder / 'sshd.log').read_text(errors='replace'), file=sys.stderr)
            raise
        finally:
            if server.poll() is None:
                server.terminate()
                try:
                    server.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait(timeout=5)
            log.close()
    print('PASS real SSH tool workflow integration', flush=True)


if __name__ == '__main__':
    main()
