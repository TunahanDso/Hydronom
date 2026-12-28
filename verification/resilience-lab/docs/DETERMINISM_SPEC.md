# HYD-RL-17 — Determinism Verification & Floating-Point Tolerance Specification

## Separated Non-Deterministic Fields

The following OS/runtime provenance metadata is explicitly isolated from simulation equivalence checks so real multi-process runs can be verified reproducibly:

- `RuntimePid`, `HydRustPid` (assigned by the OS kernel per process spawn)
- `ExperimentRunId`, `RunId` (timestamped run identifier)
- `StartedUtc`, `FinishedUtc`, `WallClockUtc`, `WallShutdownSec` (wall-clock timing)

## Physically Grounded Floating-Point Tolerances

| Channel | Tolerance | Physical Rationale |
|---|---|---|
| `PositionM` & `EstimatedPositionM` | `1e-9 m` (1 nm) | Deterministic `DeterministicSimulationClock` + fixed-seed PRNG produces bit-exact IEEE-754 double trajectories on the same machine; 1 nm absorbs only cross-platform FMA rounding. |
| `VelocityMps` | `1e-9 m/s` | Same deterministic integration step (`dt = 0.05 s`). |
| `OrientationDeg` | `1e-6 deg` | Angle wrap-around (`IEEERemainder`) precision bound (sub-arcsecond). |
| `VirtualForceN` | `1e-6 N` | Binary IEEE-754 little-endian transfer across HydroLink HR/2 `MotionTargetAck`. |
| `VirtualTorqueNm` | `1e-6 Nm` | Binary IEEE-754 little-endian transfer across HydroLink HR/2 `MotionTargetAck`. |
| `EnergyWh` | `1e-9 Wh` | Per-tick accumulated `Wh` step arithmetic bound. |
| `FaultApplicationTimeSec` | `1e-6 s` | Logical simulation timestamp precision (`TickMs = 50 ms`). |

## First-Divergence Attribution Order

On every tick `k`, channels are checked in causal pipeline order so `FirstDivergenceComponent` pinpoints the origin rather than downstream consequences:
1. `SensorFusion/CDSE` (`EstimatedPosition`, `EstimatedStateAvailability`)
2. `DecisionEngine` (`SelectedDecision`: `ControlMode`, `ConsumedIntentKind`, `ConsumedIntentReason`)
3. `HydRustVirtualActuator` (`AchievedForceN`, `AchievedTorqueNm`)
4. `SimulationPhysics` (`PositionM`, `VelocityMps`, `OrientationDeg`)
5. `EnergyAccounting` (`EnergyStepWh`)
