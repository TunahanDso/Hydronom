# Hydronom P13 — Multimodal Perception, Sensor Physics & Environmental Intelligence Report

**Branch:** `development/perception-intelligence-p13`  
**Base (Frozen P10.2):** `9f172caaa0b9fced32c4228cdcc710a2675646e6` (`development/hardware-communications-p10`)  
**Target Operation:** Operation Confluence (12 × 12 km multi-domain SAR: DEMİRAĞ VTOL, MAVERA USV, DERUN UUV, ARAZİ UGV)

---

## 1. P10.2 Independent Audit Closures (P13-01 .. P13-03)

| Item | Closure Summary | Verification |
|---|---|---|
| **P13-01** | Added `--hardware-pipeline <config.json>` entrypoint to `Hydronom.Runtime` (`Program.HardwarePipeline.cs` + `Program.Shutdown.cs`). Spawns real separate `Hydronom.Runtime` process streaming `HardwareSensorSuiteSnapshotV1` over HTTP into live `HydronomOps.Gateway` and read back by Studio's `HardwareTelemetryClientAdapter` over both `FileReplay` and `VirtualSerial` transports. | `P13AuditClosuresTests` (2 real-process E2E tests) |
| **P13-02** | Hardened `GatewayHardwareTelemetryStore` with strict temporal freshness, duplicate rejection, future-timestamp skew rejection, invalid vehicle ID rejection, missing provenance rejection, retired prior-session rejection, cross-vehicle isolation, thread-safe concurrency, and explicit `SimTimeSeconds` vs `RealWallClockUtc` separation. | `P13AuditClosuresTests` (8-case hardening + concurrency test) |
| **P13-03** | Built `SensorInventoryExporter` as a single source of truth reconciling Code (`UniversalSensorRegistry`), JSON, CSV, and Markdown with hard mathematical invariants: **27** total families = **15** `DriverImplemented` + **7** `SimulationOnly` + **5** `ContractOnly` (`PhysicalBenchVerified = 0`, `FieldVerified = 0`). Artifacts exported to `P13_SENSOR_INVENTORY.{json,csv,md}`. | `P13AuditClosuresTests` + `SensorInventoryExporter` |

---

## 2. Explicit Model Fidelity & Physical Boundaries

Every P13 sensor and perception component explicitly declares its modeling fidelity — approximate or geometric models are **never** presented as full-physics or trained ML inference:

| Subsystem | Modeling Fidelity Tag | Real Physical Effects Modeled | Explicit Model Boundary (What It Is NOT) |
|---|---|---|---|
| **Sensor Physics Engine** | `PhysicalGeometricModel` (`IdealReferenceOnly` strictly blocked unless tagged) | Min/max range, H/V FOV, rate Hz, sample + tx latency, noise, bias, drift, saturation, dropout, 3D mount offset/orientation, coordinate frame, power (W) & cumulative energy (Wh). | Not circuit-level ADC/RF front-end simulation. |
| **Environmental GNSS** | `PhysicalGeometricModel` + `PhenomenologicalModel` (explicitly split!) | **Physical-Geometric:** 8-compass terrain horizon mask, `SkyViewFactor01`, under-bridge roof occlusion, tunnel total blockage, underwater RF attenuation (`> 0.15 m`), forest canopy attenuation, HDOP inflation. **Phenomenological:** correlated multipath offset, atmospheric/thermal noise floor, stochastic dropout, re-acquisition lock timer. | Not orbital ephemeris / carrier-phase RTK ray-tracing. |
| **Physical IMU** | `PhysicalGeometricModel` | Gyro/accel bias, ARW/VRW random walk, temperature-dependent bias drift, harmonic rotor/motor vibration, saturation clipping, 3D mounting misalignment, timing jitter, stuck-measurement fault, packet dropout. | Not MEMS finite-element structural dynamics. |
| **2D / 3D LiDAR** | `PhysicalGeometricModel` | Per-beam raycast against `IWorldGeometryQuery` (terrain, bridges, piers, buildings, trees, objects), **strict first-hit occlusion**, range noise, surface reflectivity threshold, rain/fog two-way extinction + weather backscatter returns. | Not multi-echo waveform digitization. |
| **Cameras (RGB / Stereo / Depth / Thermal)** | `PhysicalGeometricModel` (`GeometryBasedDetection` / `RenderedImage`) | Pinhole + Brown-Conrady radial distortion (`k1, k2`), extrinsics, frustum check, **strict raycast occlusion**, ambient lux vs LWIR thermal contrast (`ThermalDeltaC`), fog/rain extinction, distance-dependent uncertainty, optional `ICameraImageProvider` hook. | **Never** reports `TrainedModelInference` or `ImageProcessing` for geometric detections. |
| **Underwater Sonar (FLS / Single-Beam / Multi-Beam)** | `GeometricStatisticalApproximation` | Transducer submersion requirement, underwater ray occlusion against river bed, bridge piers & submerged targets, range/turbidity SNR decay, ~1500 m/s acoustic travel latency, statistical multipath ghost returns. | **Explicitly NOT** a full underwater acoustic wave-equation / parabolic-equation solver. |
| **Communication Geography** | `PhysicalGeometricModel` (`GeographicFleetLinkChannel`) | Mountain LOS blockage, valley shadow, forest canopy path loss, under-bridge attenuation, distance decay, underwater RF blockage, ~1500 m/s underwater acoustic delay, surface reconnection tracking. | Wraps `RealisticFleetLinkChannel`; leaves P11's `FleetChannel.cs` untouched. |

---

## 3. Common Observation Model, Anti-Echo Multi-Vehicle Tracking & SAR Classes

- **`PerceptionObservation` (`Hydronom.Core`):** Carries all 15 mandatory fields (`ObservationId`, `SourceVehicleId`, `SensorId`, `SensorType`, `CaptureTimestampUtc`, `ReceivedTimestampUtc`, `CoordinateFrame`, `PositionEstimate`, `VelocityEstimate`, `MeasurementUncertaintyM`, `Confidence01`, `Classification`, `Provenance`, `IsValid`, `ExpirationUtc`) plus `CanonicalOriginKey` and `RelayVehicleChain`. **Zero hidden simulation truth IDs** ever enter Runtime or tracking!
- **`MultiVehicleObjectTracker` (`Hydronom.Core`):**
  - Cross-sensor and cross-vehicle association via inverse-variance weighted fusion.
  - **Anti-Echo Confidence Guard:** Tracks both `SeenObservationIds` and `CanonicalOriginKey = (SourceVehicleId, SensorId, CaptureTimestampUtc, Classification)`. Re-broadcasting or relaying an existing observation across peers is suppressed (`DuplicateOrEchoSuppressed = true`) and **never** inflates confidence or shrinks uncertainty.
  - Supports conflicting classification tracking (`ConflictCount`), spatial mismatch detection (`MismatchCount`), constant-velocity prediction, age uncertainty growth, and `Tentative → Confirmed → Coasting → Lost → Reacquired` lifecycle transitions.
- **11 Operation Confluence SAR Classes (`SarTargetDetectionModel`):** `Human`, `DistressSignal`, `Lifebuoy`, `FloatingDebris`, `CivilBoat`, `SubmergedObject`, `DamagedBridge`, `BlockedRoad`, `LandslideZone`, `SafeShore`, `TraversableTerrain`. Strictly conditional on sensing conditions (map presence ≠ detected); multi-vehicle observations produce distinct confidences & uncertainties.

---

## 4. Real Hardware Readiness (`LinuxI2cRegisterBus`)

- Implemented `LinuxI2cRegisterBus : II2cRegisterBus` targeting Raspberry Pi 5, NVIDIA Jetson Orin Nano, Linux ARM64, and Intel N200 (`/dev/i2c-*`), compiling cleanly on Windows x64 and Linux x64.
- **Safety & Provenance:** Strictly refuses to open without `ExplicitOperatorDeviceApproval = true`; validates `^/dev/i2c-[0-9]{1,3}$` path; uses `ioctl(I2C_SLAVE = 0x0703)` on real Linux hosts (`EvidenceSource = PhysicalSensor`); verified in CI via injectable `ILinuxI2cEmulatedEndpoint` running real MS5837 PROM CRC-4 reads with strictly preserved `EvidenceSource = VirtualTransport`.

---

## 5. 30-Seed × 10-Environment Perception Campaign (300 Real Deterministic Runs)

Full per-run CSV: [`P13_CAMPAIGN_METRICS.csv`](./P13_CAMPAIGN_METRICS.csv)  
Aggregated JSON: [`P13_CAMPAIGN_SUMMARY.json`](./P13_CAMPAIGN_SUMMARY.json)

### 5.1 Results by Environment (30 Seeds Each)

| Environment | GNSS RMSE (m) | Heading Err (°) | Range Err (m) | Det. Rate | FP Rate | Missed Rate | Reacq. (s) | Fault Det. (s) | Fusion Rel. | Latency (ms) | Mem (KB) | Obs |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `01_open_terrain` | 0.7212 | 0.3869 | 0.0500 | 0.9542 | 0.0000 | 0.0458 | 0.0000 | 0.0000 | 0.9688 | 15.45 | 504.5 | 2,816 |
| `02_mountain_valley` | 3.2471 | 0.4430 | 0.0000 | 1.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | 0.9708 | 4.79 | 473.5 | 960 |
| `03_dense_forest` | 2.1474 | 0.4246 | 0.0500 | 1.0000 | 1.0000 | 0.0000 | 0.0000 | 0.0000 | 0.9292 | 9.68 | 496.3 | 1,057 |
| `04_under_bridge` | *N/A (outage)* | 0.3945 | 0.0500 | 0.0000 | 0.0000 | 1.0000 | 0.0000 | 0.0000 | 0.0000 | 2.57 | 278.9 | 5,236 |
| `05_foggy_river` | 0.7872 | 0.4594 | 0.1250 | 1.0000 | 1.0000 | 0.0000 | 0.0000 | 0.0000 | 0.8333 | 7.33 | 451.6 | 1,242 |
| `06_underwater` | *N/A (outage)* | 0.4506 | 0.1162 | 0.9833 | 0.0587 | 0.0167 | 0.0000 | 0.0000 | 0.0000 | 5.07 | 278.4 | 1,088 |
| `07_gnss_outage` | 0.6813 | 0.4091 | 0.0500 | 0.9542 | 0.0000 | 0.0458 | 1.5500 | 0.0000 | 0.4188 | 8.33 | 391.6 | 2,807 |
| `08_imu_drift` | 0.7165 | 3.3852 | 0.0500 | 0.9750 | 0.0000 | 0.0250 | 0.0000 | 0.5000 | 0.9792 | 9.04 | 511.2 | 2,832 |
| `09_comm_outage` | 0.8496 | 0.4321 | 0.0500 | 1.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | 0.9604 | 11.25 | 473.3 | 4,397 |
| `10_multi_sensor_faults` | 0.7706 | 0.5810 | 0.0483 | 1.0000 | 0.9667 | 0.0000 | 1.4833 | 0.5000 | 0.3229 | 5.20 | 342.5 | 1,093 |

### 5.2 Results by Sensor Family

| Sensor Family | Samples / Beams | Mean Error Metric | Availability / Detection Rate | Spurious / False Rate | Mean Energy / Run (Wh) |
|---|---:|---:|---:|---:|---:|
| `GNSS` | 5,100 | 1.7061 m RMSE | 0.6008 | 0.0000 | 0.002000 |
| `IMU` | 5,100 | 0.7366° abs | 0.9412 | 0.0000 | 0.000889 |
| `LiDAR_3D` | 38,880 | 0.0596 m | 0.3215 | 0.0410 | 0.010000 |
| `Camera_RGB` | 1,380 | — | 0.2529 | 0.0000 | 0.004000 |
| `Camera_Thermal` | 1,380 | — | 0.2486 | 0.0000 | 0.005500 |
| `Sonar_FLS` | 420 | 0.1160 m | 0.0312 | 0.0781 | 0.002667 |
| `Comm_Geography` | 1,200 | — | 0.5775 | 0.0000 | 0.000000 |

---

## 6. Integration Hooks for Claude (P12) & Pıt Pıt (P11)

- **Claude (P12):** Implement `IWorldGeometryQuery` on Operation Confluence's 12×12 km terrain/water/structures and optionally attach `ICameraImageProvider` for rendered pixels (see [`CLAUDE_P12_INTEGRATION_GUIDE.md`](./CLAUDE_P12_INTEGRATION_GUIDE.md)). All P13 sensor models, SAR detectors, and `GeographicFleetLinkChannel` attach directly without code changes.
- **Pıt Pıt (P11):** Consume `PerceptionObservation` / `PerceptionObservationV1` and `TrackedObjectSnapshot` / `TrackedObjectV1` as cooperative fleet situational awareness without modifying `FleetChannel.cs` or P11 task assignment.

---

## 8. P13.2 — Corrected Evaluation Metrics (V2), GNSS-Denied Localization & Comparative Outage Campaign

### 8.1 Measurement Bug Fixes (V1 Legacy vs V2 Independent Evaluator)

Legacy V1 results are preserved at [`P13_CAMPAIGN_SUMMARY_V1_LEGACY.json`](./P13_CAMPAIGN_SUMMARY_V1_LEGACY.json). V2 replaces ad-hoc campaign formulas with [`IndependentPerceptionEvaluator`](../../../src/Hydronom.Simulation/Perception/PerceptionEvaluationMatrix.cs):
- **Zero-denominator honesty:** When `TP + FN == 0` (no ground-truth objects in sensor FOV, e.g., `02_mountain_valley`, `03_dense_forest`, `05_foggy_river`), `Recall` is strictly `null` / `N/A` (never `1.0`).
- **Strict 3-layer separation:** Raw sensor rays (`LiDAR_3D`, `Sonar_FLS`), per-sensor / per-class object detections (`Camera_RGB`, `Camera_Thermal`, `Sonar_FLS`), and multi-vehicle tracks (`MultiVehicleTracks`) are never mixed or clamped with `Math.Min(1.0, ...)`.
- **Semantic + spatial ground-truth matching only inside independent evaluator:** Misclassified detections count as `FP` for the predicted class and `FN` for the true class (zero truth IDs ever enter Runtime).

| Scope (V2 — 300 Runs) | TP | TN | FP | FN | Precision | Recall | Specificity | F1 | FPR | FDR |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `OverallObjectDetections` | 1,703 | 1,184 | 255 | 2,257 | 0.8698 | 0.4301 | 0.8228 | 0.5755 | 0.1772 | 0.1302 |
| `Camera_RGB` | 928 | 588 | 118 | 992 | 0.8872 | 0.4833 | 0.8329 | 0.6258 | 0.1671 | 0.1128 |
| `Camera_Thermal` | 655 | 596 | 137 | 1,265 | 0.8270 | 0.3411 | 0.8131 | 0.4830 | 0.1869 | 0.1730 |
| `Sonar_FLS` | 120 | 0 | 0 | 0 | 1.0000 | 1.0000 | N/A | 1.0000 | N/A | 0.0000 |
| `MultiVehicleTracks` | 867 | 567 | 287 | 1,173 | 0.7513 | 0.4250 | 0.6639 | 0.5429 | 0.3361 | 0.2487 |

Full V2 artifacts: [`P13_CAMPAIGN_SUMMARY_V2.json`](./P13_CAMPAIGN_SUMMARY_V2.json), [`P13_CAMPAIGN_METRICS_V2.csv`](./P13_CAMPAIGN_METRICS_V2.csv), [`P13_CONFUSION_MATRIX_V2.csv`](./P13_CONFUSION_MATRIX_V2.csv).

### 8.2 GNSS-Denied Localization Campaign (480 Runs: Modes A/B/C/D × 5..300 s × 4 Vehicle Families)

Full artifacts: [`P13_LOCALIZATION_OUTAGE_SUMMARY.json`](./P13_LOCALIZATION_OUTAGE_SUMMARY.json), [`P13_LOCALIZATION_OUTAGE_METRICS.csv`](./P13_LOCALIZATION_OUTAGE_METRICS.csv).

| Mode (All 4 Vehicles Avg.) | 5 s RMSE | 15 s RMSE | 30 s RMSE | 60 s RMSE | 120 s RMSE | 300 s RMSE | Availability | Faults Rejected |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **A: GNSS+IMU (`GpsImuStateEstimator`)** | N/A | N/A | N/A | N/A | N/A | N/A | 0.0000 | 0 |
| **B: Inertial Only (ESKF)** | 0.79 m | 3.83 m | 15.16 m | 87.61 m | 472.45 m | 4,977.84 m | 1.0000 | 0 |
| **C: Platform-Aided (No Gating)** | 9.22 m | 10.96 m | 11.37 m | 11.82 m | 12.43 m | 24.89 m | 1.0000 | 0 |
| **D: Health & Covariance Supervised ESKF** | **0.35 m** | **0.65 m** | **0.68 m** | **1.18 m** | **2.29 m** | **18.74 m** | **1.0000** | **623** |

Per-vehicle Mode D highlights (60 s / 120 s / 300 s outage RMSE):
- **DERUN (DVL + Depth + IMU):** 0.80 m / 1.09 m / 7.07 m (vs Inertial-Only 90.06 m / 466.99 m / 4,981.36 m)
- **ARAZİ (Wheel Odometry + ZUPT + Baro + IMU):** 1.82 m / 3.32 m / 9.08 m (with patinaj spikes rejected)
- **MAVERA (River DVL + Depth + IMU):** 0.66 m / 1.45 m / 43.01 m *(exits river bend & loses DVL lock past ~200 s)*
- **DEMİRAĞ (Baro + Visual Odometry + IMU):** 1.44 m / 3.30 m / 15.79 m (107 VO outliers rejected at 300 s)

### 8.3 Remaining Open Limitations (Honest Assessment)

1. **Physical Hardware (`L4`/`L6`):** Remains `0/27` (`NOT_VERIFIED`) until physical sensors are connected with explicit operator approval.
2. **Wheel Odometry Bias vs Covariance Consistency:** Under sustained unmodeled longitudinal wheel slip over 120–300 s without GNSS, ARAZİ's NEES consistency drops (0.28 at 120 s, 0.12 at 300 s) because systematic slip acts as a colored bias rather than zero-mean white noise — motivating future online slip-scale state augmentation.
3. **Long-Horizon Unanchored XY:** Even with DVL/Wheel/VO aiding, global XY remains weakly observable without an external position reference (GNSS, USBL acoustic beacon, or map landmark loop closure).
4. **Acoustic & Visual Fidelity:** Sonar remains a Geometric-Statistical Acoustic Approximation; camera detections remain `GeometryBasedDetection` until Claude attaches rendered images (`ICameraImageProvider`) and a trained inference backend.

