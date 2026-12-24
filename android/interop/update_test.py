#!/usr/bin/env python3
"""An old copy of the app finds the newest release, downloads it and installs it, the way a user would.
usage: update_test.py <old.apk> <folder for pictures>"""
import os, re, subprocess, sys, time

apk, out = sys.argv[1:3]
os.makedirs(out, exist_ok=True)
PKG = "com.polemarxos.deskreach"


def sh(*a):
    return subprocess.run(["adb", *a], capture_output=True).stdout


def shot(name):
    open(os.path.join(out, name + ".png"), "wb").write(sh("exec-out", "screencap", "-p"))


def tap(pattern, seconds=60):
    end = time.time() + seconds
    while time.time() < end:
        sh("shell", "uiautomator", "dump", "/sdcard/d.xml")
        ui = sh("shell", "cat", "/sdcard/d.xml").decode(errors="replace")
        if "isn't responding" in ui.replace("&#39;", "'") or "isn&apos;t responding" in ui:
            sh("shell", "am", "force-stop", "com.google.android.apps.nexuslauncher")
        for m in re.finditer(r'text="([^"]*)"[^>]*bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"', ui):
            if re.fullmatch(pattern, m[1]):
                x0, y0, x1, y1 = map(int, m.groups()[1:])
                sh("shell", "input", "tap", str((x0 + x1) // 2), str((y0 + y1) // 2))
                print("tapped", m[1])
                return
        time.sleep(1)
    shot("missing")
    sys.exit(f"FAILED: not on screen: {pattern}")


def version():
    m = re.search(r"versionName=(\S+)", sh("shell", "dumpsys", "package", PKG).decode())
    return m[1] if m else ""


want = subprocess.run(["gh", "release", "view", "-R", os.environ["GITHUB_REPOSITORY"], "--json", "tagName", "--jq", ".tagName"], capture_output=True, text=True).stdout.strip()
sh("shell", "settings", "put", "global", "hide_error_dialogs", "1")
sh("shell", "am", "force-stop", "com.google.android.apps.nexuslauncher")
print(sh("install", "-g", apk).decode().strip())
sh("shell", "appops", "set", PKG, "REQUEST_INSTALL_PACKAGES", "allow")
print("installed", version(), "- newest release", want)
sh("shell", "am", "start", "-W", "-n", PKG + "/.MainActivity")
time.sleep(8)
shot("1-offer")
tap("Update")                       # the app's own question
time.sleep(12)
shot("2-android")
tap("(?i)update|install")          # Android's installer
end = time.time() + 90
while time.time() < end and version() != want:
    time.sleep(2)
shot("3-after")
print("now", version())
if version() != want:
    sys.exit("FAILED: still " + version())
sh("shell", "am", "start", "-W", "-n", PKG + "/.MainActivity")
time.sleep(6)
shot("4-new-version")
