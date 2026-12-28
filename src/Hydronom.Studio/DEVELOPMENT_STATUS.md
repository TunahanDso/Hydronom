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
| STI-12 Packaging | Open | `hydrust-host` is in the package script |

## Rules of this area

- Runtime production code: only `Program.SilRoute.cs` may change here. Everything else is a proposal.
- Shared contracts (`Hydronom.Contracts`) change in commits of their own.
- `development/studio-viz` stays at `96a8187b`. The pull request of this branch has that branch as its base.
- Studio has no physics, planner, controller or predictor. A value that the Runtime did not report is shown as missing.
