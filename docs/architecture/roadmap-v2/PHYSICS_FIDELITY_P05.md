# Hydronom Simulation Engine Package 05 — Physical Fidelity & Digital Twin Integrity

**Branch:** `development/simulation-engine-p04` (PR #36)  
**Scope:** P0.1 (Single-Source Physics Telemetry), P0.2 (Sensor Fault & Recovery Semantics), P1.1 (8-Profile Frame/Sidecar Consistency & Parameter Provenance), P1.2 (Physical Realism Audit & Upgrades), P1.3 (SI Energy Accounting), P2.1 (11 Analytical Benchmarks + 100/50/20/10 ms Convergence), P2.2 (8-Profile Real Runtime + `hydrust-host` Production Integration).

---

## 1. Single-Source-of-Truth Physics Telemetry (P0.1)

- Eliminated duplicate physics recomputation and hardcoded zero fields (`SailWindForceWorldN`, `RestoringTorqueBodyNm`, `RollingResistanceLossW`) in `Program.SilSensorFaults.cs`.
- `VehicleState.IntegrateMarine(..., out MarineIntegrationDiagnostics)` now emits immutable step-level diagnostics capturing exact sub-step count, initial instantaneous derivative (`InitialInstantaneousForceWorldN` / `InitialInstantaneousTorqueBodyNm`), step-weighted net force & torque (`StepWeightedNetForceWorldN` / `StepWeightedNetTorqueBodyNm`), drag dissipation energy `[J]`, and external mechanical work `[J]`.
- `RigidBody6DofIntegrator.Step(...)` emits `RigidBodyStepDiagnostics` separating initial instantaneous derivative (`k1.Wrench`) from RK4 step-weighted wrench `(k1 + 2*k2 + 2*k3 + k4)/6` and individual stage wrenches `[k1, k2, k3, k4]`.
- `Program.SilReserve.cs` (`ApplySailEnvironment`, `ApplyEnvironmentalDisturbance`) and `Program.SyntheticPhysics.cs` forward exact decomposed breakdowns (`SailboatDynamicsEvaluation`, `GroundTireForceBreakdown`, `AerialFlightForceBreakdown`, `FlowDisturbanceBodyN`, `MarineIntegrationDiagnostics`) directly into `RuntimePhysicsStepDiagnostics`.
- Every force, moment, and energy channel carries an explicit `TelemetryValueKindV1` (`Measured`, `Computed`, `Estimated`, `Unavailable`, `NotApplicable`) so uncomputed or domain-inapplicable fields are never disguised as physical zeros.

---

## 2. Sensor Fault Lifecycle, FIFO Exit Policy & Overlapping Composition (P0.2)

- Separated all 9 states explicitly across `SensorFaultOutcomeKindV1`, `SensorFaultRuleLifecycleV1`, and `DownstreamRecoveryObservationV1`:
  - **Adapter-provable:** `FaultRequested`, `FaultApplied`, `MeasurementSuppressed`, `MeasurementDelayed`, `MeasurementDiscarded`, `NormalSampleDelivered`, `SensorDataRestored`.
  - **Downstream observer contract (`ISensorFaultDownstreamRecoveryObserver`):** `EstimatorRecoveryObserved` and `MissionRecoveryObserved` (NEVER asserted by the sensor adapter itself; Claude's decision layer untouched).
- Added explicit `LatencyQueueExitPolicy`:
  - `DiscardPendingOnFaultEnd` (default): explicitly records every pending FIFO entry as `MeasurementDiscarded` with exact count and reason (`LATENCY_WINDOW_ENDED_PENDING_FIFO_DISCARDED` / `EXPIRED_FIFO_DISCARDED`) before resuming fresh live delivery.
  - `DrainPendingOnFaultEnd`: drains buffered delayed entries in strict chronological FIFO order (`Phase = PostFaultDrain`), explicitly accounting for superseded live ticks (`LIVE_SAMPLE_SUPERSEDED_DURING_FIFO_DRAIN`), and declares `SensorDataRestored` only after the queue empties and a fresh live sample is delivered.
- Overlapping simultaneous rules on the same sensor compose deterministically via explicit precedence (`CompositionPrecedence`, tie-broken by `FaultId`), proven order-independent in `ScheduledSensorFaultInjectionTests`.

---

## 3. Vehicle Profile Consistency & Structured Parameter Provenance (P1.1)

- Corrected all 3 legacy left-handed (`body_x_forward_y_right_z_up`) profiles to right-handed FLU (`body_x_forward_y_left_z_up`, `+X` forward, `+Y` left, `+Z` up) **including physical geometry reflection (`y -> -y`) on actuator positions and canted directions**:
  - `hydronom_uuv_main_2026`: `thruster_surge_left` `y: -0.18 -> +0.18`, `thruster_surge_right` `y: +0.18 -> -0.18`; `physical.json` reconciled with sidecar `buoyancy.json` (`displacedVolumeM3 = 0.0137`) and `hydrodynamics.json` (`linearDrag = (8, 12, 14)`, `addedMass = (2, 3, 3.5)`); `control.json` `bodyFrame` aligned.
  - `hydronom_mini_rov_2026`: `mini_surge_left` `y: -0.075 -> +0.075`, `dir.y: -0.70710678 -> +0.70710678`; `mini_surge_right` `y: +0.075 -> -0.075`, `dir.y: +0.70710678 -> -0.70710678`.
  - `hydronom_surface_mk1`: `surface_left_prop` `y: -0.18 -> +0.18`, `surface_right_prop` `y: +0.18 -> -0.18`.
  - All centerline sensors (`y = 0`, `rotationDeg = (0,0,0)`), CoM/CoB (`y = 0`), diagonal inertia, and drag magnitudes remain physically exact under reflection.
- `VehicleProfilePhysicsAuditor` now enforces FLU thruster geometry sign checks and emits per-parameter `PhysicalParameterMetadata` (`Name`, `Value`, `Unit`, `Source`, `EvidenceReference`, `Confidence`, `RelativeUncertainty`, `ValidationStatus`). **0 of 8 shipped profiles are marked experimentally validated** because no linked experimental dataset exists yet.

---

## 4. Physical Realism Production Audit Matrix (P1.2)

| Domain | Feature | Status | Production / Simulation Model & Missing Parameters |
|---|---|---|---|
| **Marine / UUV** | Hydrostatic restoring moments | **SimulationModelVerified** | `MarineHydrodynamicsModel` (`(r_CoB - r_CoM) x F_buoy`). Runtime synthetic path uses planar projection for USV; UUV uses 6-DoF RK2. |
| **Marine / UUV** | Wave-induced forces (Airy) | **SimulationModelVerified** | `OceanEnvironmentField` (`WaveComponent` $\eta(x,y,t)$ + orbital velocity) + `MarineHydrodynamicsModel`. Runtime uses calm water unless wave config added. |
| **Marine / UUV** | Added mass (Kirchhoff/Fossen) | **SimulationModelVerified** | `RigidBody6DofIntegrator` (anisotropic $M_a$ + Munk moment). Not yet wired into Runtime `VehicleState.IntegrateMarine` (marked explicit gap). |
| **Marine / UUV** | Nonlinear damping & relative flow | **ProductionWired** | Runtime `IntegrateMarine` (RK2) + `ApplyEnvironmentalDisturbance` (water current) + `MarineHydrodynamicsModel`. |
| **Marine / UUV** | Partial submersion & depth pressure | **ProductionWired** | `MarineHydrodynamicsModel` + `PhysicsTelemetryV1` ($P(d)=101.325+\rho gd\cdot 10^{-3}\text{ kPa}$). |
| **Marine / UUV** | Thruster lag & ESC efficiency | **SimulationModelVerified** | `ActuatorDynamicsModel` (1st-order $\tau$, asymmetric saturation, ESC $\eta$, voltage sag). Missing per-thruster measured $\tau$ in profiles. |
| **Aerial / VTOL** | Relative airspeed, lift/drag, stall | **SimulationModelVerified** | `VtolAerialDynamicsModel` (SO(3) body fuselage drag, $\vec{L}\perp\vec{v}_{\text{air}}$, post-stall drop above `0.28 rad`). Runtime hover path uses `AerialFlightPhysics`. |
| **Aerial / VTOL** | VTOL transition, IGE, rotor lag | **SimulationModelVerified** | `VtolAerialDynamicsModel` (Cheeseman-Bennett ground effect, 1st-order rotor lag, airspeed-blended transition). Transition aero dataset still **Experimental/Unverified**. |
| **Ground / UGV** | Tire slip, traction cone, rolling resistance | **ProductionWired** | Runtime `GroundTirePhysics.ComputeDetailed` + `GroundVehicleDynamicsModel` (Coulomb cone, slope equilibrium, `Asphalt`/`WetAsphalt`/`CompactedDirt`/`Gravel`/`Mud`/`Ice`). |
| **Ground / UGV** | Braking & regenerative dynamics | **SimulationModelVerified** | `GroundVehicleDynamicsModel` + `PhysicalEnergyAccountingModel` (regenerative efficiency optional; profiles lack drivetrain regen specs). |
| **Sail** | Apparent wind, polar, no-go, rudder, heel, leeway | **ProductionWired** | Runtime `ApplySailEnvironment` directly invokes `SailboatDynamicsModel.ComputeWrench` (water-current relative rudder/keel, 22° AWA luffing, leeway angle, heel/righting torque). |

---

## 5. Independent Physics Verification Summary (P2.1 & P2.2)

- **11 Canonical Benchmarks (`IndependentPhysicsVerificationP05Tests`):**
  1. Free fall ($|z - z_{\text{exact}}| < 10^{-10}\text{ m}$, $|\Delta(K+U)| < 10^{-9}\text{ J}$)
  2. Constant force acceleration ($< 10^{-10}\text{ m}$)
  3. Constant torque angular acceleration ($< 10^{-10}\text{ rad/s}$)
  4. Terminal velocity (linear + quadratic drag root $< 10^{-5}\text{ m/s}$)
  5. Neutral buoyancy equilibrium ($< 10^{-10}\text{ m}$ over 5 s)
  6. Static slope equilibrium (holds at $15^\circ$ with $\mu=0.75$; slides at $45^\circ$ with $\mu=0.50$)
  7. Ambient current drift (converges within $< 0.01\text{ m/s}$)
  8. Sailboat zero-wind / no-go drag / beam-reach speed, leeway & heel
  9. Work-energy theorem ($\Delta K + E_{\text{drag}} = W_{\text{act}}$ relative residual $< 10^{-3}$) & SI `J`/`W`/`Wh` energy accounting (`PhysicalEnergyAccountingModel`)
  10. Multi-timestep convergence (`100 ms -> 50 ms -> 20 ms -> 10 ms`):
      - RK4 errors: `3.373e-5 -> 7.183e-6 -> 2.280e-7 -> 1.456e-8` (observed order **3.97**, theoretical $O(\Delta t^4)$)
      - Adaptive RK2 errors: `6.003e-4 -> 5.801e-4 -> 3.624e-4 -> 1.647e-4` (monotonic convergence)
  11. SO(3) rotation invariance ($< 10^{-9}\text{ m}$ trajectory error under arbitrary yaw rotation)
- **8-Profile Real Runtime + Real `hydrust-host` Verification (`EightProfileProductionPhysicsIntegrationTests`):**
  - All 8 shipped profiles execute cleanly through `RuntimeAutonomyHost` + separate OS `hydrust-host` process, reporting exact production physics model identity, integrator-matched forces/torques, truthful `TelemetryValueKindV1`, and bit-exact external JSON round-trip.
  - Cross-path consistency verified between real `--sil-session` (`SilRouteSession`) and `RuntimeAutonomyHost`.
