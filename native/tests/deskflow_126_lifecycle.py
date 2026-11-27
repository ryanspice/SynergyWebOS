#!/usr/bin/env python3
"""D0-B3 production-path dry-run lifecycle for bounded Deskflow 1.26 repeats.

Real daemon + real CLI + real Client/Session, synthetic TCP server advertising
classic protocol 1.8. No real input device, no Dragon, no network service.
"""
from __future__ import annotations
import json
import os
from pathlib import Path
import socket
import struct
import subprocess
import sys
import tempfile
import time

DAEMON, CTL = map(str, map(Path, sys.argv[1:3]))
checks = 0

def check(value: bool, label: str) -> None:
    global checks
    checks += 1
    if not value:
        raise AssertionError(label)

def wait(predicate, limit: float = 3.0):
    end = time.monotonic() + limit
    while time.monotonic() < end:
        value = predicate()
        if value:
            return value
        time.sleep(0.015)
    raise AssertionError("condition deadline: " + str(predicate))

def receive(sock: socket.socket, size: int) -> bytes:
    data = bytearray()
    while len(data) < size:
        part = sock.recv(size - len(data))
        if not part:
            raise EOFError("peer closed")
        data += part
    return bytes(data)

def packet(sock: socket.socket) -> bytes:
    length, = struct.unpack("!I", receive(sock, 4))
    check(4 <= length <= 4 * 1024 * 1024, "bounded server response")
    return receive(sock, length)

def send(sock: socket.socket, body: bytes) -> None:
    sock.sendall(struct.pack("!I", len(body)) + body)

def dkrp_ext(key: int, mods: int, count: int, button: int, lang: bytes) -> bytes:
    return (b"DKRP" + struct.pack("!HHHH", key, mods, count, button)
            + struct.pack("!I", len(lang)) + lang)

def rpc(root: Path, op: str, **fields):
    with socket.socket(socket.AF_UNIX) as sock:
        sock.settimeout(3)
        sock.connect(str(root / "control.sock"))
        data = json.dumps({"op": op, **fields}).encode()
        sock.sendall(struct.pack("!I", len(data)) + data)
        count, = struct.unpack("!I", receive(sock, 4))
        return json.loads(receive(sock, count))

def cli(root: Path, *args: str) -> dict:
    result = subprocess.run(
        [CTL, "--runtime-dir", str(root), *args],
        text=True, capture_output=True, timeout=5)
    check(result.returncode == 0,
          "CLI %s failed (exit %d): %s" %
          (args[0] if args else "request", result.returncode,
           (result.stdout + result.stderr).strip()))
    try:
        return json.loads(result.stdout)
    except json.JSONDecodeError as error:
        raise AssertionError("CLI %s returned non-JSON output: %r" %
                             (args[0] if args else "request", result.stdout)) from error

def configure_cli(root: Path, config: dict) -> dict:
    request = root / "config-request.json"
    request.write_text(json.dumps(config), encoding="utf-8")
    os.chmod(request, 0o600)
    response = cli(root, "configure", "--file", str(request))
    check(response.get("ok") is True, "CLI configure accepted")
    return response

def connect_peer(peer: socket.socket, name: str = "native-test"):
    peer.settimeout(3)
    hello = b"Synergy" + struct.pack("!HH", 1, 8)  # advertise classic 1.8
    send(peer, hello)
    reply = packet(peer)
    check(reply == b"Synergy" + struct.pack("!HHI", 1, 4, len(name)) + name.encode(),
          "client answered 1.8 hello with classic 1.4")
    send(peer, b"QINF")
    check(packet(peer) == b"DINF" + struct.pack("!7H", 0, 0, 1920, 1080, 0, 0, 0),
          "screen negotiation")
    send(peer, b"CINN" + struct.pack("!HHIH", 100, 200, 7, 3))
    check(packet(peer) == b"CNOP", "synthetic focus enter")
    wait(lambda: state_is_active(root_holder[0]))
    send(peer, b"DKDN" + struct.pack("!HHH", ord("a"), 3, 30))
    check(packet(peer) == b"CNOP", "key down acknowledged")

root_holder: list[Path] = []

def state_is_active(root: Path) -> bool:
    return rpc(root, "status")["client"]["state"] == "active"

def client_snapshot(root: Path):
    return rpc(root, "status")["client"]

def main() -> None:
    with tempfile.TemporaryDirectory(prefix="d0b2-", dir="/tmp") as temp:
        root = Path(temp)
        root_holder.append(root)
        os.chmod(root, 0o755)
        daemon = subprocess.Popen([DAEMON, "--runtime-dir", temp],
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        listener = None
        try:
            wait(lambda: (root / "control.sock").is_socket())
            base = rpc(root, "status")["saved_config"]
            check(base.get("deskflow_126_repeat_compat") in (None, False),
                  "flag defaults off (omitted when false) in saved config")

            listener = socket.socket()
            listener.bind(("127.0.0.1", 0))
            listener.listen(4)
            listener.settimeout(4)
            port = listener.getsockname()[1]

            # --- enabled: extended repeat succeeds, lifecycle stays healthy ---
            enabled = dict(base, server="127.0.0.1", port=port, name="native-test",
                           idle_timeout_ms=4000, deskflow_126_repeat_compat=True)
            configure_cli(root, enabled)
            check(rpc(root, "start", once=True)["ok"], "start accepted")
            peer, _ = listener.accept()
            with peer:
                connect_peer(peer)
                before = client_snapshot(root)["input_events"]
                send(peer, dkrp_ext(ord("a"), 3, 5, 30, b"en"))
                check(packet(peer) == b"CNOP", "extended repeat acknowledged")
                after = client_snapshot(root)["input_events"]
                check(after >= before + 5, "extended repeat delivered through real client")
                send(peer, b"CALV")
                check(packet(peer) == b"CALV" and packet(peer) == b"CNOP", "CALV continues after extended repeat")
                send(peer, b"DKUP" + struct.pack("!HHH", ord("a"), 3, 30))
                check(packet(peer) == b"CNOP", "key up acknowledged")
                send(peer, b"COUT")
                check(packet(peer) == b"CNOP", "leave acknowledged")
                state = wait(lambda: (s if (s := client_snapshot(root))["state"] == "connected" else None))
                check(state["input_events"] >= after + 2, "key up and COUT release held input")
                check(cli(root, "stop").get("ok") is True, "CLI Stop accepted")
            wait(lambda: not client_snapshot(root)["running"])
            print("PASS enabled lifecycle")

            # --- disabled: extended repeat closes the real session ---
            disabled = dict(enabled, deskflow_126_repeat_compat=False)
            configure_cli(root, disabled)
            check(rpc(root, "start", once=True)["ok"], "restart accepted")
            peer, _ = listener.accept()
            with peer:
                connect_peer(peer)
                before = client_snapshot(root)["input_events"]
                send(peer, dkrp_ext(ord("a"), 3, 5, 30, b"en"))
                peer.settimeout(2)
                tail = b""
                try:
                    while True:
                        chunk = peer.recv(64)
                        if not chunk:
                            break
                        tail += chunk
                    closed = True
                except socket.timeout:
                    closed = False
                check(closed, "real session closes after rejected extended repeat")
                check(tail == b"", "rejected frame produces no CNOP acknowledgement")
                after = client_snapshot(root)["input_events"]
                check(after - before < 5, "no five-repeat batch injected from rejected frame (teardown releases only)")
            wait(lambda: not client_snapshot(root)["running"])
            status = rpc(root, "status")
            check(not status["client"]["running"], "daemon survives rejected session")
            print("PASS disabled-close lifecycle")

            # --- enabled but malformed: length 33 closes the real session ---
            configure_cli(root, enabled)
            check(rpc(root, "start", once=True)["ok"], "start for malformed case")
            peer, _ = listener.accept()
            with peer:
                connect_peer(peer)
                before = client_snapshot(root)["input_events"]
                send(peer, dkrp_ext(ord("a"), 3, 5, 30, b"x" * 33))
                peer.settimeout(2)
                tail = b""
                try:
                    while True:
                        chunk = peer.recv(64)
                        if not chunk:
                            break
                        tail += chunk
                    closed = True
                except socket.timeout:
                    closed = False
                check(closed, "real session closes after malformed language length")
                check(tail == b"", "malformed frame produces no CNOP acknowledgement")
                check(client_snapshot(root)["input_events"] - before < 5, "no five-repeat batch injected from malformed frame")
            wait(lambda: not client_snapshot(root)["running"])
            print("PASS malformed-close lifecycle")

            # --- Stop during deferred repeat work ---
            check(cli(root, "restart", "--once").get("ok") is True,
                  "CLI Restart accepted for cancellation case")
            peer, _ = listener.accept()
            with peer:
                connect_peer(peer)
                requested = 65535
                before_stop = int(client_snapshot(root)["input_events"])
                send(peer, dkrp_ext(ord("a"), 3, requested, 30, b"en"))
                # CNOP proves that the extended frame was accepted. It does not
                # by itself prove that the whole repeat batch is still pending.
                check(packet(peer) == b"CNOP", "extended repeat accepted before Stop")
                started = wait(lambda: (count if (count := int(client_snapshot(root)["input_events"])) > before_stop else None))
                check(started - before_stop < requested,
                      "repeat work is observably in progress before Stop")
                began = time.monotonic()
                stop_result = cli(root, "stop")
                check(stop_result.get("ok") is True, "CLI Stop accepted during deferred repeats")
                elapsed = time.monotonic() - began
                check(elapsed < 2.0, "Stop completes promptly during deferred repeats (%.3fs)" % elapsed)
            wait(lambda: not client_snapshot(root)["running"])
            stopped = int(client_snapshot(root)["input_events"])
            time.sleep(0.2)
            settled = int(client_snapshot(root)["input_events"])
            check(settled - stopped <= 1, "no repeat burst continues after Stop")
            check(daemon.poll() is None, "daemon survives Stop during deferred repeats")
            print("PASS cancellation lifecycle requested=%d events_before_stop=%d events_started=%d stop_seconds=%.6f" %
                  (requested, before_stop, started - before_stop, elapsed))
        finally:
            if daemon.poll() is None:
                daemon.terminate()
                try:
                    daemon.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    daemon.kill()
                    daemon.wait()
            if listener is not None:
                listener.close()
    print("PASS: %d checks" % checks)

if __name__ == "__main__":
    main()
