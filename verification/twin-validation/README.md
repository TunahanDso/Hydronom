# ATHENA digital twin validation and uncertainty

Standalone validation package. It does not modify Intelligence Lab, Runtime, Simulation, `Hydronom.sln`, or CI workflows.

The forecast engine is the production `PredictiveRolloutEngine` in `src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs`. The C# driver loads vehicle profiles and calls that engine in process.

The repository foundation policy allows tracked Python only under `research/intelligence-lab/`. This package is therefore implemented in C# so it can live in `verification/twin-validation/` without changing that shared policy.

## What the published archives contain

v2 Stage B 135 raw ticks are 0.05 s and include estimated pose, physics pose, achieved wrench, and `energyStepWh`. They do not include body velocity. Telemetry samples are 0.5 s. Held-out RMSE in the campaign CSV is relative to estimates, not physics truth. Derun horizontal estimates in v2 telemetry are placeholder zeros.

This package reconstructs initial velocity by finite difference and labels that reconstruction. It drives the twin with the recorded achieved wrench held constant over the horizon, because the production desired-speed heuristic inputs are not archived. Angular velocity follows the `main` SilReserve contract and writes deg/s into the rad/s field.

## Setup

```sh
dotnet build verification/twin-validation/TwinValidation.sln -c Release
```

## Tests

```sh
dotnet verification/twin-validation/rollout/bin/Release/net8.0/hydronom-twin-rollout.dll test
```

Self-test fixtures are synthetic math checks plus campaign inventory counts. They are not SIL experiment results.

## Evaluation

```sh
dotnet verification/twin-validation/rollout/bin/Release/net8.0/hydronom-twin-rollout.dll inventory
dotnet verification/twin-validation/rollout/bin/Release/net8.0/hydronom-twin-rollout.dll evaluate --output verification/twin-validation/results
```

Campaigns stay separate:

- `results/v2_stage_b_135/` primary 135-run SIL campaign, raw ticks, including family-by-horizon tables
- `results/legacy_stage_b_135/` older 135-run set, telemetry only, timeouts kept
- `results/ac20_450/` 450-cell identification window, inventory only

Read family tables before pooled RMSE. Demirag runs end before 15 s, so pooled long-horizon scores drop that family.

Blue Horizon records are evaluated only if they exist on the checked-out tree.

## Horizons and metrics

Horizons: 0.5, 1, 2, 4, 8, 15, 30 s. A sample is scored only when future reference data exist.

Metrics: position RMSE, velocity RMSE, heading error, depth error, altitude error, energy prediction error, prediction bias, prediction interval coverage, calibration error, missing reference ratio, forecast validity.

Fixed / Passive / Active and OFF / Shadow / Predictive are separate slices. Campaign `Disabled` is labeled OFF.

## Documents

- [Acceptance and rejection](docs/ACCEPTANCE_CRITERIA.md)
- [Long-mission protocol](docs/LONG_MISSION_PROTOCOL.md)
- [Reference contract](docs/REFERENCE_CONTRACT.md)
