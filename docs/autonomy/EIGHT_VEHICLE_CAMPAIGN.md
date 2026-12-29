# Eight vehicles, three seeds

Real Runtime, real hydrust-host, simulated vehicle (`--sil-session`), twin in Shadow, seeds 1337, 7 and 42.
"Before" is commit `56f4c503`, measured before any of the later changes. No target, tolerance or obstacle was changed between the two.

## Repeat it

```powershell
dotnet build Hydronom.sln -c Release
$env:HYDRONOM_CAMPAIGN_OUTPUT = "$env:TEMP\hydronom-campaign"
dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release --no-build --filter "FullyQualifiedName~EightVehicleCampaign"
```

This takes about 30 s and writes `campaign.csv` and one JSONL file per run (about 450 MB in all). Each JSONL record holds the motion target, the output of hydrust-host, the estimated and the true state, the mission progress and the energy of one tick.
Without the variable, the normal test suite runs one seed and writes nothing.

## Result

66 runs: 57 completed, 9 refused, no collision. The Runtime never read the true state for a decision and sent nothing to a physical output.

| Vehicle | Mission | Completed | Seconds | Energy, Wh | Least distance to an obstacle, m |
|---|---|---|---|---|---|
| Mavera | route | 3/3 → 3/3 | 52.5 → 37.1–37.2 | 0.60 → 0.63 | |
| | wall 11 m | 3/3 → 3/3 | 41.4–41.5 → 26.9–27.1 | 0.59 → 0.66 | 1.20–1.23 → 1.07–1.08 |
| | wall 60 m | 3/3 → 3/3 | 136.9 → 73.3–73.5 | 1.70 → 2.03 | 0.98 → 0.97–0.98 |
| MK1 | route | 3/3 → 3/3 | 53.0–53.4 → 42.1–42.2 | 0.55 → 0.55 | |
| | wall 11 m | 3/3 → 3/3 | 41.5–41.9 → 31.6–31.8 | 0.53 → 0.51 | 1.11–1.12 → 1.03–1.04 |
| | wall 60 m | 3/3 → 3/3 | 140.9–141.2 → 88.7–89.0 | 1.54 → 1.54–1.55 | 0.73–0.74 → 0.96–0.98 |
| Arazi (UGV) | route | 3/3 → 3/3 | 33.0 → 29.9–30.1 | 0.37 → 0.35 | |
| | wall 11 m | 3/3 → 3/3 | 26.9–27.6 → 23.4 | 0.28–0.29 → 0.24 | 1.12–1.18 → 1.15–1.17 |
| | wall 60 m | 3/3 → 3/3 | 84.0–84.5 → 60.4–60.5 | 0.61–0.62 → 0.50 | 1.00–1.02 → 0.98–0.99 |
| Yelkin (sail) | route, wind 5 m/s | 3/3 → 3/3 | 35.8–35.9, same | 0.20, same | |
| | route, wind −5 m/s | 3/3 → 3/3 | 46.4–46.5, same | 0.25, same | |
| | wall 11 m | **2/3 → 3/3** | 46.9–51.0 → 46.9–50.8 | 0.26–0.31 → 0.26–0.30 | **collision (seed 1337)** → 1.02–1.14 |
| | wall 60 m | 3/3 → 3/3 | 168.8–169.2, same | 0.86, same | 0.96–0.98, same |
| UUV | depth −5, −2 | 3/3 → 3/3 | 9.9–10.9, same | 0.23–0.25, same | |
| | heading | 3/3 → 3/3 | 3.4 → 1.6 | 0.12 → 0.07 | |
| Mini ROV | depth −3 | 3/3 → 3/3 | 3.2–3.8, same | 0.03–0.04, same | |
| Quad | height 5, 2 | 3/3 → 3/3 | 5.5–5.6, same | 0.19, same | |
| Demirağ (VTOL) | height 5, 2 | 3/3 → 3/3 | 6.1, same | 0.51, same | |
| | route in 3D | 3/3 → 3/3 | 14.0–14.1, same | 1.20–1.21, same | |

What got worse: Mavera is faster, but uses more energy (+5 % on the route, +12 % and +20 % at the walls). Mavera and MK1 pass the short wall 0.1 m closer than before, still outside the wanted distance.

## Refused missions

| Vehicle | Mission | Class | Why |
|---|---|---|---|
| UUV, Mini ROV | point in 3D | `OBSERVABILITY_BLOCKED` | No sensor for the horizontal position (no GPS under water, no DVL) |
| Quad | point in 3D | `UNSUPPORTED_CAPABILITY` | It has a GPS, but its profile has no surge thrust, no tilt loop and no yaw moment |

All nine runs stop after 3 s, and hydrust-host gets no command. The test requires exactly these reasons.

## What the campaign does not show

- Only a simulation. The profiles hold representative masses and drags, not measured ones.
- No current and no gusts. The obstacles stand still; `NAVIGATION_AND_MISSION_CONTROL.md` has moving ones.
- The GPS of the simulation is accurate to about 4 cm. The clearance includes no allowance for a worse one, because the estimate reports no uncertainty.
