# HYDRA Advanced Autonomy Benchmark

Independent SIL laboratory for Hydronom autonomy. It drives the production `Hydronom.Runtime.dll --sil-session` process and that checkout's `hydrust-host`. It does not replace the controller or the physics plant.

## Layout

- `scenarios/` — 20 family definitions
- `campaigns/` — pilot and multi-seed plans
- `docs/ACCEPTANCE.md` — thresholds and sources
- `Hydronom.AutonomyBenchmark/` — CLI, runner, independent evaluator
- `Hydronom.AutonomyBenchmark.Tests/` — loader, applicability, metrics, evaluator tests
- `results/` — compact CSV/JSON summaries only

## Build the target Runtime and HydRust

Use each checkout's own tree. SDK 9.0.321 can target `net8.0`. `hydrust-host` needs Rust 1.84 or newer. If only the .NET 9 runtime is installed, set `DOTNET_ROLL_FORWARD=LatestMajor`.

```bash
dotnet build src/Hydronom.Runtime/Hydronom.Runtime.csproj -c Release
cargo build --release -p hydrust-host --manifest-path hydrust/Cargo.toml
dotnet build verification/autonomy-benchmark/Hydronom.AutonomyBenchmark.sln -c Release
```

## CLI

```bash
dotnet verification/autonomy-benchmark/Hydronom.AutonomyBenchmark/bin/Release/net8.0/hydra-autonomy-benchmark.dll list-scenarios
dotnet verification/autonomy-benchmark/Hydronom.AutonomyBenchmark/bin/Release/net8.0/hydra-autonomy-benchmark.dll probe --checkout .
dotnet verification/autonomy-benchmark/Hydronom.AutonomyBenchmark/bin/Release/net8.0/hydra-autonomy-benchmark.dll run --campaign pilot --checkout . --out verification/autonomy-benchmark/results/pilot
dotnet verification/autonomy-benchmark/Hydronom.AutonomyBenchmark/bin/Release/net8.0/hydra-autonomy-benchmark.dll run --campaign multiseed --checkout . --out verification/autonomy-benchmark/results/multiseed
```

Compare another checkout without writing to it:

```bash
dotnet ... run --campaign pilot \
  --checkout /path/to/other-worktree \
  --runtime-dll /path/to/other-worktree/src/Hydronom.Runtime/bin/Release/net8.0/Hydronom.Runtime.dll \
  --hydrust /path/to/other-worktree/hydrust/target/release/hydrust-host \
  --profiles /path/to/other-worktree/src/Hydronom.Runtime/Vehicles/Profiles \
  --out verification/autonomy-benchmark/results/compare-p04
```

## Rules

- Applicability is derived from the target checkout's vehicle profiles.
- If a required production interface is missing, the scenario is recorded as `unsupported` with the missing interface.
- Failed runs stay in the result files.
- Raw JSONL logs are not committed. Pass `--keep-raw` only for local diagnosis.
