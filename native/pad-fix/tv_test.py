"""End-to-end check on the TV, as root: a fake Bluetooth Xbox pad through uhid.
Usage: python3 tv_test.py /path/to/spice-pad-fix (service must not be running)"""
import os, select, struct, subprocess, sys, time

EVENT = struct.Struct("@llHHi")
# Buttons 1-15, sticks X Y Z Rz (0-65535), triggers brake/accelerator (0-1023).
DESC = bytes.fromhex(
    "05010905a101" "05091901290f150025017501950f8102 75019501 8103"
    "0501 0930 0931 0932 0935 1500 27ffff0000 7510 9504 8102"
    "0502 09c5 09c4 1500 26ff03 7510 9502 8102 c0".replace(" ", ""))


def report(buttons=0, x=32768, y=32768):
    return struct.pack("<7H", buttons, x, y, 32768, 32768, 0, 0)


def nodes():
    out = {}
    for n in os.listdir("/sys/class/input"):
        if n.startswith("event"):
            try:
                out[n] = open(f"/sys/class/input/{n}/device/name").read().strip()
            except OSError:
                pass
    return out


def wait(test, why, seconds=8):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        value = test()
        if value:
            return value
        time.sleep(.05)
    raise SystemExit("FAIL " + why)


uhid = os.open("/dev/uhid", os.O_RDWR | os.O_NONBLOCK)
NAME = "Synthetic Test Pad"
# UHID_CREATE2: name[128] phys[64] uniq[64] size bus vendor product version country data
os.write(uhid, struct.pack("<I128s64s64sHHIIII", 11, NAME.encode(), b"", b"", len(DESC), 5,
                           0x045e, 0x0b13, 0x0509, 0) + DESC.ljust(4096, b"\0"))
send = lambda data: os.write(uhid, struct.pack("<IH", 12, len(data)) + data.ljust(4096, b"\0"))
service = None
try:
    source = wait(lambda: next((n for n, v in nodes().items() if v == NAME), None), "fake pad did not appear")
    base = os.path.realpath(f"/sys/class/input/{source}/device/device")
    raw = ["/dev/" + n for n in os.listdir(base + "/hidraw")] if os.path.isdir(base + "/hidraw") else []
    before = {p: os.stat(p).st_mode & 0o777 for p in raw + ["/dev/input/" + source]}
    print("source", source, "modes", {p: oct(m) for p, m in before.items()})
    service = subprocess.Popen([sys.executable, "-I", sys.argv[1], "run"])
    clean = wait(lambda: next((n for n, v in nodes().items() if v == NAME + " (steady)"), None), "no corrected pad")
    time.sleep(.6)
    assert all(os.stat(p).st_mode & 0o777 == 0 for p in before), "original nodes still open to apps"
    quiet = os.open("/dev/input/" + source, os.O_RDONLY | os.O_NONBLOCK)
    fd = os.open("/dev/input/" + clean, os.O_RDONLY | os.O_NONBLOCK)

    def read(seconds=.4):
        got, end = {}, time.monotonic() + seconds
        while time.monotonic() < end:
            if select.select([fd], [], [], .05)[0]:
                for _, _, kind, code, value in EVENT.iter_unpack(os.read(fd, 4096)):
                    if kind:
                        got[kind, code] = value
        return got

    send(report()); read()
    send(report(1, y=0)); got = read()
    assert got.get((3, 1), 99) <= 1 and got.get((1, 304)) == 1, got
    send(report(0, y=32768 - 18951)); got = read()
    assert got.get((3, 1)) == 32768 and got.get((1, 304)) == 0, got
    send(report(0, y=32768 - 18000)); got = read()
    assert (3, 1) not in got, got
    assert not select.select([quiet], [], [], .2)[0], "original pad still reports"
    delays = []
    for i in range(200):
        start = time.monotonic()
        send(report(i & 1 ^ 1))
        assert select.select([fd], [], [], 1)[0], "lost event"
        delays.append((time.monotonic() - start) * 1000)
        time.sleep(.004)
        os.read(fd, 4096)
    delays.sort()
    print("added delay ms: median %.2f, 99%% %.2f, worst %.2f" % (delays[100], delays[197], delays[-1]))
    service.terminate(); service.wait(5); service = None
    after = {p: os.stat(p).st_mode & 0o777 for p in before}
    assert after == before, "node modes not restored"
    assert clean not in nodes(), "corrected pad left behind"
    send(report(0, y=1000))
    assert select.select([quiet], [], [], 1)[0], "original pad not released"
    print("PASS")
finally:
    if service:
        service.terminate(); service.wait(5)
    os.write(uhid, struct.pack("<I", 1).ljust(4380, b"\0"))
    os.close(uhid)
