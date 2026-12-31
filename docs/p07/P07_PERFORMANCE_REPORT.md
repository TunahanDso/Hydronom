# P07 isolated SIL performance report

Measured on Linux x86_64 after the dedicated HydRust stdout reader change.

| Item | Value |
|---|---|
| Code under test | `development/grok-atlas-p07-completion` after timing commit `5e82b64f` |
| Runtime | Release `net8.0` |
| .NET SDK used locally | 10.0.405 targeting `net8.0` (workflow requests `8.0.x`; GitHub runners also have a newer SDK) |
| Rust | `rustc 1.101.0` (`hydrust-host` Release) |
| Seed | 1337 |
| Tick | 20 ms |
| HydRust read timeout | 1500 ms (not raised) |
| Profile | `hydronom_usv_mavera_2026` |
| Warmup | 8 ticks, then timed `StepOnceAsync` wall samples |

These are wall times of one Runtime step with HydRust enabled. They are not MCU WCET numbers.

## Latency

| Scenario | n | P50 ms | P95 ms | P99 ms | Max ms | CPU workers |
|---|---|---|---|---|---|---|
| Low CPU, single host | 80 | 0.556 | 1.193 | 1.507 | 1.521 | 0 |
| High CPU, single host | 80 | 7.088 | 12.137 | 14.772 | 17.178 | 8 |
| Three concurrent hosts, A | 40 | 0.843 | 1.731 | 3.086 | 3.832 | 0 |
| Three concurrent hosts, B | 40 | 0.766 | 1.606 | 1.651 | 1.667 | 0 |
| Three concurrent hosts, C | 40 | 0.830 | 1.581 | 1.623 | 1.648 | 0 |

No timed tick approached the 1500 ms HydRust read timeout.

## Other isolated scenarios

| Scenario | Result |
|---|---|
| Process restart and controlled shutdown | Pass. Second host initialized and stepped after the first host disposed. |
| HydRust disconnect | Pass. After the host process was killed, the next step force was ~0. Timeout was not raised. |
| High CPU load | Pass. Max 17.178 ms, still far below the 1500 ms read timeout. |

## Timing root cause

Earlier Windows Foundation failures on PR #37 and PR #40 reported HydRust read timeouts under load. Claude's existing fix reads the child stdout on a dedicated thread because anonymous pipes do not complete overlapped `ReadAsync` without a thread-pool worker. This branch applies that same approach and keeps P07-09 actuator integrity. A second, different timeout workaround was not added.

PR #39's Resilience Lab failure on the Intelligence P05 head was `Negative04b` isolation on a main-based tree, not a HydRust timeout. P07 already contains Gemini's isolated-worker directory fix.

## Reproduction

```bash
dotnet build Hydronom.sln -c Release
cargo build --manifest-path hydrust/Cargo.toml -p hydrust-host --release --locked
dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release --filter FullyQualifiedName~P07IsolatedSil
```

The test writes `P07-SIL` percentile lines. Raw tick logs are not committed.
