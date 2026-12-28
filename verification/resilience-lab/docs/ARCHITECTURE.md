# Hydronom System Resilience Lab — Architecture

## Purpose

`verification/resilience-lab/` is an independent, self-contained `.NET 8` automated verification and fault-injection framework for Hydronom V2.2. It executes repeatable resilience experiments against the real production `Hydronom.Runtime` and external `hydrust-host` OS processes without modifying `Hydronom.sln`, production runtime projects, HydRust, HydroLink, Studio, Visualization, Intelligence Lab, or central CI workflows.

## Module Layout

```text
verification/resilience-lab/
├── Hydronom.ResilienceLab.sln
├── Hydronom.ResilienceLab/             # Core engine + `hydronom-resilience` CLI
│   ├── Domain/                         # Scenario contract, validator, taxonomy, capability matrix
│   ├── Execution/                      # Baseline/fault runner, live process supervisor, subsystem verifier, campaign orchestrator
│   ├── Metrics/                        # Standardized HYD-RL-09 recovery metrics & run comparator
│   └── Evidence/                       # SHA-256 sealed evidence archives, PII/token redaction, replay & export
├── Hydronom.ResilienceLab.LinkProxy/   # Controlled local HydroLink HR/2 fault-injection proxy
├── Hydronom.ResilienceLab.Tests/       # Automated xUnit verification suite
├── scenarios/                          # Versioned JSON scenarios (5 families + multi-fault + campaigns)
├── schemas/                            # JSON Schemas for scenario & evidence manifest contracts
├── scripts/                            # PowerShell helper scripts for Windows workflows
└── docs/                               # Capability matrix, metric formulas, missing contracts, production findings
```

## Execution Boundaries (Strict Provenance Separation)

Every experiment explicitly declares and records its `ExecutionScope`:

1. **`ProductionSilTwoProcess`**: Launches a real separate `Hydronom.Runtime.dll --sil-session <config.json>` OS process connected over binary HydroLink HR/2 stdio framing to a real separate `hydrust-host` OS process. Runs a fault-free baseline first under identical seed/inputs, then runs the fault configuration.
2. **`ProductionSilWithLinkProxy`**: Launches real `Hydronom.Runtime.dll --sil-session` connected through our controlled local `Hydronom.ResilienceLab.LinkProxy` process wrapping the real `hydrust-host` OS process. Enables deterministic HR/2 link interruption, latency, packet loss, CRC corruption, host crash, and virtual-domain (`OutputDomainCode == 1`) actuation perturbation with exact frame-level proof logging.
3. **`ProductionLiveProcessSupervision`**: Launches real live `Hydronom.Runtime.dll` (TCP CommandServer + TCP Telemetry + external `hydrust-host`) for graceful shutdown/restart lifecycle verification, orphan PID counting, and unexpected child-host termination fail-closed verification.
4. **`CoreSimulationSubsystem`**: Directly verifies production `Hydronom.Core` and `Hydronom.Simulation` classes (`SensorFaultInjector`, `CapabilityDrivenStateEstimator`, `StateAuthorityManager`, `MissionObservabilityGate`, `ActuatorDynamicsModel`, `BatteryEnergyModel`). Explicitly separated from two-process `--sil-session` execution so subsystem results are never misrepresented as full-runtime support.

## Safety & Isolation Guarantees

- **Zero physical hardware access**: Every execution runs strictly in `Simulation:Mode = Sim`, `MotorController:Type = Mock`, and `OutputDomainCode = 1 (VirtualSimulation)`.
- **Zero unrelated process interference**: `ProcessSupervisor` tracks and cleans up ONLY processes spawned by the current Resilience Lab run.
- **Mandatory 3-Stage Fault Proof**: Every fault test records `(1) FaultRequested`, `(2) FaultApplied`, and `(3) SystemResponseObserved`. A fault test cannot be classified `PASS` unless all three are evidenced.
- **No silent PASS on unsupported capabilities**: Any scenario referencing a fault type or physical disturbance not wired into production Runtime is deterministically classified `UNSUPPORTED` with an explicit missing-contract reference.
