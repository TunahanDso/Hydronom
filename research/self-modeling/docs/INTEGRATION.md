# Integration feasibility

This package is offline research code. It is not wired into Runtime, HydRust,
Studio, or Intelligence Lab.

## What could later enter Hydronom

- An identifiability gate that refuses unique mass or inertia when the force
  scale is unknown or the residual is unexplained.
- A SIL observation contract that logs body surge, yaw rate, timestamps,
  commands, achieved wrench, and energy on one clock.
- Separation of Runtime energy accounting coefficients from physical battery
  measurements.

## What should not be integrated yet

- Publishing SIL mass or drag from reconstructed pose rates. Current MAVERA
  stage B ticks do not support a reliable unique dynamic estimate on the
  command-plus-estimated-pose path.
- Treating `energyStepWh` as a measured battery coefficient. In main
  `44c66353`, Runtime computes propulsion power as
  `(|Fx|+|Fy|+|Fz|)*3.5 + (|Tx|+|Ty|+|Tz|)*5.0` plus avionics hotel load.
- Using simulator truth pose as if it were a sensor.

## Guard and CI

Only Python modules directly under research/self-modeling/hydronom_self_modeling/ and research/self-modeling/tests/ are permitted here. Production restrictions remain unchanged.

## New research proposal

Measure, on the same MAVERA plant, three records:

1. Open-loop persistingly exciting commands with logged body rates.
2. Closed-loop mission commands with the same sensors.
3. The same mission with an independent force or mass reference.

Compare published parameter sets and held-out prediction. The scientific
claim is the identifiability boundary, not a new learner.
