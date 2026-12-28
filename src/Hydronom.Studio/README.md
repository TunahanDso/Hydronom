# Hydronom Studio

Cross-platform desktop workspace using .NET 8, Avalonia and the Rust/wgpu visualization engine. It designs vehicles and worlds, runs missions in the real Runtime as an isolated local simulation, compares truth, estimate and digital twin, and replays, measures and exports the recordings. Operator commands to a real vehicle are outside its verified scope.

## Local simulation

Run these commands from the repository root.

```sh
dotnet build Hydronom.sln -c Release -warnaserror
dotnet build src/Hydronom.Studio -c Release -p:BuildViz=true
dotnet run --project src/Hydronom.Studio -c Release --no-build
```

1. On **Start**, choose **Open the MAVERA sample**, another vehicle or a `.hydronom.json` project.
2. Edit waypoints, obstacles and the geofence under **Mission**, or turn on **Edit world**, choose a tool and click or drag in the 3D view. Buoys, obstacles and no-go zones reach the Runtime as circles; gates, zones and mission objects only change the picture and the evaluation of Studio. Set current, wind, seed and twin mode under **Environment**. Waves, visibility and sun change the picture only.
3. **F5** starts or resumes, **F6** pauses, **F10** advances one 50 ms tick, **Shift+F5** stops, **F11** fills the screen.
4. Charts, live values, the digital twin state and the mission result are read from Runtime samples. Every finished run is saved under `Documents/Hydronom Studio/Recordings` and can be replayed, or exported as CSV, PNG or MP4.
5. **Digital twin** switches truth, estimate, twin, uncertainty and paths one by one. A layer that the Runtime did not report is marked unavailable. The Runtime reports the twin only at the present time, so the forecast layer is always unavailable today.
6. Keys **1** to **9** choose a camera. **Second view** shows the same scene with another camera.

The interface is available in English and Turkish (`Hydronom.Studio.Client/Localization`). Colours live in `Theme/Tokens.axaml`. `HYDRONOM_STUDIO_HOME` moves projects, recordings and preferences to another folder.

Yerel SIL ayrı Runtime sürecini çalıştırır. Fiziksel sürücü veya motor komutu başlatmaz. 3B görünüm yalnız çizim için iki kayıtlı örnek arasında ara değer üretir; kayıtlar değişmez.

## Two simulation modes

| | Standalone SIL | HydRust integrated SIL |
|---|---|---|
| Runtime entry | `--sil-route` | `--sil-session` |
| Processes | Runtime | Runtime and a separate `hydrust-host`, connected over HydroLink HR/2 |
| Pause, single step, speed | Yes | No. The Runtime computes the mission as a batch; Studio follows it and replays it |
| A point counts as reached | Capture radius of the task manager | Within 1.5 m, or 0.75 m vertically, of the true position |
| Holds | At every point | Only at the last point, at most 120 s |
| Not reported | — | Roll and pitch, angular velocity, active waypoint, single actuators, twin state, gate, saturation |

**Sessions** lists what this Studio started, with identity, times and the reason for the end. **Continue in background** frees the workspace while a session goes on. For an integrated session the panel checks the output of the Runtime: both process numbers, commands run by HydRust, and zero truth reads, C# allocator calls and physical outputs. A value that is not in the output counts as missing, never as zero.

Studio looks for `hydrust-host` in `HYDRONOM_HYDRUST_HOST`, beside the Runtime, and in `hydrust/target` of a checkout. Build it with `cargo build --release --locked -p hydrust-host` in the `hydrust` folder.

A recording is written while the session runs, in a folder that ends in `.partial`. After a crash of Studio the next start closes it and keeps every complete sample. `run.json` has the SHA-256 of the samples, and Studio warns when they were changed.

## What each vehicle family can do

Measured on 28 December 2026 with the starter mission of each vehicle and seed 1337. A picture of a vehicle is not a claim that its mission works.

| Vehicle | Picture | Mission in the Runtime |
|---|---|---|
| Mavera USV | Hull, thrusters, wake, sea | Completed: 4 waypoints in 63.7 s |
| Surface MK1 USV | Hull, thrusters, sea | Completed: 4 waypoints in 61.9 s |
| Derun UUV | Frame, thrusters, seabed | Depth steps completed in 21.5 s. X, Y, Z waypoints are refused: no horizontal position |
| Mini ROV | Frame, thrusters, seabed | Depth steps completed in 23.9 s |
| Arazi UGV | Chassis, wheels, terrain | Not completed: accepted, reaches the first waypoint, then circles the second |
| Demirağ VTOL | Airframe, rotors, terrain | Not completed: accepted, but climbs without a limit (884 m after 120 s) |
| Quadrotor | Airframe, rotors, terrain | Refused: no heading capability |
| Yelkin sailboat | Hull, sail, rudder, sea | Refused: no horizontal position. It drifts with the wind |

Propellers, rudders, wheels and sails move only when a sample reports them.

## Video

The **Video** panel draws a recording again with the camera and layers of the simulation view, at 30 or 60 frames per second and up to 3840 × 2160. MP4 needs an FFmpeg that you choose in the panel, in `HYDRONOM_FFMPEG`, beside Studio or in `PATH`. libx264, OpenH264 and Media Foundation give H.264; an FFmpeg without them gives MPEG-4 Part 2, and the panel names the codec. A file gets its final name only after every frame was decoded again.

## Windows package

```powershell
./scripts/package-studio.ps1 -Zip
```

This writes `publish/HydronomStudio-win-x64` with Studio, Runtime, renderer, video worker, vehicle packages, sample projects, licences and checksums. It needs neither .NET nor Rust on the other computer. The package is not signed, so Windows may warn at the first start. FFmpeg is not included.

## Laboratory reports

**Experiments → Lab report** reads an `analysis.json` with the schema `hydronom.lab.v1`. Studio shows the verdicts of the report and calculates none.

## Gateway observations

Start Gateway in a separate terminal.

```sh
dotnet run --project src/HydronomOps.Gateway -- --urls http://127.0.0.1:5186
```

Use **Operations → Monitor**. Missing or stale data is explicitly reported. Do not expose the Gateway to an untrusted network. The current Studio command history is observational, and end-to-end operator command authority remains outside the verified scope.

## Verification

[Production paths and gaps](../../docs/architecture/roadmap-v2/R3_R7_AUDIT.md) · [SIL, replay and encoder checks](../../docs/architecture/roadmap-v2/SIL_MEASUREMENTS.md)

A supported graphical desktop and wgpu-compatible adapter are required for live rendering. The recorded Linux render experiment uses a Mesa software adapter. The desktop application has been exercised on Windows with an RTX 3050 Ti (Vulkan): one view at 1920 × 1078 pixels ran at 71 to 72 frames per second, two views in a 1900 × 1040 window at 86 to 111 each. Other GPUs and desktops remain open.

[Back to Hydronom](../../README.md)
