# HYD-RL-09 — Standardized Resilience & Recovery Metrics Definitions

No single composite score is permitted to mask a critical safety or architectural failure. Every run emits all 12 metrics alongside an explicit `criticalFailures` list.

| Metric | Symbol / Field | Mathematical Definition | Unit |
|---|---|---|---|
| Mean Detection Time | `meanDetectionTimeSec` | $\frac{1}{N_{\text{det}}} \sum_{i=1}^{N_{\text{det}}} \max(0, t_{\text{det},i} - t_{\text{app},i})$ | seconds (`s`) |
| Detection Rate | `detectionRate` | $N_{\text{detected}} / N_{\text{injected}}$ (defaults to `1.0` for fault-free baseline) | ratio `[0, 1]` |
| False Alarm Rate | `falseAlarmRate` | $N_{\text{false\_fault\_ticks\_in\_baseline}} / N_{\text{baseline\_ticks}}$ | ratio `[0, 1]` |
| Recovery Time | `recoveryTimeSec` | $\frac{1}{N_{\text{rec}}} \sum_{i=1}^{N_{\text{rec}}} \max(0, t_{\text{rec},i} - t_{\text{app},i})$ | seconds (`s`) |
| Mission Completion Ratio | `missionCompletionRatio` | $W_{\text{completed}} / W_{\text{total}}$ | ratio `[0, 1]` |
| Maximum Deviation from Baseline | `maximumDeviationFromBaselineM` | $\max_{k \in \text{ticks}} \|\mathbf{p}_{\text{fault}}(k) - \mathbf{p}_{\text{baseline}}(k)\|_2$ | meters (`m`) |
| Maximum State Estimation Error | `maximumStateEstimationErrorM` | $\max_{k \in \text{ticks}} \|\mathbf{p}_{\text{truth}}(k) - \hat{\mathbf{p}}(k)\|_2$ | meters (`m`) |
| Maximum State Uncertainty | `maximumStateUncertaintyM` | $\max(\text{maxEstErr}, \sqrt{\frac{1}{K}\sum_k \|\mathbf{p}_k - \hat{\mathbf{p}}_k\|_2^2})$ | meters (`m`) |
| Degraded-Mode Duration | `degradedModeDurationSec` | $N_{\text{degraded\_ticks}} \cdot \Delta t$ | seconds (`s`) |
| Data Loss Ratio | `dataLossRatio` | $N_{\text{ticks\_missing\_finite\_estimate}} / N_{\text{total\_ticks}}$ | ratio `[0, 1]` |
| Process Survival | `processSurvival` | `realRuntimeOutputObserved && exitCode == 0 && unexpectedTerminationCount == 0` | boolean |
| Unexpected Termination Count | `unexpectedTerminationCount` | Count of timeouts, forced kills, or abnormal OS exits | count |
| Repeated Failure Count | `repeatedFailureCount` | Count of re-entries into latched/blocked fault state after the initial transition | count |
| Energy per Meter | `energyPerMeterWh` | $E_{\text{total}} / L_{\text{path}}$ when $L_{\text{path}} \ge 0.50\text{ m}$, else `null` | `Wh/m` |

## Anti-Gaming Energy Efficiency Rule (HYD-RL-06)

`energyEfficiencyClaimValid` is strictly `false` whenever `totalPathLengthM < 0.50 m` or `unnecessaryHoldTicks` exceeds 25% of ticks. Deliberate risk-management holds (`SIL_ENERGY_RESERVE`, `PLAN_HARD_COLLISION_GUARD`, `OBSERVABILITY_BLOCKED`) are tracked separately (`deliberateRiskHoldTicks`) from unintended immobility (`unnecessaryHoldTicks`).
