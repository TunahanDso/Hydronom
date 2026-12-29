# ATHENA digital twin validation and uncertainty

Standalone validation package. It does not modify Intelligence Lab, Runtime, Simulation, `Hydronom.sln`, or CI workflows.

The forecast engine is the production `PredictiveRolloutEngine` in `src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs`. A thin driver loads vehicle profiles and calls that engine. Persistence or constant-velocity numbers, if added later, must be labeled as baselines.

## What the published archives contain

v2 Stage B 135 raw ticks are 0.05 s and include estimated pose, physics pose, achieved wrench, and `energyStepWh`. They do not include body velocity. Telemetry samples are 0.5 s. Held-out RMSE in the campaign CSV is relative to estimates, not physics truth. Derun horizontal estimates in v2 telemetry are placeholder zeros.

This package reconstructs initial velocity by finite difference and labels that reconstruction. It drives the twin with the recorded achieved wrench held constant over the horizon, because the production desired-speed heuristic inputs are not archived. That input contract is recorded in every summary.

## Setup

```sh
# .NET 8 SDK is required for the real twin engine.
dotnet build verification/twin-validation/TwinValidation.sln -c Release
```

Python 3.10+ with the standard library is enough.

## Tests

```sh
cd verification/twin-validation
python3 -m unittest discover -s tests -v
```

Unit-test fixtures are synthetic math checks. They are not SIL experiment results.

## Evaluation

```sh
cd verification/twin-validation
python3 -m hydronom_twin_validation inventory
python3 -m hydronom_twin_validation evaluate --output results
```

Campaigns stay separate:

- `results/v2_stage_b_135/` primary 135-run SIL campaign, raw ticks, including family-by-horizon tables
- Read family tables before pooled RMSE. Demirag runs end before 15 s, so pooled long-horizon scores drop that family.
- `results/legacy_stage_b_135/` older 135-run set, telemetry only, timeouts kept
- `results/ac20_450/` 450-cell identification window, inventory only

Blue Horizon records are evaluated only if they exist on the checked-out tree.

## Horizons and metrics

Horizons: 0.5, 1, 2, 4, 8, 15, 30 s. A sample is scored only when future reference data exist.

Metrics: position RMSE, velocity RMSE, heading error, depth error, altitude error, energy prediction error, prediction bias, prediction interval coverage, calibration error, missing reference ratio, forecast validity.

Fixed / Passive / Active and OFF / Shadow / Predictive are separate slices. Campaign `Disabled` is labeled OFF.

## Documents

- [Acceptance and rejection](docs/ACCEPTANCE_CRITERIA.md)
- [Long-mission protocol](docs/LONG_MISSION_PROTOCOL.md)
