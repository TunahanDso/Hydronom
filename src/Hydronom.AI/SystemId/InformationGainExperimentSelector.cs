using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.AI.SystemId;

public enum ExperimentSelectionStatus
{
    Selected,
    StopNoEligibleCandidates,
    StopInformationSaturated,
    StopBudgetExhausted
}

public sealed record ExperimentCandidateScoreInput(
    string ExperimentId,
    bool Eligible,
    string EligibilityReason,
    double ExpectedInformationGain,
    double DurationSeconds,
    double EnergyWh,
    double UncertaintyRiskScore);

public sealed record RankedExperimentCandidate(
    string ExperimentId,
    bool Eligible,
    double UtilityScore,
    string RejectionOrRankReason);

public sealed record ExperimentSelectionDecision(
    ExperimentSelectionStatus Status,
    string? SelectedExperimentId,
    double SelectedExpectedInfoGain,
    string StopOrSelectionReason,
    IReadOnlyList<RankedExperimentCandidate> Rankings);

/// <summary>
/// HYD-AC-13: Active Digital Twin information-gain experiment selector.
/// Evaluates eligible candidates by expected Fisher/entropy information gain penalized by
/// duration, energy, and uncertainty risk; tie-breaks deterministically by ExperimentId;
/// stops cleanly when candidates are exhausted, budget is spent, or information gain saturates.
/// </summary>
public sealed class InformationGainExperimentSelector
{
    public ExperimentSelectionDecision SelectNext(
        IReadOnlyList<ExperimentCandidateScoreInput> candidates,
        double remainingDurationSeconds,
        double remainingEnergyWh,
        double minInfoGainThreshold = 0.05,
        double durationCostWeight = 0.04,
        double energyCostWeight = 0.50,
        double riskCostWeight = 0.25)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var rankings = new List<RankedExperimentCandidate>();
        var viable = new List<(ExperimentCandidateScoreInput Cand, double Score)>();

        bool anyEligible = false;
        bool anyWithinBudget = false;

        foreach (var c in candidates)
        {
            if (!c.Eligible)
            {
                rankings.Add(new RankedExperimentCandidate(c.ExperimentId, false, double.NegativeInfinity, $"INELIGIBLE:{c.EligibilityReason}"));
                continue;
            }
            anyEligible = true;

            if (c.DurationSeconds > remainingDurationSeconds + 1e-9 || c.EnergyWh > remainingEnergyWh + 1e-9)
            {
                rankings.Add(new RankedExperimentCandidate(c.ExperimentId, false, double.NegativeInfinity, "EXCEEDS_REMAINING_BUDGET"));
                continue;
            }
            anyWithinBudget = true;

            if (!double.IsFinite(c.ExpectedInformationGain) || c.ExpectedInformationGain < minInfoGainThreshold)
            {
                rankings.Add(new RankedExperimentCandidate(c.ExperimentId, true, 0.0, "BELOW_MIN_INFO_GAIN_THRESHOLD"));
                continue;
            }

            double utility = c.ExpectedInformationGain
                - durationCostWeight * c.DurationSeconds
                - energyCostWeight * c.EnergyWh
                - riskCostWeight * c.UncertaintyRiskScore;

            viable.Add((c, utility));
            rankings.Add(new RankedExperimentCandidate(c.ExperimentId, true, utility, "VIABLE"));
        }

        if (!anyEligible)
        {
            return new ExperimentSelectionDecision(
                ExperimentSelectionStatus.StopNoEligibleCandidates, null, 0.0, "NO_ELIGIBLE_CANDIDATES", rankings);
        }

        if (!anyWithinBudget)
        {
            return new ExperimentSelectionDecision(
                ExperimentSelectionStatus.StopBudgetExhausted, null, 0.0, "BUDGET_EXHAUSTED", rankings);
        }

        if (viable.Count == 0)
        {
            return new ExperimentSelectionDecision(
                ExperimentSelectionStatus.StopInformationSaturated, null, 0.0, "INFORMATION_GAIN_SATURATED", rankings);
        }

        // Deterministic ordering: highest utility first, tie-break strictly by ordinal ExperimentId!
        var best = viable
            .OrderByDescending(v => Math.Round(v.Score, 9))
            .ThenBy(v => v.Cand.ExperimentId, StringComparer.Ordinal)
            .First();

        return new ExperimentSelectionDecision(
            ExperimentSelectionStatus.Selected,
            best.Cand.ExperimentId,
            best.Cand.ExpectedInformationGain,
            "SELECTED_HIGHEST_INFO_GAIN_PER_COST",
            rankings.OrderByDescending(r => double.IsFinite(r.UtilityScore) ? r.UtilityScore : -1e9)
                    .ThenBy(r => r.ExperimentId, StringComparer.Ordinal)
                    .ToArray());
    }
}
