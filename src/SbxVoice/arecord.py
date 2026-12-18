#!/usr/bin/env python3
"""arecord stand-in for Docker Sandboxes (sbx-voice), installed as ~/.local/bin/arecord.

A sandbox is a Linux microVM without a sound card. Claude Code /voice then records with arecord
and reads raw PCM from its stdout. This stand-in fetches the PCM from sbx-voiced on the Windows
host instead. Installed and removed by `sbx-voice enable` / `sbx-voice disable`.

Calls from Claude Code (2.1.335 per sandbox-mic-bridge, 2.1.352 tested):
  arecord --version                                  must exit 0
  arecord -f S16_LE -r 16000 -c 1 -t raw /dev/null   probe; a failure disables voice for the whole
                                                     session, so it never touches the network
  arecord -f S16_LE -r 16000 -c 1 -t raw -q -        raw PCM on stdout until SIGTERM

Check from a sandbox shell:  arecord --ping
"""
import os
import signal
import socket
import sys

CONF = os.environ.get("SBX_VOICE_CONF") or os.path.expanduser("~/.config/sbx-voice/conf")


def read_conf():
    cfg = {"HOST": "host.docker.internal", "PORT": "47130", "TOKEN": ""}
    with open(CONF) as fh:
        for line in fh:
            key, sep, val = line.strip().partition("=")
            if sep:
                cfg[key] = val
    return cfg


def connect(cfg, command):
    sock = socket.create_connection((cfg["HOST"], int(cfg["PORT"])), timeout=4)
    sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    sock.sendall(f"{command} {cfg['TOKEN']}\n".encode())
    return sock


def ping():
    try:
        answer = connect(read_conf(), "PING").recv(16)
    except (OSError, ValueError) as exc:
        print(f"arecord (sbx-voice): cannot reach the host: {exc}", file=sys.stderr)
        return 1
    if answer.strip() == b"OK":
        print("arecord (sbx-voice): host server reachable, token accepted.")
        return 0
    # If the server is not running, the sbx proxy still accepts the connection and closes it at once.
    print("arecord (sbx-voice): no answer from sbx-voiced (not running? outdated token?). "
          "On the host run: sbx-voice check", file=sys.stderr)
    return 1


def record():
    # Claude Code stops recording with SIGTERM: leave quietly, closing the socket turns the mic off.
    signal.signal(signal.SIGTERM, lambda *_: os._exit(0))
    received = 0
    try:
        sock = connect(read_conf(), "MIC")
        sock.settimeout(None)
        out = sys.stdout.fileno()
        while True:
            data = sock.recv(4096)
            if not data:
                break
            received += len(data)
            os.write(out, data)
    except BrokenPipeError:
        return 0
    except (OSError, ValueError) as exc:
        print(f"arecord (sbx-voice): {exc}", file=sys.stderr)
        return 1
    if received == 0:
        print("arecord (sbx-voice): no audio from the host. On the host run: sbx-voice check", file=sys.stderr)
        return 1
    return 0


def main():
    args = sys.argv[1:]
    if "--version" in args:
        print("arecord: version 1.2.14 (sbx-voice stand-in)")
        return 0
    if "--ping" in args:
        return ping()
    if not args or args[-1] != "-":
        return 0  # probe or recording to a file: nothing to do
    return record()


if __name__ == "__main__":
    sys.exit(main())
