# Production Findings & Confirmed Defects Observed During Resilience Verification

This report documents production defects and missing integration contracts discovered while executing the Hydronom System Resilience Lab against `main` (`503438b6`) and cross-checking read-only against `development/autonomy-integration` (`c46be3b9`). No production files were modified.

---

## BUG-01 (Confirmed Crash) — `Program.SilSession.cs:453` Throws Unhandled `ArgumentException` on `double.NaN` During GPS-Only Loss
- **File**: `src/Hydronom.Runtime/ProgramParts/Program.SilSession.cs`
- **Function / Lines**: `Program.RunSilSessionAsync(string configJsonPath)` (lines 255–275 and line 453)
- **Reproduction Command**:
  ```powershell
  dotnet verification/resilience-lab/Hydronom.ResilienceLab/bin/Release/net8.0/hydronom-resilience.dll run verification/resilience-lab/scenarios/mavera/mavera_bug01_gps_only_loss_nan_crash.json
  ```
- **Expected Behavior**: When GNSS is disabled on Mavera USV (which has no depth sensor), `CapabilityDrivenStateEstimator` produces an IMU-only confidence (`0.24 < 0.45`), `StateStore` rejects updates (`AcceptedUpdateCount == 0`), Runtime enters `ESTIMATE_UNAVAILABLE` with `0.0 N` thrust, and `--sil-session` continues writing valid JSONL trace records (emitting `null` for unavailable estimates) until clean termination.
- **Observed Behavior**: On Tick 0, Runtime safely sets `mode=ESTIMATE_UNAVAILABLE` and `Fx=0.00`, then crashes with exit code `1` at `Program.SilSession.cs:453`:
  ```text
  [SIL-SESSION FAILED] System.ArgumentException: .NET number values such as positive and negative infinity cannot be written as valid JSON.
     at System.Text.Json.JsonSerializer.Serialize[TValue](TValue value, JsonSerializerOptions options)
     at Program.RunSilSessionAsync(String configJsonPath) in src/Hydronom.Runtime/ProgramParts/Program.SilSession.cs:line 453
  ```
- **Root Cause**: `estX`, `estY`, `estZ`, `estYawDeg`, `estVx`, `estVy`, `estVz`, `estYawRateDeg` are initialized to `double.NaN` (lines 255–256) and serialized with default `JsonSerializer.Serialize(record)` without `JsonNumberHandling.AllowNamedFloatingPointLiterals` or nullable `double?`.
- **Recommended Fix**: Change uninitialized estimate trace fields in `Program.SilSession.cs` from `double` (`double.NaN`) to nullable `double?` (`null`) when `StateStore.AcceptedUpdateCount == 0`, so JSONL output remains strictly RFC 8259 compliant.

---

## BUG-02 (Confirmed on `main`, Fixed on `development/autonomy-integration`) — `MissionObservabilityGate` Rejects Thrusterless Yelkin Sailboat on Tick 1
- **File**: `src/Hydronom.Core/Control/MissionObservabilityGate.cs`
- **Function / Lines**: `EvaluateCore` (lines 170–187)
- **Reproduction Command**:
  ```powershell
  dotnet verification/resilience-lab/Hydronom.ResilienceLab/bin/Release/net8.0/hydronom-resilience.dll run verification/resilience-lab/scenarios/yelkin/yelkin_reduced_and_oscillating_wind.json
  ```
- **Expected Behavior**: Yelkin Autonomous Sailboat (`hydronom_sailboat_yelkin_2026`, wind-propelled with sail + rudder authority and 0 active thrusters) should authorize `GlobalWaypoint` navigation under valid GNSS + IMU + wind.
- **Observed Behavior on `main` (`503438b6`)**: Tick 1 immediately enters `controlMode="OBSERVABILITY_BLOCKED"` and terminates with `MissionAborted`, because `hasForwardActuation` checks `capability.PositiveSurgeAuthority > 1e-6`, which evaluates to `false` for thrusterless sail profiles.
- **Cross-Branch Verification (`development/autonomy-integration` @ `c46be3b9`)**: Commit `28ef12ab` fixes Yelkin sail observability on `development/autonomy-integration`.

---

## FINDING-03 (Missing Integration Contract) — `SimSensorFaultProfile` and `SensorFaultInjector` Are Not Wired into Production Runtime Sensors
- **Files**:
  - `src/Hydronom.Core/Simulation/Faults/SimSensorFaultProfile.cs`
  - `src/Hydronom.Simulation/Sensors/SensorFaultInjector.cs`
  - `src/Hydronom.Runtime/Sensors/Backends/Sim/SimGpsSensor.cs`, `SimImuSensor.cs`, `SimDepthSensor.cs`, `SimLidarBackend.cs`
  - `src/Hydronom.Runtime/ProgramParts/Program.RuntimeTelemetry.cs`
- **Observed Behavior**: Mid-mission scheduled GPS/IMU/Depth dropouts, intermittent loss, constant bias, drift, frozen readings, raw FIFO latency, duplicate observations, and LiDAR partial/empty/stale scans cannot be injected into `--sil-session`. Resilience Lab honestly classifies these `--sil-session` scenarios as `UNSUPPORTED` and verifies the underlying `Core`/`Simulation` classes separately under `CoreSimulationSubsystem`.
- **Recommended Fix**: Wire optional `SilSession:SensorFaults[]` config into `Program.RuntimeTelemetry.cs` delegating to `SensorFaultInjector` / `SimSensorFaultProfile`.

---

## FINDING-04 (Missing Integration Contract) — `Simulation:WindNorthMps` Ignored for Non-Sailboat Profiles & Missing 2D Wind Vector
- **File**: `src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs` (`ApplySailEnvironment`, lines 141–156)
- **Observed Behavior**: `Simulation:WindNorthMps` returns immediately when `p.Actuation.HasAnyActiveThruster` is true, and no `Simulation:WindEastMps` parameter exists for wind direction shifts.
- **Recommended Fix**: Add 2D wind vector (`WindEastMps`, `WindNorthMps`) and couple aerodynamic wind drag for non-sailboat platforms.

---

## FINDING-05 (Missing Integration Contract) — `ActuatorDynamicsModel` and `BatteryEnergyModel` Not Coupled Into `--sil-session`
- **Files**:
  - `src/Hydronom.Simulation/Actuators/ActuatorDynamicsModel.cs`
  - `src/Hydronom.Simulation/Actuators/BatteryEnergyModel.cs`
  - `src/Hydronom.Runtime/ProgramParts/Program.SilSession.cs`
- **Observed Behavior**: `--sil-session` does not wire per-thruster lag/degradation/asymmetry or battery OCV/voltage-sag into the virtual plant loop.
- **Recommended Fix**: Bind optional `ActuatorDynamicsModel` and `BatteryEnergyModel` inside `Simulation:Mode=Sim` while keeping `hydrust-host` as the sole constrained allocator.
