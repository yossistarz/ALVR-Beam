"""Opt-in test of an idle, paired X4000. Only renders a test scene; no automatic trust."""
import argparse
import ipaddress
import json
from pathlib import Path
import queue
import re
import shutil
import socket
import subprocess
import sys
import threading
import time
import zipfile
from contextlib import contextmanager

import numpy as np


ROOT = Path(__file__).resolve().parents[2]
BUILD = ROOT / "Build"
LAB = BUILD / "DeviceTests"
PACKAGE = "com.avtl.beam"


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def paired_device(adb, identity, serial):
    """Use the explicitly selected connection or an already authorized matching Beam."""
    devices = subprocess.check_output([adb, "devices"], timeout=10, text=True)
    candidates = [row.split()[0] for row in devices.splitlines() if row.endswith("\tdevice")]
    if serial:
        candidates = [serial]
    else:
        listing = subprocess.check_output([adb, "mdns", "services"], timeout=10, text=True)
        for row in listing.splitlines():
            if row.startswith(f"adb-{identity}-") and "_adb-tls-connect._tcp" in row:
                candidates.append(row.split()[-1])
    for address in dict.fromkeys(candidates):
        if ":" in address and address + "\tdevice" not in devices:
            try:
                status = subprocess.check_output([adb, "connect", address], text=True, timeout=12)
            except subprocess.TimeoutExpired:
                print("Timed out connecting to the paired Beam", address)
                continue
            if not status.startswith(("connected to ", "already connected to ")):
                print(status.strip())
                continue
        actual = subprocess.check_output([adb, "-s", address, "shell", "getprop ro.serialno"], timeout=8, text=True)
        if actual.strip() == identity:
            return address
    raise RuntimeError("Paired Beam unavailable; device tests not run")


class Scene:
    def __init__(self):
        self.events = queue.Queue()
        self.proc = subprocess.Popen([LAB / "Scene.exe"], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        threading.Thread(target=self.reader, daemon=True).start()

    def reader(self):
        try:
            for line in self.proc.stdout:
                if line.startswith(b"{"):
                    self.events.put((time.monotonic(), json.loads(line)))
        finally:
            self.events.put((time.monotonic(), None))

    def wait(self, predicate=lambda _: True, timeout=6):
        start = time.monotonic()
        latest = None
        while time.monotonic() < start + timeout:
            try:
                stamp, event = self.events.get(timeout=.5)
            except queue.Empty:
                continue
            require(event is not None, "SteamVR scene exited unexpectedly")
            if stamp < start:
                continue
            latest = event
            if predicate(event):
                return event
        raise RuntimeError(f"SteamVR condition timed out: {latest}")

    def show_target(self):
        self.proc.stdin.write(b"d")
        self.proc.stdin.flush()
        self.wait(lambda e: e["testPanel"] and e["dashboard"])

    def close(self):
        if self.proc.poll() is None:
            self.proc.stdin.close()
            try:
                self.proc.wait(timeout=6)
            except subprocess.TimeoutExpired:
                self.proc.terminate()
                self.proc.wait(timeout=5)
        if self.proc.returncode and sys.exc_info()[0] is None:
            raise RuntimeError("Test scene failed or stalled")


@contextmanager
def fixture():
    scene = Scene()
    try:
        scene.wait(lambda e: e["frames"] > 30, 15)
        yield scene
    finally:
        scene.close()


def flash_metrics(frames, seconds):
    """Analyze the distinct color fields and timing marker, not the user's desktop."""
    require(len(frames) >= seconds * 20, "Insufficient display samples")
    eyes = frames.reshape(-1, 90, 2, 160, 3).transpose(0, 2, 1, 3, 4)
    center = eyes[:, :, 26:64, 36:124, :]
    rgb = center.mean(axis=(2, 3), dtype=np.float32)
    # Teal left and orange right. An all-black/frozen capture is not a test pass.
    separation = (rgb[:, :, 2] - rgb[:, :, 0]) * [1, -1]
    require(np.min(np.median(separation, axis=0)) > 15, "Pattern missing, mono or reversed eyes")
    luminance = rgb.mean(axis=2)
    median = np.median(luminance, axis=0)
    bad = (np.abs(luminance - median) > np.maximum(20, median * .32)) | (separation < 10)
    marker = eyes[:, :, 16:33, 34:126].mean(axis=4, dtype=np.float32)
    motion = np.abs(np.diff(marker, axis=0)).mean(axis=(2, 3))
    changes = (motion > .7).sum(axis=0)
    require(int(changes.min()) >= seconds * 2, "Moving reference not updating in both eyes")
    return {"frames": len(frames), "badLeft": int(bad[:, 0].sum()), "badRight": int(bad[:, 1].sum()),
            "both": int(bad.all(axis=1).sum()), "markerChanges": changes.tolist()}


class Beam:
    def __init__(self, args):
        self.identity = args.device_id
        serial = paired_device(args.adb, self.identity, args.serial)
        self.cmd = [args.adb, "-s", serial]
        if args.host:
            self.host = str(ipaddress.IPv4Address(args.host))
        else:
            require(":" in serial, "Provide --host for USB ADB")
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as route:
                route.connect((str(ipaddress.IPv4Address(serial.rsplit(":", 1)[0])), 9946))
                self.host = route.getsockname()[0]
        self.display = None
        self.check()
        require(self.shell("getprop ro.product.model") == "X4000", "Expected an XREAL Beam Pro")
        displays = self.shell("dumpsys SurfaceFlinger --display-id")
        glasses = re.findall(r'Display (\d+) .*displayName="[^"]*Air 2 Ultra[^"]*"', displays)
        require(len(glasses) == 1, "Air 2 Ultra display unavailable")
        self.display = glasses[0]
        size = self.shell("wm size")
        require("Physical size: 1080x2400" in size and "Override" not in size, "Unsupported touchscreen layout")

    def adb(self, *args, timeout=15):
        return subprocess.check_output([*self.cmd, *args], timeout=timeout)

    def shell(self, command):
        return self.adb("shell", command).decode(errors="replace").strip()

    def check(self):
        require(self.shell("getprop ro.serialno") == self.identity, "Wrong Android device")

    def install(self, apk):
        self.check()
        if self.shell(f"pidof {PACKAGE} || true"):
            self.shell(f"am force-stop {PACKAGE}")
            time.sleep(3)
        result = self.adb("install", "-r", str(apk), timeout=150)
        require(b"Success" in result, f"Installation failed: {result!r}")

    def log(self):
        return self.adb("logcat", "-d", f"--pid={self.pid}", "Unity:I", "AVTL:I", "*:S").decode(errors="replace")

    def wait_log(self, message, timeout=25):
        end = time.monotonic() + timeout
        latest = []
        while time.monotonic() < end:
            text = self.log()
            events = [line.split(" : ", 1)[-1][:150] for line in text.splitlines()
                      if "[AVTL]" in line or "[AVTL REPLAY]" in line or "Exception:" in line]
            if events:
                latest = events[-5:]
            if message in text:
                return text
            if "RenderTexture.Create failed: Texture must have width greater than 0" in text:
                raise RuntimeError(f"XR display lost while waiting for {message}: {latest}")
            require(self.shell(f"pidof {PACKAGE}") == self.pid, f"Client exited: {latest}")
            time.sleep(.4)
        raise RuntimeError(f"Missing device event {message!r}. Latest events: {latest}")

    def foreground(self):
        require(PACKAGE + "/" in self.shell("dumpsys window | grep mCurrentFocus="), "AVTL not in front")
        require(self.shell(f"pidof {PACKAGE}") == self.pid, "AVTL restarted")

    def tap(self, x, y, duration=0):
        self.foreground()
        if duration:
            self.shell(f"input swipe {x} {y} {x} {y} {duration}")
        else:
            self.shell(f"input tap {x} {y}")

    def start(self):
        # MyGlasses registers the new package asynchronously after installation.
        time.sleep(6)
        self.shell(f"am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER "
                   f"-n {PACKAGE}/ai.nreal.activitylife.NRXRActivity")
        self.pid = self.shell(f"pidof {PACKAGE}")
        require(self.pid.isdigit(), "AVTL did not launch")
        self.wait_log("[AVTL] Tracking: Position")
        log = self.wait_log(f"[AVTL REPLAY] discovered {self.host} 1080 2400")
        hosts = re.findall(r"\[AVTL REPLAY\] discovered (\S+)", log)
        require(set(hosts) == {self.host}, "Ambiguous host selection")
        if "[AVTL] Input:" not in log:
            # The XREAL startup panel can still own touch when the first pose arrives.
            time.sleep(2)
            if "[AVTL] Input:" not in self.log():
                self.tap(540, 1014, 140)  # expanded first PC: primary action
        self.wait_log("[AVTL] Input:", 8)
        self.wait_log(f"[AVTL REPLAY] controls False 1080 2400 {self.host}", 50)
        self.wait_log("[AVTL] First decoded frame")

    def capture(self, seconds):
        self.foreground()
        recording = self.adb("exec-out", "screenrecord", "--display-id", self.display, "--size", "640x180",
                             "--time-limit", str(seconds), "--output-format=h264", "-", timeout=seconds+15)
        pixels = subprocess.run(["ffmpeg", "-v", "error", "-f", "h264", "-i", "pipe:0", "-vf",
                                 "scale=320:90", "-fps_mode", "passthrough", "-pix_fmt", "rgb24",
                                 "-f", "rawvideo", "pipe:1"], input=recording, stdout=subprocess.PIPE,
                                check=True, timeout=30).stdout
        return flash_metrics(np.frombuffer(pixels, dtype=np.uint8).reshape(-1, 90, 320, 3), seconds)


def exercise(beam, scene, seconds, report):
    if scene.wait()["dashboard"]:
        beam.tap(304, 760)
        scene.wait(lambda e: not e["dashboard"])
    time.sleep(2)
    report["video"] = beam.capture(seconds)
    print("Display:", report["video"], flush=True)
    require(not scene.wait()["dashboard"], "Dashboard interrupted the flash test")
    beam.tap(304, 1657)  # recenter
    before = scene.wait(lambda e: e["right"]["valid"] and not e["dashboard"])
    report["beamAim"] = before["right"]
    require(abs(before["right"]["x"]) <= .09 and abs(before["right"]["y"]) <= .09,
            f"Beam missed the scene target: {before['right']}")
    beam.tap(540, 1200)
    after = scene.wait(lambda e: e["right"]["hits"] > before["right"]["hits"])
    report["sceneSelection"] = after["right"]

    scene.show_target()
    for mode in ("beam", "hand"):
        minimum_moves = 0
        if mode == "hand":
            beam.tap(774, 760)
            beam.wait_log(f"[AVTL REPLAY] controls True 1080 2400 {beam.host}")
            report["deviceRoles"] = scene.wait(lambda e: e["hands"] == 1 and not e["grips"])
            minimum_moves = report["deviceRoles"]["moves"]
        # Never click other panels, the desktop, or SteamVR's navigation bar.
        state = scene.wait(lambda e: e["testPanel"] and e["dashboard"] and e["moves"] > minimum_moves and
                           abs(e["mouse"][0]-320) <= 60 and abs(e["mouse"][1]-200) <= 60)
        guard = scene.wait()
        require(guard["testPanel"] and guard["dashboard"] and abs(guard["mouse"][0] - 320) <= 60 and
                abs(guard["mouse"][1] - 200) <= 60, "Test panel or target lost focus")
        beam.tap(540, 1200, 240)
        result = scene.wait(lambda e: e["testPanel"] and e["clicks"] == state["clicks"] + 1)
        report[mode+"Dashboard"] = result["mouse"]
        require(result["misses"] == 0, f"Missed {mode} target")
    require(not (report["video"]["badLeft"] or report["video"]["badRight"]), "Display discontinuity")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--serial", help="Authorized adb serial or wireless address")
    parser.add_argument("--device-id", help="Expected hardware serial number")
    parser.add_argument("--host", help="This PC's Wi-Fi IPv4 address")
    parser.add_argument("--seconds", type=int, choices=range(5, 61), default=15)
    parser.add_argument("--adb", default="adb")
    parser.add_argument("--scene-only", action="store_true", help="Smoke-test the PC scene only")
    args = parser.parse_args()
    if args.scene_only:
        with fixture() as scene:
            print("PC SCENE ONLY:", scene.wait())
        return
    require(args.device_id, "Specify --device-id")
    require(shutil.which("ffmpeg"), "ffmpeg is required")
    release, replay = BUILD / "ALVR-Beam.apk", LAB / "AVTL-Replay.apk"
    require(release.exists() and replay.exists(), "Build normal and -Replay APKs first")
    for apk in (release, replay):
        with zipfile.ZipFile(apk) as archive:
            metadata = archive.read("assets/bin/Data/Managed/Metadata/global-metadata.dat")
            require((b"[AVTL REPLAY]" in metadata) == (apk == replay), f"Incorrect APK type: {apk}")
    report = {"passed": False}
    try:
        beam = Beam(args)
        with fixture() as scene:
            beam.install(replay)
            try:
                beam.start()
                exercise(beam, scene, args.seconds, report)
            finally:
                beam.install(release)
                report["normalApkRestored"] = True
        report["passed"] = True
    except (RuntimeError, subprocess.SubprocessError, OSError, ValueError) as error:
        report["error"] = str(error)
        raise
    finally:
        (LAB / "result.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        print(json.dumps(report))


if __name__ == "__main__":
    main()
