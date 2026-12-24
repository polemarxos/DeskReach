#!/usr/bin/env python3
"""Runs the device tests on the connected emulator, with the Windows app's own code as the other side.
usage: emulator.py <Interop.dll> <app.apk> <test.apk> <output folder> [<release.apk>]"""
import base64, os, queue, re, subprocess, sys, threading, time

dll, app, test, out = sys.argv[1:5]
os.makedirs(out, exist_ok=True)
PKG = "com.polemarxos.deskreach"
bad = []


def sh(*a, **k):
    return subprocess.run(["adb", *a], capture_output=True, **k).stdout


class Partner:
    def __init__(self, *args):
        env = dict(os.environ, DR_EMULATOR="1")
        self.p = subprocess.Popen(["dotnet", dll, *args], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, env=env, bufsize=1)
        self.q = queue.Queue()
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.p.stdout:
            print("   [pc]", line.rstrip()[:400], flush=True)
            self.q.put(line.rstrip())

    def say(self, s):
        self.p.stdin.write(s + "\n")
        self.p.stdin.flush()

    def expect(self, start, seconds=30):
        end = time.time() + seconds
        while True:
            try:
                line = self.q.get(timeout=max(0.01, end - time.time()))
            except queue.Empty:
                bad.append(f"the PC side never said {start}")
                return ""
            if line.startswith("ERROR"):
                bad.append(line)
                return ""
            if line.startswith(start):
                return line[len(start):].strip()


for f in (app, test):
    print(sh("install", "-r", "-g", "-t", f).decode().strip())
# the emulator's own launcher sometimes hangs; its message must not cover the app
sh("shell", "settings", "put", "global", "hide_error_dialogs", "1")
sh("shell", "am", "force-stop", "com.google.android.apps.nexuslauncher")
url = Partner("ntfy")
server = url.expect("NTFY ").replace("127.0.0.1", "10.0.2.2")
local = server.replace("10.0.2.2", "127.0.0.1")
host = Partner("host", local)
pc = host.expect("ID ")
sh("logcat", "-c")
log = subprocess.Popen(["adb", "logcat", "-v", "raw", "-s", "DRTEST:I"], stdout=subprocess.PIPE, text=True, errors="replace")
sample = []
view = None


def shot(name):
    d = sh("exec-out", "screencap", "-p")
    open(os.path.join(out, name + ".png"), "wb").write(d)


def do(cmd):
    global view
    if cmd == "host move":
        host.say("move")
    elif cmd == "host stop":
        host.say("stop")
    elif cmd.startswith("expect "):
        host.say("inputs")
        got = host.expect("INPUTS ")
        for w in cmd.split()[1:]:
            if w not in got:
                # the pointer is somewhere in the middle: only the kind of step matters there
                if w.startswith("01") and re.search(r"(^| )01", got):
                    continue
                op = "04" if len(w) == 10 else "02"
                if op == "04" and re.search(rf"(^| )04{w[:2]}00....01|(^| )04{w[:2]}00....03", got):
                    continue
                if op == "02" and re.search(r"(^| )0200000100", got):
                    continue
                bad.append(f"input {w} is missing in: {got}")
    elif cmd == "host-end":
        host.expect("SESSION none")
    elif cmd == "wait":
        got = view.expect("IN ", 40)
        if "phone=True" not in got:
            bad.append("the phone didn't say it is a phone: " + got)
    elif cmd == "compare":
        import io
        from PIL import Image
        im = Image.open(io.BytesIO(sh("exec-out", "screencap", "-p"))).convert("RGB")
        view.say("pixel|10|10")
        w, h = map(int, view.expect("PIXEL ").split()[:2])
        if abs(w / h - im.width / im.height) > 0.02:
            bad.append(f"picture {w}x{h} for a screen {im.width}x{im.height}")
        for fx, fy in ((0.02, 0.5), (0.5, 0.9), (0.98, 0.3), (0.5, 0.35)):
            x, y = int(w * fx), int(h * fy)
            view.say(f"pixel|{x}|{y}")
            got = list(map(int, view.expect("PIXEL ").split()[2:5]))
            want = im.getpixel((int(im.width * fx), int(im.height * fy)))
            print(f"   pixel {fx},{fy}: {got} / {want}")
            if max(abs(a - b) for a, b in zip(got, want)) > 40:
                bad.append(f"colour at {fx},{fy}: {got} instead of {want}")
    elif cmd == "closed":
        got = view.expect("CLOSED ")
        if "stopped" not in got:
            bad.append("the PC side didn't hear about Stop: " + got)
    else:
        view.say(cmd)
        if cmd.startswith("copy|"):
            got = view.expect("COPY ", 60)
            if not got.endswith("True"):
                bad.append("copying a file there and back: " + got)


def follow():
    global view
    for line in log.stdout:
        line = line.rstrip()
        if line.startswith("SAMPLE "):
            sample.append(line[7:])
            continue
        print("[phone]", line[:300], flush=True)
        try:
            if line == "SAMPLE-END":
                open(os.path.join(out, "android-h264.bin"), "wb").write(base64.b64decode("".join(sample)))
            elif line.startswith("SHOT "):
                shot(line[5:])
            elif line.startswith("PHONE "):
                view = Partner("view", local, line[6:])
            elif line.startswith("DO "):
                do(line[3:])
        except Exception as e:
            bad.append(f"{line[:80]}: {e!r}")


threading.Thread(target=follow, daemon=True).start()
r = subprocess.run(["adb", "shell", "am", "instrument", "-w", "-e", "ntfy", server, "-e", "pc", pc.replace(" ", ""), f"{PKG}.test/androidx.test.runner.AndroidJUnitRunner"], capture_output=True, text=True, timeout=900)
time.sleep(2)
print(r.stdout[-9000:])
open(os.path.join(out, "logcat.txt"), "wb").write(sh("logcat", "-d", "-t", "4000"))
applog = sh("shell", "run-as", PKG, "sh", "-c", "'cat files/*.txt cache/*.txt 2>/dev/null'").decode(errors="replace")
print(applog[-3000:])
if "OK (" not in r.stdout:
    bad.append("the device tests failed")
# the shrunk release build starts and shows its address
if len(sys.argv) > 5:
    sh("uninstall", PKG + ".test"); sh("uninstall", PKG)
    print(sh("install", "-g", sys.argv[5]).decode().strip())
    sh("shell", "am", "force-stop", "com.google.android.apps.nexuslauncher")
    sh("logcat", "-c")
    sh("shell", "am", "start", "-W", "-n", PKG + "/.MainActivity")
    time.sleep(8)
    shot("release")
    ui = ""
    for _ in range(4):              # this tool sometimes fails on a slow emulator
        sh("shell", "uiautomator", "dump", "/sdcard/d.xml")
        ui = sh("shell", "cat", "/sdcard/d.xml").decode(errors="replace").replace("1234 5678", "")
        if re.search(r"\d{4} \d{4}", ui):
            break
        time.sleep(4)
    if not re.search(r"\d{4} \d{4}", ui.replace("1234 5678", "")):
        bad.append("the release build doesn't show its address")
        print(sh("logcat", "-d", "-s", "AndroidRuntime:E").decode(errors="replace")[-3000:])
for b in bad:
    print("FAILED:", b)
sys.exit(1 if bad else 0)
