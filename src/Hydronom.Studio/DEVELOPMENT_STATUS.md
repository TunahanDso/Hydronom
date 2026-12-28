# Studio development status — package 03

Branch `development/studio-integration`, started from `96a8187b` (`development/studio-viz`). For whoever continues the work. The roadmap IDs are not touched here.

| Task | State | Notes |
|---|---|---|
| STI-01 HydRust integrated SIL host | Done | Real `--sil-session` with `hydrust-host`; batch only. Interactive control is a [proposal](../../docs/architecture/roadmap-v2/SIL_SESSION_PROTOCOL_PROPOSAL.md) |
| STI-02 Session manager | Done | Several sessions, background sessions, crash-safe recording |
| STI-03 Sensor layer | Partial | Health, age, mounting axes and declared volumes are real. Measured values are `PENDING_RUNTIME_DATA`; drawing them works with the Runtime change of the [proposal](../../docs/architecture/roadmap-v2/SIL_SENSOR_MEASUREMENT_PROPOSAL.md) |
| STI-04 Actuator and force layer | Partial | Thrust, saturation, health, requested and achieved wrench, residual, wind, current. The Runtime reports no wheel contact, slip, sail or aerodynamic force |
| STI-05 Twin comparison | Partial | Truth, estimate, twin, errors, age. Forecasts are compared at their target time; no Runtime mode reports one yet |
| STI-07 Engineering inspector | Partial | The whole chain of one tick with its revisions. Rejected candidates are not reported by the Runtime |
| STI-06 Experiment comparison | Done | Studio recordings and `telemetry_runs_v1.json` of the laboratory in one view, four alignments with their limits, matched check. No statistics: they stay in the laboratory |
| STI-11 Replay and archive | Partial | `hydronom.run_archive.v1` is written and read, marks, bookmarks, range export, damaged records. Frames of an archive are found through its index, but a run for replay is still held in memory (30 simulated minutes: 1.7 s, 94 MB). Archives with another payload than SIL observations show no vehicle |
| STI-08 Vehicle designer | Partial | Component tree, move and turn handles (vehicle or part axes, snapping), measuring on the surface, scale from a known length, fields that read other units, mass checks. Missing: check with third-party GLB models (none downloaded), products of inertia (not in the profile schema) |
| STI-09 World editor | Done | Selection of several things, groups, layers, grid, align, distribute, clipboard, measuring, scenario check, arrival tolerance per waypoint in `--sil-route`. The integrated session has one arrival radius for the whole mission |
| STI-10 Rendering quality | Done | State and measurements in [RENDERING.md](RENDERING.md). One adapter measured; during a run 72 of 144 display refreshes get a frame |
| STI-12 Packaging | Done | 130 third-party components, each with its licence text; the script stops when one is missing. Tried without .NET on the PATH, in a folder with spaces and Turkish letters, in both languages, without Vulkan (falls back to Direct3D 12), without the renderer, hydrust-host or FFmpeg, with a damaged project and after a kill during a run. Not tried on a second computer or without any GPU |

## Rules of this area

- Runtime production code: only `Program.SilRoute.cs` may change here. Everything else is a proposal.
- Shared contracts (`Hydronom.Contracts`) change in commits of their own.
- `development/studio-viz` stays at `96a8187b`. The pull request of this branch has that branch as its base.
- Studio has no physics, planner, controller or predictor. A value that the Runtime did not report is shown as missing.

## Missions of the vehicles

`--sil-route`, up to 150 simulated seconds, 2026-12-29. "Merged" is this branch together with `development/autonomy-integration` at `2a4a3af4`, in a temporary worktree. The merge had no conflicts. All .NET tests passed there except the tolerance test, which expected the old arrival rule; it now accepts both and passes on both trees. The Rust tests were not run there.

| Vehicle | Mission | This branch | Merged |
|---|---|---|---|
| Mavera USV 2026 | 3 waypoints | done at 41.4 s | done at 42.2 s |
| Surface MK1 | 3 waypoints | done at 41.5 s | done at 42.2 s |
| Yelkin sailboat | 3 waypoints, wind 5 m/s | drifts past the first point, gate refuses | not done, gate accepts |
| ARAZİ UGV | 3 waypoints | circles around the second point | done at 29.8 s |
| UUV Main | depths −5, −2 (3 s hold), 0 m | done at 13.1 s | done at 14.6 s |
| UUV Main | one point at depth 3 m | refused by the gate | refused by the gate |
| Mini ROV | depths −3, 0 m | done at 5.8 s | done at 7.2 s |
| Quadrotor reference | heights 5, 2 m | refused by the gate | refused by the gate |
| Demirağ VTOL | heights 5, 2 m | reported done at 1.9 s while still climbing at 4.2 m/s, so **not a valid result** | done at 3.6 s |

The VTOL result comes from the arrival radius of the task manager, which grew with speed also for a last point. The other branch corrects that.

## Next

- After the merge: `DescribeProfile` in `Program.SilRoute.cs` should ask `PlatformCapabilityEvaluator`, so that gate and report share one rule.
- Measured sensor values need the `LastSamples` change of the sensor proposal in the Runtime.
- Third-party GLB models have not been tried; none was downloaded.
