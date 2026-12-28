# Learning lifecycle · research contract v1

Run from research/intelligence-lab (PowerShell or bash). The installed hydronom-lab entry
point also accepts these arguments. All examples under examples/synthetic are fictitious.
Use a fresh database for examples. Do not commit databases.

```sh
python -m hydronom_intelligence model register --input examples/synthetic/LearningModelArtifact.json --db demo.sqlite --run R1
python -m hydronom_intelligence model list --db demo.sqlite
python -m hydronom_intelligence model compare --input examples/synthetic/ModelEvaluation.json
python -m hydronom_intelligence model validate --input examples/synthetic/ModelEvaluation.json
python -m hydronom_intelligence model drift --input examples/synthetic/ModelDrift.json
python -m hydronom_intelligence model compatibility --input examples/synthetic/ModelCompatibility.json
python -m hydronom_intelligence energy amortization --input examples/synthetic/LearningEnergyLedger.json
python -m hydronom_intelligence energy amortization --pilot ../../docs/architecture/roadmap-v2/evidence/ac20_450run_campaign/ac20_campaign_cells.csv
python -m hydronom_intelligence experiment plan --input examples/synthetic/plan.json --pilot ../../docs/architecture/roadmap-v2/evidence/ac20_450run_campaign/ac20_campaign_cells.csv
python -m unittest discover -s tests -v
```

PowerShell inspection and contract checks (PowerShell 7.4+).

```powershell
$sha = (python -m hydronom_intelligence model list --db demo.sqlite | ConvertFrom-Json)[0].artifact.ArtifactSha256
python -m hydronom_intelligence model inspect --db demo.sqlite --sha $sha
Get-ChildItem examples/synthetic/*.json | Where-Object Name -ne 'plan.json' | ForEach-Object {
  if (!(Test-Json -Path $_.FullName -SchemaFile ("schemas/" + $_.Name))) { throw $_.Name }
}
```

## Gemini integration

At 874418921c0aecd5ef7512282a20e8c844541e40, DigitalTwinModelRegistry.cs owns shadow,
authorization, promotion and rollback. CommissioningContractsV1.ModelDecisionV1 is an
authorized decision. ModelPromotionRecommendation is offline only and must never be
cast to that record. Preserve BaseModelHashSha256, CandidateModelHashSha256,
ValidationRunIds and MetricDiff (candidate minus current). Independent validation,
compatibility and critical failures are external attestations. Review individual
strata before setting them. Any adverse metric beyond a predeclared margin vetoes
promotion. All metrics are nonnegative, only completion rate is higher-is-better.
Aggregate inputs cannot detect concealed per-run failures.

LearningModelArtifact retains TwinModelVersionRecord identifiers and Parameters.
Do not infer model SHA from artifact SHA or from a truncated CSV value. Register an
existing artifact again with --run to associate a new run. ArtifactSha256 covers sorted
compact UTF-8 JSON, ensure_ascii=False, without ArtifactSha256, using Python JSON number
serialization. SQLite uniqueness and triggers prevent application-level overwrites.
Keep trusted digests separately against malicious database replacement. Optional absent
metadata stays absent. Validate schemas/*.json externally before exchange, then check
units and cross-field invariants. The CLI has semantic checks, no full schema interpreter.

TrainingSession IDs identify cost events across model versions. Report one unique ID
per incremental online or in-mission event, same ID for all uses of one shared session.
Pretrained costs use the declared accounting horizon. Unknown cost is not zero.
Each mission records final full model hash and all allocated session IDs. Reuse counts
distinct final model hashes on multiple runs. Do not combine overlapping ledgers.
Net Wh = sum of mission-only Wh plus unique learning Wh. Lifetime benefit = baseline sum
minus net. Break-even projects fixed investment divided by average gross saving less
recurring online/in-mission cost, rounded up. Retraining in this horizon is fixed.
Future retraining schedules need separate scenarios. Missing baseline yields unknown.

ModelCompatibility compares row-major 3x3 inertia, dimensions, exact identifiers, and
all source envelope limits against target conditions in the same units. A match only
permits further study. ModelDrift uses non-overlapping windows of absolute errors,
a frozen baseline mean plus margin and a consecutive window threshold. Each episode
alarms once. Label onset_s or known_clean for false alarm counts. Delay is in seconds.
Log payload, mass, thrust efficiency, drag, grip, wind and sensor bias under conditions.
Persistence alone cannot identify a cause. Calibrate thresholds on independent data.

## AC20 pilot, descriptive only

150 Active observations, 50 prefix groups across three modes. No session IDs.
Independent training would cost 8.184621 Wh (net 14.867694 Wh). Sharing each group
would cost 2.728207 Wh (net 9.411280 Wh). Both arms used 6.683073 mission Wh.
Neither scenario breaks even under unchanged mission savings. No real artifact registered.

Example prospective primary position RMSE, secondary XTE. First primary drives the
calculation. Worst sample SD of paired Active minus Fixed errors within family and
ADT is 0.049773816 m (10 seeds per cell). Illustrative MDE 0.05 m, power 80%, two-sided
alpha .05, 180 comparisons, first Holm threshold .05/180. Cost unit one simulation run.
Normal approximation with known SD, 45 cells per seed. Pilot SD is uncertain.
For other endpoints set prospective paired_sd explicitly. Do not apply to binary endpoints.

|Seeds|Runs|Approximate power|80% MDE m|
|---:|---:|---:|---:|
|10|450|32.33%|0.07047|
|20|900|80.43%|0.04983|
|30|1350|96.90%|0.04068|
|50|2250|99.97%|0.03151|
|100|4500|>99.99%|0.02228|

13 independent nonzero differences are the minimum for exact two-sided p resolution.
20 seeds meet the illustrative normal target. Neither result guarantees Wilcoxon power.
Plan 30 as a sensitivity case. Freeze endpoints before a new experiment. Existing tests unchanged.
