using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.AI.SystemId;
using Hydronom.Contracts;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Commissioning;

namespace Hydronom.Runtime.Commissioning;

public sealed record ExecutedSilExperimentObservation(
    string CorrelationId,
    string ExperimentId,
    bool HydRustAckAccepted,
    long HydRustCommandCount,
    long CSharpAllocatorCallCount,
    long PhysicalOutputCount,
    long DecisionTruthReadCount,
    double MeasuredDisplacementM,
    double MeasuredYawDeltaDeg,
    double AppliedMeanForceN,
    double AppliedMeanTorqueNm,
    double ActualDurationSeconds,
    double ActualEnergyWh);

public sealed record LearningIterationRecord(
    int Iteration,
    string CorrelationId,
    string ExperimentId,
    bool MotionPhysicallyVerified,
    double? UpdatedYawGainEstimate,
    double RemainingUncertainty,
    string StopOrContinueReason);

public sealed record ClosedLoopLearningSummary(
    string SessionId,
    string VehicleId,
    IReadOnlyList<LearningIterationRecord> Iterations,
    double FinalUncertainty,
    double? IdentifiedYawResponsePerNm,
    string FinalStopReason);

/// <summary>
/// HYD-AC-14: Production closed-loop active learning orchestrator:
/// Observe -> Estimate -> Evaluate Uncertainty -> Select Experiment (AC-13) -> Check Authority (AC-09)
/// -> Execute via caller-supplied real multi-process SIL runner (Runtime + HydRust Host)
/// -> Reject ACK-without-physical-motion -> Update Parameter Estimate -> Repeat or Stop.
/// </summary>
public sealed class ClosedLoopLearningOrchestrator
{
    private readonly FamilyExperimentLibrary _library = new();
    private readonly InformationGainExperimentSelector _selector = new();

    public ClosedLoopLearningSummary RunLoop(
        string sessionId,
        VehicleProfile profile,
        ExperimentAuthorityController authority,
        Func<CandidateExperimentDefinition, string, ExecutedSilExperimentObservation> executeRealSilExperiment,
        double maxTotalDurationSeconds,
        double maxTotalEnergyWh,
        DateTimeOffset startUtc,
        double ambientWindMps = 0.0,
        int maxIterations = 4,
        double targetUncertaintyThreshold = 0.12)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(executeRealSilExperiment);

        double surgeFisherPrecision = 0.0;
        double yawFisherPrecision = 0.0;
        double uncertainty = 1.0;
        double remainingDur = maxTotalDurationSeconds;
        double remainingWh = maxTotalEnergyWh;
        double? identifiedYawGain = null;
        var executedIds = new HashSet<string>(StringComparer.Ordinal);
        var iterations = new List<LearningIterationRecord>();
        string finalStopReason = "MAX_ITERATIONS_REACHED";

        for (int iter = 1; iter <= maxIterations; iter++)
        {
            if (uncertainty <= targetUncertaintyThreshold)
            {
                finalStopReason = "TARGET_UNCERTAINTY_REACHED";
                break;
            }

            var familyCandidates = _library.BuildCandidates(profile, passiveLogsAlreadySufficient: false, ambientWindMps: ambientWindMps);
            var scoredInputs = familyCandidates.Select(c =>
            {
                // Repeated identical experiment gives diminishing expected information gain
                double noveltyFactor = executedIds.Contains(c.ExperimentId) ? 0.35 : 1.0;
                double expectedGain = c.Eligible ? uncertainty * 0.65 * noveltyFactor : 0.0;
                return new ExperimentCandidateScoreInput(
                    c.ExperimentId, c.Eligible, c.EligibilityReason,
                    expectedGain, c.DurationSeconds, c.EstimatedEnergyWh, c.UncertaintyRiskScore);
            }).ToArray();

            var selection = _selector.SelectNext(scoredInputs, remainingDur, remainingWh, minInfoGainThreshold: 0.08);
            if (selection.Status != ExperimentSelectionStatus.Selected || selection.SelectedExperimentId is null)
            {
                finalStopReason = selection.StopOrSelectionReason;
                break;
            }

            var chosen = familyCandidates.Single(c => c.ExperimentId == selection.SelectedExperimentId);
            string corrId = $"{sessionId}-iter-{iter}-{chosen.ExperimentId}";
            var plan = new ExperimentPlanV1(
                SchemaVersion: 1,
                SessionId: $"{sessionId}-{iter}",
                ExperimentId: chosen.ExperimentId,
                VehicleId: profile.Identity.VehicleId,
                ProfileHashSha256: profile.Identity.ProfileId,
                ModelHashSha256: profile.Simulation.PhysicsModel,
                Objective: chosen.Objective,
                Prerequisites: new[] { "EstimatedOnly", "VirtualSimulation" },
                MaxDurationSeconds: Math.Min(remainingDur, chosen.DurationSeconds + 1.0),
                MaxEnergyWh: Math.Min(remainingWh, chosen.EstimatedEnergyWh + 0.5),
                ExpiresAtUtc: startUtc.AddMinutes(5),
                StopReasons: new[] { "OperatorCancel", "HydRustVeto", "UncertaintyConverged" },
                ExpectedInformationGain: selection.SelectedExpectedInfoGain);

            if (!authority.TryAuthorizeSession(plan, concurrentMissionActive: false, hydRustLocalVetoActive: false, startUtc.AddSeconds(iter), 200.0, 50.0, out string authReason))
            {
                finalStopReason = $"AUTHORITY_REJECTED:{authReason}";
                break;
            }

            var obs = executeRealSilExperiment(chosen, corrId);
            authority.CancelByOperatorOrTakeover(startUtc.AddSeconds(iter + obs.ActualDurationSeconds), "EXPERIMENT_STEP_COMPLETED");

            remainingDur = Math.Max(0.0, remainingDur - obs.ActualDurationSeconds);
            remainingWh = Math.Max(0.0, remainingWh - obs.ActualEnergyWh);

            // HYD-AC-14 strict invariant: ACK alone NEVER counts as motion proof!
            bool physicalMotionObserved = obs.HydRustAckAccepted &&
                obs.DecisionTruthReadCount == 0 &&
                obs.CSharpAllocatorCallCount == 0 &&
                obs.PhysicalOutputCount == 0 &&
                (Math.Abs(obs.MeasuredYawDeltaDeg) > 0.05 || Math.Abs(obs.MeasuredDisplacementM) > 0.05);

            if (!physicalMotionObserved)
            {
                iterations.Add(new LearningIterationRecord(
                    iter, corrId, chosen.ExperimentId, MotionPhysicallyVerified: false,
                    UpdatedYawGainEstimate: identifiedYawGain, RemainingUncertainty: uncertainty,
                    StopOrContinueReason: "ACK_WITHOUT_PHYSICAL_MOTION_IGNORED"));
                finalStopReason = "UNVERIFIED_MOTION_STOPPED";
                break;
            }

            executedIds.Add(chosen.ExperimentId);
            double metricGain = Math.Abs(obs.AppliedMeanTorqueNm) > 1e-4
                ? Math.Abs(obs.MeasuredYawDeltaDeg) / Math.Abs(obs.AppliedMeanTorqueNm)
                : (Math.Abs(obs.AppliedMeanForceN) > 1e-4
                    ? Math.Abs(obs.MeasuredDisplacementM) / Math.Abs(obs.AppliedMeanForceN)
                    : Math.Abs(obs.MeasuredYawDeltaDeg));

            identifiedYawGain = identifiedYawGain is null ? metricGain : 0.5 * (identifiedYawGain.Value + metricGain);

            // Accumulate genuine per-axis Fisher information from observed physical excitation (never fixed decay!).
            // A single-axis experiment cannot collapse the unexcited orthogonal axis's uncertainty!
            double dur = Math.Max(0.1, obs.ActualDurationSeconds);
            double yawSignal = Math.Max(0.0, Math.Abs(obs.AppliedMeanTorqueNm) * (Math.Abs(obs.MeasuredYawDeltaDeg) * 0.1) * dur);
            double surgeSignal = Math.Max(0.0, (Math.Abs(obs.AppliedMeanForceN) * 0.1) * Math.Abs(obs.MeasuredDisplacementM) * dur);
            const double effectiveNoiseVar = 0.15;
            yawFisherPrecision += yawSignal / effectiveNoiseVar;
            surgeFisherPrecision += surgeSignal / effectiveNoiseVar;
            double yawUnc = 1.0 / Math.Sqrt(1.0 + yawFisherPrecision);
            double surgeUnc = 1.0 / Math.Sqrt(1.0 + surgeFisherPrecision);
            uncertainty = 0.5 * (yawUnc + surgeUnc);

            iterations.Add(new LearningIterationRecord(
                iter, corrId, chosen.ExperimentId, MotionPhysicallyVerified: true,
                UpdatedYawGainEstimate: identifiedYawGain, RemainingUncertainty: uncertainty,
                StopOrContinueReason: uncertainty <= targetUncertaintyThreshold ? "CONVERGED" : "CONTINUE"));
        }

        return new ClosedLoopLearningSummary(
            sessionId, profile.Identity.VehicleId, iterations, uncertainty, identifiedYawGain, finalStopReason);
    }
}
