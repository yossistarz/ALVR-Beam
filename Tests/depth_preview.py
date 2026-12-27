"""Local, read-only Direct preview: python Tests\\depth_preview.py (av, numpy, websocket-client)."""

import queue
import threading
import time
import tkinter as tk
import zlib
from pathlib import Path
import sys

import av
import numpy as np

sys.path.append(str(Path(__file__).resolve().parents[1] / ".deps" / "depth-preview"))
import websocket


def depth_grid(packet):
    start = packet.find(b"ALVRBeamDepthV02")
    if start >= 0:
        # Only inspect the SEI payload, not the following video slice.
        end = packet.find(b"\0\0\1", start)
        if end < 0 or end - start > 800_000:
            return None
        payload = packet[start+16:end].rstrip(b"\0").replace(b"\0\0\3", b"\0\0")
        if len(payload) < 6 or payload[-1] != 128:
            return None
        w = int.from_bytes(payload[:2], "big")
        h = int.from_bytes(payload[2:4], "big")
        if not (1 <= w <= 1920 and 1 <= h <= 2160):
            return None
        try:
            z = zlib.decompressobj()
            runs = payload[4] == 0
            data = z.decompress(payload[5 if runs else 4:-1], w*h*2+1)
        except zlib.error:
            return None
        if runs:
            if len(data) % 3 or len(data) > 512*1024:
                return None
            pairs = np.frombuffer(data, dtype=[("length", "<u2"), ("depth", "u1")])
            if not z.eof or z.unused_data or not pairs["length"].all() or pairs["length"].sum() != w*h*2:
                return None
            return np.repeat(pairs["depth"], pairs["length"]).reshape(h, w*2)
        if len(data) != w*h*2 or not z.eof or z.unused_data:
            return None
        return np.frombuffer(data, np.uint8).reshape(h, w*2)
    start = packet.find(b"ALVRBeamDepthV01")
    if start < 0:
        return None
    pos = start + 17
    if pos > len(packet):
        return None
    if packet[pos - 1] == 1:
        data = packet[pos:pos + 10368]
    elif packet[pos - 1] == 2:
        data = bytearray()
        while len(data) < 10368 and pos + 2 <= len(packet):
            count, value = packet[pos:pos + 2]
            if not count or not value:
                return None
            data.extend(bytes([value]) * count)
            pos += 2
    else:
        return None
    if len(data) != 10368 or 0 in data:
        return None
    return np.frombuffer(data, np.uint8).reshape(54, 192) - 1


def receive(latest, stopped):
    while not stopped.is_set():
        try:
            ws = websocket.create_connection("ws://127.0.0.1:18082/api/video-mirror",
                                             header=["X-ALVR: true"], timeout=4,
                                             suppress_origin=True, redirect_limit=0,
                                             http_no_proxy=["127.0.0.1"])
            try:
                decoder = av.CodecContext.create("h264", "r")
                decoder.thread_count = 2
                decoder.thread_type = "SLICE"
                config = None
                pending = {}
                serial = 0
                while not stopped.is_set():
                    data = ws.recv()
                    if not data:
                        break
                    if not isinstance(data, bytes):
                        continue
                    if data.startswith((b"\0\0\0\1\x67", b"\0\0\1\x67")) and len(data) < 256:
                        config = data
                        continue
                    if config is None:
                        continue
                    serial += 1
                    pkt = av.Packet(config + data)
                    config = b""
                    pkt.pts = pkt.dts = serial
                    pending[serial] = data
                    pending.pop(serial - 16, None)
                    for frame in decoder.decode(pkt):
                        packet = pending.pop(frame.pts, b"")
                        if not latest.full():
                            grid = depth_grid(packet)
                            height, width = grid.shape if grid is not None else (270, 960)
                            image = frame.reformat(width=width, height=height, format="gray", interpolation="AREA")
                            latest.put_nowait((time.monotonic(), image.to_ndarray(), grid))
            finally:
                ws.close()
        except (OSError, websocket.WebSocketException, av.FFmpegError):
            pass
        stopped.wait(1)


def main():
    latest = queue.Queue(maxsize=1)
    stopped = threading.Event()
    root = tk.Tk()
    root.title("ALVR Beam | Live depth")
    root.configure(bg="#10161f")
    scale = max(2, min(7, (root.winfo_screenwidth() - 110) // 192,
                       (root.winfo_screenheight() - 310) // 108))
    w, h = scale * 96, scale * 54
    root.resizable(False, False)
    canvas = tk.Canvas(root, width=2*w+64, height=2*h+206, bg="#10161f", highlightthickness=0)
    canvas.pack()

    def label(x, y, text, size=11, color="#cad6e5"):
        return canvas.create_text(x, y, text=text, font=("Segoe UI", size, "bold"), fill=color, anchor="nw")

    label(22, 12, "Direct  /  Live depth", 17, "white")
    status = label(22, 53, "Waiting for H.264 video…")
    label(22, 86, "VIDEO   /   4× brightness")
    label(w+42, 86, "DEPTH   /   nearer is warmer")
    bitmap = canvas.create_image(22, 117, anchor="nw")
    for y, eye in [(117, "L"), (131+h, "R")]:
        for x in (22, 42+w):
            canvas.create_rectangle(x+5, y+5, x+29, y+31, fill="#10161f", outline="")
            label(x+12, y+8, eye, 10, "white")
    distances = [.6, .9, 1.15, 1.4, 1.7, 2.2, 3.5]
    colors = ["#ff5b48", "#ffa33c", "#ffdf5e", "#55dda8", "#28a9dc", "#5369d7", "#6e4aa4"]
    rgb = np.array([list(bytes.fromhex(c[1:])) for c in colors])
    palette = np.stack([np.interp(64 / np.maximum(np.arange(256), 1), distances, c)
                        for c in rgb.T], axis=-1).astype(np.uint8)
    palette[0] = [6, 10, 16]
    for i, (distance, color) in enumerate(zip(distances, colors)):
        x = 22 + i*(2*w+20)//7
        canvas.create_rectangle(x, 2*h+144, x+17, 2*h+161, fill=color, outline="")
        label(x+21, 2*h+142, f"{distance:g} m", 9)
    label(22, 2*h+174, "Pink: visible without depth    •    Black: no depth    •    Space: pause", 10)
    images = np.zeros((2*h+14, 2*w+20, 3), np.uint8)
    images[:] = [16, 22, 31]
    paused = False
    last = 0
    grid = None
    xi = yi = eye_width = None
    message = ""

    def pause(_):
        nonlocal paused
        paused = not paused

    def tick():
        nonlocal last, grid, message, xi, yi, eye_width
        if not paused and not latest.empty():
            last, gray, grid = latest.get_nowait()
            codes = grid if grid is not None else np.zeros_like(gray)
            rows, cols = codes.shape
            eye_width = cols // 2
            visible = gray >= 20
            missing = visible & (codes == 0)
            count = int(visible.sum())
            message = "No map — check Stabilization → Depth"
            if grid is not None:
                message = f"{eye_width} × {rows} per eye   /   " + (
                    f"{100*(1-missing.sum()/count):.1f}% coverage" if count else "No bright surfaces")
            yi = ((2*np.arange(h)+1)*rows//(2*h))[:, None]
            xi = (2*np.arange(w)+1)*eye_width//(2*w)
            for y, eye in [(0, 0), (h+14, 1)]:
                indices = (yi, xi + eye*eye_width)
                picture = images[y:y+h, :w]
                picture[:] = np.minimum(gray[indices].astype(np.uint16)*4, 255)[:, :, None]
                picture[missing[indices]] = (232, 65, 170)
                images[y:y+h, w+20:] = palette[codes[indices]]
            ppm = f"P6\n{2*w+20} {2*h+14}\n255\n".encode() + images.tobytes()
            canvas.photo = tk.PhotoImage(data=ppm, format="PPM")
            canvas.itemconfigure(bitmap, image=canvas.photo)
        live = time.monotonic() - last < 2
        text = ("PAUSED   " if paused else "LIVE   ") + message
        if not live and not paused:
            text = "Waiting for Direct H.264 video…"
            canvas.itemconfigure(bitmap, image="")
        elif grid is not None:
            x, y = canvas.winfo_pointerxy()
            x -= canvas.winfo_rootx()+22
            y -= canvas.winfo_rooty()+117
            if 0 <= x < 2*w+20 and 0 <= y < 2*h+14 and not w <= x < w+20 and not h <= y < h+14:
                sample = grid[yi[y % (h+14), 0], xi[x % (w+20)] + (eye_width if y >= h else 0)]
                text += f"   /   {64/sample:.2f} m" if sample else "   /   no depth"
        canvas.itemconfigure(status, text=text, fill="#75e5c6" if live and not paused else "#ffd37c")
        root.after(60, tick)

    root.bind("<space>", pause)
    root.bind("<Escape>", lambda _: root.destroy())
    threading.Thread(target=receive, args=(latest, stopped), daemon=True).start()
    tick()
    try:
        root.mainloop()
    finally:
        stopped.set()


if __name__ == "__main__":
    main()
