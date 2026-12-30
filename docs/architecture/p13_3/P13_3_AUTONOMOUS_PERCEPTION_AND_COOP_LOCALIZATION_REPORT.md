# HYDRONOM P13.3 — Autonomous Perception & Cooperative Localization Technical Report

- **Package:** HYDRONOM P13.3 (`AUTONOMOUS PERCEPTION & COOPERATIVE LOCALIZATION`)
- **Repository:** `https://github.com/TunahanDso/Hydronom`
- **Branch:** `development/perception-cooperative-p13-3`
- **Frozen Base (PR #49 / P13.2):** `development/perception-intelligence-p13` (`9f7a167cfd81f60a142ec296d3b9b38aa17dcd00`)
- **Physical Hardware Verification Status:** `0 / 27` sensors verified on physical hardware (`NOT_VERIFIED` — no physical ports opened, no actuators energized).

---

## 1. P13.2 Independent Audit & Evaluator Upgrade

Independent mathematical verification of the P13.2 raw campaign metrics was completed via `docs/architecture/p13_3/tools/verify_p13_2_metrics.ps1` and documented in `docs/architecture/p13_3/P13_2_INDEPENDENT_AUDIT.md`.

- **Audit verification output (`verify_p13_2_metrics.ps1`):**
  - `Rows Checked: 19`, `Formula Mismatches: 0`
  - `Edge Case TP=0, FP>0, FN=0 Rows: 14`, `Violations: 0` (correctly reports `Precision = 0.0000`, `Recall = N/A`, `F1 = N/A`, `FDR = 1.0000`)
  - Computes both **Micro** and **Macro** averages per sensor and per target class (`AUDIT_VERIFICATION=PASS`).
- **Evaluator upgrades (`src/Hydronom.Simulation/Perception/PerceptionEvaluationMatrix.cs`):**
  - Added per-class True Negative (`TN`) accounting across every evaluated frame so `Specificity = TN / (TN + FP)` and `FPR = FP / (FP + TN)` are mathematically defined per class as well as per sensor.
  - Added `MacroAverageSnapshot` (per-sensor and per-class unweighted macro means over defined metrics).
  - Added `TrackContinuityMetrics` (`UniqueTruthObjectsObserved`, `UniqueTruthObjectsTracked`, `IdentitySwitches`, `FalseMerges`, `TrackLossEvents`, `MeanTimeToFirstDetectionSeconds`) so duplicate detections of the same truth object are explicitly accounted for rather than silently inflated.
- **Forensic root-cause of P13.2 CI failure (`HydF15_01_ShortRegressionMemoryPlateau_BoundedQueue_AndP99TickLatencyBudget`):**
  - `git diff` confirms zero lines were modified in `RuntimeAutonomyHost`, `DigitalTwinSession`, or `PhysicsIntegrator` by P13.2 or P13.3.
  - Passed locally in ~3 s and passed on PR-triggered Windows (`52801443216`) and Ubuntu runs; failed solely on push-triggered Windows (`52801433696`) with `p99 = 163.71 ms > 50 ms` due to transient shared-runner OS preemption / GC pause. The 50 ms test budget was **not** weakened or skipped.

---

## 2. Real Pixel-Consuming Vision & Image Processing Pipeline

- **Production pipeline (`src/Hydronom.Core/Perception/Vision/PixelImageProcessingPipeline.cs`):**
  - Consumes actual pixel byte buffers through `ICameraImageProvider` across four pixel formats: `RGB8`, `THERMAL8`, `DEPTH16`, and `STEREO_RGB8`.
  - Performs 4-connected BFS blob labeling, thermal histogram thresholding, depth slicing, and stereo SAD block-matching disparity to produce 2D `PixelBoundingBox`, 3D `EstimatedPosition`, and 3×3 `PositionCovariance3x3` across all 13 `SemanticTargetClass` categories.
  - Every observation is tagged honestly with `Method = "ImageProcessing"`.
  - Provides an extensible `IOnnxObjectDetectorBackend` contract with `NoBundledOnnxModelBackend` reporting `WeightsLoaded = false` (no fake ML inference or synthetic confidence scores).
- **Image source adapters (`src/Hydronom.Core/Perception/Vision/CameraImageSourceAdapters.cs`):**
  - `DiskFrameSequenceImageProvider`: deterministic frame playback from local disk buffers.
  - `RustWgpuRenderFrameAdapter`: bridges rendered Studio/wgpu RGBA frames into `ICameraImageProvider` without modifying any Rust wgpu code.
  - `PhysicalCameraAdapterGuard`: enforces `explicitOperatorDeviceApproval: true` and returns `null` / `NOT_VERIFIED` when no approved physical hardware camera is attached.
- **Synthetic pixel renderer (`src/Hydronom.Simulation/Perception/SyntheticPixelCameraProvider.cs`):**
  - Generates real `RGB8`, `THERMAL8`, `DEPTH16`, and `STEREO_RGB8` byte frames with physical fog attenuation, rain streaks, low-light noise, sun glare, motion blur, water-surface specular reflection, camera vibration jitter, and lens contamination.

---

## 3. Upgraded Multi-Modal Sensor Realism & Model Boundaries

- **LiDAR (`src/Hydronom.Simulation/Perception/PhysicalLidarSensorModel.cs`):**
  - Added Fresnel grazing-angle water-surface dropout, multi-return separation behind foliage and rain clutter, and linear/angular motion-induced point-cloud skew.
- **Sonar (`src/Hydronom.Simulation/Perception/UnderwaterSonarSensorModel.cs`):**
  - Decoupled acoustic propagation from optical turbidity NTU (uses acoustic absorption, grazing aspect angle, and water-current Doppler broadening instead).
- **GNSS (`src/Hydronom.Simulation/Perception/EnvironmentalGnssSensorModel.cs`):**
  - Added gradual degradation ramp under foliage/canyon/bridge occlusion alongside explicit sudden multipath position-jump detection flags.

---

## 4. Extended 5–900 s GNSS-Denied Localization (19-State ESKF)

- **Filter upgrade (`src/Hydronom.Core/Fusion/Estimation/GnssDeniedErrorStateKalmanEstimator.cs`):**
  - Expanded from 15 to **19 error states**: `[0..2]` position, `[3..5]` velocity, `[6..8]` attitude, `[9..11]` accel bias, `[12..14]` gyro bias, `[15]` online **wheel-slip scale** (`ARAZİ`), and `[16..18]` online **3D water-current vector** (`DERUN` / `MAVERA`).
  - Added `ApplyAcousticPositionReference`, `ApplyShorelineLateralCorrection`, `ApplyWaterTrackVelocity`, `ObserveWaterCurrent`, `ApplyCovarianceIntersectionPositionUpdate`, continuous `NIS` innovation monitoring, and `IsFalseConfidenceAt`.
- **96-run campaign (`docs/architecture/p13_3/P13_3_LOCALIZATION_900S_SUMMARY.json` & `.csv`):**
  - 8 outage durations (`5, 15, 30, 60, 120, 300, 600, 900 s`) × 4 vehicle families × 3 deterministic seeds (`31001, 31097, 31193`).

| Vehicle | Outage (s) | Mean RMSE (m) | P50 (m) | P95 (m) | Max (m) | Mean NEES | Mean NIS | Cov. Consist. | False Conf. |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **DERUN** (DVL+Depth+Current+45s Acoustic) | 30 | 0.3519 | 0.3188 | 0.5142 | 0.5400 | 0.9010 | 0.2691 | 100.0% | 0.0% |
| **DERUN** | 60 | 0.4819 | 0.3876 | 0.7986 | 0.9457 | 0.8655 | 0.2848 | 100.0% | 0.0% |
| **DERUN** | 300 | 1.8040 | 1.1414 | 3.2414 | 3.4245 | 1.9341 | 0.3123 | 100.0% | 0.0% |
| **DERUN** | 600 | 3.3541 | 1.8600 | 6.5302 | 7.9201 | 8.0733 | 0.4443 | 76.1% | 13.4% |
| **DERUN** | 900 | 8.0710 | 2.7388 | 20.5151 | 26.1256 | 32.4150 | 0.4753 | 70.2% | 20.4% |
| **ARAZİ** (Wheel Odo + Online Slip + Mud) | 30 | 1.6281 | 1.3704 | 2.6743 | 2.8275 | 9.0996 | 0.5191 | 55.6% | 0.0% |
| **ARAZİ** | 60 | 4.4050 | 3.7274 | 7.2673 | 7.6230 | 27.1852 | 0.5192 | 16.7% | 42.5% |
| **ARAZİ** | 300 | 18.5789 | 16.2349 | 30.3309 | 31.7048 | 22.2927 | 0.3521 | 34.9% | 0.0% |
| **ARAZİ** | 600 | 33.9660 | 26.5573 | 59.3245 | 62.9646 | 22.3257 | 0.2851 | 34.6% | 0.0% |
| **ARAZİ** | 900 | 62.4630 | 47.4379 | 114.1446 | 125.5111 | 35.8397 | 0.2627 | 47.4% | 0.8% |
| **MAVERA** (Water-Track+Current+10s Shoreline) | 30 | 0.4453 | 0.2940 | 0.7184 | 0.7929 | 0.5116 | 0.1729 | 100.0% | 0.0% |
| **MAVERA** | 60 | 0.6150 | 0.4350 | 1.2357 | 1.3604 | 0.4134 | 0.1507 | 100.0% | 0.0% |
| **MAVERA** | 300 | 2.8020 | 2.5769 | 4.2980 | 4.5510 | 0.7548 | 0.1110 | 100.0% | 0.0% |
| **MAVERA** | 600 | 2.9579 | 2.9142 | 4.4169 | 4.9035 | 0.4523 | 0.0800 | 100.0% | 0.0% |
| **MAVERA** | 900 | 4.8867 | 4.7392 | 7.1268 | 7.8081 | 0.6422 | 0.0740 | 100.0% | 0.0% |
| **DEMİRAĞ** (Baro + VO w/ 15% Fog VO Blackout) | 30 | 0.6680 | 0.6650 | 0.9001 | 1.0582 | 2.9513 | 0.4867 | 97.8% | 0.0% |
| **DEMİRAĞ** | 60 | 1.0771 | 0.7802 | 1.7690 | 2.0936 | 2.3275 | 0.5161 | 100.0% | 0.0% |
| **DEMİRAĞ** | 300 | 19.9516 | 9.3485 | 35.0616 | 66.1231 | 6.3318 | 0.5595 | 76.9% | 4.7% |
| **DEMİRAĞ** | 600 | 61.0462 | 30.1308 | 101.9055 | 216.7370 | 15.5418 | 0.5875 | 68.2% | 3.2% |
| **DEMİRAĞ** | 900 | 282.1903 | 120.3821 | 525.4712 | 1304.8467 | 34.4915 | 0.5722 | 58.9% | 2.1% |

**Honest physical failure modes exposed by 900 s stress testing:**
1. **ARAZİ mud-slip transient (`60 s`):** Sudden mud-zone slip onset spikes `NEES = 27.19` and `FalseConf = 42.5%` before the online slip-scale state `[15]` adapts and brings false confidence back down to `0.0%–0.8%` at `300–900 s`.
2. **DEMİRAĞ sustained fog VO blackout (`900 s`):** A 15% VO blackout corresponds to 135 s of pure IMU inertial dead reckoning in wind/drag, causing honest divergence (`RMSE = 282.19 m`, `Max = 1,304.85 m`) unless cooperative aiding or re-acquired VO/GNSS intervenes.
3. **DERUN 600–900 s bottom-lock loss:** With acoustic references spaced 45 s apart during sustained DVL water-track drift, covariance consistency drops from `100%` (at 300 s) to `70.2%` (at 900 s) with `FalseConf = 20.4%`.

---

## 5. Cooperative Localization (Covariance Intersection + 8 Risk Guards)

- **Implementation (`src/Hydronom.Core/Perception/Localization/CooperativeLocalizationEngine.cs`):**
  - Enforces 8 mandatory guards before any cooperative position aiding reaches the ESKF:
    1. Target vehicle ID match
    2. Self-origin & circular rumour-loop rejection (`DependencyVehicleChain`)
    3. Reference frame validation (`map` / `enu`)
    4. Numerical finiteness (`NaN` / `Infinity` / non-positive variance rejection)
    5. Future clock-skew rejection
    6. Stale measurement age rejection
    7. Duplicate / origin replay suppression
    8. Mahalanobis chi-squared outlier gate + 1D-optimized **Covariance Intersection** (`ω ∈ [0.05, 0.95]`) preventing artificial covariance collapse from correlated cross-vehicle updates.
  - Emits full `CooperativeCorrectionAuditRecord` for every accepted or rejected correction.

---

## 6. Shared Multi-Vehicle Tracking & Communication Constraints

- **Shared tracker (`src/Hydronom.Core/Perception/Tracking/MultiVehicleObjectTracker.cs`):**
  - Upgraded with `TrackMotionState` (`Unknown` / `Static` / `Moving`), `MergeConvergentTracks`, `TrySplitTrack`, `PrimaryOriginVehicleId`, unknown-object preservation, and cross-vehicle occlusion handoff (`P13_3SharedTrackingTests`: **5/5 PASSED**).
- **10-regime link constraints & bandwidth accounting (`P13_3CommConstraintsAndBandwidthTests`):**
  - Verified across all 10 communication regimes (clear RF, mountain valley multipath, forest foliage, heavy rain, bridge structural occlusion, underwater acoustic, acoustic air-gap block, comm shadow, severe 2400 bps congestion, priority queue protection).
  - Compact track/localization packets achieve **>2,500× bandwidth savings vs raw RGB** and **>50× savings vs raw LiDAR**, while Priority-3 critical localization aid is preserved under 2400 bps congestion.

---

## 7. 1,200-Run Comparative Cooperative Campaign

- **Artifacts:** `docs/architecture/p13_3/P13_3_COOP_CAMPAIGN_1200_SUMMARY.json` & `.csv`
- **Design:** 4 modes × 10 environments × 30 deterministic seeds = **1,200 independent runs**, checkpoint-resumable, reporting mean + 95% confidence interval half-widths.

| Mode | Runs | TP | TN | FP | FN | Micro Prec. | Micro Rec. | Micro F1 | Loc. Error (m, 95% CI) | TTFD (s, 95% CI) | Track Loss | IDSW | False Merges | Wire Bytes | Comm Energy (Wh) | CPU (ms) | Mem (KB) | Coop Aid Acc/Rej |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **A: Independent Sensors** | 300 | 1,248 | 300 | 123 | 3,102 | 0.9103 | 0.2869 | 0.4363 | 3.0507 ± 0.2986 | 2.0571 ± 0.2597 | 152 | 10 | 786 | 0.0 | 0.000000 | 5.78 | 705.1 | 0 / 0 |
| **B: In-Vehicle Fusion** | 300 | 2,744 | 600 | 240 | 5,806 | 0.9196 | 0.3209 | 0.4758 | 2.7130 ± 0.2576 | 0.7646 ± 0.1144 | 247 | 14 | 1,039 | 0.0 | 0.000000 | 6.09 | 810.8 | 0 / 0 |
| **C: Shared Perception** | 300 | 3,492 | 600 | 261 | 7,442 | 0.9305 | 0.3194 | 0.4755 | 2.7130 ± 0.2576 | 0.6042 ± 0.1058 | 255 | 28 | 1,042 | 869.3 | 0.000048 | 6.46 | 842.3 | 0 / 0 |
| **D: Shared Perc. + Coop Loc.** | 300 | 3,488 | 600 | 261 | 7,430 | 0.9304 | 0.3195 | 0.4756 | **1.6444 ± 0.1929** | **0.6042 ± 0.1058** | 255 | 28 | 1,042 | 1,484.5 | 0.000568 | 7.92 | 862.5 | **449 / 120** |

**Key quantitative conclusions & honest limitations:**
- **TTFD reduction:** In-vehicle fusion (B) cuts mean time-to-first-detection by **63%** (`2.06 s → 0.76 s`); adding shared perception (C/D) cuts it by **71%** (`2.06 s → 0.60 s`).
- **Cooperative localization gain:** Mode D reduces mean localization error by **46% vs Mode A** (`3.05 m → 1.64 m`) and **39% vs Modes B/C** (`2.71 m → 1.64 m`), with mean per-update cooperative error reduction **`+0.4135 ± 0.0997 m`** across 449 accepted updates (`02_mountain_valley`: `4.97 m → 1.47 m`, `03_dense_forest`: `4.95 m → 1.46 m`, `10_mixed_sar_rescue`: `4.99 m → 1.47 m`).
- **Honest failure & limitation disclosures:**
  1. **`05_under_bridge` (Mode D):** 120/132 cooperative aid transmissions were structurally blocked (`GEO_BLOCKED:BRIDGE_STRUCTURE_BLOCKED`, 30/30 runs), leaving only 12 brief edge-of-bridge updates (`4.9997 m → 4.8300 m`).
  2. **`08_underwater` (Mode D):** Acoustic modem propagation + 1200 bps transmission latency exceeds the 0.5 s short-window step horizon in the 1,200-run short scenario (`0` aid packets delivered within the 0.5 s budget despite `1,480 B` queued and `0.004933 Wh` acoustic TX energy spent); longer acoustic aiding cycles (45 s cadence) are validated in the 96-run 5–900 s DERUN campaign.
  3. **Tight-target false merges (`786–1,042`):** In `ConfluenceReferenceWorld`, `truth_human_1` `(180, 20)` and `truth_distress_1` `(185, 22)` are separated by only `5.4 m` (inside the 12 m association gate), causing frequent track-merge clustering — reported transparently as a spatial-resolution limit.
  4. **Zero-target environments (`05_under_bridge`, `09_comm_shadow`):** Correctly report `TP = 0, FP = 0, FN = 0, TN = 150–300` and `Precision/Recall/F1 = N/A`.

---

## 8. Claude P12 / Studio Integration Contracts

- **Contracts (`src/Hydronom.Contracts/CooperativePerceptionContractsV1.cs`) & Spec (`docs/architecture/p13_3/CLAUDE_P13_3_COOPERATIVE_CONTRACTS.md`):**
  - Published all 8 versioned contracts (`CooperativeLocalizationObservationV1`, `RelativeVehiclePoseV1`, `SharedPerceptionTrackV1`, `SensorVisibilitySnapshotV1`, `EnvironmentalPerceptionHealthV1`, `LocalizationCorrectionEventV1`, `PerceptionFailureReasonV1`, `DetectionEvidenceV1`) plus `StudioPerceptionOperatorBriefV1.Project(...)` answering all 10 Studio operator questions with **zero Studio XAML or Rust wgpu edits**.

---

## 9. Exact Reproduction Commands

```powershell
# 1. Independent P13.2 raw-log formula audit
pwsh -File docs/architecture/p13_3/tools/verify_p13_2_metrics.ps1

# 2. Release build (-warnaserror, single-threaded for shared workstation)
dotnet build Hydronom.sln -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false -p:TreatWarningsAsErrors=true --verbosity minimal

# 3. Default CI-fast P13.3 xUnit suites (contracts, vision, ESKF/CI, tracking, comm, pilots)
dotnet test tests/Hydronom.Core.Tests/Hydronom.Core.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~P13_3|FullyQualifiedName~P13GnssDenied"
dotnet test tests/Hydronom.Simulation.Tests/Hydronom.Simulation.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~P13_3"
dotnet test tests/Hydronom.Runtime.Tests/Hydronom.Runtime.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~P13_3"

# 4. Full 96-run (5..900s) + 1,200-run (4 modes x 10 envs x 30 seeds) campaign regeneration
$env:HYDRONOM_P13_3_FULL_CAMPAIGN = "1"
dotnet test tests/Hydronom.Runtime.Tests/Hydronom.Runtime.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~P13_3ExtendedLocalizationCampaignTests"
dotnet test tests/Hydronom.Simulation.Tests/Hydronom.Simulation.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~P13_3CooperativeCampaignTests"
Remove-Item Env:HYDRONOM_P13_3_FULL_CAMPAIGN
```

---

## 10. Strict 8-Category Maturity Matrix

| # | Category | Exact Components & Status |
|---|---|---|
| **1** | **Gerçekten uygulanan (Implemented)** | `PixelImageProcessingPipeline` (`RGB8`/`THERMAL8`/`DEPTH16`/`STEREO_RGB8`), `DiskFrameSequenceImageProvider`, `RustWgpuRenderFrameAdapter`, `PhysicalCameraAdapterGuard`, `IOnnxObjectDetectorBackend` + `NoBundledOnnxModelBackend`, upgraded `PhysicalLidarSensorModel` / `UnderwaterSonarSensorModel` / `EnvironmentalGnssSensorModel`, 19-state `GnssDeniedErrorStateKalmanEstimator`, `CooperativeLocalizationEngine` (8 guards + CI), `MultiVehicleObjectTracker` (merge/split/static-moving/handoff), `PerceptionEvaluationMatrix` (per-class TN + Macro/Micro + IDSW/FalseMerges), `CooperativePerceptionContractsV1` + `StudioPerceptionOperatorBriefV1`. |
| **2** | **Runtime'a bağlanan (Runtime-Wired)** | 19-state `GnssDeniedErrorStateKalmanEstimator` running inside `StateEstimatorRunner` & `HardwareRuntimePipeline` (`P13GnssDeniedRuntimeFusionTests`, `P13_3ExtendedLocalizationCampaignTests`). |
| **3** | **Yalnızca bağımsız test edilen (Unit / Module Tested Only)** | `PixelImageProcessingPipeline`, `DiskFrameSequenceImageProvider`, `RustWgpuRenderFrameAdapter`, `PhysicalCameraAdapterGuard`, `CooperativeLocalizationEngine` (unit + campaign harness), `MultiVehicleObjectTracker` merge/split/handoff, `StudioPerceptionOperatorBriefV1.Project`, 10-regime comm & bandwidth tests. |
| **4** | **Simülasyonda doğrulanan (Simulation-Verified)** | 96-run 5–900 s GNSS-denied localization campaign across DERUN, ARAZİ, MAVERA, DEMİRAĞ; 1,200-run comparative 4-mode × 10-environment cooperative perception & localization campaign; `SyntheticPixelCameraProvider` + degraded LiDAR/Sonar/GNSS models. |
| **5** | **Fiziksel donanımda doğrulanan (Physical Hardware-Verified)** | **`0 / 27` (`NOT_VERIFIED`)**. No physical cameras, LiDARs, sonars, DVLs, IMUs, or RF/acoustic modems were connected or tested; `PhysicalCameraAdapterGuard` enforces explicit operator approval. |
| **6** | **Henüz eksik olan (Not Yet Implemented / Open)** | Bundled trained ONNX object-detection weights (`NoBundledOnnxModelBackend` reports `WeightsLoaded = false`); live Runtime multi-process ingestion of `CooperativeLocalizationObservationV1` over HydroLink/fleet bus; tight-target (<6 m) sub-gate cluster separation for reducing false merges; adaptive mud-slip process-noise inflation for ARAZİ 60 s transient; Studio XAML binding of `StudioPerceptionOperatorBriefV1`. |
| **7** | **Başarısız / Sınır Zorlayan Deneyler (Failures & Limits)** | ARAZİ 60 s mud-slip ramp (`NEES = 27.19`, `FalseConf = 42.5%`); DEMİRAĞ 900 s with 135 s fog VO blackout (`RMSE = 282.19 m`, `Max = 1,304.85 m`); DERUN 900 s prolonged bottom-lock loss (`FalseConf = 20.4%`); Mode D `05_under_bridge` structural occlusion (`120` rejected aid packets); Mode D `08_underwater` 0.5 s step window too short for acoustic latency (`0` delivered inside 0.5 s); tight-target false merges (`786–1,042`). |
| **8** | **Claude'un bağlaması gereken noktalar (Claude P12 / Studio Hooks)** | Bind `StudioPerceptionOperatorBriefV1` and the 8 contracts in `src/Hydronom.Contracts/CooperativePerceptionContractsV1.cs` into Studio Ops UI & Gateway telemetry; connect `RustWgpuRenderFrameAdapter` to live wgpu viewport readback when visual simulation is enabled; route inter-vehicle `CooperativeLocalizationObservationV1` and `SharedPerceptionTrackV1` over the fleet bus into each vehicle's Runtime `CooperativeLocalizationEngine` and `MultiVehicleObjectTracker` (without altering vehicle safety limiters or P11 task ownership). |
