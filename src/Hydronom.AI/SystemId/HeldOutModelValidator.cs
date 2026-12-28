using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.AI.SystemId;

public sealed record ModelValidationRunMetrics(
    string RunId,
    string ArmName, // "Fixed", "Passive", "Active"
    double PositionRmseM,
    double VelocityRmseMps,
    double WrappedHeadingErrorDeg,
    double UncertaintyCoverageRatio, // 0..1
    double EnergyConsumedWh,
    double LearningOverheadWh);

public sealed record PhysicalParameterBoundsCheck(
    double MassKg,
    double LinearDrag,
    double YawInertiaKgM2);

public sealed record ModelValidationVerdict(
    bool AcceptedForPublication,
    bool DataLeakageDetected,
    bool PhysicalBoundsValid,
    double FixedMeanPosRmseM,
    double PassiveMeanPosRmseM,
    double ActiveMeanPosRmseM,
    double ActiveImprovementRatioVsFixed,
    double ActiveMeanUncertaintyCoverage,
    string Reason);

/// <summary>
/// HYD-AC-15: Independent held-out validation gate for learned dynamics models.
/// Enforces strict run-level train/holdout separation (rejects data leakage immediately),
/// physical parameter bounds, and pre-specified RMSE/improvement/coverage acceptance thresholds.
/// </summary>
public sealed class HeldOutModelValidator
{
    public ModelValidationVerdict Validate(
        IReadOnlyCollection<string> trainingRunIds,
        IReadOnlyList<ModelValidationRunMetrics> heldOutRuns,
        PhysicalParameterBoundsCheck candidateParams,
        double maxAllowedPosRmseM = 0.50,
        double minImprovementRatioVsFixed = 0.05,
        double minUncertaintyCoverage = 0.80)
    {
        ArgumentNullException.ThrowIfNull(trainingRunIds);
        ArgumentNullException.ThrowIfNull(heldOutRuns);

        // 1. Physical bounds check
        bool boundsOk =
            double.IsFinite(candidateParams.MassKg) && candidateParams.MassKg > 0.0 &&
            double.IsFinite(candidateParams.LinearDrag) && candidateParams.LinearDrag >= 0.0 &&
            double.IsFinite(candidateParams.YawInertiaKgM2) && candidateParams.YawInertiaKgM2 > 0.0;

        if (!boundsOk)
        {
            return new ModelValidationVerdict(false, false, false, 0, 0, 0, 0, 0, "PHYSICAL_PARAMETER_BOUNDS_VIOLATED");
        }

        // 2. Strict run-level data leakage check (same run NEVER allowed in both training & held-out validation!)
        var trainSet = new HashSet<string>(trainingRunIds, StringComparer.OrdinalIgnoreCase);
        bool leakage = heldOutRuns.Any(r => trainSet.Contains(r.RunId));
        if (leakage)
        {
            return new ModelValidationVerdict(false, DataLeakageDetected: true, PhysicalBoundsValid: true,
                0, 0, 0, 0, 0, "DATA_LEAKAGE_TRAIN_RUN_IN_HOLDOUT_REJECTED");
        }

        var fixedRuns = heldOutRuns.Where(r => r.ArmName.Equals("Fixed", StringComparison.OrdinalIgnoreCase)).ToList();
        var passiveRuns = heldOutRuns.Where(r => r.ArmName.Equals("Passive", StringComparison.OrdinalIgnoreCase)).ToList();
        var activeRuns = heldOutRuns.Where(r => r.ArmName.Equals("Active", StringComparison.OrdinalIgnoreCase)).ToList();

        if (fixedRuns.Count == 0 || activeRuns.Count == 0)
        {
            return new ModelValidationVerdict(false, false, true, 0, 0, 0, 0, 0, "MISSING_BASELINE_OR_CANDIDATE_HOLDOUT_RUNS");
        }

        double fixedRmse = fixedRuns.Average(r => r.PositionRmseM);
        double passiveRmse = passiveRuns.Count > 0 ? passiveRuns.Average(r => r.PositionRmseM) : fixedRmse;
        double activeRmse = activeRuns.Average(r => r.PositionRmseM);
        double improvement = fixedRmse > 1e-9 ? (fixedRmse - activeRmse) / fixedRmse : 0.0;
        double coverage = activeRuns.Average(r => r.UncertaintyCoverageRatio);

        if (activeRmse > maxAllowedPosRmseM)
        {
            return new ModelValidationVerdict(false, false, true, fixedRmse, passiveRmse, activeRmse, improvement, coverage,
                $"HOLDOUT_RMSE_EXCEEDS_THRESHOLD:{activeRmse:F3}>{maxAllowedPosRmseM:F3}");
        }

        if (improvement < minImprovementRatioVsFixed)
        {
            return new ModelValidationVerdict(false, false, true, fixedRmse, passiveRmse, activeRmse, improvement, coverage,
                $"INSUFFICIENT_IMPROVEMENT_VS_FIXED:{improvement:P1}<{minImprovementRatioVsFixed:P1}");
        }

        if (coverage < minUncertaintyCoverage)
        {
            return new ModelValidationVerdict(false, false, true, fixedRmse, passiveRmse, activeRmse, improvement, coverage,
                $"UNCERTAINTY_COVERAGE_TOO_LOW:{coverage:P1}<{minUncertaintyCoverage:P1}");
        }

        return new ModelValidationVerdict(true, false, true, fixedRmse, passiveRmse, activeRmse, improvement, coverage,
            "CANDIDATE_PASSED_INDEPENDENT_HOLDOUT_VALIDATION");
    }
}
