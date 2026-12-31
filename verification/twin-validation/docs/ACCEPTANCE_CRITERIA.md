# Model acceptance and rejection

This validator measures the digital twin. It does not promote a model into Runtime.

## Splits

- Calibration seeds: 9101, 9238
- Evaluation seed: 9375
- Interval widths are estimated only on the calibration split.
- Coverage and calibration error are measured only on the evaluation split.
- If the calibration split has fewer than 30 scored residuals, the report writes `insufficient_data` and does not emit a confidence width.

## Reject

A campaign slice is `REJECT` when any of the following is true:

- Evaluation 90% interval coverage is measured and below 0.80
- Forecast validity among samples with future reference is below 0.95
- Horizontal estimate metrics used Derun placeholder XY zeros as if they were valid observations
- Evaluation position RMSE versus physics truth at 4 s is above 5.0 m

## Research only

A slice stays `RESEARCH_ONLY` when it is not hard-rejected but any of the following is true:

- Fewer than 10 independent seeds
- Position RMSE, coverage, missing-reference ratio, or forecast validity is unmeasured
- Missing-reference ratio is above 0.50

## Further SIL only

`ACCEPT_FOR_FURTHER_SIL_ONLY` requires all measured gates and at least 10 seeds. Even then, Runtime promotion remains false.

## References

Every table names the reference:

- `estimate`: recorded estimated pose
- `physics_truth`: recorded `posX/posY/posZ`
- velocity: finite difference of recorded pose, because body velocity is not archived
- energy: sum of recorded `energyStepWh` versus `PredictedEnergyWh`
