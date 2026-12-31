# Hydronom Simulation Engine Package 04 — Independent Physics Audit & Parameter Provenance

Audit base commit: `44c663533402305c7f611c56434aad2d34491bf5` (`main`)
Branch: `development/simulation-engine-p04`

## 1. Eight-Profile Physical Invariant & Provenance Audit

All eight shipped vehicle profiles in `src/Hydronom.Runtime/Vehicles/Profiles/` were audited via `VehicleProfilePhysicsAuditor` against rigid-body inertia triangle inequalities, hydrostatic buoyancy/stability, hover thrust-to-weight ratios, coordinate convention hygiene, and **strict parameter provenance**.

**Honesty rule:** No parameter without a linked experimental dataset or citation is marked experimentally validated.

| Profile ID | Medium | Mass (kg) | Inertia Tri. | $\rho V / m$ | $z_B - z_G$ (m) | Added Mass | Hover TWR | Provenance | Key Audit Findings |
|---|---|---:|:---:|---:|---:|:---:|---:|---|---|
| `hydronom_usv_mavera_2026` | SurfaceWater | 16.5 | Pass | 1.056 | +0.070 | Yes | n/a | `CadOrDesignDerived` | `massSource="Cad"`, `dragSource="Assumption"` (drag/added-mass unverified experimentally) |
| `hydronom_surface_mk1` | SurfaceWater | 12.0 | Pass | 1.039 | +0.060 | Yes (X/Y) | n/a | `UnverifiedRepresentative` | Legacy tag `coordinateFrame="body_x_forward_y_right_z_up"` (left-handed tag; runtime is FLU); heave drag/added-mass zeroed |
| `hydronom_uuv_main_2026` | Underwater | 13.5 | Pass | 1.012 | +0.050 | Yes | n/a | `UnverifiedRepresentative` | Conflicting `physical.json` vs overriding `buoyancy.json`/`hydrodynamics.json` values; legacy `y_right_z_up` tag; representative mass/dimensions |
| `hydronom_mini_rov_2026` | Underwater | 2.4 | Pass | 1.005 | +0.030 | Yes | n/a | `UnverifiedRepresentative` | Legacy `y_right_z_up` tag; representative mass/dimensions; unverified drag |
| `hydronom_ugv_arazi_ref` | Ground | 45.0 | Pass | n/a | n/a | n/a | n/a | `UnverifiedRepresentative` | 4WD differential skid-steer geometry defined; tire stiffness/friction parameters lack experimental calibration citation |
| `hydronom_uav_quad_ref` | Air | 3.2 | Pass | n/a | n/a | n/a | 2.29 | `UnverifiedRepresentative` | Multirotor hover TWR healthy; aero drag parameters unverified |
| `hydronom_vtol_demirag_2026` | Air | 8.5 | Pass | n/a | n/a | n/a | 1.82 | `UnverifiedRepresentative` | Tag `aeroDataSource="wind_tunnel_bench_v1"` has no linked experimental dataset artifact in repo; treated as unverified until bench data is attached |
| `hydronom_sailboat_yelkin_2026` | SurfaceWater | 42.0 | Pass | 1.001 | +0.180 | Yes | n/a | `UnverifiedRepresentative` | Thrusterless wind-sail + keel/rudder; polar table & sail/keel coefficients are analytical estimates, not tank/wind-tunnel validated |

## 2. Verified Physics Defects Found & Fixed in Package 04

1. **VTOL SO(3) Rotational Frame Invariance Bug (`VtolAerialDynamicsModel.cs`)**:
   - *Defect*: Anisotropic fuselage parasitic drag (`0.18` X vs `0.35` Y) was computed directly on world-frame `airVelWorld` instead of body-frame velocity, causing a 2.3× fuselage drag error when flying North (`yaw = 90°`) vs East (`yaw = 0°`).
   - *Fix*: Transform airspeed to body frame via `WorldToBody`, apply body-frame drag, and transform back via `BodyToWorld`. Also aligned wing lift strictly orthogonal to airspeed in the vertical flight plane ($\vec{L} \cdot \vec{v}_{\text{air}} = 0$) and added smooth post-stall $C_L$ drop above $\alpha_{\text{stall}} = 0.28\text{ rad}$.
   - *Verification*: `P1_VtolAerial_So3DragFrameInvariance_LiftOrthogonality_PostStallDrop_AndHoverEquilibrium` verifies `< 1e-10 N` yaw invariance across `0°, 90°, 137°, -45°` and `< 1e-10 W` lift orthogonality.

2. **UGV Slope Static-Friction Discontinuity (`GroundVehicleDynamicsModel.cs`)**:
   - *Defect*: On slopes within the Coulomb static cone ($\tan\theta \le \mu$), static hold was evaluated only when `|cmdForceBody.X| < 1e-9`; applying a small uphill drive command below `m g \sin\theta` disabled static friction and caused immediate backward rollback.
   - *Fix*: Extended static friction hold continuously whenever near rest (`|vLong| < VelocitySmoothingMps`) and uphill drive is below the slope gravity component within the friction cone.
   - *Verification*: `P1_Ground_SlopeStaticHoldContinuity_FrictionCone_AndRollingResistanceLoss` proves `< 1e-3 N` net tangential force at both `0 N` and `+10 N` uphill command on a `15°` slope.

3. **Underwater Hydrostatic Depth Pressure & Optional Hull Compressibility (`MarineHydrodynamicsModel.cs`)**:
   - *Enhancement*: Added exact hydrostatic pressure $P(d) = 101.325 + \rho g d \times 10^{-3}\text{ kPa}$, optional hull volumetric compressibility $\Delta V = -V_0 \beta \rho g d$, and `ComputeWrenchDetailed` exposing decomposed forces, restoring torques, and passive drag power dissipation.

4. **Sailboat Water-Current Relative Flow, Apparent-Wind Luffing & 6-DoF Roll Torque (`SailboatDynamicsModel.cs`)**:
   - *Enhancement*: Added water-current relative surge/sway velocity for keel and rudder forces (Galilean invariance verified to `< 1e-11 N·m`), smooth apparent-wind luffing cutoff below `|AWA| = 22°`, and optional 6-DoF aerodynamic heel vs metacentric righting roll torque.

## 3. Versioned Physics & Sensor-Fault Telemetry Contracts (P2)

- `Hydronom.Contracts.SensorFaultTelemetrySnapshotV1` (`hydronom.sensor_fault_telemetry.v1`)
- `Hydronom.Contracts.PhysicsTelemetryV1` (`hydronom.physics_telemetry.v1`) with `ForceMomentBreakdownV1`, `EnergyLossBreakdownV1` (explicitly listing unmodeled loss components), and `EnvironmentStateSummaryV1`.
- Constructed cleanly via `Hydronom.Runtime.Simulation.Physics.PhysicsTelemetryBuilder` (preserving `Hydronom.Simulation`'s pure zero-Contracts dependency boundary) and exposed read-only via `Program.SilSensorFaults.cs` / `RuntimeAutonomyHost` without modifying Claude's autonomy core or `Program.SilSession.cs`.
