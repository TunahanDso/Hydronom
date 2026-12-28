# Hydronom System Resilience & Automated Verification Lab

**Module path:** `verification/resilience-lab/`  
**Target:** Hydronom V2.2 (`main` + cross-version comparisons against `development/autonomy-integration`)  
**Stack:** Independent `.NET 8` solution (`Hydronom.ResilienceLab.sln`) + local controlled HydroLink HR/2 proxy (`Hydronom.ResilienceLab.LinkProxy`) + xUnit verification suite (`Hydronom.ResilienceLab.Tests`)

> Zero modifications to `Hydronom.sln`, `Hydronom.Core`, `Hydronom.Runtime`, `Hydronom.Simulation`, `Hydronom.AI`, `Hydronom.Studio`, `HydRust`, `HydroLink`, `visualization/`, `research/intelligence-lab/`, or central CI workflows.

---

## Implemented Packages

### Package 01 — Core Resilience Infrastructure (HYD-RL-01 .. HYD-RL-12)
- **HYD-RL-01 — Scenario Definition Engine:** Versioned JSON scenario schema (`schemas/resilience-scenario.v1.schema.json`), strict validator (`INVALID_CONFIGURATION`), deterministic SHA-256 scenario digest, and 5 fault triggers (`SimulationTimestamp`, `TickIndex`, `MissionProgress`, `WaypointArrival`, `RuntimeEvent`).
- **HYD-RL-02 — Baseline Runner:** Fault-free baseline reference run before every fault experiment via real `Hydronom.Runtime.dll --sil-session` + external `hydrust-host` OS processes, recording PIDs, digests, Git SHA, position/health histories, and recovery events.
- **HYD-RL-03 — Sensor Fault Campaign:** End-to-end Runtime tests for supported sensor faults, honest `UNSUPPORTED` classification for unwired mid-mission `--sil-session` sensor faults, and dedicated `CoreSimulationSubsystem` verification for `SensorFaultInjector` + `CDSE` + `StateAuthorityManager` + `MissionObservabilityGate`.
- **HYD-RL-04 — Virtual Actuator Faults:** Virtual-only (`OutputDomainCode == 1`) tests for unarmed veto, `hydrust-host` `ConstrainedAllocator` saturation, controlled HR/2 virtual proxy degradation/asymmetry/lag, and `ActuatorDynamicsModel` subsystem verification. Zero physical hardware access.
- **HYD-RL-05 — Process & Link Reliability:** Controlled local HR/2 `LinkProxy` testing link interruption, latency timeout, packet loss, CRC corruption, host unexpected exit, plus live `Hydronom.Runtime` + `hydrust-host` graceful shutdown/restart and `0` orphan PID verification.
- **HYD-RL-06 — Energy Degradation:** Real Runtime battery reserve threshold crossing, eco-cruise arbitration, `EnergyReserveReached` vs `MissionCompleted`/`MissionAborted`/`MissionTimeout` separation, and anti-gaming immobility guard.
- **HYD-RL-07 — Environmental Disturbance:** Telemetry-verified environmental disturbances across all 5 families (Mavera, Derun, ARAZİ, Demirağ, Yelkin) with honest `UNSUPPORTED` reporting for unmodeled physics.
- **HYD-RL-08 — Multi-Fault Combinations:** Small controlled compound fault matrix comparing compound effects against single-fault baselines.
- **HYD-RL-09 — Recovery Metrics:** All 12 metrics with mathematical definitions & units (`docs/METRICS_DEFINITIONS.md`) and zero masking of critical architectural failures.
- **HYD-RL-10 — Automated Campaign Runner (`hydronom-resilience`):** Resumable CLI with isolated working directories and automatic child process cleanup.
- **HYD-RL-11 — Evidence Archive:** SHA-256 sealed manifests (`manifest.json` + `SHA256SUMS.txt`), automatic redaction of local paths/usernames/tokens, plus `Hydronom.Data` and Intelligence Lab v1.0 compatible exports.
- **HYD-RL-12 — First Acceptance Pilot (Mavera 21-run Pilot):** 7 Mavera conditions × 3 deterministic seeds (`1337`, `2026`, `4096`) with mandatory 3-stage fault proof (`Requested` → `Applied` → `Observed`).

### Package 02 — Continuous Verification & Failure Analysis (HYD-RL-13 .. HYD-RL-22)
- **HYD-RL-13 — Evidence Correctness:** Eliminated all config-only `applied=true` shortcuts; enforces independent application proof (`RuntimeLog`, `Telemetry`, `Kinematics`, `LinkProxy`, `PredictiveDecisionProposal`), expected-vs-observed rejection reason matching, `INCONCLUSIVE` when proof is absent (e.g. GAP-05), and causal sensor-delay vs energy-reserve verification.
- **HYD-RL-14 — Sensor Configuration Integrity:** Explicit profile mutation metadata (`ProfileConfigMode`, `ProfileModifiedFromOriginal`, `AddedAuxiliarySensors`, `RemovedSensors`), 5 separate Mavera sensor scenarios (`mavera_sensor_cfg_01..05`), and separated BUG-01/BUG-02 historical reproducers vs post-fix regression contracts (`DefectProbeRunner`).
- **HYD-RL-15 — Version Comparison Runner:** Independent 10-dimension cross-commit comparator (`IMPROVED`, `REGRESSED`, `UNCHANGED`, `INCONCLUSIVE`, `UNSUPPORTED`, `INVALID_COMPARISON`) with explicit profile-change and execution-mode limitation reporting.
- **HYD-RL-16 — Failure Timeline:** Studio Engineering Inspector compatible `hydronom.resilience_timeline.v1` JSON (`schemas/resilience-timeline.v1.schema.json`), auto-sealed into every archive (`failure_timeline.json`), never fabricating missing events.
- **HYD-RL-17 — Determinism Verification:** Repeated-run bit-exact comparator (`DeterminismVerifier`, `docs/DETERMINISM_SPEC.md`) separating non-deterministic OS fields and pinpointing `FirstDivergenceTick` & `FirstDivergenceComponent`.
- **HYD-RL-18 — Resource & Performance Monitor:** Independent OS resource sampler (`ProcessResourceMonitor` @ 100 ms: CPU, Working Set, Private/Peak Memory, Threads, Handles, wall vs sim RTF, tick latency `p50/p95/p99`, orphan count) plus ready-to-run 3h/8h soak scripts (`scripts/run-soak-3h.ps1`, `scripts/run-soak-8h.ps1` — NOT auto-started).
- **HYD-RL-19 — Automated Regression Campaign:** 29-scenario inventory + Stage A (42 Mavera executions across 2 commits) + Stage B (5 vehicle families across 2 commits) with separate baseline/fault sub-run and OS process counts.
- **HYD-RL-20 — Failure Minimization:** Automated delta-debugging minimizer (`FailureMinimizer`) preserving original failing scenarios, re-verifying exact failure signatures, and emitting redacted reproducer bundles (`docs/reproducers/bug01/`, `docs/reproducers/bug02/`).
- **HYD-RL-21 — Fault Coverage Matrix:** Machine-readable `docs/coverage/fault_coverage_matrix.json` & `.csv` across vehicle families and fault categories, keeping `UNSUPPORTED` rows transparently in overall coverage denominators.
- **HYD-RL-22 — Continuous Verification CLI & CI Guide:** 15 CLI commands + standalone `docs/CI_INTEGRATION_GUIDE.md` (no changes to `.github/workflows/`).

---

## PowerShell Quickstart (Windows)

### 1. Build Prerequisites (Production Runtime, HydRust Host, and Resilience Lab)
```powershell
.\verification\resilience-lab\scripts\build-prerequisites.ps1
```

### 2. Core Commands (Package 01)
```powershell
$cli = ".\verification\resilience-lab\Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"
dotnet $cli validate .\verification\resilience-lab\scenarios
dotnet $cli list .\verification\resilience-lab\scenarios --family Mavera
dotnet $cli run .\verification\resilience-lab\scenarios\mavera\mavera_pilot_05_link_interruption.json --seed 1337 --out .\out_link
.\verification\resilience-lab\scripts\run-mavera-pilot.ps1 -OutDir .\pilot_out
dotnet $cli replay .\pilot_out\runs\<run_dir> --verify-only
dotnet $cli compare .\pilot_out\runs\<baseline_run_dir> .\pilot_out\runs\<fault_run_dir>
dotnet $cli export .\pilot_out\runs --out .\pilot_export --format all
```

### 3. Continuous Verification & Failure Analysis Commands (Package 02)
```powershell
$cli = ".\verification\resilience-lab\Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"

# Cross-version comparison (HYD-RL-15)
dotnet $cli compare-versions .\verification\resilience-lab\scenarios\yelkin\yelkin_reduced_and_oscillating_wind.json `
  --baseline-repo "$env:USERPROFILE\Hydronom-Resilience-Lab" `
  --candidate-repo "$env:USERPROFILE\Hydronom-Autonomy-Integration-RO" --seed 1337

# Automated Stage A (42 runs) + Stage B 3-Seed (30 runs, 5 families) Regression Campaign (HYD-RL-19)
dotnet $cli regression `
  --baseline-repo "$env:USERPROFILE\Hydronom-Resilience-Lab" `
  --candidate-repo "$env:USERPROFILE\Hydronom-Autonomy-Integration-2a4a3af4-RO" `
  --stage all --require-pinned-candidate --out .\regression_out

# Single-Commit Provenance Fault Coverage Matrix (HYD-RL-21)
dotnet $cli coverage --scenarios .\verification\resilience-lab\scenarios --commit <commit_sha> --results .\regression_out --out .\coverage_out

# Failure Reproduction & Delta-Debugging Minimization (HYD-RL-20)
dotnet $cli reproduce .\verification\resilience-lab\scenarios\mavera\mavera_bug01_gps_only_loss_nan_crash.json --seed 1337
dotnet $cli minimize .\verification\resilience-lab\scenarios\mavera\mavera_bug01_gps_only_loss_nan_crash.json --seed 1337 --out .\repro_bug01

# Determinism, Resource Monitor, Failure Timeline & Coverage Matrix (HYD-RL-16, 17, 18, 21)
dotnet $cli determinism .\verification\resilience-lab\scenarios\mavera\mavera_pilot_01_normal.json --runs 3 --seed 1337
dotnet $cli monitor .\verification\resilience-lab\scenarios\mavera\mavera_pilot_01_normal.json --seed 1337
dotnet $cli timeline .\verification\resilience-lab\scenarios\mavera\mavera_pilot_02_gps_loss.json --seed 1337 --out .\timeline.json
dotnet $cli coverage --scenarios .\verification\resilience-lab\scenarios --results .\verification\resilience-lab\docs --out .\coverage_out

# Optional Long-Duration Soak Scripts (HYD-RL-18 — manual opt-in only)
# .\verification\resilience-lab\scripts\run-soak-3h.ps1 -OutDir .\soak_3h_out
# .\verification\resilience-lab\scripts\run-soak-8h.ps1 -OutDir .\soak_8h_out
```

### 4. Run the Automated xUnit Verification Suite (82 Tests)
```powershell
.\verification\resilience-lab\scripts\run-resilience-tests.ps1
```

---

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Production Capability & Fault Support Matrix](docs/CAPABILITY_AND_SUPPORT_MATRIX.md)
- [Recovery Metrics Definitions](docs/METRICS_DEFINITIONS.md)
- [Determinism Specification & Physical Tolerances](docs/DETERMINISM_SPEC.md)
- [CI Integration Guide (Standalone)](docs/CI_INTEGRATION_GUIDE.md)
- [Missing Production Integration Contracts (GAP-01..05)](docs/MISSING_INTEGRATION_CONTRACTS.md)
- [Production Findings & Confirmed Defects (BUG-01, BUG-02)](docs/PRODUCTION_FINDINGS.md)
- [Regression Results (Stage A 42-Run & Stage B 5-Family)](docs/regression-results/)
- [Minimized Defect Reproducer Bundles (BUG-01, BUG-02)](docs/reproducers/)
- [Fault Coverage Matrix (JSON / CSV)](docs/coverage/)
- [Development Status](DEVELOPMENT_STATUS.md)

### Reproducing the historical crash test

Run the suite on a named branch for the moving-ref rejection test. From the repository root, prepare the detached historical fixture once in PowerShell. Use a clean worktree. The minimizer tests the original crash there while the current production probe requires DEFECT_FIXED.

```powershell
$old = '2a4a3af44042b144d9d5f402310e2580e47f3454'
$dir = Join-Path $HOME 'Hydronom-Autonomy-Integration-2a4a3af4-RO'
git worktree add --detach $dir $old
Push-Location $dir
cargo build --manifest-path hydrust/Cargo.toml -p hydrust-host --release --locked
dotnet build src/Hydronom.Runtime -c Release
Pop-Location
cargo build --manifest-path hydrust/Cargo.toml -p hydrust-host --release --locked
dotnet build src/Hydronom.Runtime -c Release
dotnet test verification/resilience-lab/Hydronom.ResilienceLab.sln -c Release
```
