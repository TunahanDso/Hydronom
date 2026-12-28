"""Run beside the paced Runtime measurement. No simulated timings or display server."""
import ctypes as c
import json
from pathlib import Path
import statistics
import sys
import time

folder = Path(sys.argv[1])
lib = c.CDLL(str(Path(sys.argv[2]).resolve()))
lib.viz_create.restype = c.c_void_p
lib.viz_create.argtypes = [c.c_uint32] * 4
lib.viz_destroy.argtypes = [c.c_void_p]
lib.viz_destroy.restype = None
lib.viz_apply_delta.argtypes = [c.c_void_p, c.c_char_p, c.c_size_t]
lib.viz_render_frame.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t]
lib.viz_abi_version.restype = c.c_uint32
if lib.viz_abi_version() != 1:
    raise ValueError("ABI mismatch")
frames = [json.loads(line) for line in (folder / "scene.ndjson").read_bytes().splitlines()]
if len(frames) < 2:
    raise ValueError("Runtime recording not ready")
ctx = lib.viz_create(1, 800, 450, 128)
if not ctx:
    raise ValueError("Cannot initialize wgpu")
pixels = c.create_string_buffer(800 * 450 * 4)
times = []
start = time.monotonic()
try:
    with (folder / "render.csv").open("x") as out:
        print("frame,elapsed_s,render_ms", file=out)
        while not (folder / "summary.json").exists():
            i = len(times)
            if time.monotonic() - start > float(sys.argv[3]):
                raise TimeoutError("Missing Runtime completion report")
            frame = frames[i % len(frames)]
            frame["sequence"] = i + 1
            frame["epoch"] = 1 + i // len(frames)
            data = json.dumps(frame, separators=(",", ":")).encode()
            tick = time.monotonic()
            if lib.viz_apply_delta(ctx, data, len(data)) or lib.viz_render_frame(ctx, pixels, len(pixels)):
                raise RuntimeError("wgpu rejected frame")
            times.append((time.monotonic() - tick) * 1000)
            print(i, tick - start, times[-1], sep=",", file=out)
            time.sleep(max(0, tick + .05 - time.monotonic()))
finally:
    lib.viz_destroy(ctx)
if len(times) < 100:
    raise RuntimeError("Insufficient concurrent samples")
q = statistics.quantiles(times, n=100, method="inclusive")
with (folder / "render.json").open("x") as out:
    json.dump(dict(frames=len(times), elapsed=time.monotonic()-start, p50=q[49], p95=q[94], p99=q[98], max=max(times)), out)
