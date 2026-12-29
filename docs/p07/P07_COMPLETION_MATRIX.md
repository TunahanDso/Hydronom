# P07 completion matrix

Branch: `development/grok-atlas-p07-completion`  
Base: `b34d100593a2a4426144cb5c77c9fac0241d3734` (`development/system-integrity-p07`)  
Gemini history is preserved. This package completes remaining gaps without rewriting working P07 parts.

Status values: **Complete**, **Partial**, **Open**.

| ID | Topic | Status at takeover (`b34d1005`) | Status after this package | Evidence |
|---|---|---|---|---|
| P07-01 | Gateway → Runtime command delivery and ACK honesty | Partial. Bridge registered; default closed; fail-closed ACK present. | Partial / operationally complete when enabled. Default remains fail-closed without keys. Real process test delivers Arm through the signed bridge. | `P07CompletionProcessTests.RealGatewayAndRuntimeProcesses_DeliverAuthenticatedArmThroughSignedBridge` |
| P07-02 | CommandServer identity and authorization | Partial. Auth implemented; Foundation CI red because harnesses sent unsigned commands and no HMAC key. | Complete for SIL/CI. Auth stays required. Tests and harnesses use the authenticated path. Concurrent client cap added. | Security tests 14/14; process tests; lifecycle smoke |
| P07-03 | Telemetry source, vehicle identity, connection isolation | Complete on P07. | Complete. No rewrite. | Existing `P07SystemIntegrityTests` P07-03 |
| P07-04 | Resilience Lab CI stability | Partial. Temp-dir race fixed. Live process runner still sent unsigned Arm. Linux link-proxy shim was not executable. | Complete for the issues found here. Live runner signs commands. Linux shim is executable. Isolation race remains as Gemini left it. | Resilience real-process 19/19 locally; HydRl20 still needs the CI pinned worktree |
| P07-05 | TCP port and endpoint consistency | Complete on P07 (`RuntimeTcpOptions` defaults 5055/5060/5061). | Complete. | Existing validator and options |
| P07-06 | Loopback and safe network defaults | Complete on P07. Null remote IP fails closed. | Complete. | Existing P07-05/06 tests |
| P07-07 | Persistent audit logging | Complete on P07 (disk NDJSON default). | Complete. | Existing P07-07 test |
| P07-08 | Rate limiting and operator lease ownership | Complete on P07. EmergencyStop bypasses rate limit. | Complete. | Existing P07-08 test |
| P07-09 | HydRust actuator profile integrity | Complete on P07. Missing motor capacity fails closed. | Complete. Timing fix did not revert this. | `P07ActuatorProfileIntegrityTests` |
| P07-10 | Safe key configuration and test isolation | Complete on P07. Placeholder keys rejected. | Complete. Tests use ephemeral keys, not committed production secrets. | Existing P07-10 test |
| P07-11 | Exception handling and resource lifecycle | Partial. Error counters present; CommandServer had no client cap. | Complete for the remaining cap. | `P07_02_CommandServer_RejectsExcessConcurrentClients` |
| P07-12 | Dependency and character encoding | Partial. Dependabot added. Some smoke readers used default encoding. | Complete for CommandServer/lifecycle UTF-8 readers. Dependabot unchanged. | Lifecycle smoke PASS |

## Foundation CI

Takeover SHA `b34d1005` Foundation CI failed 9 acceptance tests because CommandServer required authentication and the HMAC key was unset. The fix is authenticated harnesses plus an ephemeral test key in the process environment. Authorization was not relaxed.

## Timing

Windows HydRust timeouts on earlier PR #37/#40 runs match Claude's diagnosis: `ReadAsync` on a child-process pipe waits for a thread-pool worker. This branch applies the same dedicated reader-thread approach already used on `development/autonomy-core-p04` and `development/operation-blue-horizon`. Timeouts were not raised.

## Out of scope / still open

- HydRust MCU/HIL adapter, host lease watchdog, live HydroLink session binding (ATLAS-001/003/004).
- Default Gateway command bridge remains off until operators configure keys and enable it.
- Full solution regression is deferred to the coordinator.
- 8-hour soak was not run.
