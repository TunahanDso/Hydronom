# Rendering and its frame times

What the renderer does, and what it costs. Everything here only changes the picture. Waves, sky, fog, light and shadows never reach the Runtime.

## Picture

| Part | State |
|---|---|
| Depth | Reversed 32-bit float depth, near plane 2 % of the camera distance, far plane 4 km |
| Anti-aliasing | 4× multisampling, lines have a constant width in pixels |
| Light and materials | One sun, sky light, gloss per vertex, tone mapping. Textures and materials of an imported GLB beyond its colours are reported, not drawn |
| Shadows | Two maps of 1536²: one around the vehicle, one of 16 to 256 m around what the camera looks at |
| Water | Visual waves, reflection of the sky, sun glitter, view from below with the critical angle |
| Under water, haze | Colour loss with distance and depth, visibility setting |
| Objects out of view | Left out by their bounding sphere, for the camera and for each shadow map |
| Levels of detail | None. 200 objects cost about 0.5 ms at 1920×1080, so they would only add seams. The water and ground grid is dense near the vehicle and coarse far away |
| Picking | Ray against the real triangles of the vehicle body, on the CPU |
| GPU resources | One device for all viewports, buffers for the last three picture sizes, a new device after a loss |

## Frame times

Measured on 2026-12-29 with an NVIDIA GeForce RTX 3050 Ti Laptop GPU over Vulkan. A frame includes the readback to the CPU. Other adapters were not measured.

### Renderer alone

`cargo run --release -p hydronom-viz-core --example frame_times`, 1.5 s per row.

| Picture | Load | Frames | p50 ms | p95 ms | p99 ms | Over 16.7 ms | Video memory MiB |
|---|---|---|---|---|---|---|---|
| 1366×768 | mission, 4 objects | 543 | 1.58 | 2.17 | 2.45 | 0 | 61 |
| 1366×768 | all layers | 784 | 1.77 | 2.46 | 2.76 | 0 | 61 |
| 1366×768 | 200 objects | 748 | 1.89 | 2.45 | 2.86 | 0 | 61 |
| 1366×768 | trail of 4096 points | 799 | 1.73 | 2.47 | 2.82 | 0 | 61 |
| 1366×768 | two views, half each | 715 | 1.92 | 2.76 | 3.33 | 0 | 81 |
| 1920×1080 | mission, 4 objects | 448 | 3.09 | 4.49 | 5.38 | 0 | 99 |
| 1920×1080 | all layers | 425 | 3.33 | 4.24 | 4.65 | 0 | 99 |
| 1920×1080 | 200 objects | 394 | 3.64 | 4.60 | 5.18 | 0 | 99 |
| 1920×1080 | trail of 4096 points | 407 | 3.52 | 4.56 | 5.28 | 0 | 99 |
| 1920×1080 | two views, half each | 453 | 3.09 | 3.90 | 4.24 | 0 | 119 |
| 2560×1440 | mission, 4 objects | 271 | 5.21 | 6.06 | 7.10 | 0 | 160 |
| 2560×1440 | all layers | 279 | 5.13 | 6.02 | 6.98 | 0 | 160 |
| 2560×1440 | 200 objects | 242 | 5.84 | 6.99 | 7.30 | 0 | 160 |
| 2560×1440 | trail of 4096 points | 277 | 5.14 | 6.18 | 6.99 | 0 | 160 |
| 2560×1440 | two views, half each | 252 | 5.65 | 6.81 | 7.27 | 0 | 180 |

Two viewports of different sizes used to rebuild their GPU buffers in every frame. The same two rows before that fix: p50 3.38 and p95 6.37 ms at 1920×1080, p50 7.79 and p95 9.40 ms at 2560×1440.

### In the running application

From **Tools ▸ Write frame times to the console**, on a 144 Hz display, 1200 frames, Release build. "Late" counts frames that came late because the renderer was still busy.

| Situation | Picture | Rendering p50 / p95 / p99 ms | Between frames p50 / p95 / p99 ms | Late |
|---|---|---|---|---|
| Project open, no run | 1036×520 | 2.2 / 2.9 / 3.5 | 7.2 / 14.4 / 15.2 | 1 |
| Live run, force and sensor layers | 1356×600 | 3.2 / 5.1 / 6.6 | 13.9 / 17.4 / 23.0 | 0 |
| Live run, two viewports | 678×600 and 674×600 | 2.5 / 5.1 / 6.4 and 4.1 / 5.7 / 7.6 | 14.0 / 18.3 / 22.9 | 0 |
| Replay of a 30-minute recording | 1356×600 | 3.3 / 5.2 / 6.7 | 13.9 / 16.8 / 20.6 | 2 |

The 30-minute replay in full screen (1920×1078) ran at 72 frames per second with about 5 ms of rendering; its percentiles were not recorded. During a run or replay the application shows a frame at every second display refresh although the renderer has time left.
