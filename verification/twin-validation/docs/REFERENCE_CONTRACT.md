# Reference contract

| Quantity | Estimate reference | Physics-truth reference | Notes |
|---|---|---|---|
| Position | `estX/estY/estZ` | `posX/posY/posZ` | Derun estimate XY is a placeholder zero and is excluded from horizontal estimate metrics |
| Velocity | finite difference of estimates | finite difference of physics pose, or telemetry `truth.vx/vy/vz` when present | Archive has no body velocity |
| Heading | `estYawDeg` | `yawDeg` | Wrapped to [-180, 180]. In the v2 raw archive, Derun `estYawDeg` equals `yawDeg` on every tick. |
| Depth | `-estZ` for Derun | `-posZ` for Derun | World +Z is up |
| Altitude | `estZ` for Demirag | `posZ` for Demirag | |
| Energy | not an estimate field | sum of `energyStepWh` | Compared with twin `PredictedEnergyWh` |
| Campaign held-out RMSE | estimate | not used | CSV `heldout_pos_rmse_m` |

Live-twin fallback that labels physics state as estimated is a production defect (XA-001). This package does not repair it. Campaign records used here still carry separate `est*` and `pos*` fields.
