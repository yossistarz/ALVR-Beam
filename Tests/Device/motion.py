"""Analyze AVTL-Motion eye-layer captures locally. No screen recording or network access."""

import argparse
from pathlib import Path
import struct
import subprocess

import numpy as np


def read_capture(path, export=False):
    records = {}
    with path.open("rb") as stream:
        width, height, band = struct.unpack("<3i", stream.read(12))
        six = band == -1
        if not (256 <= width <= 4096 and 128 <= height <= 4096 and (six or 1 <= band <= height // 4)):
            raise ValueError("Invalid XR texture dimensions")
        if six:
            import cv2
            calibration = np.frombuffer(stream.read(88), "<f4").reshape(2, 11)
        record = struct.Struct("<4i15fi" if six else "<4i5fi")
        while raw := stream.read(record.size):
            tick, *meta, size = record.unpack(raw)
            full = size == width * height * 8
            preview_size = (width // 4) * (height // 4) * 8 if six else width * band * 24
            if not full and size != preview_size:
                raise ValueError("Invalid eye-layer readback size")
            if not 0 <= tick < 1080 or tick in records:
                raise ValueError("Unexpected or duplicate render tick")
            w = width // 4 if six and not full else width
            data = stream.read(size)
            if len(data) != size:
                raise ValueError("Truncated eye image")
            pixels = np.frombuffer(data, np.uint8).reshape(2, -1, w, 4)
            if full:
                if export:
                    # GLES rows are bottom-first within each layer.
                    stereo = np.concatenate(pixels[:, ::-1], axis=1)
                    subprocess.run(["ffmpeg", "-v", "error", "-n", "-f", "rawvideo", "-pix_fmt", "rgba",
                                    "-s", f"{2*width}x{height}", "-i", "pipe:0", "-frames:v", "1",
                                    str(path.with_name(f"{path.stem}-{tick:04d}.png"))],
                                   input=stereo.tobytes(), check=True)
                if six:
                    pixels = np.stack([cv2.resize(eye, (width//4, height//4), interpolation=cv2.INTER_AREA)
                                       for eye in pixels])
                else:
                    rows = [i * height // 4 - band // 2 for i in (1, 2, 3)]
                    pixels = np.concatenate([pixels[:, y:y+band] for y in rows], axis=1)
            if six:
                signal = np.stack([cv2.cvtColor(eye, cv2.COLOR_RGBA2GRAY) for eye in pixels[:, ::-1]])
            else:
                signal = pixels[:, :, :, 1].reshape(6, band, width).mean(axis=1, dtype=np.float32)
            records[tick] = (meta, signal)
    if len(records) != 1080:
        raise ValueError(f"Incomplete capture: {len(records)} of 1080 render ticks")
    metadata, signals = zip(*(records[tick] for tick in range(1080)))
    return np.array(metadata), np.array(signals), calibration if six else None


def shifts(signals):
    # Phase correlation on horizontal gradients, independently for each eye and band.
    width = signals.shape[-1]
    n = 1 << (width - 1).bit_length()
    spectrum = np.fft.rfft(np.diff(signals, axis=-1), n=n, axis=-1)
    cross = spectrum[1:] * spectrum[:-1].conj()
    corr = np.fft.irfft(cross / np.maximum(1e-6, np.abs(cross)), axis=-1)
    delta = (corr.argmax(axis=-1) + n // 2) % n - n // 2
    valid = (corr.max(axis=-1) > .045) & (np.abs(delta) < width / 7)
    return np.ma.median(np.ma.array(delta, mask=~valid), axis=1).astype(float).filled(np.nan)


def rotation(q):
    x, y, z, w = q
    cross = np.array([[0, -z, y], [z, 0, -x], [-y, x, 0]])
    return np.eye(3) + 2 * (w * cross + cross @ cross)


def predicted(points, first, second, eye, shape, distance):
    """Old pixel -> world at the specified eye Z -> new pixel, using both 6DoF poses."""
    h, w = shape
    left, right, top, bottom = eye[:4]
    scale = np.array([(right-left)/w, (bottom-top)/h])
    rays = np.column_stack(((points+.5)*scale + [left, top], np.ones(len(points))))
    r0, r1 = rotation(first[3:]), rotation(second[3:])
    local = rotation(eye[7:])
    delta = first[:3] - second[:3] + (r0-r1) @ eye[4:7]
    current = (rays * distance @ (r0 @ local).T + delta) @ (r1 @ local)
    return ((current[:, :2]/current[:, 2:] - [left, top])/scale - .5).astype(np.float32)


def visible_windows(views):
    coverage = (views > 20).mean(axis=(1, 2))
    return coverage, (coverage > .015) & (views.std(axis=(1, 2)) > 6)


def report_motion(frames, images, calibration):
    import cv2
    cv2.setNumThreads(2)
    for side, eye in enumerate(calibration):
        views = images[:, side]
        coverage, visible = visible_windows(views)
        measured, opposite, errors = 0, 0, []
        for i in range(1, len(frames)):
            if not (visible[i-1] and visible[i]):
                continue
            before, after = views[i-1], views[i]
            features = cv2.goodFeaturesToTrack(before, 100, .012, 10)
            if features is None or len(features) < 12:
                continue
            points = features[:, 0]
            poses = frames[i-1:i+1, 4:11]
            near = predicted(points, *poses, eye, before.shape, .5)
            far = predicted(points, *poses, eye, before.shape, 3.)
            guess = predicted(points, *poses, eye, before.shape, 1.)
            dest, ok, err = cv2.calcOpticalFlowPyrLK(before, after, points, guess.copy(),
                                                     flags=cv2.OPTFLOW_USE_INITIAL_FLOW, maxLevel=2)
            back, valid, _ = cv2.calcOpticalFlowPyrLK(after, before, dest, points.copy(),
                                                       flags=cv2.OPTFLOW_USE_INITIAL_FLOW, maxLevel=2)
            good = (ok[:, 0] & valid[:, 0]).astype(bool) & (err[:, 0] < 15)
            good &= np.linalg.norm(back-points, axis=1) < 1
            if good.sum() < 12:
                continue
            # Unknown window distance: test the entire 0.5–3 m parallax segment,
            # not just a single assumed plane. Ignore unreliable or occluded tracks.
            segment = far - near
            u = ((dest-near)*segment).sum(axis=1) / np.maximum(1e-8, (segment**2).sum(axis=1))
            offset = dest - near - np.clip(u, 0, 1)[:, None]*segment
            errors.append(np.median(np.linalg.norm(offset[good], axis=1)))
            motion = dest - points
            reverse = np.linalg.norm(motion, axis=1) > 2
            for bound in (near, far):
                reverse &= ((bound-points)*motion).sum(axis=1) < -4
            opposite += int(np.mean(reverse[good]) > .5)
            measured += 1
        print(f"  {'LR'[side]} visible {visible.sum()}/{len(views)}, median coverage {np.median(coverage):.1%}, "
              f"tracked {measured}/{len(views)-1}, reversed {opposite}")
        if visible.mean() < .9 or measured < .75*(len(views)-1):
            raise ValueError("Insufficient visible window detail; do not interpret this run as stable")
        print(f"  p95 motion outside projected range: {np.percentile(errors, 95)*4:.2f} eye pixels")


def report(metadata, signals, calibration=None):
    print(f"Ticks: {len(metadata)}, missing maps: {np.count_nonzero(metadata[:, 2] == 0)}, "
          f"video ticket regressions: {np.count_nonzero(np.diff(metadata[:, 0]) < 0)}")
    for start, label in ((0, "Rotation"), (360, "Depth"), (720, "2 m")):
        cycle = metadata[start:start+360]
        ticks = np.arange(1, 360)
        # Omit startup and the much larger full-pair readbacks.
        ordinary = (ticks > 5) & (np.abs(ticks - 140) > 6) & (np.abs(ticks - 250) > 6)
        intervals = 1000 * np.diff(cycle[:, 3])[ordinary]
        print(f"{label}: {np.count_nonzero(intervals > 33)}/{len(intervals)} gaps over 33 ms, "
              f"p95 interval: {np.percentile(intervals, 95):.2f} ms")
        if calibration is not None:
            report_motion(cycle, signals[start:start+360], calibration)
            continue
        for lo, hi, motion in ((6, 89, "turn"), (95, 179, "turn + slide"), (185, 359, "slide")):
            part = slice(start + lo, start + hi)
            frames = metadata[part]
            observed = shifts(signals[part])
            valid = np.isfinite(observed)
            prefix = f"{label:8} {motion:12} {valid.sum()}/{len(valid)} steps"
            if valid.mean() < .75:
                print(prefix, "insufficient contrast")
                continue
            # Fit pixels per degree/metre for this scene, not an optical ground truth.
            drive = np.diff(frames[:, 5 if motion == "slide" else 4])[valid]
            seen = observed[valid]
            expected = drive * np.linalg.lstsq(drive[:, None], seen, rcond=None)[0][0]
            reverse = (seen * expected < 0) & (np.abs(seen) > 3) & (np.abs(expected) > 3)
            p95 = np.percentile(np.abs(seen - expected), 95)
            print(prefix, f"reverse: {reverse.sum()}, p95 residual: {p95:.2f} px, "
                  f"held video: {np.count_nonzero(np.diff(frames[:, 0]) == 0)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path)
    parser.add_argument("--export", action="store_true", help="Use FFmpeg to save the six full stereo PNGs")
    args = parser.parse_args()
    report(*read_capture(args.capture, args.export))
