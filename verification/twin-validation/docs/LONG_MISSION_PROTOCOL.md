# Long-mission experiment protocol

This protocol is for a later campaign. It is not a result.

## Purpose

Measure whether twin forecast error, interval coverage, and decision impact stay stable over long active missions. Short v2 Stage B runs of about 13–47 s cannot answer 15–30 s horizon questions for every origin, and they cannot answer hour-scale drift.

## Keep campaigns separate

- v2 Stage B 135
- legacy Stage B 135
- AC20 450 identification window
- Blue Horizon fleet records, only if those records are actually present
- this long-mission campaign

Do not pool completion rates or RMSE across these sets.

## Required record

Each tick or 0.5 s sample must store:

- estimated position, estimated body velocity, estimated yaw and yaw rate
- physics-truth pose and velocity, labeled as referee data
- achieved and desired body wrench
- twin mode, learning arm, model hash, seed, scenario, commit
- predicted pose and predicted energy at 0.5, 1, 2, 4, 8, 15 and 30 s
- whether the decision changed because of the twin

Missing fields stay missing. Do not write zero for an unmeasured velocity.

## Horizons and missing reference

Score a horizon only when the run still has reference data at `t + H`. Report the missing-reference ratio. Do not drop failed or timed-out runs from the denominator.

## Splits

Hold out entire seeds for evaluation. Do not calibrate interval widths on the evaluation seeds. Training runs used to fit a learned twin model must not be the evaluation missions.

## Primary endpoints

1. Mission completion, duration, mission Wh, learning Wh, collisions
2. Position RMSE versus physics truth and versus estimate, reported separately
3. Interval coverage on the evaluation seeds
4. Decision-change rate in Predictive mode versus OFF and Shadow

Held-out RMSE is not mission success.

## Seeds and statistics

Use at least 10 independent environment seeds. With n=3, report descriptive ranges only. Pre-register the primary endpoint before the campaign. Keep failed runs.

## Stop conditions

Stop and reject the model for decision use if coverage collapses, forecast validity falls, or placeholder estimates enter the horizontal score.
