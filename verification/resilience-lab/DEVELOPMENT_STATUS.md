# Hydronom System Resilience Lab — Development Status

**Last Updated:** 2026-12-29  
**Integrated Reference (`main`):** `44c663533402305c7f611c56434aad2d34491bf5` (Resilience Lab runs in central GitHub Actions `.github/workflows/offline-labs.yml`)  
**Active Branch (branched from `main @ 44c66353`):** `development/resilience-recovery-semantics`  
**Historical Pinned Fixtures Preserved:** `659868a6` (archived), `2a4a3af4` (pre-BUG-01-fix CI fixture)  
**Owner:** İbrahim Ak (`akibrahim1`)  
**Scope:** `verification/resilience-lab/` (zero modifications to production projects, `Hydronom.sln`, or central CI)

---

## Package 01 Checklist (HYD-RL-01 .. HYD-RL-12) — COMPLETE

| Package | Component | Status | Verification Evidence |
|---|---|---|---|
| **HYD-RL-01** | Scenario Definition Engine & Validator | **DONE** | 29/29 scenarios valid (`hydronom-resilience validate`), 5 trigger kinds tested in `ScenarioEngineTests` |
| **HYD-RL-02** | Baseline Runner (`--sil-session` + `hydrust-host`) | **DONE** | Baseline-first execution, PID/digest/SHA tracking, deterministic replay `<1e-6m` |
| **HYD-RL-03** | Sensor Fault Campaign | **DONE** | Supported Runtime faults verified; unwired mid-run faults classified `UNSUPPORTED`; 13 `CoreSimulationSubsystem` sensor fault tests passing |
| **HYD-RL-04** | Virtual Actuator Faults | **DONE** | Virtual HR/2 proxy asymmetric/degraded/lag + `hydrust-host` saturation/veto + 6 `ActuatorDynamicsModel` subsystem tests (zero physical hardware) |
| **HYD-RL-05** | Process & Link Reliability | **DONE** | Controlled local `LinkProxy` (link drop, latency timeout, CRC corruption) + live Runtime/HydRust shutdown & restart (`0` orphan PIDs) |
| **HYD-RL-06** | Energy Degradation | **DONE** | Real Runtime low-battery / reserve threshold / `EnergyReserveReached` + immobility anti-gaming rule + `BatteryEnergyModel` subsystem test |
| **HYD-RL-07** | Environmental Disturbance | **DONE** | Telemetry-verified across Mavera, Derun, ARAZİ, Demirağ, and Yelkin (fixed on `autonomy-integration`); unmodeled physics classified `UNSUPPORTED` |
| **HYD-RL-08** | Multiple Fault Combinations | **DONE** | 4/4 controlled multi-fault matrix runs PASS (`docs/pilot-results/multi_fault_matrix_runs.csv`) |
| **HYD-RL-09** | Recovery Metrics | **DONE** | All 12 metrics with units (`docs/METRICS_DEFINITIONS.md`), zero masking of critical failures |
| **HYD-RL-10** | Automated Campaign Runner CLI | **DONE** | All 7 core subcommands (`validate`, `list`, `run`, `campaign`, `compare`, `replay`, `export`) verified with checkpoint resume |
| **HYD-RL-11** | Evidence Archive | **DONE** | SHA-256 sealed manifests + tamper detection + PII/token redaction + `Hydronom.Data` & Intelligence Lab v1.0 compatible export |
| **HYD-RL-12** | First Acceptance Pilot (Mavera 21-Run) | **DONE** | **21/21 PASS** across 7 Mavera conditions × 3 seeds (`1337`, `2026`, `4096`), all 3 fault proof stages verified (`docs/pilot-results/mavera_pilot_21_runs.csv`) |

---

## Package 02 Checklist (HYD-RL-13 .. HYD-RL-22) — COMPLETE

| Package | Priority | Component | Status | Verification Evidence |
|---|---|---|---|---|
| **HYD-RL-13** | P0 | Evidence Correctness | **DONE** | Eliminated all config-only `applied=true` shortcuts; independent runtime/telemetry/kinematics/proxy/proposal proof required; expected-vs-observed rejection reason matching; pure `--sil-session` delayed GPS honestly classified `INCONCLUSIVE` (GAP-05); `runtime_host_hydrust` captures exact `"Stale observation age ... > ...; fell back cleanly."`; causal attribution for sensor-delay vs energy-reserve |
| **HYD-RL-14** | P0 | Sensor Configuration Integrity | **DONE** | Explicit metadata (`ProfileConfigMode`, `ProfileModifiedFromOriginal`, `AddedAuxiliarySensors`, `RemovedSensors`); 5 separate Mavera sensor integrity scenarios (`mavera_sensor_cfg_01..05`); BUG-01 & BUG-02 historical reproducers separated from post-fix regression contracts via `DefectProbeRunner` (`DEFECT_REPRODUCED` vs `DEFECT_FIXED`) |
| **HYD-RL-15** | P0 | Version Comparison Runner | **DONE** | 10-dimension cross-commit comparator (`VersionComparisonRunner`) with all 6 verdicts (`IMPROVED`, `REGRESSED`, `UNCHANGED`, `INCONCLUSIVE`, `UNSUPPORTED`, `INVALID_COMPARISON`) and explicit comparison limitation reporting (including `runtime_host_hydrust` managed-assembly boundary) |
| **HYD-RL-16** | P1 | Failure Timeline | **DONE** | Studio Engineering Inspector compatible `hydronom.resilience_timeline.v1` JSON (`schemas/resilience-timeline.v1.schema.json`), automatically sealed into every evidence archive (`failure_timeline.json`) with zero fabricated events; sample in `docs/timeline-samples/mavera_pilot_02_timeline.json` |
| **HYD-RL-17** | P1 | Determinism Verification | **DONE** | `DeterminismVerifier` + `docs/DETERMINISM_SPEC.md`; bit-exact `maxDeltas = 0` verified across Mavera, Derun, and ARAZİ (`docs/determinism-results/*.json`), separating OS PID/RunId/wall-clock fields and pinpointing `FirstDivergenceTick` & `FirstDivergenceComponent` |
| **HYD-RL-18** | P1 | Resource & Performance Monitor | **DONE** | `ProcessResourceMonitor` (`System.Diagnostics.Process` @ 100 ms + `hydRustStepNs` p50/p95/p99 latency + wall vs sim RTF + orphan count); short pilot archived in `docs/monitor-results/mavera_monitor_pilot.json`; ready-to-run 3h/8h soak scripts (`scripts/run-soak-3h.ps1`, `scripts/run-soak-8h.ps1`) provided and NOT auto-started |
| **HYD-RL-19** | P1 | Automated Regression Campaign | **DONE** | 29-scenario inventory (`docs/regression-results/scenario_inventory.json`); **Stage A**: `42/42` Mavera executions (`42` baseline + `36` fault sub-runs = `78` sub-runs, **150 OS processes**, `0` orphans, `21 UNCHANGED`, `0 REGRESSED`); **Stage B**: `10/10` 5-family executions (`10` baseline + `10` fault sub-runs = `20` sub-runs, **40 OS processes**, `3 IMPROVED` [ARAZİ, Demirağ, Yelkin], `2 UNCHANGED` [Mavera, Derun], `0 REGRESSED`) |
| **HYD-RL-20** | P2 | Failure Minimization | **DONE** | Delta-debugging `FailureMinimizer` preserving original scenarios and re-verifying identical failure signatures; archived BUG-01 (`20s -> 5s`) and BUG-02 (`30s -> 5s`) reproducer bundles in `docs/reproducers/bug01/` and `docs/reproducers/bug02/` |
| **HYD-RL-21** | P2 | Fault Coverage Matrix | **DONE** | Machine-readable `docs/coverage/fault_coverage_matrix.json` & `.csv` across all 29 defined rows (`23` supported, `6` `UNSUPPORTED` openly included in denominator): **72.41%** verified of all defined (`21/29`), **91.30%** verified of supported (`21/23`), `0` `NOT_EXECUTED` |
| **HYD-RL-22** | P2 | Continuous Verification CLI & CI Guide | **DONE** | All 15 CLI commands live (`validate`, `list`, `run`, `campaign`, `compare`, `replay`, `export`, `compare-versions`, `reproduce`, `minimize`, `determinism`, `monitor`, `timeline`, `coverage`, `regression`) + standalone `docs/CI_INTEGRATION_GUIDE.md` (no changes to `.github/workflows/`) |

---

## Automated Verification Results (Post-Integration on `main @ 44c66353` — 6-Dimension Recovery Semantics)

- **Solution Build & Exact CI Command (`dotnet test verification/resilience-lab/Hydronom.ResilienceLab.sln -c Release`):** `0 Warnings, 0 Errors`
- **xUnit Suite (`Hydronom.ResilienceLab.Tests`):** **95 / 95 PASS** (`0 Failed, 0 Skipped`)
  - Preserved all Şap Şup integration fixes (`2807fe76`: historical `2a4a3af4` minimizer fixture + strict `DEFECT_FIXED` BUG-01 assertion + README guide)
  - Hardened BUG-02 probe to strict `Assert.Equal(DefectProbeStatus.DEFECT_FIXED, probe.Status)` on `main`
  - Added strict `SafeFailClosed` / `SafeReserveHold` / `SafeDegraded` vs temporal `Recovery` separation tests (`Negative08`, `Negative09`, `Negative10`) and CI-aligned `2a4a3af4 -> main` live isolated worker & BUG-01 `IMPROVED` tests
- **Full 23-Scenario 6-Dimension Single-Commit Coverage on `main @ 44c66353` (`docs/coverage/fault_coverage_matrix.csv`):**
  - `29` defined (`23` supported, `6` `UNSUPPORTED` retained), **`23/23` supported executed** (`0 NOT_EXECUTED`)
  - `InjectionVerified = 20` | `DetectionVerified = 20` | `ResponseVerified = 20` | `SafeHandlingVerified = 20`
  - **`RecoveryVerified = 8`** (strict temporal post-fault functional restoration only — NEVER inflated by `SafeFailClosed`/`SafeReserveHold`/`DetectionEvents > 0`!)
  - **`MissionCompletionVerified = 10`** (`2` baseline + `8` fault-recovered missions)
  - `NotApplicable(baseline) = 2` | `Inconclusive = 1` (`GAP-05` still open) | `ProvenanceConflict = 0`
  - `RegressionProtected = 20/29 (68.97%)` defined | `20/23 (86.96%)` supported
- **Cross-Version Verification (`2a4a3af4` historical → `main @ 44c66353`, `docs/regression-results/main_44c66353/`):**
  - **BUG-01 (`bug01_2a4a3af4_to_main.json`):** `BLOCKED_BY_RUNTIME` → **`PASS` (`IMPROVED`, `DEFECT_FIXED`)**, explicit JSON `null` estimates + `estimateAvailable=false`, `SafeHandling=VERIFIED`, `Recovery=NOT_APPLICABLE`, `MissionCompletion=NOT_VERIFIED`.
  - **Stage B 3-Seed (`stage_b_five_family_3seed_summary.json`, seeds `1337, 2026, 4096`):** `30/30` executions (`120` OS processes, `0` orphans, `0` regressions) — all 5 families (`ARAZİ`, `Demirağ`, `Derun`, `Mavera`, `Yelkin`) achieve `3/3 MissionCompleted` and `3/3 Recovered` (`15 UNCHANGED`, `0 REGRESSED`).
  - Historical `659868a6` and `2a4a3af4` archives preserved untouched under `docs/regression-results/`.

---

## Confirmed Production Findings & Contracts (No Production Files Modified)

1. **BUG-01 (`Program.SilSession.cs:453`):** Unhandled `System.ArgumentException` serializing `estX = double.NaN` on GPS-only loss without Depth (`EnableGps=false, EnableDepth=false`). Minimized reproducer bundle: `docs/reproducers/bug01/` (`20s -> 5s`).
2. **BUG-02 (`MissionObservabilityGate.cs` on `main @ 503438b6`):** Thrusterless Yelkin aborts on Tick 1 (`OBSERVABILITY_BLOCKED`) on `main`; verified **FIXED (`IMPROVED`)** on `development/autonomy-integration @ 659868a6`. Minimized reproducer bundle: `docs/reproducers/bug02/` (`30s -> 5s`).
3. **Missing Contracts (`docs/MISSING_INTEGRATION_CONTRACTS.md`, GAP-01..05):**
   - **GAP-01..04:** Unwired `SensorFaultInjector`, `ActuatorDynamicsModel`/`BatteryEnergyModel`, non-sailboat 2D wind, dynamic buoyancy/UGV lateral grip.
   - **GAP-05 (Package 02):** `Program.SilSession.cs:411-415` omits `SilProposal.DecisionExplanation`, preventing pure `--sil-session` from distinguishing stale-age fallback from other `CanEmitLive=false` causes (hence honestly classified `INCONCLUSIVE` in pure `--sil-session`, while verified via `runtime_host_hydrust`).
