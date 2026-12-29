# Possible file conflicts with `development/operation-blue-horizon`

Compared at Blue Horizon SHA `76eb5d692d5d794e3d92e7c14729b7087f151bf8` against this P07 completion branch.

These files are edited on both sides relative to `main`. Integration should be done by the coordinator; this package does not modify Claude's branch.

| File | Why it can conflict |
|---|---|
| `src/Hydronom.Runtime/CommandServer.cs` | P07 authentication, lease, and client cap versus Blue Horizon command handling. |
| `src/Hydronom.Runtime/Execution/HydRustHostProcessExecutor.cs` | P07 actuator integrity plus the shared dedicated reader-thread timing fix. Blue Horizon also carries actuator-health ACK fields. |
| `src/Hydronom.Runtime/Program.cs` | P07 CommandServer/bridge wiring versus fleet-node and Blue Horizon Runtime changes. |
| `src/HydronomOps.Gateway/Program.cs` | P07 bridge/audit registration versus fleet Gateway endpoints. |
| `tests/Hydronom.Runtime.LifecycleSmokeTest/Program.cs` | P07 authenticated smoke path versus Blue Horizon lifecycle edits. |
| `tests/Hydronom.Autonomy.AcceptanceTests/ProcessEndToEndTests.cs` | Authenticated process E2E versus Blue Horizon process-test edits. |
| `tests/Hydronom.Autonomy.AcceptanceTests/RealProcessHydRustIntegrationTests.cs` | Authenticated HydRust process harness versus Blue Horizon harness edits. |

No conflict is expected in `Hydronom.sln` or `.github/workflows` from this package, because those files were not changed here.
