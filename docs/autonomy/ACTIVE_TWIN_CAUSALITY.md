# What the digital twin causes

The learned model halves the error of the forecast. Used in the control, it makes the mission 5 to 6 % shorter for 1 % more energy. When the battery is short, the energy rule of the twin makes the mission worse. All of this is SIL with one vehicle, the Mavera.

## Experiment

A Mavera whose real mass is 1.4, inertia 1.45, linear drag 1.6 and angular drag 1.5 times its profile sails 19 m to a point. Runtime and hydrust-host are real processes.

- **How it learns:** Fixed (profile only), Passive (one normal mission), Active (one more surge experiment, 0.080 Wh).
- **How the twin is used:** Off, Shadow (watches), Advisory (may stop for the energy reserve), Integrated (Advisory, and the control uses the learned model).
- **Battery:** ample 25 Wh, enough 10.56 Wh, scarce 10.30 Wh. The mission uses 0.51 Wh and 10 Wh are the reserve.
- Seeds 1337, 7 and 42, 90 runs. Each run is compared tick by tick with the Off run of the same seed and battery.

The seeds change only the sensor noise. They differ by less than 0.15 s, so they show repeatability and not three independent situations.

## Results

Seed 1337. The other seeds have the same classes.

| Battery | Learning | Use | Time | Energy | Forecast error after 4 s | Class |
|---|---|---|---|---|---|---|
| ample | – | Off | 22.35 s | 0.509 Wh | – | Reference |
| ample | Fixed | all | 22.35 s | 0.509 Wh | 0.63 m | Inconclusive |
| ample | Passive | Shadow, Advisory | 22.35 s | 0.509 Wh | 0.36 m | Prediction improved |
| ample | Active | Shadow, Advisory | 22.35 s | 0.509 Wh | 0.33 m | Prediction improved |
| ample | Passive | Integrated | 20.95 s | 0.515 Wh | 0.45 m | Prediction improved, Decision changed, Mission improved |
| ample | Active | Integrated | 21.05 s | 0.514 Wh | 0.37 m | Prediction improved, Decision changed, Mission improved |
| scarce | – | Off | 10.05 s, 9.9 m left | 0.300 Wh | – | Reference |
| scarce | all | Advisory, Integrated | 25–26 s, 12.5 m left | 0.300 Wh | – | Decision changed, **Mission degraded** |

- "enough" gives the same results as "ample". No run stopped although the energy sufficed.
- **Energy improved** never occurred.
- **Active against Passive:** a better forecast, but no shorter mission. The experiment costs 0.080 Wh, which one such mission does not earn back.
- **Scarce battery:** the twin stops the boat 6.4 s after the start, before the reserve is touched. The boat then uses its sensors and holds its place until the reserve is reached anyway. It ends 2.6 m further from the target than without a twin. Stopping saves nothing as long as nobody decides what comes next, such as going home or switching loads off.

## Chain of cause and effect

First tick that differs from the run without a twin:

| Case | Decision | Command after the limiter | Output of hydrust-host | Position |
|---|---|---|---|---|
| Shadow | none | none | none | none |
| scarce, Advisory | 128 | 128 | 128 | 128 |
| ample, Integrated (Active) | 420 | 20 | 20 | 20 |

With Integrated the control changes first. The decision differs only because the boat arrives earlier.

## What was wrong before

- **The forecast held one force and one moment for 4 s.** The boat in the forecast never ended its turn. The need was 17 to 38 % too high, and a learned model made it worse. The forecast now runs the controller of the vehicle in every step. For the Mavera its need is within 4 % of the real one over the mission and 7 % too low in the first 10 s.
- **A failed forecast took the decision away.** The step diverged for the light roll axis of the submarine, and the exception left the vehicle without any intent. The step is now stable, and a fault of the twin is reported as `TWIN_FAULT:...` while the vehicle goes on.
- **The twin could learn from the simulated truth** when no estimate was accepted. It now learns from the estimate only.

Three tests rested on the old formula:

| Test | Was | Is |
|---|---|---|
| `HydAc20_..._ClosedLoopAdaptiveCausality` | The learned model predicts 15 % more energy than the nominal one | The learned model predicts the position at least 20 % better, and both are within 15 % of the real energy |
| `HydAdt08_..._AllSevenPredictiveConditions` | Battery 10.15 Wh | Battery 10.13 Wh. The need in a current of 2.5 m/s is 0.145 Wh and not 0.22 Wh. All assertions are the same |
| `HydAc20_..._IndependentMissionAndEnergySuite` | Counts every hold as unnecessary | Counts holds before the target is reached |

## Open

- **Current in the simulation.** It acts through the linear drag only. The twin uses the speed through the water with all of the drag. In a current of 2.5 m/s the twin expects the boat to drift back at 1.5 m/s, but the simulated boat goes forward at 0.35 m/s. The forecast need is 10 % too high there. This belongs to the simulation.
- **Sailboat.** The model of the twin has no sail. Its forecast keeps a constant force, and its error is 1.6 m after 4 s.
- **UGV.** The forecast need is 25 % too low (30 of 40 mWh in 4 s).
- **VTOL.** Its forecast error in level flight is 2.5 m after 4 s.
- **Uncertainty.** The estimate has none, so the twin uses constants (0.15 m, 0.05 m/s).

## Repeat

```powershell
dotnet build Hydronom.sln -c Release
$env:HYDRONOM_TWIN_EXPERIMENT_OUTPUT = "$PWD\twin.csv"
dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release --no-build --filter "FullyQualifiedName~TwinCausality_FixedPassiveActive"
```
