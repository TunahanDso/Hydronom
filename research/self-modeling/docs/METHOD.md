# Method

## Question

Can a MAVERA vehicle identify effective mass, linear drag, quadratic drag, yaw
inertia, yaw damping, actuator lag, and an energy coefficient from known
commands and measured motion?

Intelligence Lab P04 assumes measured applied wrench and compares acceleration
learners. P05 asks whether learning changes mission energy. This prototype
asks a different question: which parameters are separately identifiable, and
which must remain unpublished.

## Grey-box model

Independent Euler plant, not production physics:

```
m u_dot = F_lag - d_l u - d_q |u| u
I_z r_dot = N_lag - n_l r - n_q |r| r
tau F_lag_dot + F_lag = scale * F_cmd
E = (P_hotel + k_F |F| + k_T |N|) dt / 3600
```

Nominal synthetic truth uses profile CAD mass plus surge added mass
(`16.5 + 2.0 = 18.5 kg`) and assumption-tagged drag. Those numbers are not
hardware measurements.

## Observation path

Primary path: commands plus motion. Achieved wrench is hidden.

SIL path: `desiredFx`, `desiredTz`, `estX`, `estY`, `estYawDeg`, `energyStepWh`.
`posX`, `posY`, `yawDeg` are present in the archive and are not used.
Body rates are reconstructed from estimated pose. A 5-sample moving average is
applied before differentiation. Unsmoothed finite differences are retained as
a diagnostic.

## Estimators

- Batch least squares
- Recursive least squares
- Huber iteratively reweighted regression
- Instrumental variables, using lagged commands as instruments

Lag is chosen on a 0–0.40 s residual grid after the command is filtered.

## Publication rule

A unique parameter is published only when the design is identifiable, the
force scale is known, the lag is not on the grid boundary, and the residual
explains most of the target. Otherwise the published value is missing.

## Closed loop

Mission SIL records are closed-loop. Forssell and Ljung (B04) warn that
feedback can bias open-loop identification. IV is the comparison method for
that regime.
