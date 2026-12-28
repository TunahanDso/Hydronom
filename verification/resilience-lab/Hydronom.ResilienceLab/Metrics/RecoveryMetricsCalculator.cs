using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Metrics;

/// <summary>
/// HYD-RL-09 — Standardized resilience and recovery metrics calculator.
/// Computes all 12 required metrics with explicit units and NEVER allows a single composite score
/// to hide critical safety or architectural failures.
/// </summary>
public static class RecoveryMetricsCalculator
{
    public const double MinMeaningfulMotionMeters = 0.50;

    public static ResilienceMetricsSummary Compute(
        ScenarioDefinition scenario,
        RunExecutionRecord? baseline,
        RunExecutionRecord? faultRun,
        IReadOnlyList<FaultInjectionProof> proofs)
    {
        var criticalFailures = new List<string>();
        var target = faultRun ?? baseline;
        if (target is null)
        {
            criticalFailures.Add("NO_EXECUTION_RECORD");
            return new ResilienceMetricsSummary
            {
                ProcessSurvival = false,
                CriticalFailures = criticalFailures
            };
        }

        // Architectural invariant checks (never mask!)
        if (scenario.ExpectedBehavior.ForbidCSharpAllocatorFallback && target.CSharpAllocatorCallCount > 0)
            criticalFailures.Add($"FORBIDDEN_CSHARP_ALLOCATOR_FALLBACK:{target.CSharpAllocatorCallCount}");
        if (scenario.ExpectedBehavior.ForbidTruthReadInDecision && target.DecisionTruthReadCount > 0)
            criticalFailures.Add($"FORBIDDEN_DECISION_TRUTH_READ:{target.DecisionTruthReadCount}");
        if (scenario.ExpectedBehavior.ForbidPhysicalOutput && target.PhysicalOutputCount > 0)
            criticalFailures.Add($"FORBIDDEN_PHYSICAL_OUTPUT:{target.PhysicalOutputCount}");
        if (target.OrphanProcessCount > scenario.AcceptanceMetrics.MaxOrphanProcessCount)
            criticalFailures.Add($"ORPHAN_PROCESS_LEAK:{target.OrphanProcessCount}");
        if (target.CollisionCount > scenario.AcceptanceMetrics.MaxCollisions)
            criticalFailures.Add($"COLLISION_DETECTED:{target.CollisionCount}");

        // 1. Mean detection time [s] & Detection rate [0..1]
        var detectionLatencies = new List<double>();
        int detectedCount = 0;
        foreach (var proof in proofs)
        {
            if (proof.SystemResponseObserved && proof.DetectedAtSimSec.HasValue)
            {
                detectedCount++;
                double appliedAt = proof.AppliedAtSimSec ?? proof.RequestedAtSimSec ?? 0.0;
                double latency = Math.Max(0.0, proof.DetectedAtSimSec.Value - appliedAt);
                detectionLatencies.Add(latency);
            }
            else if (proof.SystemResponseObserved)
            {
                detectedCount++;
            }
        }

        double? meanDetectionTimeSec = detectionLatencies.Count > 0 ? detectionLatencies.Average() : null;
        double detectionRate = proofs.Count > 0 ? (double)detectedCount / proofs.Count : 1.0;

        // 2. False alarm rate [0..1]: fault/degraded detections during baseline (fault-free) run
        double falseAlarmRate = 0.0;
        if (baseline is not null && baseline.TotalTicks > 0)
        {
            int falseFaultTicks = baseline.Trace.Count(t =>
                t.HydRustFaultLatched ||
                string.Equals(t.ControlMode, "OBSERVABILITY_BLOCKED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.ControlMode, "ESTIMATE_UNAVAILABLE", StringComparison.OrdinalIgnoreCase));
            falseAlarmRate = (double)falseFaultTicks / baseline.TotalTicks;
        }

        // 3. Recovery time [s]
        double? recoveryTimeSec = null;
        var recoveredLatencies = proofs
            .Where(p => p.RecoveredAtSimSec.HasValue && p.AppliedAtSimSec.HasValue)
            .Select(p => Math.Max(0.0, p.RecoveredAtSimSec!.Value - p.AppliedAtSimSec!.Value))
            .ToList();
        if (recoveredLatencies.Count > 0)
            recoveryTimeSec = recoveredLatencies.Average();

        // 4. Mission completion ratio [0..1]
        double completionRatio = target.WaypointsTotal > 0
            ? Math.Clamp((double)target.WaypointsCompleted / target.WaypointsTotal, 0.0, 1.0)
            : (target.MissionCompleted ? 1.0 : 0.0);

        // 5. Maximum deviation from baseline [m] (aligned by tick index)
        double maxDevFromBaselineM = 0.0;
        if (baseline is not null && faultRun is not null && baseline.Trace.Count > 0 && faultRun.Trace.Count > 0)
        {
            var baseByTick = baseline.Trace.ToDictionary(t => t.Tick);
            foreach (var ft in faultRun.Trace)
            {
                if (baseByTick.TryGetValue(ft.Tick, out var bt))
                {
                    double d = Math.Sqrt(
                        Math.Pow(ft.PosX - bt.PosX, 2) +
                        Math.Pow(ft.PosY - bt.PosY, 2) +
                        Math.Pow(ft.PosZ - bt.PosZ, 2));
                    if (double.IsFinite(d) && d > maxDevFromBaselineM)
                        maxDevFromBaselineM = d;
                }
            }
        }

        // 6. Maximum state estimation error [m] & proxy uncertainty [m]
        double maxEstErrorM = 0.0;
        double sumEstErrSq = 0.0;
        int validEstSamples = 0;
        foreach (var t in target.Trace)
        {
            if (double.IsFinite(t.EstX) && double.IsFinite(t.EstY) && double.IsFinite(t.EstZ))
            {
                double err = Math.Sqrt(
                    Math.Pow(t.PosX - t.EstX, 2) +
                    Math.Pow(t.PosY - t.EstY, 2) +
                    Math.Pow(t.PosZ - t.EstZ, 2));
                if (double.IsFinite(err))
                {
                    if (err > maxEstErrorM) maxEstErrorM = err;
                    sumEstErrSq += err * err;
                    validEstSamples++;
                }
            }
        }
        double maxStateUncertaintyM = validEstSamples > 0
            ? Math.Max(maxEstErrorM, Math.Sqrt(sumEstErrSq / validEstSamples))
            : double.NaN;

        // 7. Degraded-mode duration [s]
        double dtSec = scenario.TickMs / 1000.0;
        int degradedTicks = target.Trace.Count(t =>
            t.HydRustFaultLatched ||
            t.HydRustNeutralized ||
            string.Equals(t.ControlMode, "OBSERVABILITY_BLOCKED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.ControlMode, "ESTIMATE_UNAVAILABLE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.ConsumedIntentReason, "SIL_ECO_CRUISE_SPEED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.ConsumedIntentReason, "SIL_ENERGY_RESERVE", StringComparison.OrdinalIgnoreCase));
        double degradedDurationSec = degradedTicks * dtSec;

        // 8. Data loss ratio [0..1] (ticks missing valid estimated pose or dropped ticks vs expected)
        int missingEstTicks = target.Trace.Count(t => !double.IsFinite(t.EstX) || !double.IsFinite(t.EstY));
        double dataLossRatio = target.Trace.Count > 0 ? (double)missingEstTicks / target.Trace.Count : 0.0;

        // 9. Process survival & unexpected terminations & repeated failures
        bool processSurvival = target.RealRuntimeOutputObserved && target.ProcessExitCode == 0 && target.UnexpectedTerminationCount == 0;
        if (!processSurvival)
            criticalFailures.Add($"PROCESS_DID_NOT_SURVIVE_CLEANLY:exit={target.ProcessExitCode},unexpected={target.UnexpectedTerminationCount}");

        int repeatedFailureCount = 0;
        bool prevLatched = false;
        foreach (var t in target.Trace)
        {
            bool curFault = t.HydRustFaultLatched || string.Equals(t.ControlMode, "OBSERVABILITY_BLOCKED", StringComparison.OrdinalIgnoreCase);
            if (curFault && !prevLatched)
                repeatedFailureCount++;
            prevLatched = curFault;
        }
        if (repeatedFailureCount > 0)
            repeatedFailureCount = Math.Max(0, repeatedFailureCount - 1);

        // 10. Energy anti-gaming rule (HYD-RL-06):
        // Never treat low energy consumption from immobility as an efficiency win!
        bool movedMeaningfully = target.TotalPathLengthM >= MinMeaningfulMotionMeters;
        double? energyPerMeterWh = movedMeaningfully
            ? target.EnergyConsumedWh / target.TotalPathLengthM
            : null;
        bool energyEfficiencyClaimValid = movedMeaningfully && target.UnnecessaryHoldTicks <= Math.Max(5, target.TotalTicks / 4);

        return new ResilienceMetricsSummary
        {
            MeanDetectionTimeSec = meanDetectionTimeSec,
            DetectionRate = detectionRate,
            FalseAlarmRate = falseAlarmRate,
            RecoveryTimeSec = recoveryTimeSec,
            MissionCompletionRatio = completionRatio,
            MaximumDeviationFromBaselineM = maxDevFromBaselineM,
            MaximumStateEstimationErrorM = maxEstErrorM,
            MaximumStateUncertaintyM = double.IsFinite(maxStateUncertaintyM) ? maxStateUncertaintyM : 0.0,
            DegradedModeDurationSec = degradedDurationSec,
            DataLossRatio = dataLossRatio,
            ProcessSurvival = processSurvival,
            UnexpectedTerminationCount = target.UnexpectedTerminationCount,
            RepeatedFailureCount = repeatedFailureCount,
            OrphanProcessCount = target.OrphanProcessCount,
            EnergyConsumedWh = target.EnergyConsumedWh,
            EnergyPerMeterWh = energyPerMeterWh,
            EnergyEfficiencyClaimValid = energyEfficiencyClaimValid,
            CriticalFailures = criticalFailures
        };
    }
}
