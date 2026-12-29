# Hydronom Intelligence Lab

Offline Python 3.11+ (stdlib only). From research/intelligence-lab, in either PowerShell or Linux:

```sh
python -m venv --without-pip .venv
python -m unittest discover -s tests -v
python -m hydronom_intelligence analyze --input ../../docs/architecture/roadmap-v2/evidence/ac20_450run_campaign/ac20_campaign_cells.csv --label simulation --output reports
python -m hydronom_intelligence compare --input ../../docs/architecture/roadmap-v2/evidence/ac20_450run_campaign/ac20_campaign_cells.csv --baseline Passive --candidate Active --label simulation --output reports-passive
```

For isolated execution replace python after setup with .venv/Scripts/python.exe on Windows or .venv/bin/python on Linux.
Open reports/report.html. PowerShell schema check:

```powershell
Test-Json -Path reports/analysis.json -SchemaFile schemas/analysis.json
```

Use inspect for inventory, validate for strict complete strategy and mode grids, report or analyze for the full bundle.
compare --axis adt_mode --baseline Disabled --candidate Shadow holds learning strategy fixed.
regression --baseline SHA_A --candidate SHA_B --input runs --thresholds thresholds.json groups by git_commit_sha.
Thresholds are nonnegative absolute tolerances, e.g. {"Mavera_USV/route1":{"mean_xte_m":0.05}}.
Default tolerance zero. CI may archive manifest.json and analysis.json and use exit 4 for adverse point estimates,
3 for absent/incomplete comparisons, 2 for invalid input/grid, 0 otherwise. Inspect the confidence status separately.
Use separate output directories outside the input tree. The input directory must contain only experiment artifacts.
Do not combine JSON and CSV for the same campaign. Use --decimal , for semicolon-separated decimal-comma CSV.
See docs/contract.md for required trace enrichment. All test inputs other than test_campaign are synthetic.

## Reading results

Each comparison holds the other axis fixed and groups by available context, including seed.
A missing field can match another missing field. Review unavailable before interpreting results.
Missing keys, explicit nulls and invalid records are distinct in JSON except empty CSV cells become null.
Quality errors exclude a run and appear in issues. Failed thresholds and unsuccessful missions remain.
Incomplete or ambiguous groups are reported separately. The source prefix before @ is CSV record number.
No implicit module dependency is added to Runtime. A source distribution without Git records null for analysis commit.

Group keys are family, scenario, then the held-fixed axes. Within each stratum use one paired mean difference
per seed, candidate minus reference. Binary duplicates are invalid. Seed independence is an experimental assumption.
Intervals use 2,000 paired percentile resamples. dz divides by sample SD. Wilcoxon uses signed midranks
excluding zero, exact up to 100 nonzero pairs, assuming symmetric differences. McNemar uses exact two-sided
binomial tails. The t diagnostic assumes approximately normal paired differences. Holm covers the selected
contrast across all reported strata and metrics. No equivalence claim. Fewer than six seeds cannot yield a directional
verdict. No percentage below a 1e-8 absolute reference. Significance alone does not establish engineering value.

Mission completion is the mean of recorded booleans. Progress and prediction accuracy are fractions (higher better).
Lower is preferred for logged absolute XTE (m), prediction RMSE (m, m/s), heading error (deg), remaining distance (m),
consumption and learning cost (Wh), collisions (count), hold ticks and p99 latency (ms). Short duration (s) is useful
only for comparable terminal states. Timeouts and aborts stay in the denominator. Do not add learning cost to total
unless the experiment defines cost accounting. Telemetry uses mean absolute, RMS and maximum absolute lateral error,
sum of positive step energy and signed net energy, Euclidean planar segment lengths and gross Wh per metre
when distance is positive. Prediction bias, MAE and RMSE use forecast minus aligned truth per horizon in input units.
Omit unavailable metrics. No interpolation or inferred arrival. Energy reserve, missing progress and motionless runs
need inspection before interpreting a small error as success.

## Evidence

Upstream 503438b6c73c386579fb2b11fc0c68139209f3ba, AC20 blob 1d9d442d40f0a150eccb2069142856ff4d11cda3.
450 simulation cells, 446 threshold passes, zero completions. Active vs Fixed position error decreased
in 139 of 150 pairs. Active vs Passive decreased in 112, increased in 26 and tied in 12.
Logged travel, mean XTE, final distance and energy matched across all Fixed/Active pairs at CSV precision.
No proof of equivalent trajectories or completed long missions. Four failures were Fixed Yelkin_Sailboat
seeds 1943 and 2044 in Disabled and Shadow. The bootstrap and hypothesis tests do not establish a mission benefit.
No live controls or hardware involved.

## Evidence dashboard v2

Open report.html with JavaScript enabled, offline. Switch TR/EN with the top button.
Field names, test identifiers and upstream enums are stable across locales. Five selection
filters drive the descriptive tables and cards. Search only affects the 12-row condition
table. All averages use available observations. Filters never refit tests. The original
Holm family is every computable primary p-value across strata and metrics for the CLI
contrast. A paired t diagnostic is not used for selection. With 10 independent pairs
even 2/1024 exceeds .05/180. A six-seed floor does not imply adequate power.

Only the exact archived AC20 CSV digest activates scheduled 45-tick denominators and
short-window classification. Source: AutonomousCommissioningAc15To20AcceptanceTests.cs.
Terminal coverage is independent of window outcome. AC20 EnergyWh is run.TotalEnergyWh,
LearningCostWh separate. Sum both per cell, not as independent training sessions.
Other datasets must declare energy_basis "separate" or supply the recognized xUnit log.
Use inspect or report --input synthetic.log --label synthetic to audit long-mission lines.
Incomplete identities stay excluded, visible in the audit. Text output rounds E and netE
to 4 decimals so derived learning cost has up to 0.0001 Wh rounding uncertainty.
Estimated XY speed <=0.01 m/s counts as idle. At least 5 continuous seconds of idle
while motionExpected is true signals a possible stall. These exploratory thresholds
need vehicle-specific calibration. No motion intent means no stall verdict.
Learning curves require heldOutRmseM on an aligned fixed evaluation set.
Run node tests/dashboard_smoke.cjs reports/report.html on AC20 for DOM logic checks.
See docs/GEMINI_TELEMETRY_v1.0.md for the proposed data contract.


[Package 03 · offline model lifecycle, CLI examples and pilot](docs/LIFECYCLE.md)

## Package 04

Install the optional learning extra with Python 3.11+ in a separate environment
(`python -m pip install ".[learning]"`). Run the full suite with NumPy available.
[Commands and results](docs/learning/BENCHMARK.md) |
[Gemini handoff](docs/learning/GEMINI.md) |
[Turkish learning guide](docs/learning/REHBER.md)

## Package 05 • paired SIL validation

With the learning extra installed, run from research/intelligence-lab:

```sh
python -m hydronom_intelligence validate-missions --output reports/p05
python -m unittest discover -s tests
node tests/p05_smoke.cjs reports/p05/Hydronom_P05.html
```

Open Hydronom_P05.html offline. See [the protocol and limits](docs/P05.md).
The P04 fit CLI also accepts --method integral. Never use summary rows as training observations.
