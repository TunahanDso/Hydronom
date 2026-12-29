# Hydronom Simulation Engine Package 06 — Dynamic Environment & Scenario Engine

**Branch:** `development/environment-engine-p06` (based on frozen `development/simulation-engine-p04` @ `bb94d40c`)  
**Target PR Base:** `development/simulation-engine-p04` (**NOT merged to `main`**)

---

## 1. P0 Audit — Extending Existing Infrastructure Without Parallel Systems

| Existing Asset | Location | Package 06 Action |
|---|---|---|
| `OceanEnvironmentField` & `WaveComponent` | `src/Hydronom.Simulation/Environment/OceanEnvironmentField.cs` | Extended in-place with `IWaterCurrentField`, finite-depth dispersion & orbital attenuation, depth-dependent marine column properties (`SampleMarineColumn`), fluid parcel acceleration (`GetWaterAccelerationWorldMps2`), shallow-water / breaking validity flags, and active moving environmental objects. |
| `MarineHydrodynamicsModel` | `src/Hydronom.Simulation/Dynamics/MarineHydrodynamicsModel.cs` | Extended in-place with optional Froude-Krylov / Morison wave inertial force (`WaveInertialForceWorldN`, strictly zero in calm water). |
| `ITerrainHeightField`, `FlatTerrainHeightField`, `SlopedPlaneTerrainHeightField`, `GridTerrainHeightField` | `src/Hydronom.Simulation/Environment/TerrainHeightField.cs` | Extended in-place with `TerrainSurfaceKind`, `Sand` preset, `TerrainSurfacePatch`, and C1-smooth `RegionalTerrainHeightField`. |
| `SensorFaultInjector` | `src/Hydronom.Simulation/Sensors/SensorFaultInjector.cs` | Reused directly by `ScenarioEventEngine` for scheduled sensor faults and recovery (zero duplicate fault engines). |
| `MonteCarloRunner` | `src/Hydronom.Simulation/Experiments/MonteCarloRunner.cs` | Extended backward-compatibly with wave, terrain friction, mass, actuator efficiency, and turbulence uncertainty axes, `MaterializeEnvironmentVariation`, and `EstimateCampaignResources`. |

---

## 2. Implemented Models & Explicit Validity Boundaries (P1–P5)

### P1 — Dynamic Marine Environment (`DynamicMarineEnvironment.cs`, `OceanEnvironmentField.cs`, `MarineHydrodynamicsModel.cs`)
- **Spatially & temporally varying currents (`DynamicWaterCurrentField`):** Base current + bounded linear ramp + tidal harmonic + horizontal shear + divergence-free 2D Lamb-Oseen Gaussian eddy + exponential depth shear.
- **Regular & Irregular Waves (`WaveSpectrumFactory`):** Regular Airy dispersion (`lambda = g*T^2/(2*pi)`) and deterministic seeded Pierson-Moskowitz multi-component directional spectrum preserving exact $H_s = 4\sqrt{\sum \frac{1}{2}A_i^2}$.
- **Depth-dependent column properties (`MarineColumnSample`):** Thermocline temperature $T(z)$, pycnocline density $\rho(z)$, dynamic viscosity $\mu(T)$, kinematic viscosity $\nu = \mu/\rho$, hydrostatic pressure $P(z)$, underwater optical visibility $V(z)$.
- **Shallow-water & breaking validity limits:** Classifies `DeepWater` ($kh > \pi$), `IntermediateDepth` ($0.31 < kh \le \pi$), `ShallowWater` ($kh \le 0.31$), and explicitly flags `OutOfScopeWaveSteepnessBreaking` ($H/\lambda > 1/7$), `OutOfScopeShallowSurfBreaking` ($H/h > 0.78$), `OutOfScopeNegativeDepthAboveSeabed`, and `UnvalidatedRepresentativeSpectrum`.
- **Wave-induced forces:** Analytical Airy orbital drag + optional Froude-Krylov / Morison inertial force $\vec{F}_{\text{FK}} = \rho(1 + C_a)V_{\text{sub}}\dot{\vec{u}}_w$.
- **Moving environmental objects (`MovingEnvironmentObject`):** Deterministic kinematic and current-drifting obstacles with spawn/despawn windows.

### P2 — Dynamic Atmosphere (`DynamicAtmosphereField.cs`)
- **ISA Troposphere ($0 \dots 11\text{ km}$):** Exact altitude-dependent temperature $T(h)$, pressure $P(h)$, density $\rho(h)$, and Sutherland dynamic viscosity $\mu(T)$; flags `OutOfScopeAboveTroposphere11Km` above 11 km and `OutOfScopeNegativeAltitude` below -500 m.
- **Wind, Gusts, Turbulence:** Spatially/temporally varying mean wind + vertical/horizontal shear + C1-smooth MIL-F-8785C 1-cosine discrete gusts (`WindGustEvent`) + deterministic seeded 8-mode band-limited continuous turbulence (pure function of `(pos, t)` for RK4 accuracy; explicitly tagged `UnvalidatedRepresentativeTurbulence`).
- **Visibility & Sensor Observation Conditions (`SensorObservationConditions`):** Koschmieder / Beer-Lambert extinction $\sigma = 3.912/V_{\text{met}}$, precipitation degradation, LiDAR max-range derating, optical contrast factor, GNSS noise multiplier, underwater optical visibility, and acoustic turbidity.

### P3 — Regional Terrain (`TerrainHeightField.cs`)
- Presets: `Asphalt`, `WetAsphalt`, `CompactedDirt`, `Gravel`, `Sand`, `Mud`, `Ice`.
- `RegionalTerrainHeightField` overlays `TerrainSurfacePatch` regions on any base `ITerrainHeightField` (flat, sloped, or 2D grid) with C1-smooth cubic Hermite transitions (`TransitionWidthM`), directly consumed by `GroundVehicleDynamicsModel`.

### P4 — Scenario Event Engine (`ScenarioEventEngine.cs`)
- Time-window AND mission-condition-triggered events (`WindRamp`, `WindGust`, `CurrentRamp`, `WaveStateChange`, `VisibilityChange`, `MovingObstacleSpawn`, `SensorFault`).
- Reuses existing `SensorFaultInjector` directly; audits every event's `EventId`, `EventSeed`, `StartSimTimeSec`, `EndSimTimeSec`, `Status`, `AppliedCount`, `FirstAppliedSimTimeSec`, `LastAppliedSimTimeSec`.
- Ships canonical multi-stage scenario (`0–30s normal -> 30–60s rising wind -> 60–90s shifting current -> 90s moving obstacle -> 120–150s GPS dropout -> 150s+ sensor recovery`).

### P5 — Monte Carlo Scenario Generator (`MonteCarloRunner.cs`)
- Deterministic SHA-256 `(BaseSeed, TrialIndex, StreamId)` sampling across all 7 axes: wind, current, waves, terrain friction, mass uncertainty, sensor noise, actuator efficiency (+ turbulence).
- `MaterializeEnvironmentVariation` converts any `MonteCarloTrialSpec` into concrete `OceanEnvironmentField`, `DynamicAtmosphereField`, and `ITerrainHeightField`.
- `EstimateCampaignResources` reports projected wall time and disk footprint before launching large campaigns.

---

## 3. Ownership Boundary & Runtime Production Integration Contract

Per Package 06 ownership boundaries, **zero edits** were made to:
- `AerialFlightPhysics.cs`
- `RuntimeAutonomyHost.cs`
- `Program.cs`
- `Program.SilReserve.cs`
- `Program.SilSession.cs`
- Claude's autonomy core (`AdvancedDecision`, `AdvancedTaskManager`, `MissionObservabilityGate`, control policies, `SafetyLimiter`), `hydrust/`, Studio, Rust renderer, or physical hardware.

### Explicit Production Wiring Contract (Ready for Coordinated Merge Window)
1. **Runtime Environment Binding (when `Program.cs` / `Program.SilReserve.cs` open for integration):**
   - Construct `ScenarioEventEngine` during `RuntimeHostEngine.InitializeAsync()` from `Simulation:ScenarioEvents` config.
   - At each deterministic tick `t = _timeSource.Elapsed.TotalSeconds`, evaluate `var envEval = _scenarioEventEngine.Evaluate(new ScenarioMissionContext(t, _state.Position, wpIdx, phase))`.
   - Feed `envEval.Ocean` current/wind directly into `ApplySailEnvironment` and `ApplyEnvironmentalDisturbance` (replacing static `DynamicCurrent*` / `DynamicWind*` overrides), and upsert `envEval.ActiveMovingObstacles` into `RuntimeWorldModel` (tagged `environment_moving_obstacle`).
2. **Sensor Environmental Degradation Binding (zero conflict with autonomy core):**
   - Pass `envEval.Atmosphere.EvaluateSensorObservationConditions(truth.Position, t, lidarMaxRangeM, envEval.Ocean)` to `SimLidarBackend` (`EffectiveLidarMaxRangeM`) and `SimGpsSensor` (`GnssNoiseMultiplier`) inside `Program.RuntimeTelemetry.cs` / `VehicleProfileSensorMapper.cs`.
3. **Aerial ISA Density Binding (when `AerialFlightPhysics.cs` opens):**
   - Scale aerodynamic drag by `atmoSample.AirDensityKgM3 / 1.225` and use `atmoSample.TotalWindWorldMps` for airspeed `v_air = v_ground - v_wind`.

---

## 4. Honest Model-Scope & Experimental Validation Disclosures

- **Zero experimental sea/wind-tunnel datasets are attached** to the wave spectra, turbulence intensities, precipitation attenuation coefficients, or terrain friction presets; all represent standard analytical engineering models (Airy linear wave theory, Pierson-Moskowitz, ISA 1976 troposphere, MIL-F-8785C 1-cosine gust, Koschmieder visibility, Coulomb/rolling resistance) and are NOT claimed as experimentally validated against physical vehicle trials.
- **Explicitly out-of-scope regimes** (flagged via `MarineModelValidityFlags` and `AtmosphereValidityFlags`): breaking waves ($H/\lambda > 1/7$), surf-zone wave breaking ($H/h > 0.78$), sub-seabed queries, stratosphere altitudes ($> 11\text{ km}$), nonlinear Stokes/cnoidal waves, 3D turbulent CFD wakes, and wet-tire hydroplaning.
