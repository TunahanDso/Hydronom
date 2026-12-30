# P13.2 Independent Critical Self-Audit & `HydF15_01` Forensic Investigation (P13.3 Section 1)

**Audited Base Commit:** `9f7a167cfd81f60a142ec296d3b9b38aa17dcd00` (PR #49)  
**Audit Tool:** [`docs/architecture/p13_3/tools/verify_p13_2_metrics.ps1`](./tools/verify_p13_2_metrics.ps1)

---

## 1. Independent Raw-Log Recomputation (`P13_CAMPAIGN_METRICS_V2.csv` & `P13_CONFUSION_MATRIX_V2.csv`)

Recomputing all 19 confusion-matrix scopes and all 300 run rows directly from raw TP/TN/FP/FN counts using full double-precision intermediates:
- **Micro Totals (300 runs):** `TP = 1,703`, `TN = 1,184`, `FP = 255`, `FN = 2,257` → `Micro Precision = 0.8698`, `Micro Recall = 0.4301`, `Micro Specificity = 0.8228`, `Micro F1 = 0.5755`.
- **Macro Averages (valid-denominator scopes):**
  - Per-Sensor Macro (`Camera_RGB`, `Camera_Thermal`, `Sonar_FLS`): `Precision = 0.9047`, `Recall = 0.6081`, `F1 = 0.7029`.
  - Per-Class Macro (`Human`, `DistressSignal`, `Lifebuoy`, `FloatingDebris`, `SubmergedObject`): `Precision = 0.8800`, `Recall = 0.5298`, `F1 = 0.6022`.
- **Edge-Case Check (`TP = 0, FP > 0, FN = 0` — e.g. `05_foggy_river` with `FP = 14`):** 14/14 rows in CSV properly yielded `Precision = 0.0000`, `Recall = N/A`, `FDR = 1.0000` (0 violations in code).

---

## 2. Genuine Defects Found & Fixed in P13.3

1. **Imprecise Prose in P13.2 Delivery Text:** The P13.2 Turkish prose loosely grouped `Precision / Recall / F1 / FDR` under `TP + FN == 0`. Mathematically:
   - `Recall = TP / (TP + FN)` is undefined (`N/A`) iff `TP + FN == 0`.
   - `Precision = TP / (TP + FP)` and `FDR = FP / (TP + FP)` are undefined (`N/A`) iff `TP + FP == 0`; when `TP = 0, FP = 14, FN = 0`, `Precision = 0.0000` and `FDR = 1.0000` while `Recall = N/A`.
   - `Specificity = TN / (TN + FP)` and `FPR = FP / (TN + FP)` are undefined (`N/A`) iff `TN + FP == 0`.
2. **Per-Class True Negative (`TN`) Omission in P13.2 Evaluator:** In P13.2, `EvaluateSensorFrame` only incremented `TN` on completely empty frames (`truthObjectsInEnvelope.Count == 0`), leaving per-class `TN = 0` across positive scenes (`01_open_terrain` showed `Specificity = 0.0000, FPR = 1.0000`). **Fixed in P13.3:** per-class `TN` is now incremented for every SAR class absent in both ground truth and predictions in each evaluated frame!
3. **Missing Macro Averages & Unique-Instance Continuity Metrics:** P13.2 only reported frame-level micro totals. **Fixed in P13.3:** `PerceptionEvaluationMatrix.cs` now computes `MacroAverageSnapshot` (both per-sensor and per-class) AND `TrackContinuityMetrics` (`UniqueTruthObjectsObserved`, `UniqueTruthObjectsTracked`, `IdentitySwitches`, `FalseMerges`, `TrackLossEvents`, `MeanTimeToFirstDetectionSeconds`) separating frame-level opportunities from unique target instances!

---

## 3. Forensic Investigation of `HydF15_01_ShortRegressionMemoryPlateau_BoundedQueue_AndP99TickLatencyBudget`

- **Observed Failure:** Push-triggered `windows-latest` job `52801433696` on `9f7a167c` failed at `ReleaseR7AndAdt08ClosedLoopTests.cs:218` with:  
  `p99 tick latency 163.71 ms exceeded 50 ms budget.`
- **Code Footprint Evidence (`git diff --stat 9f172caa..9f7a167c`):**
  - P13/P13.2 modified **0 lines** in `RuntimeAutonomyHost`, `DigitalTwinSession`, `PhysicsIntegrator`, `AdvancedTaskManager`, `AdvancedDecision`, or `CapabilityDrivenStateEstimator`.
  - The only modified existing file in `Hydronom.Core/Fusion` was +2 lines in `FusionSampleCohort.cs` adding a `WheelEncoder` pattern arm (not emitted by `hydronom_usv_mavera_2026`).
- **Execution Evidence on Exact Same Commit `9f7a167c`:**
  - Local Release run of `HydF15_01`: **PASS** (3 s total).
  - GitHub Actions PR-triggered `windows-latest` (`52801443216`): **PASS**.
  - GitHub Actions `ubuntu-latest` (`52801443216` & `52801433696`): **PASS**.
- **Root Cause Conclusion:** `HydF15_01` measures live wall-clock `Stopwatch` p99 over 400 ticks (`50 ms` threshold where only 4 preempted ticks trip p99) while `dotnet test` executes multiple heavy test assemblies on shared 2–4 vCPU `windows-latest` hosted runners. A host OS thread preemption / Gen2 GC pause during concurrent CI execution triggered the 163.71 ms tail spike. **We do NOT relax the 50 ms assertion** and keep the finding transparently documented.
