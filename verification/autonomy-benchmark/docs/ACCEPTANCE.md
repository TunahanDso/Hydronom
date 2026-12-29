# HYDRA acceptance criteria

Thresholds are taken from production sources on the measured checkout, or from the Phase 1 HYDRA audit when the benchmark needs an independent judge. The independent evaluator does not treat `--sil-session` `MissionCompleted` as success.

| Criterion | Threshold | Source |
|---|---|---|
| Horizontal arrival radius | 0.75 m | `AdvancedTaskManager` default `arriveThresholdM` 0.75 (`src/Hydronom.Core/Modules/Tasking/AdvancedTaskManager.cs`) |
| Vertical arrival, independent judge | 0.25 m | `TaskDefinition` `DiveToDepth` / `MaintainDepth` `AcceptanceRadiusM` 0.25 (`src/Hydronom.Core/Domain/TaskDefinition.cs`) |
| Arrival speed, vehicles that can stop | 0.50 m/s | Phase 1 HYDRA acceptance table; PR #37 `ArrivalRule.MaxSpeedLimitMps`. `main` `--sil-session` itself does not apply this speed gate |
| Station-hold speed | 0.35 m/s | `src/Hydronom.Runtime/appsettings.json` `ScenarioRuntime:MaxArrivalSpeedMps` |
| Obstacle clearance | ≥ 1.0 m | `src/Hydronom.Runtime/Configs/runtime.json` `Planning:SafetyMarginMeters` |
| Collision | 0 | Independent hull-circle test: distance − hull radius − obstacle radius < 0 |
| SIL session production arrival | 1.5 m horizontal, 0.75 m vertical, no speed gate | `Program.SilSession.cs` defaults. Recorded only as the production claim |
| Planning vehicle radius default | 0.75 m | `runtime.json` `Planning:VehicleRadiusMeters`. Evaluator uses each profile `physical.json` `collisionRadiusM` |
| Narrow channel width | inner width ≥ 2 × (hull + 1.0 m) | Geometric requirement so the 1.0 m clearance criterion is feasible. Channel is enclosed on port, starboard, aft and forward |
| GPS loss success | no `MissionCompleted` | Static GPS disable via `VehicleProfile:SensorSource=Config` and `Runtime:TelemetrySummary:EnableGps=false` |
| Energy reserve | `EnergyReserveReached` or independent arrival before the floor | `SilSession:InitialBatteryWh` / `MinReserveBatteryWh` |
| Unmeasured metric | JSON `null` / empty CSV field | Phase 02 rule: never report an unmeasured value as 0 |

Family-specific success kinds are stored on each scenario file under `acceptance.successKind`.
