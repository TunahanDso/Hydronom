# Hydronom Studio

Cross-platform desktop workspace using .NET 8, Avalonia and the Rust/wgpu visualization engine. Current verified paths include loopback Gateway observations, isolated Mavera route execution, viewport playback, scene history and replay. Full editor, operator command, device-GPU and distribution acceptance remain open.

## Local simulation

Run these commands from the repository root.

```sh
dotnet build Hydronom.sln -c Release -warnaserror
dotnet build src/Hydronom.Studio -c Release -p:BuildViz=true
dotnet run --project src/Hydronom.Studio -c Release --no-build
```

In **Scenario & Mission**, enter a route with one waypoint per line (for example `8,1,0`) and a geofence radius of `20`. Keep the default Mavera profile. Select **Preview** and **Run local SIL**. Use Play, Pause and Step in **3D Viewport**. Save scene history from **Simulation & Replay** and open it again or export to MP4. Export needs FFmpeg with libx264.

Yerel SIL ayrı Runtime sürecini çalıştırır. Fiziksel sürücü veya motor komutu başlatmaz.

## Gateway observations

Start Gateway in a separate terminal.

```sh
dotnet run --project src/HydronomOps.Gateway -- --urls http://127.0.0.1:5186
```

Use **Overview / Ops → Monitor**. Missing or stale data is explicitly reported. Do not expose the Gateway to an untrusted network. The current Studio command history is observational, and end-to-end operator command authority remains outside the verified scope.

## Verification

[Production paths and gaps](../../docs/architecture/roadmap-v2/R3_R7_AUDIT.md) · [SIL, replay and encoder checks](../../docs/architecture/roadmap-v2/SIL_MEASUREMENTS.md)

A supported graphical desktop and wgpu-compatible adapter are required for live rendering. The recorded Linux render experiment uses a Mesa software adapter. Real GPU performance, general interactive desktop acceptance and advanced scene realism remain open.

[Back to Hydronom](../../README.md)
