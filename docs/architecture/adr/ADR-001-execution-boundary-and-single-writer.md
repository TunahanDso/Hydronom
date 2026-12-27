# ADR-001: Hydronom / HydroLink / HydRust Execution Boundary & Single-Writer Ownership (`HYD-B01`)

- **Status:** Accepted (`V2/R1`, `HYD-B01`)
- **Branch:** `development/f01-f02-core`
- **Governing Spec:** `docs/architecture/roadmap-v2/HYDRONOM_MASTER_V2.md` (§03, §04, §05, §18)

---

## 1. Architectural Decision

1. **Hydronom Core & Runtime** own perception, fusion, world model, mission/task authority, planning, decision, high-level motion targets, policy safety limits, and telemetry/recording.
2. **HydroLink** owns versioned, bounded, authenticated transport contracts between Hydronom and HydRust.
3. **HydRust** owns fast local target tracking, local thruster/actuator allocation, hardware device I/O (PWM/ESC/CAN/UART/SPI/I²C), and final local safety veto.
4. **C# `ActuatorManager` (`Hydronom.Runtime.Actuators.ActuatorManager`) is strictly isolated as the `ReferenceSil` simulation adapter.** It must NEVER be used for physical vehicle I/O (`Hil` / `Field`) or as a hidden writer in `IntegratedSil`, `Replay`, or `Shadow`.
5. **Single Mode, Single Writer Invariant:** Every Runtime session runs in exactly one `HydronomExecutionMode` (`ExecutionBoundaryPolicy`) and permits **at most one active actuation writer per `vehicleId`** via `VehicleActuationWriterRegistry`. Any second writer attempt or any physical I/O attempt in Sim/Replay/Shadow fails closed (`DUPLICATE_ACTUATION_WRITER` / `EXECUTION_BOUNDARY_VIOLATION`).

---

## 2. Production & Test Execution Chain Inventory (File & Symbol Level)

### 2.1 Production Entry Point (`src/Hydronom.Runtime/Program.cs`)

| Stage | File & Symbol | Inputs | Outputs | Writer / Authority | Mode Scope |
|---|---|---|---|---|---|
| 1. Bootstrap & Config | `Program.cs:RunRuntimeAsync` → `Program.Bootstrap.cs:ReadRuntimeOptions`, `ReadPhysicsOptions` | `appsettings.json`, `Configs/*.json` | `RuntimeOptions` (Sim-only guard), validated config `PhysicsOptions` | Config authority; rejects non-`Sim`, retired native C sensors, retired serial/Python/Twin | `ReferenceSil` |
| 2. Profile Binding | `VehicleProfileRuntimeBootstrapper.Bootstrap` → `ResolveEffectivePhysicsOptions` | `Vehicles/Profiles/*` | `ActiveVehicleContext`, `VehicleProfilePhysicsParameters` | `VehicleProfileValidator` (fail-closed) | `ReferenceSil` |
| 3. Motor / Actuator Setup | `Program.Modules.cs:CreateMotorController`, `CreateActuatorSystem` | `config`, `activeVehicleContext`, `VehicleActuationWriterRegistry` | `MockMotorController`, `ActuatorManager` (sole writer lease), `ActuatorBus` | `VehicleActuationWriterRegistry.AcquireWriter(..., CSharpReferenceSimAdapter, accessesPhysicalIo: false)` | `ReferenceSil` only; rejects `MotorController:Type != Mock` and `Actuator:Serial:*` |
| 4. Control Capability | `PlatformControlModule.SetCapabilityProfile` (`src/Hydronom.Core/Modules/Control/PlatformControlModule.cs`) | `ActiveVehicleContext.CapabilityProfile` | `ControlOutput` (`DecisionCommand` wrench) | Pure Core algorithm; **zero** hardware/channel/actuator I/O | Mode-agnostic (Core) |
| 5. Command Authority | `CommandServer.WithControlAuthority` + `RuntimeTaskAuthority` + `RuntimeWorldModel` | TCP `:5060` commands | `ControlAuthoritySnapshot`, task & world revisions | Exclusive authority lock | `ReferenceSil` |
| 6. Final Host Gate | `SimulationActuationGate.Tick` (`src/Hydronom.Runtime/Control/SimulationActuationGate.cs`) | `authority`, `SimulationControlSnapshot`, `AutomaticControlCandidate`, `manual`, `SafetyLimiter` | `SimulationActuationResult` | Sole caller of `ActuatorManager.Apply(limited.Output)` and `ActuatorManager.Neutralize` | `ReferenceSil` only; never grants physical I/O authority |
| 7. Virtual Allocation | `ActuatorManager.Apply` (`src/Hydronom.Runtime/Actuators/ActuatorManager.cs`, `.Allocation.cs`) | `DecisionCommand` (body wrench) | `VehicleState` wrench (`LastForceBody`, `LastTorqueBody`), `ActuatorAllocationReport`, `MockMotorController.ApplyAsync` | Sole `ReferenceSil` virtual writer | `ReferenceSil` only |
| 8. Physics Integration | `Program.SyntheticPhysics.cs:IntegrateSyntheticStateIfNeeded` → `VehicleState.IntegrateMarine` | `gated.WrenchState`, `PhysicsOptions`, `WorldOptions` | Committed `SimulationControlSnapshot` via `SimulationControlState.CommitSynthetic` | Simulation truth owner | `ReferenceSil` |
| 9. Telemetry & Sensors | `Program.RuntimeTelemetry.cs:CreateRuntimeTelemetryRuntime` → `RuntimeTelemetryPipeline`, `Program.OpsTelemetry.cs:TryPublishOpsTelemetryFramesAsync` | `SimulationControlSnapshot` → `PhysicsTruthProvider` → `CSharpSensorRuntime` → `FusionRuntimeHost` | `RuntimeTelemetrySummary` + Ops NDJSON frames on TCP `:5055` | Read-only observation & projection; zero actuation write | `ReferenceSil` |

### 2.2 Alternative Entry Points & Supporting Projects Audited

| Project | Entry / Key Symbol | Role | Physical Actuation Access? |
|---|---|---|---|
| `src/Hydronom.Core/Communication/Transport/SerialRf/*` | `SerialRfHydronomPacketTransport` (`System.IO.Ports.SerialPort`) | Optional RF telemetry/packet framing transport library (NOT referenced by Runtime actuation, control, or simulation loop) | **No** (telemetry transport only; never called from `ActuatorManager`, `SimulationActuationGate`, or `PlatformControlModule`) |
| `src/Hydronom.Runtime/Actuators/LoggerActuator.cs` | `LoggerActuator : IActuator` | Diagnostic console logger | **No** |
| `src/Hydronom.Runtime/Actuators/MotorControllerActuator.cs` | `MotorControllerActuator : IActuator` | Legacy adapter wrapping `IMotorController` (not wired in `Program.cs`) | **No** (`MockMotorController` is the sole `IMotorController` implementation in `src/`) |
| `src/Hydronom.Runtime/Buses/ActuatorBus.cs` | `ActuatorBus : IActuatorBus` | Legacy fan-out wrapper; **not** used as a second writer in `Program.cs` (`SimulationActuationGate` drives `ActuatorManager` directly) | **No** |
| `src/Hydronom.ControlApp` | `Program.cs` | Standalone console operator client sending JSON commands over TCP | **No** (TCP client only) |
| `src/Hydronom.GroundStation` | `Program.cs` | Ground station service/AI helper | **No** |
| `src/HydronomOps.Gateway` | `Program.cs` | HTTP/WebSocket ops gateway (depends only on `Hydronom.Contracts`) | **No** |
| `src/Hydronom.Studio` | `App.axaml.cs` | .NET/Avalonia desktop application (depends only on `Hydronom.Studio.Client`) | **No** |
| `tests/*` | 32 standalone smoke tests + 3 xUnit projects (`Architecture.Tests`, `Core.Tests`, `Runtime.Tests`) | Automated verification suites; hardware RF smoke test explicitly isolated as `mode=hardware` in `scripts/smoke-inventory.json` | **No** (software tests use `MockMotorController` and loopback only) |

---

## 3. Mode × Source × Writer Matrix (Enforced by `ExecutionBoundaryPolicy`)

| `HydronomExecutionMode` | State Source for Decisions | Permitted Sole Writer | Physical I/O Allowed? |
|---|---|---|---|
| `ReferenceSil` | Labelled Simulation Truth | `CSharpReferenceSimAdapter` (`ActuatorManager`) | **No** |
| `EstimatedSil` | Estimated State Only | `VirtualComparisonAdapter` | **No** |
| `IntegratedSil` | Estimated State Only | `HydroLinkHydRustHost` | **No** |
| `Replay` | Recorded Events | `None` (output disabled) | **No** |
| `Shadow` | Copied Observations | `None` (output disabled) | **No** |
| `Hil` | Authorized Bench Measurements | `HydRustPhysicalTarget` | Yes (HydRust only, never C#) |
| `Field` | Authorized Vehicle Measurements | `HydRustPhysicalTarget` | Yes (HydRust only, never C#) |

---

## 4. Verification Gates

- **Compiled boundary tests (`tests/Hydronom.Architecture.Tests/ExecutionBoundaryTests.cs`):**
  - Verifies zero `System.IO.Ports` / `SerialPort` references inside `Hydronom.Runtime` assembly or source.
  - Verifies `PlatformControlModule` has zero references to `ActuatorManager`, `IMotorController`, `IActuator`, or hardware channel I/O.
  - Verifies `MockMotorController` is the sole `IMotorController` implementation across `src/`.
- **Runtime single-writer & negative counter-example tests (`tests/Hydronom.Runtime.Tests/ExecutionBoundaryRuntimeTests.cs`):**
  - Deliberately registering a second writer for the same vehicle throws `DUPLICATE_ACTUATION_WRITER`.
  - Deliberately requesting physical I/O in any Sim/Replay/Shadow mode throws `EXECUTION_BOUNDARY_VIOLATION`.
  - Deliberately registering `CSharpReferenceSimAdapter` outside `ReferenceSil` throws `EXECUTION_BOUNDARY_VIOLATION`.
