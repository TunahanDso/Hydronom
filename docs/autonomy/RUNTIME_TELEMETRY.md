# Runtime telemetry of a tick

`SilDetailV1` (`src/Hydronom.Contracts/SilRouteV1.cs`) describes one tick. `--sil-route` sends it as `Detail`, `--sil-session` as `detail` in every record. Both come from the same code, `DescribeStep` in `Program.SilRoute.cs`.
It only reads what the Runtime computed anyway. No decision depends on it, and the Runtime needs no Studio.

A quantity that was not measured or computed is absent or named in `Unreported`. It is never a zero.

## New in Package 04

| Field | Source |
|---|---|
| `Plan` | Planner: status, points, clearance, margin, blocking obstacle, risk, age, revisions of task and world |
| `Arrival` | Arrival rule: kind, error, tolerance, speed and its limit |
| `Clearance` | Predicted least distance of the turn, way to contact, and whether the turn is allowed |
| `Forecasts` | Twin: expected state at the end of the horizon |
| `Sensors[].Measurement` | The samples that the estimator received in this tick (position, IMU, depth, LiDAR) |
| `Sail` | Course, manoeuvre, wind angle and leeway of the sail guidance |
| `Thrusters` in a session | Thrusts that hydrust-host acknowledged in this tick |

`--sil-session` had none of `Gate`, `Twin`, `Fusion`, `Sensors`, `Allocation` and `Task` before. It now has all of them, and also the true roll and pitch.

## Compatibility

All fields are optional additions. Studio still reads recordings without `detail` and names what they lack (`SessionTraceTests`). A record grows from about 4 to 9.5 KB, or 11 KB with a LiDAR.

## Not reported

- **Uncertainty of the estimate and the forecast.** The estimator has none. `Twin.PositionStdM` is a constant.
- **Wind measurement.** There is no wind sample in the sensor pipeline. `Sail.WindNorthMps` is the simulated wind.
- **Sail angle.** The simulation has a fixed one, and no command for it exists.
- **Thrusts while the Runtime itself neutralizes the output.** hydrust-host gets no command in such a tick.
