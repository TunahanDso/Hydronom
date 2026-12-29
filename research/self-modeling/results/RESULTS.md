# Campaign results

Git commit used for the recorded campaign: `0b3b54df6b0857aef130a33af3e791bd321115dd`.
The branch started from `44c663533402305c7f611c56434aad2d34491bf5`.
Synthetic and SIL tables are separate. Empty cells are unpublished or unmeasured
values, not zeros.

Reproduce from `research/self-modeling`:

```sh
python3 -m unittest discover -s tests -v
python3 -m hydronom_self_modeling campaign --output results
```

`campaign.json` is generated locally and is not stored in git.

## Synthetic

204 trials. No fit crashed. Held-out scoring used independent seeds.

Noiseless open-loop persistingly exciting commands recovered the seven
synthetic truth values to numerical precision for batch least squares.
That check shows estimator consistency with the research plant. It is not
a field identification result.

| Case | What remained identifiable | What was withheld or degraded |
|---|---|---|
| Open-loop PE | Mass, both drag terms, yaw inertia, yaw damping, lag, energy when residuals passed the publication gate | Noise 0.03 withheld some dynamic parameters |
| Closed-loop | Surge parameters in the quieter half of trials; energy usually published | Yaw inertia median relative error 0.62 when published; lag often on the grid boundary |
| Low excitation | Sometimes mass during the initial transient | Drag, yaw parameters, and energy unpublished |
| Unknown force scale | Lag in noiseless trials | Absolute mass, drag, inertia, damping, yaw damping, and energy coefficient unpublished |
| Parameter change | Same pattern as open-loop PE against the changed truth | Noise still withholds some unique values |
| Missing 15% samples | Same as open-loop when remaining intervals suffice | Same noise gate |
| Sensor bias +0.08 m/s | Mass closer than drag | Linear drag median relative error 0.45; quadratic drag 0.66 |
| Command delay 2 steps | Mass better than lag | Lag median relative error 1.17 when published |
| Uncertain initial surge | Mass nearer than drag | Drag relative errors about 0.43 and 0.53 |

Median published mass relative error by method, all synthetic cases mixed:
BLS 0.0045, RLS 7.5e-5, Huber 0.0016, IV 2.5e-15. These medians exclude
unpublished trials and are not a ranking across SIL.

## Real SIL, MAVERA stage B

Archive: `docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/raw_ticks_all_runs.jsonl.gz`.
27 MAVERA runs, 22,908 ticks. Producer commit `bc49c9b650a93cb827d64d924f0e8324c1e7307c`.
Train: seed 9101, Fixed, Disabled. Test: seed 9375, same arm and mode.

Published unique values:

| Parameter | BLS / RLS / Huber / IV |
|---|---|
| Effective mass | missing |
| Linear drag | missing |
| Quadratic drag | missing |
| Yaw inertia | missing |
| Yaw damping | missing |
| Actuator lag | missing |
| Energy coefficient | 3.711 W per command-newton |

Held-out surge acceleration RMSE is about 1.31 m/s². The surge residual
explains little of the reconstructed acceleration. Raw unique mass from the
smoothed fit is about 5.75 kg and is not published. Unsmoothed finite
differences give raw mass about 1.37 kg and train RMSE about 5.10 m/s².

The energy coefficient is close to the Runtime accounting factor 3.5 W/N.
Hotel load fit is about 14.1 W. This recovers the SIL energy accountant, not
a measured battery coefficient. Parameter truth for SIL dynamics is missing:
profile drag is tagged `Assumption`.

Current is present in run metadata (`CurrentEastMps=-0.1`,
`CurrentNorthMps=0.14`) and absent from tick observations.
