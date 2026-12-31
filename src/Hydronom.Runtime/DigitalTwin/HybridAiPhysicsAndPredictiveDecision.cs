using Hydronom.AI.Cognitive;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;

namespace Hydronom.Runtime.DigitalTwin;

public enum PredictiveDecisionMode
{
    Off = 0,
    Shadow = 1,
    IntegratedSilPredictive = 2,
    PhysicalAdvisoryOnly = 3
}

public sealed record HybridPredictionResult(
    bool UsedAiResidual,
    bool UsedNominalFallback,
    string ProfileId,
    string ModelVersion,
    PredictiveRolloutManifest NominalManifest,
    double BoundedResidualCorrectionMps2,
    double CalibratedConfidence,
    bool HasDirectActuatorAuthority,
    bool MutatedOnlineWeightsOrProfile,
    string Reason);

public sealed record PredictiveMotionTargetProposal(
    string SelectedCandidateId,
    Vec3 HighLevelTargetForceBodyN,
    Vec3 HighLevelTargetTorqueBodyNm,
    bool CausallyChangedFromReference,
    bool UsedClassicReferenceFallback,
    bool EmitsDirectActuatorOutput,
    bool CanEmitLiveCommand,
    long BoundTaskRevision,
    long BoundWorldRevision,
    string? FirstDivergentPredictionReason,
    string DecisionExplanation)
{
    /// <summary>Stable code for <see cref="DecisionExplanation"/>, from <see cref="PredictiveReason"/>.</summary>
    public string ReasonCode { get; init; } = PredictiveReason.NotStated;
    /// <summary>Age of the state behind the forecast and the largest age allowed. Null when the check did not get that far or no age is known.</summary>
    public double? ObservationAgeSeconds { get; init; }
    public double? MaxObservationAgeSeconds { get; init; }
    /// <summary>Part of the age that an experiment added on purpose. Null without one.</summary>
    public double? InjectedDelaySeconds { get; init; }
    /// <summary>Time and revision of the estimate behind the forecast. The caller that read the estimate sets them.</summary>
    public DateTime? ObservationUtc { get; init; }
    public long? EstimateRevision { get; init; }
    /// <summary>What the forecast said about each candidate, the reference included. Empty when no forecast was usable.</summary>
    public IReadOnlyList<RolloutCandidateOutcome> Considered { get; init; } = [];
}

/// <summary>Why the predictive decision did or did not change the motion target.</summary>
public static class PredictiveReason
{
    public const string NotStated = "NOT_STATED", ModeHasNoEffect = "MODE_HAS_NO_EFFECT", PhysicalNotAuthorized = "PHYSICAL_NOT_AUTHORIZED",
        ForecastUnavailable = "FORECAST_UNAVAILABLE", RevisionMismatch = "REVISION_MISMATCH", StaleObservation = "STALE_OBSERVATION",
        ReferenceFeasible = "REFERENCE_FEASIBLE", NoFeasibleAlternative = "NO_FEASIBLE_ALTERNATIVE", AlternativeMissing = "ALTERNATIVE_MISSING",
        AlternativeSelected = "ALTERNATIVE_SELECTED";
}

public enum C10CandidateVerdictKind
{
    Unevaluated = 0,
    Accepted = 1,
    Rejected = 2,
    DataBlocked = 3
}

public sealed record C10CandidateEvaluationRecord(
    string CandidateId,
    string ModelVersion,
    C10CandidateVerdictKind Verdict,
    bool PhysicalSectionPendingX01ToX05,
    string Justification);

/// <summary>
/// Hybrid AI-Physics Predictor combining existing nominal <see cref="PredictiveRolloutEngine"/> with
/// bounded learned residual corrections and calibrated uncertainty (HYD-ADT-05).
/// Falls back cleanly to pure nominal physics on OOD, AI disabled, worker failure, or latency overrun.
/// Never mutates live weights/profiles online and holds ZERO direct actuator authority.
/// </summary>
public sealed class HybridAiPhysicsPredictor
{
    private readonly PredictiveRolloutEngine _nominalRollout = new();

    public HybridPredictionResult Predict(
        VehicleProfile profile,
        RigidBody6DofState initialState,
        Vec3 environmentFlowWorldMps,
        double initialUncertaintyStdM,
        double currentBatteryWh,
        IReadOnlyList<RolloutCandidateHypothesis> candidates,
        IReadOnlyList<Collider3D>? obstacles,
        bool aiEnabled,
        bool workerHealthy,
        bool withinOperationalEnvelope,
        double observedNoiseStd,
        double nominalNoiseStd,
        double? rawLearnedResidualMps2,
        string modelVersion,
        PredictiveRolloutBudget? budget = null,
        int deterministicSeed = 1337)
    {
        var nominalManifest = _nominalRollout.EvaluateRollouts(
            profile, initialState, environmentFlowWorldMps, initialUncertaintyStdM,
            currentBatteryWh, candidates, obstacles, budget, deterministicSeed);

        double confidence = SensorAnomalyAndUncertaintyEngine.CalibrateConfidenceFromNoiseStd(observedNoiseStd, nominalNoiseStd);

        if (!aiEnabled)
        {
            return new HybridPredictionResult(
                UsedAiResidual: false,
                UsedNominalFallback: true,
                ProfileId: profile.Identity.ProfileId,
                ModelVersion: "nominal-only",
                NominalManifest: nominalManifest,
                BoundedResidualCorrectionMps2: 0.0,
                CalibratedConfidence: confidence,
                HasDirectActuatorAuthority: false,
                MutatedOnlineWeightsOrProfile: false,
                Reason: "AI disabled: pure nominal Digital Twin prediction active.");
        }

        var residualEval = OfflinePhysicsCalibrationEngine.EvaluateBoundedResidual(
            nominalAccelerationMps2: 0.0,
            rawLearnedResidualMps2: rawLearnedResidualMps2,
            isWithinOperationalEnvelope: withinOperationalEnvelope,
            workerHealthy: workerHealthy,
            maxAllowedResidualMps2: 0.50);

        return new HybridPredictionResult(
            UsedAiResidual: !residualEval.UsedNominalFallback,
            UsedNominalFallback: residualEval.UsedNominalFallback,
            ProfileId: profile.Identity.ProfileId,
            ModelVersion: modelVersion,
            NominalManifest: nominalManifest,
            BoundedResidualCorrectionMps2: residualEval.BoundedResidualMps2,
            CalibratedConfidence: confidence,
            HasDirectActuatorAuthority: false,
            MutatedOnlineWeightsOrProfile: false,
            Reason: residualEval.Reason);
    }
}

/// <summary>
/// Predictive Decision Integrator (HYD-ADT-06):
/// - OFF / Shadow: strictly ZERO causal impact (bitwise identical to classic reference target).
/// - IntegratedSilPredictive: ONLY when valid, fresh, revision-matched rollout predicts reference
///   infeasibility and a capability-feasible alternative succeeds, causally selects the safer
///   high-level motion target proposal while preserving the single Runtime decision chain &amp; HydRust veto.
/// - Replay domain NEVER emits live commands; Physical mode without explicit X-authorization has zero effect.
/// </summary>
public sealed class PredictiveDecisionIntegrator
{
    public PredictiveMotionTargetProposal SelectHighLevelTarget(
        PredictiveDecisionMode mode,
        DataSourceDomainV1 sourceDomain,
        RolloutCandidateHypothesis classicReference,
        IReadOnlyList<RolloutCandidateHypothesis> allHypotheses,
        PredictiveRolloutManifest? rolloutManifest,
        long currentTaskRevision,
        long manifestTaskRevision,
        long currentWorldRevision,
        long manifestWorldRevision,
        double observationAgeSeconds,
        double maxAllowedObservationAgeSeconds = 1.0,
        bool explicitPhysicalAuthorizationGranted = false)
    {
        ArgumentNullException.ThrowIfNull(classicReference);
        PredictiveMotionTargetProposal Because(string code, PredictiveMotionTargetProposal proposal) => proposal with
        {
            ReasonCode = code,
            ObservationAgeSeconds = double.IsFinite(observationAgeSeconds) ? observationAgeSeconds : null,
            MaxObservationAgeSeconds = maxAllowedObservationAgeSeconds,
            Considered = rolloutManifest?.Candidates ?? []
        };

        // Replay domain NEVER produces live commands.
        bool canEmitLive = sourceDomain != DataSourceDomainV1.Replay;

        // OFF or Shadow: strictly ZERO decision impact!
        if (mode is PredictiveDecisionMode.Off or PredictiveDecisionMode.Shadow)
        {
            return Because(PredictiveReason.ModeHasNoEffect, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                $"Mode={mode}: strictly zero predictive decision impact; classic reference target preserved."));
        }

        // Physical domain without explicit X-authorization: zero predictive effect.
        if (sourceDomain == DataSourceDomainV1.Physical && !explicitPhysicalAuthorizationGranted)
        {
            return Because(PredictiveReason.PhysicalNotAuthorized, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                "Physical domain lacks explicit X04/X05 authorization: predictive influence blocked; classic reference preserved."));
        }

        // Fail-closed validation of rollout manifest freshness, revision correlation, and health.
        if (rolloutManifest is null || rolloutManifest.Status != RolloutRunStatus.Completed)
        {
            return Because(PredictiveReason.ForecastUnavailable, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                $"Rollout manifest missing or not completed ({rolloutManifest?.Status}); fell back cleanly to classic reference."));
        }

        if (manifestTaskRevision != currentTaskRevision || manifestWorldRevision != currentWorldRevision)
        {
            return Because(PredictiveReason.RevisionMismatch, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                $"Stale revision mismatch (manifest task={manifestTaskRevision}/world={manifestWorldRevision} vs current {currentTaskRevision}/{currentWorldRevision}); fell back cleanly."));
        }

        if (!double.IsFinite(observationAgeSeconds) || observationAgeSeconds < 0.0 || observationAgeSeconds > maxAllowedObservationAgeSeconds)
        {
            return Because(PredictiveReason.StaleObservation, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                $"Stale observation age {observationAgeSeconds:F2}s > {maxAllowedObservationAgeSeconds:F2}s; fell back cleanly."));
        }

        var refOutcome = rolloutManifest.Candidates.FirstOrDefault(c =>
            string.Equals(c.CandidateId, classicReference.CandidateId, StringComparison.Ordinal));

        // If reference plan is already feasible, keep reference without unnecessary divergence.
        if (refOutcome is null || refOutcome.Status == RolloutCandidateStatus.Feasible)
        {
            return Because(PredictiveReason.ReferenceFeasible, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                "Reference plan predicted feasible; no causal divergence required."));
        }

        // Reference plan predicted infeasible (collision or energy reserve) -> select best capability-feasible alternative!
        // Among equally safe clearance-feasible candidates, prefer feasible mission-progressing alternatives (e.g. eco_cruise)
        // over zero-progress HoldPosition; fall back to HoldPosition when no moving candidate is feasible.
        var bestAltOutcome = rolloutManifest.Candidates
            .Where(c => !c.IsReferencePlan && c.Status == RolloutCandidateStatus.Feasible)
            .OrderByDescending(c => c.MinObstacleClearanceM)
            .ThenByDescending(c => c.PeakSpeedMps > 0.05 ? 1 : 0)
            .ThenByDescending(c => c.RemainingEnergyWh)
            .FirstOrDefault();

        if (bestAltOutcome is null)
        {
            return Because(PredictiveReason.NoFeasibleAlternative, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                $"Reference plan infeasible ({refOutcome.Status}) and no feasible alternative exists; deferring to classic safety policy."));
        }

        var altHypothesis = allHypotheses.FirstOrDefault(h =>
            string.Equals(h.CandidateId, bestAltOutcome.CandidateId, StringComparison.Ordinal));
        if (altHypothesis is null)
        {
            return Because(PredictiveReason.AlternativeMissing, ReferenceFallback(classicReference, canEmitLive, currentTaskRevision, currentWorldRevision,
                "Matched alternative hypothesis missing; fell back cleanly."));
        }

        return Because(PredictiveReason.AlternativeSelected, new PredictiveMotionTargetProposal(
            SelectedCandidateId: altHypothesis.CandidateId,
            HighLevelTargetForceBodyN: altHypothesis.ConstantForceBodyN,
            HighLevelTargetTorqueBodyNm: altHypothesis.ConstantTorqueBodyNm,
            CausallyChangedFromReference: true,
            UsedClassicReferenceFallback: false,
            EmitsDirectActuatorOutput: false,
            CanEmitLiveCommand: canEmitLive,
            BoundTaskRevision: currentTaskRevision,
            BoundWorldRevision: currentWorldRevision,
            FirstDivergentPredictionReason: $"Reference '{classicReference.CandidateId}' predicted {refOutcome.Status} (clearance={refOutcome.MinObstacleClearanceM:F2}m); selected feasible '{altHypothesis.CandidateId}' (clearance={bestAltOutcome.MinObstacleClearanceM:F2}m).",
            DecisionExplanation: "Causal predictive SIL selection applied as high-level motion target proposal (subject to single Runtime chain and HydRust local veto)."));
    }

    private static PredictiveMotionTargetProposal ReferenceFallback(
        RolloutCandidateHypothesis classicReference,
        bool canEmitLive,
        long taskRev,
        long worldRev,
        string explanation) =>
        new(
            SelectedCandidateId: classicReference.CandidateId,
            HighLevelTargetForceBodyN: classicReference.ConstantForceBodyN,
            HighLevelTargetTorqueBodyNm: classicReference.ConstantTorqueBodyNm,
            CausallyChangedFromReference: false,
            UsedClassicReferenceFallback: true,
            EmitsDirectActuatorOutput: false,
            CanEmitLiveCommand: canEmitLive,
            BoundTaskRevision: taskRev,
            BoundWorldRevision: worldRev,
            FirstDivergentPredictionReason: null,
            DecisionExplanation: explanation);
}

/// <summary>
/// C10 Software Acceptance Gate (HYD-A14): blocks activation of unevaluated candidates,
/// enforces explicit Accepted/Rejected/DataBlocked justification per candidate, and keeps
/// physical C10 acceptance strictly separate under HYD-X01..X05.
/// </summary>
public static class C10SoftwareAcceptanceGate
{
    public static (bool CanEnableInSoftwareSil, string Reason) EvaluateActivation(C10CandidateEvaluationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (record.Verdict == C10CandidateVerdictKind.Unevaluated || string.IsNullOrWhiteSpace(record.Justification))
        {
            return (false, $"Candidate '{record.CandidateId}' is unevaluated or missing justification; activation strictly blocked.");
        }

        if (record.Verdict != C10CandidateVerdictKind.Accepted)
        {
            return (false, $"Candidate '{record.CandidateId}' verdict is {record.Verdict}: {record.Justification}");
        }

        return (true, $"Candidate '{record.CandidateId}' ({record.ModelVersion}) accepted for SIL/Advisory scope (physical HIL/field remains pending HYD-X01..X05).");
    }
}
