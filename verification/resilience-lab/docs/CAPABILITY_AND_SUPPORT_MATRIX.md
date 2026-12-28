# Production Capability & Fault Support Matrix (Hydronom V2.2)

Evaluated against `main` (`503438b6`) and cross-checked read-only against `development/autonomy-integration` (`c46be3b9`).

## Supported Faults — End-to-End Production Runtime + HydRust

| Domain | Fault Type | Execution Scope | Production Mechanism |
|---|---|---|---|
| `sensor_gps` | `static_loss` | `ProductionSilTwoProcess` | `VehicleProfile:SensorSource=Config`, `EnableGps=false` → `MissionObservabilityGate` (`OBSERVABILITY_BLOCKED`) |
| `sensor_gps` | `delayed_observation_age_bias` | `ProductionSilTwoProcess` | `ActiveDigitalTwin:ObservedAgeBiasMs` > `MaxEstimateAgeMs` → `PredictiveDecisionIntegrator` abstains |
| `sensor_imu` | `static_loss` | `ProductionSilTwoProcess` | `VehicleProfile:SensorSource=Config`, `EnableImu=false` |
| `sensor_depth` | `static_loss` | `ProductionSilTwoProcess` | `VehicleProfile:SensorSource=Config`, `EnableDepth=false` |
| `sensor_lidar` | `static_loss`, `range_noise` | `ProductionSilTwoProcess` | `EnableLidar=false` / `Runtime:TelemetrySummary:Lidar:NoiseMeters` |
| `virtual_actuator` | `actuator_unavailable` | `ProductionSilTwoProcess` | `Execution:HydRustHost:LocalVirtualArm=false` → `hydrust-host` veto & neutralization |
| `virtual_actuator` | `saturation` | `ProductionSilTwoProcess` | Real `hydrust-host` `ConstrainedAllocator` clamping & `SaturatedMask` |
| `virtual_actuator` | `reduced_efficiency`, `asymmetric_output`, `response_lag` | `ProductionSilWithLinkProxy` | Controlled local HR/2 `LinkProxy` virtual-domain (`OutputDomainCode=1`) perturbation |
| `process_link` | `link_interruption`, `link_latency`, `packet_loss`, `packet_corruption`, `missing_response`, `host_unexpected_exit`, `delayed_telemetry` | `ProductionSilWithLinkProxy` | Controlled local HR/2 `LinkProxy` wrapping real `hydrust-host` |
| `process_link` | `session_cancellation` | `ProductionSilTwoProcess` | `SilSession:AbortAtTick` → `MissionAborted` |
| `process_link` | `clean_shutdown_restart`, `unexpected_host_kill` | `ProductionLiveProcessSupervision` | Real live `Hydronom.Runtime.dll` + `hydrust-host` TCP & OS supervision |
| `energy` | `low_initial_battery`, `reduced_capacity`, `reserve_threshold_crossing`, `mission_energy_insufficiency`, `unexpected_consumption` | `ProductionSilTwoProcess` | `SilSession:InitialBatteryWh`, `MinReserveBatteryWh`, `EnableEcoCruise`, `HiddenPlant` |
| `environment` | `cross_current`, `changing_current`, `underwater_current`, `crosswind` | `ProductionSilTwoProcess` | `Simulation:CurrentEastMps`, `CurrentNorthMps`, `CurrentOscillationAmpMps` |
| `environment` | `ground_slip` | `ProductionSilTwoProcess` | `SilSession:GroundSlipStartSec`, `GroundSlipEndSec`, `GroundSlipFactor` |
| `environment` | `payload_change` | `ProductionSilTwoProcess` | `Simulation:HiddenPlant:MassScale` |
| `environment` | `reduced_wind`, `oscillating_wind` (Yelkin only) | `ProductionSilTwoProcess` | `Simulation:WindNorthMps`, `SilSession:WindOscillationAmpMps` |

## Supported in Core/Simulation Subsystem Only (Explicitly `UNSUPPORTED` in `--sil-session`)

| Domain | Fault Type | `--sil-session` Status | Subsystem Status (`CoreSimulationSubsystem`) |
|---|---|---|---|
| `sensor_gps` | `temporary_loss`, `intermittent_loss`, `stale_measurement`, `position_bias`, `delayed_observation`, `duplicate_observation` | `UNSUPPORTED` | Supported (`SensorFaultInjector` + `CDSE` + `StateAuthorityManager` + `MissionObservabilityGate`) |
| `sensor_imu` | `gyro_bias`, `accel_bias`, `increased_noise`, `frozen_reading`, `temporary_loss` | `UNSUPPORTED` | Supported (`SensorFaultInjector` + `CDSE`) |
| `sensor_depth` | `temporary_loss`, `constant_offset`, `measurement_drift`, `frozen_reading` | `UNSUPPORTED` | Supported (`SensorFaultInjector` + `CDSE`) |
| `virtual_actuator` | `reduced_efficiency`, `asymmetric_output`, `delayed_response` (native Runtime/HydRust) | `UNSUPPORTED` | Supported (`ActuatorDynamicsModel`) |
| `energy` | `voltage_sag_depletion` (native Runtime battery OCV/sag) | `UNSUPPORTED` | Supported (`BatteryEnergyModel`) |

## Unsupported in Production Runtime (`UNSUPPORTED` — Documented Contract Gaps)

| Domain | Fault Type | Reason |
|---|---|---|
| `sensor_lidar` | `empty_scan`, `partial_scan`, `stale_scan`, `missing_frames` | `SimLidarBackend` has no fault-injection hook or beam-drop mask. |
| `environment` | `wind_disturbance_non_sailboat` | `ApplySailEnvironment` only applies `Simulation:WindNorthMps` when `!HasAnyActiveThruster && HasSailAuthority`. |
| `environment` | `buoyancy_variation` | `Program.SyntheticPhysics.cs` (`IntegrateMarine`) does not integrate dynamic buoyancy error. |
| `environment` | `reduced_lateral_grip`, `variable_rolling_resistance` | Not exposed as `--sil-session` fault parameters on `main`. |
| `environment` | `wind_direction_change`, `wind_measurement_uncertainty` | Only scalar `WindNorthMps` exists (no `WindEastMps` / wind sensor model). |
