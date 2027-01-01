"""Exercise the Linux backend with a real PTY and separately with redirected stdout."""

import errno
import fcntl
import os
from pathlib import Path
import pty
import struct
import subprocess
import termios


def main():
    runner = Path(__file__).parent / "Broiler.Terminal.Tests/bin/Debug/net10.0/Broiler.Terminal.Tests.dll"
    command = ["dotnet", str(runner), "--attached"]
    environment = {**os.environ, "TERM": "xterm-256color"}

    redirected = subprocess.run(command, env=environment, check=True, capture_output=True)
    assert redirected.stdout.count(b"Hi") == 2, redirected.stdout
    assert b"Bye" in redirected.stdout and b"\x1b" not in redirected.stdout, redirected.stdout

    master, slave = pty.openpty()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 4, 12, 0, 0))
        with subprocess.Popen(command, env=environment, stdout=slave, stderr=slave) as app:
            os.close(slave)
            slave = None
            # The fixture produces less than a PTY buffer. Bound the wait before reading.
            try:
                status = app.wait(timeout=15)
            except subprocess.TimeoutExpired:
                app.kill()
                raise
            output = bytearray()
            while True:
                try:
                    chunk = os.read(master, 4096)
                except OSError as error:
                    if error.errno != errno.EIO:
                        raise
                    break
                if not chunk:
                    break
                output.extend(chunk)
    finally:
        if slave is not None:
            os.close(slave)
        os.close(master)

    assert status == 0, output
    assert output.count(b"\x1b[?1049h") == 1, output
    assert output.count(b"Hi") == 1 and output.count(b"Bye") == 1, output
    assert output.count(b"\x1b[2;1H") == 1, output
    assert b"\x1b[38;2;255;0;0m" in output, output
    assert output.endswith(b"\x1b[0m\x1b[?1049l"), output
    print("Passed Linux PTY size, full and incremental presentation, restoration, and redirection checks.")


if __name__ == "__main__":
    main()
