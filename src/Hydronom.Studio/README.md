# Hydronom Studio

Cross-platform desktop workspace using .NET 8, Avalonia and the Rust/wgpu visualization engine. Current verified paths include loopback Gateway observations, isolated Mavera route execution, viewport playback, scene history and replay. Full editor, operator command, device-GPU and distribution acceptance remain open.

## Local simulation

Run these commands from the repository root.

```sh
dotnet build Hydronom.sln -c Release -warnaserror
dotnet build src/Hydronom.Studio -c Release -p:BuildViz=true
dotnet run --project src/Hydronom.Studio -c Release --no-build
```

1. On **Start**, choose **Open the MAVERA sample**, another vehicle or a `.hydronom.json` project.
2. Edit waypoints, obstacles and the geofence under **Mission**, or turn on **Edit route** and click or drag in the 3D view. Set current, wind, seed and twin mode under **Environment**. Waves, visibility and sun change the picture only.
3. **F5** starts or resumes, **F6** pauses, **F10** advances one 50 ms tick, **Shift+F5** stops, **F11** fills the screen.
4. Charts, live values, the digital twin state and the mission result are read from Runtime samples. Every finished run is saved under `Documents/Hydronom Studio/Recordings` and can be replayed, or exported as CSV or MP4. MP4 needs FFmpeg with libx264.

The interface is available in English and Turkish (`Hydronom.Studio.Client/Localization`). Colours live in `Theme/Tokens.axaml`. `HYDRONOM_STUDIO_HOME` moves projects, recordings and preferences to another folder.

Yerel SIL ayrı Runtime sürecini çalıştırır. Fiziksel sürücü veya motor komutu başlatmaz. 3B görünüm yalnız çizim için iki kayıtlı örnek arasında ara değer üretir; kayıtlar değişmez.

## Gateway observations

Start Gateway in a separate terminal.

```sh
dotnet run --project src/HydronomOps.Gateway -- --urls http://127.0.0.1:5186
```

Use **Operations → Monitor**. Missing or stale data is explicitly reported. Do not expose the Gateway to an untrusted network. The current Studio command history is observational, and end-to-end operator command authority remains outside the verified scope.

## Verification

[Production paths and gaps](../../docs/architecture/roadmap-v2/R3_R7_AUDIT.md) · [SIL, replay and encoder checks](../../docs/architecture/roadmap-v2/SIL_MEASUREMENTS.md)

A supported graphical desktop and wgpu-compatible adapter are required for live rendering. The recorded Linux render experiment uses a Mesa software adapter. The desktop application has been exercised on Windows with an RTX 3050 Ti (Vulkan). Other GPUs and desktops remain open.

[Back to Hydronom](../../README.md)
