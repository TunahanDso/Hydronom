# Studio development status — package 03

Branch `development/studio-integration`, started from `96a8187b` (`development/studio-viz`). For whoever continues the work. The roadmap IDs are not touched here.

| Task | State | Notes |
|---|---|---|
| STI-01 HydRust integrated SIL host | Done | Real `--sil-session` with `hydrust-host`; batch only. Interactive control is a [proposal](../../docs/architecture/roadmap-v2/SIL_SESSION_PROTOCOL_PROPOSAL.md) |
| STI-02 Session manager | Done | Several sessions, background sessions, crash-safe recording |
| STI-03 Sensor layer | Open | |
| STI-04 Actuator and force layer | Open | |
| STI-05 Twin comparison | Open | |
| STI-07 Engineering inspector | Open | |
| STI-06 Experiment comparison | Open | |
| STI-11 Replay and archive | Open | |
| STI-08 Vehicle designer | Open | |
| STI-09 World editor | Open | |
| STI-10 Rendering quality | Open | |
| STI-12 Packaging | Open | `hydrust-host` is in the package script |

## Rules of this area

- Runtime production code: only `Program.SilRoute.cs` may change here. Everything else is a proposal.
- Shared contracts (`Hydronom.Contracts`) change in commits of their own.
- `development/studio-viz` stays at `96a8187b`. The pull request of this branch has that branch as its base.
- Studio has no physics, planner, controller or predictor. A value that the Runtime did not report is shown as missing.
