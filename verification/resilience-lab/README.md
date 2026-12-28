# Hydronom System Resilience & Automated Verification Lab

**Module path:** `verification/resilience-lab/`  
**Target:** Hydronom V2.2 (`main` + read-only cross-checks against `development/autonomy-integration`)  
**Stack:** Independent `.NET 8` solution (`Hydronom.ResilienceLab.sln`) + local controlled HydroLink HR/2 proxy (`Hydronom.ResilienceLab.LinkProxy`) + xUnit verification suite (`Hydronom.ResilienceLab.Tests`)

> Zero modifications to `Hydronom.sln`, `Hydronom.Core`, `Hydronom.Runtime`, `Hydronom.Simulation`, `Hydronom.AI`, `Hydronom.Studio`, `HydRust`, `HydroLink`, `visualization/`, `research/intelligence-lab/`, or central CI workflows.

---

## Implemented Packages (HYD-RL-01 .. HYD-RL-12)

- **HYD-RL-01 — Scenario Definition Engine:** Versioned JSON scenario schema (`schemas/resilience-scenario.v1.schema.json`), strict validator (`INVALID_CONFIGURATION`), deterministic SHA-256 scenario digest, and 5 fault triggers (`SimulationTimestamp`, `TickIndex`, `MissionProgress`, `WaypointArrival`, `RuntimeEvent`).
- **HYD-RL-02 — Baseline Runner:** Always runs a fault-free baseline reference experiment first under identical seed/configuration via real `Hydronom.Runtime.dll --sil-session` + external `hydrust-host` OS processes, recording PIDs, digests, Git SHA, position/health histories, and recovery events.
- **HYD-RL-03 — Sensor Fault Campaign:** End-to-end Runtime tests for supported sensor faults (`static_loss`, `delayed_observation_age_bias`, `range_noise`), honest `UNSUPPORTED` classification for unwired mid-mission `--sil-session` sensor faults, and dedicated `CoreSimulationSubsystem` verification for `SensorFaultInjector` + `CDSE` + `StateAuthorityManager` + `MissionObservabilityGate`.
- **HYD-RL-04 — Virtual Actuator Faults:** Virtual-only (`OutputDomainCode == 1`) tests for unarmed veto (`actuator_unavailable`), `hydrust-host` `ConstrainedAllocator` saturation, controlled HR/2 virtual proxy degradation/asymmetry/lag (`ProductionSilWithLinkProxy`), and direct `ActuatorDynamicsModel` subsystem verification. Zero physical hardware access.
- **HYD-RL-05 — Process & Link Reliability:** Controlled local HR/2 `LinkProxy` testing link interruption, latency timeout, packet loss, CRC corruption, host unexpected exit, plus live `Hydronom.Runtime` + `hydrust-host` graceful shutdown/restart and orphan PID (`== 0`) verification.
- **HYD-RL-06 — Energy Degradation:** Real Runtime battery reserve threshold crossing, eco-cruise arbitration, `EnergyReserveReached` vs `MissionCompleted`/`MissionAborted`/`MissionTimeout` separation, and anti-gaming immobility guard (`energyEfficiencyClaimValid = false` when path < `0.50 m`).
- **HYD-RL-07 — Environmental Disturbance:** Telemetry-verified environmental disturbances across all 5 families (Mavera cross/oscillating current, Derun underwater current, ARAZİ ground slip, Demirağ crosswind + payload mass, Yelkin reduced/oscillating wind), with honest `UNSUPPORTED` reporting for unmodeled physics.
- **HYD-RL-08 — Multi-Fault Combinations:** Small controlled compound fault matrix comparing compound effects against single-fault baselines (`mavera_multi_current_and_low_energy`, `mavera_multi_current_and_asymmetric_actuator`, `demirag_crosswind_and_payload`).
- **HYD-RL-09 — Recovery Metrics:** All 12 metrics with mathematical definitions & units (`docs/METRICS_DEFINITIONS.md`) and zero masking of critical architectural failures.
- **HYD-RL-10 — Automated Campaign Runner (`hydronom-resilience`):** Resumable CLI with `validate`, `list`, `run`, `campaign`, `compare`, `replay`, and `export`, isolated working directories, and automatic process cleanup.
- **HYD-RL-11 — Evidence Archive:** SHA-256 sealed manifests (`manifest.json` + `SHA256SUMS.txt`), automatic redaction of local paths/usernames/tokens, plus `Hydronom.Data` (`RunArchiveManifestV1`) and Intelligence Lab v1.0 compatible exports.
- **HYD-RL-12 — First Acceptance Pilot (Mavera 21-run Pilot):** 7 Mavera conditions × 3 deterministic seeds (`1337`, `2026`, `4096`) with mandatory 3-stage fault proof (`Requested` → `Applied` → `Observed`).

---

## PowerShell Quickstart (Windows)

### 1. Build Prerequisites (Production Runtime, HydRust Host, and Resilience Lab)
```powershell
.\verification\resilience-lab\scripts\build-prerequisites.ps1
```

### 2. Validate & List Scenarios
```powershell
$cli = ".\verification\resilience-lab\Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"
dotnet $cli validate .\verification\resilience-lab\scenarios
dotnet $cli list .\verification\resilience-lab\scenarios --family Mavera
```

### 3. Run a Single Scenario (Baseline + Fault + Sealed Evidence)
```powershell
dotnet $cli run .\verification\resilience-lab\scenarios\mavera\mavera_pilot_05_link_interruption.json --seed 1337 --out .\out_link
```

### 4. Run the 21-Run Mavera Acceptance Pilot Campaign (Resumable)
```powershell
.\verification\resilience-lab\scripts\run-mavera-pilot.ps1 -OutDir .\pilot_out
```

### 5. Replay, Compare, and Export Evidence Archives
```powershell
dotnet $cli replay .\pilot_out\runs\<run_dir> --verify-only
dotnet $cli compare .\pilot_out\runs\<baseline_run_dir> .\pilot_out\runs\<fault_run_dir>
dotnet $cli export .\pilot_out\runs --out .\pilot_export --format all
```

### 6. Run the Automated xUnit Verification Suite
```powershell
.\verification\resilience-lab\scripts\run-resilience-tests.ps1
```

---

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Production Capability & Fault Support Matrix](docs/CAPABILITY_AND_SUPPORT_MATRIX.md)
- [Recovery Metrics Definitions](docs/METRICS_DEFINITIONS.md)
- [Missing Production Integration Contracts](docs/MISSING_INTEGRATION_CONTRACTS.md)
- [Production Findings & Confirmed Defects (BUG-01, BUG-02)](docs/PRODUCTION_FINDINGS.md)
- [Development Status](DEVELOPMENT_STATUS.md)
