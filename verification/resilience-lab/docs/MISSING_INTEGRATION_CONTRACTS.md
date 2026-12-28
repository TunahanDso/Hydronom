# Missing Production Integration Contracts

Per Hydronom V2.2 System Resilience Lab scope boundaries, production source files outside `verification/resilience-lab/` are NOT modified by this module. Instead, each missing production contract required for full two-process `--sil-session` resilience testing is documented here so the Runtime/Simulation owners can wire them cleanly.

## GAP-01 — Sensor Fault Injection Wiring into `Hydronom.Runtime` Sim Backends
- **Existing unused/unwired production types**:
  - `src/Hydronom.Core/Simulation/Faults/SimSensorFaultProfile.cs`
  - `src/Hydronom.Simulation/Sensors/SensorFaultInjector.cs`
- **Gap**: `SimGpsSensor`, `SimImuSensor`, `SimDepthSensor`, and `SimLidarBackend` (`src/Hydronom.Runtime/Sensors/Backends/Sim/`) and `Program.RuntimeTelemetry.cs` do not accept `SimSensorFaultProfile` or `ScheduledSensorFault` rules from `IConfiguration`.
- **Impact**: Mid-mission scheduled GPS/IMU/Depth dropouts, intermittent loss, constant bias, drift, frozen readings, raw FIFO latency, duplicate samples, and LiDAR empty/partial/stale scans cannot be injected into `--sil-session`.
- **Proposed Contract**: Add `SilSession:SensorFaults[]` (referencing `SensorId`, `FaultKind`, `StartTimeSec`, `EndTimeSec`, `ConstantBias`, `WhiteNoiseStdDev`, `RandomWalkStdDev`, `LatencySec`, `DropProbability`, `ForceStale`) to `Program.RuntimeTelemetry.cs` and delegate sampling through `SensorFaultInjector` / `SimSensorFaultProfile`.

## GAP-02 — Virtual Actuator Dynamics & Fault Wiring into `Hydronom.Runtime` / `hydrust-host`
- **Existing unwired production types**:
  - `src/Hydronom.Simulation/Actuators/ActuatorDynamicsModel.cs`
  - `src/Hydronom.Simulation/Actuators/BatteryEnergyModel.cs`
- **Gap**: Neither `RuntimeHostEngine` nor `hydrust-host` wires `ActuatorDynamicsModel` (per-channel `TotalLoss`, `DegradedEfficiency`, `StuckAtCommand`, 1st-order `TimeConstantSec` lag) or `BatteryEnergyModel` (voltage sag, internal resistance) into the `--sil-session` virtual plant loop.
- **Proposed Contract**: Add `SilSession:VirtualActuatorFaults[]` and optional `SilSession:BatteryModel` config sections to `Program.SilSession.cs` applied strictly in `Simulation:Mode=Sim` post-HR/2 virtual plant response.

## GAP-03 — Non-Sailboat Wind Disturbance & 2D Wind Vector
- **Location**: `src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs` (`ApplySailEnvironment`, lines 143–153).
- **Gap**: `Simulation:WindNorthMps` is only evaluated when `!HasAnyActiveThruster && HasSailAuthority && HasRudderAuthority` (Yelkin only), and no `Simulation:WindEastMps` exists for wind direction shifts.
- **Proposed Contract**: Support `Simulation:WindEastMps` + `Simulation:WindNorthMps` with time-varying heading rotation for Yelkin and aerodynamic drag coupling for surface/aerial vehicles.

## GAP-04 — Dynamic Buoyancy & UGV Lateral Grip / Rolling Resistance
- **Location**: `src/Hydronom.Runtime/ProgramParts/Program.SyntheticPhysics.cs` and `Program.SilSession.cs`.
- **Gap**: `IntegrateMarine` does not expose dynamic buoyancy offset (`neutralBuoyancyErrorKg`) for Derun UUV, and `SilSession` on `main` does not expose separate lateral tire grip or variable rolling resistance schedules for ARAZİ UGV.
- **Proposed Contract**: Add `SilSession:BuoyancyOffsetN`, `SilSession:LateralGripScale`, and `SilSession:RollingResistanceScale` overrides in `Program.SilSession.cs`.

## GAP-05 — `Program.SilSession.cs` Omits `LastSilProposal.DecisionExplanation` & `UsedClassicReferenceFallback`
- **Location**: `src/Hydronom.Runtime/ProgramParts/Program.SilSession.cs` (lines 411–415) and `src/Hydronom.Runtime/DigitalTwin/HybridAiPhysicsAndPredictiveDecision.cs` (lines 189–193).
- **Gap**: `PredictiveDecisionIntegrator.SelectHighLevelTarget` populates `DecisionExplanation` (`"Stale observation age ... > ...; fell back cleanly."`) and `UsedClassicReferenceFallback = true` on stale observation rejection, leaving `FirstDivergentPredictionReason = null`. `Program.SilSession.cs` only emits `silProposalReason = proposal?.FirstDivergentPredictionReason ?? "NONE"`, omitting `DecisionExplanation`.
- **Impact**: Pure `--sil-session` JSONL traces cannot independently distinguish stale-age rejection from other reference fallbacks, so HYD-RL-13 classifies pure `--sil-session` `delayed_observation_age_bias` as `INCONCLUSIVE`. Resilience Lab captures exact `DecisionExplanation` via `RuntimeAutonomyHost` + external `hydrust-host` (`ProductionHostWithHydRust`).
- **Proposed Contract**: Emit `silProposalExplanation = proposal?.DecisionExplanation ?? "NONE"` and `silProposalUsedReferenceFallback = proposal?.UsedClassicReferenceFallback ?? false` in `Program.SilSession.cs`.

