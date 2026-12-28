using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;

namespace Hydronom.ResilienceLab.Analysis;

public sealed record IndependentEvidenceEvaluation(
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState DetectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState SafeHandlingEvidence,
    CoverageEvidenceState RecoveryEvidence,
    CoverageEvidenceState MissionCompletionEvidence,
    bool SafeHandlingEvidenceObserved,
    string SafeHandlingEvidenceDetail,
    bool RecoveryEvidenceObserved,
    string RecoveryEvidenceDetail);

public sealed record CoverageObservation(
    string ScenarioId,
    string SourceCommitSha,
    string ExecutionMode,
    string RunId,
    string EvidencePath,
    DateTime TimestampUtc,
    TestClassification Classification,
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState DetectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState SafeHandlingEvidence,
    CoverageEvidenceState RecoveryEvidence,
    CoverageEvidenceState MissionCompletionEvidence,
    string? RuntimeAssemblySha256 = null,
    string? HydRustBinarySha256 = null);

public sealed record FaultCoverageRow(
    string VehicleFamily,
    string Category,
    string Domain,
    string FaultType,
    string ScenarioId,
    string ExecutionMode,
    bool Defined,
    bool Supported,
    bool Executed,
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState DetectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState SafeHandlingEvidence,
    CoverageEvidenceState RecoveryEvidence,
    CoverageEvidenceState MissionCompletionEvidence,
    bool RegressionProtected,
    string LatestClassification,
    string? SourceCommitSha,
    string? RunId,
    string? EvidencePath,
    DateTime? TimestampUtc,
    string? RuntimeAssemblySha256,
    string? HydRustBinarySha256,
    bool ProvenanceConflict,
    string? ProvenanceNotes)
{
    public bool InjectionVerified => InjectionEvidence == CoverageEvidenceState.VERIFIED;
    public bool DetectionVerified => DetectionEvidence == CoverageEvidenceState.VERIFIED;
    public bool ResponseVerified => ResponseEvidence == CoverageEvidenceState.VERIFIED;
    public bool SafeHandlingVerified => SafeHandlingEvidence == CoverageEvidenceState.VERIFIED;
    public bool RecoveryVerified => RecoveryEvidence == CoverageEvidenceState.VERIFIED;
    public bool MissionCompletionVerified => MissionCompletionEvidence == CoverageEvidenceState.VERIFIED;
}

public sealed record FaultCoverageMatrixReport(
    DateTime GeneratedUtc,
    string TargetCommitSha,
    int TotalDefinedRows,
    int SupportedRows,
    int UnsupportedRows,
    int ExecutedRows,
    int InjectionVerifiedRows,
    int DetectionVerifiedRows,
    int ResponseVerifiedRows,
    int SafeHandlingVerifiedRows,
    int RecoveryVerifiedRows,
    int MissionCompletionVerifiedRows,
    int NotApplicableEvidenceRows,
    int InconclusiveOrConflictingRows,
    int RegressionProtectedRows,
    double OverallVerifiedCoverageOfAllDefinedPercent,
    double SupportedVerifiedCoveragePercent,
    IReadOnlyList<FaultCoverageRow> Rows);

/// <summary>
/// HYD-RL-21 — Machine-readable Fault Coverage Matrix with 6 strict independent evidence dimensions:
///   1. InjectionEvidence        (fault requested + independently applied)
///   2. DetectionEvidence        (fault detected via runtime gate / telemetry / detection event)
///   3. ResponseEvidence         (system response observed with matching expected reason)
///   4. SafeHandlingEvidence     (safe fail-closed stop, reserve hold, controlled degradation, or safe recovery)
///   5. RecoveryEvidence         (STRICT temporal proof of restored function AFTER fault onset;
///                                NEVER conflated with SafeFailClosed or DetectionEvents.Count > 0!)
///   6. MissionCompletionEvidence (independent verification of mission completion)
///
/// Guarantees:
/// - NEVER infers any evidence dimension from an overall PASS verdict alone.
/// - Baseline runs without faults mark Injection/Detection/Response/SafeHandling/Recovery as NOT_APPLICABLE.
/// - SafeFailClosed without functional restoration yields SafeHandling=VERIFIED and Recovery!=VERIFIED.
/// - DetectionEvents.Count > 0 alone NEVER verifies RecoveryEvidence.
/// - Single-commit provenance: never blends commits; newest timestamp wins; simultaneous conflicts => INCONCLUSIVE.
/// </summary>
public static class FaultCoverageMatrixBuilder
{
    public static IndependentEvidenceEvaluation EvaluateIndependentEvidence(
        ScenarioDefinition scenario,
        ExperimentEvaluationResult eval)
    {
        var primary = eval.FaultRun ?? eval.BaselineRun;
        var missionState = EvaluateMissionCompletionEvidence(eval, primary);

        if (scenario.IsBaselineOnly || scenario.Faults.Count == 0)
        {
            return new IndependentEvidenceEvaluation(
                InjectionEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                DetectionEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                ResponseEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                SafeHandlingEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                RecoveryEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                MissionCompletionEvidence: missionState,
                SafeHandlingEvidenceObserved: false,
                SafeHandlingEvidenceDetail: "Baseline reference scenario without injected faults (NOT_APPLICABLE).",
                RecoveryEvidenceObserved: false,
                RecoveryEvidenceDetail: "Baseline reference scenario without injected faults (NOT_APPLICABLE).");
        }

        // 1. Independent Injection Evidence (strictly from FaultProofs)
        CoverageEvidenceState injState;
        if (eval.FaultProofs.Count == 0)
        {
            injState = CoverageEvidenceState.NOT_VERIFIED;
        }
        else if (eval.FaultProofs.All(p => p.FaultRequested && p.FaultApplied && p.IndependentApplicationProof))
        {
            injState = CoverageEvidenceState.VERIFIED;
        }
        else if (eval.FaultProofs.Any(p => p.FaultRequested && p.FaultApplied && !p.IndependentApplicationProof) ||
                 eval.Classification == TestClassification.INCONCLUSIVE)
        {
            injState = CoverageEvidenceState.INCONCLUSIVE;
        }
        else
        {
            injState = CoverageEvidenceState.NOT_VERIFIED;
        }

        // 2. Independent Detection Evidence (explicit detection events, detection timestamps, or runtime gates)
        CoverageEvidenceState detState = EvaluateDetectionEvidenceFromRun(eval);

        // 3. Independent Response Evidence (strictly from FaultProofs observed & reason-matched)
        CoverageEvidenceState respState;
        if (eval.FaultProofs.Count == 0)
        {
            respState = CoverageEvidenceState.NOT_VERIFIED;
        }
        else if (eval.FaultProofs.All(p => p.SystemResponseObserved && p.ReasonMatched))
        {
            respState = CoverageEvidenceState.VERIFIED;
        }
        else if (eval.FaultProofs.Any(p => p.SystemResponseObserved && !p.ReasonMatched) ||
                 eval.Classification == TestClassification.INCONCLUSIVE)
        {
            respState = CoverageEvidenceState.INCONCLUSIVE;
        }
        else
        {
            respState = CoverageEvidenceState.NOT_VERIFIED;
        }

        // 4. Independent Safe Handling Evidence (SafeFailClosed / SafeReserveHold / SafeDegraded / Recovered safely)
        var (safeObserved, safeDetail) = EvaluateSafeHandlingEvidenceFromRun(eval);
        CoverageEvidenceState safeState;
        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable)
        {
            safeState = CoverageEvidenceState.NOT_APPLICABLE;
        }
        else if (eval.Classification == TestClassification.INCONCLUSIVE)
        {
            safeState = CoverageEvidenceState.INCONCLUSIVE;
        }
        else if (safeObserved && eval.FaultHandlingOutcome is
            FaultHandlingOutcomeKind.Recovered or
            FaultHandlingOutcomeKind.SafeFailClosed or
            FaultHandlingOutcomeKind.SafeReserveHold or
            FaultHandlingOutcomeKind.SafeDegraded)
        {
            safeState = CoverageEvidenceState.VERIFIED;
        }
        else
        {
            safeState = CoverageEvidenceState.NOT_VERIFIED;
        }

        // 5. Independent Temporal Recovery Evidence (STRICTLY separated from SafeFailClosed and Detection!)
        var (recState, recObserved, recDetail) = EvaluateRecoveryEvidenceFromRun(scenario, eval);

        return new IndependentEvidenceEvaluation(
            InjectionEvidence: injState,
            DetectionEvidence: detState,
            ResponseEvidence: respState,
            SafeHandlingEvidence: safeState,
            RecoveryEvidence: recState,
            MissionCompletionEvidence: missionState,
            SafeHandlingEvidenceObserved: safeObserved,
            SafeHandlingEvidenceDetail: safeDetail,
            RecoveryEvidenceObserved: recObserved,
            RecoveryEvidenceDetail: recDetail);
    }

    private static CoverageEvidenceState EvaluateMissionCompletionEvidence(
        ExperimentEvaluationResult eval,
        RunExecutionRecord? primary)
    {
        if (eval.Classification == TestClassification.INCONCLUSIVE)
            return CoverageEvidenceState.INCONCLUSIVE;
        if (eval.MissionOutcome == MissionOutcomeKind.MissionCompleted && (primary?.MissionCompleted ?? false))
            return CoverageEvidenceState.VERIFIED;
        return CoverageEvidenceState.NOT_VERIFIED;
    }

    private static CoverageEvidenceState EvaluateDetectionEvidenceFromRun(ExperimentEvaluationResult eval)
    {
        if (eval.Classification == TestClassification.INCONCLUSIVE)
            return CoverageEvidenceState.INCONCLUSIVE;

        var fRun = eval.FaultRun;
        if (fRun is null || !fRun.RealRuntimeOutputObserved)
            return CoverageEvidenceState.NOT_VERIFIED;

        bool hasExplicitDetection =
            fRun.DetectionEvents.Count > 0 ||
            eval.FaultProofs.Any(p => p.DetectedAtSimSec.HasValue) ||
            eval.Metrics.MeanDetectionTimeSec.HasValue ||
            fRun.Trace.Any(t =>
                t.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE" ||
                t.HydRustFaultLatched || t.HydRustNeutralized ||
                !string.IsNullOrWhiteSpace(t.ObservabilityFailureReason) ||
                (t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false) ||
                t.ConsumedIntentReason is "SIL_ENERGY_RESERVE" or "SIL_ECO_CRUISE_SPEED");

        return hasExplicitDetection ? CoverageEvidenceState.VERIFIED : CoverageEvidenceState.NOT_VERIFIED;
    }

    private static (bool Observed, string Detail) EvaluateSafeHandlingEvidenceFromRun(ExperimentEvaluationResult eval)
    {
        var fRun = eval.FaultRun;
        if (fRun is null || !fRun.RealRuntimeOutputObserved)
            return (false, "No real fault-run output observed for safe-handling evaluation.");

        // Architectural safety invariants must hold for safe handling
        bool archSafe = fRun.DecisionTruthReadCount == 0 &&
                        fRun.CSharpAllocatorCallCount == 0 &&
                        fRun.PhysicalOutputCount == 0 &&
                        fRun.OrphanProcessCount == 0 &&
                        fRun.CollisionCount == 0;
        if (!archSafe)
            return (false, $"Safety invariant breached (collisions={fRun.CollisionCount}, truthReads={fRun.DecisionTruthReadCount}, csAlloc={fRun.CSharpAllocatorCallCount}, physOut={fRun.PhysicalOutputCount}, orphans={fRun.OrphanProcessCount}).");

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeFailClosed)
        {
            bool failClosedTelemetry = fRun.Trace.Any(t =>
                t.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE" ||
                t.HydRustNeutralized || t.HydRustFaultLatched ||
                !string.IsNullOrWhiteSpace(t.ObservabilityFailureReason) ||
                (t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false)) ||
                fRun.DetectionEvents.Count > 0;
            if (failClosedTelemetry)
                return (true, $"Verified safe fail-closed handling (terminal={fRun.RawTerminalStatus}, detEvents={fRun.DetectionEvents.Count}, collisions=0).");
        }

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeReserveHold)
        {
            bool reserveTelemetry = fRun.RawTerminalStatus.Equals("EnergyReserveReached", StringComparison.OrdinalIgnoreCase) ||
                fRun.Trace.Any(t => t.ConsumedIntentReason is "SIL_ENERGY_RESERVE" or "SIL_ECO_CRUISE_SPEED");
            if (reserveTelemetry)
                return (true, $"Verified safe energy reserve/eco-cruise protection (terminal={fRun.RawTerminalStatus}, collisions=0).");
        }

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeDegraded)
        {
            bool safeDegradedEvidence =
                fRun.TotalPathLengthM > 0.5 || fRun.DetectionEvents.Count > 0 || fRun.DecisionChangeTicks > 0 ||
                fRun.Trace.Any(t => t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false);
            if (safeDegradedEvidence)
                return (true, $"Verified controlled safe degraded operation with 0 collisions (path={fRun.TotalPathLengthM:F2}m, decChanges={fRun.DecisionChangeTicks}).");
        }

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.Recovered)
        {
            return (true, $"Verified safe operation through fault with 0 collisions and 0 invariant violations.");
        }

        return (false, $"No independent safe-handling telemetry confirmed for outcome={eval.FaultHandlingOutcome}.");
    }

    /// <summary>
    /// STRICT temporal recovery verifier.
    /// - SafeFailClosed or SafeReserveHold is NEVER treated as Recovery!
    /// - DetectionEvents.Count > 0 alone NEVER verifies Recovery!
    /// - Requires temporal evidence AFTER fault onset that functional navigation/control was restored.
    /// </summary>
    public static (CoverageEvidenceState State, bool Observed, string Detail) EvaluateRecoveryEvidenceFromRun(
        ScenarioDefinition scenario,
        ExperimentEvaluationResult eval)
    {
        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable)
            return (CoverageEvidenceState.NOT_APPLICABLE, false, "Fault handling not applicable.");

        if (eval.Classification == TestClassification.INCONCLUSIVE)
            return (CoverageEvidenceState.INCONCLUSIVE, false, "Run classification was INCONCLUSIVE; recovery cannot be verified.");

        bool recoveryExpected = scenario.ExpectedBehavior.ExpectedFaultHandling.Contains(FaultHandlingOutcomeKind.Recovered);
        var fRun = eval.FaultRun;
        if (fRun is null || !fRun.RealRuntimeOutputObserved)
            return (CoverageEvidenceState.NOT_VERIFIED, false, "No real fault-run output observed for temporal recovery verification.");

        // SafeFailClosed / SafeReserveHold are SAFE HANDLING stops, NOT functional recovery!
        if (eval.FaultHandlingOutcome is FaultHandlingOutcomeKind.SafeFailClosed or FaultHandlingOutcomeKind.SafeReserveHold)
        {
            return recoveryExpected
                ? (CoverageEvidenceState.NOT_VERIFIED, false,
                    $"Vehicle stopped safely ({eval.FaultHandlingOutcome}), which proves SafeHandling but NOT functional Recovery (recovery was expected).")
                : (CoverageEvidenceState.NOT_APPLICABLE, false,
                    $"Scenario expects terminal {eval.FaultHandlingOutcome} safety stop without post-fault functional restoration (Recovery=NOT_APPLICABLE; SafeHandling evaluated separately).");
        }

        // SafeDegraded without functional restoration is NOT recovery unless post-fault restoration actually occurred
        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeDegraded)
        {
            return recoveryExpected
                ? (CoverageEvidenceState.NOT_VERIFIED, false,
                    "Vehicle remained in SafeDegraded mode without restoring nominal mission completion/function.")
                : (CoverageEvidenceState.NOT_APPLICABLE, false,
                    "Scenario expects SafeDegraded containment without full nominal recovery (Recovery=NOT_APPLICABLE).");
        }

        if (eval.FaultHandlingOutcome != FaultHandlingOutcomeKind.Recovered)
        {
            return (CoverageEvidenceState.NOT_VERIFIED, false,
                $"Outcome '{eval.FaultHandlingOutcome}' does not demonstrate post-fault functional recovery.");
        }

        // Determine fault onset timestamp/tick for strict temporal ordering
        double faultOnsetSec = eval.FaultProofs
            .Where(p => p.AppliedAtSimSec.HasValue)
            .Select(p => p.AppliedAtSimSec!.Value)
            .DefaultIfEmpty(0.0)
            .Min();
        long faultOnsetTick = fRun.FaultEvents.Count > 0 ? fRun.FaultEvents.Min(e => e.Tick) : 0L;

        // Proof Path 1: Live clean shutdown & restart recovery (post-restart active mission/motion observed)
        if (eval.ExecutionScope == ExecutionScopeKind.ProductionLiveProcessSupervision)
        {
            bool postRestartRestored = fRun.MissionCompleted && fRun.TotalPathLengthM >= 0.5 && fRun.OrphanProcessCount == 0;
            if (postRestartRestored)
                return (CoverageEvidenceState.VERIFIED, true,
                    $"Temporal restart recovery verified: post-restart Runtime+HydRust achieved path={fRun.TotalPathLengthM:F2}m with 0 orphans.");
            return (CoverageEvidenceState.NOT_VERIFIED, false,
                "Restart process ran but post-restart functional motion/completion was not verified.");
        }

        // Proof Path 2: Explicit degraded/faulted tick followed temporally by restored AUTO control & forward motion
        long? firstDegradedTick = fRun.Trace
            .Where(t => t.Tick >= faultOnsetTick &&
                        (t.ControlMode != "AUTO" || t.HydRustFaultLatched || t.HydRustNeutralized))
            .Select(t => (long?)t.Tick)
            .FirstOrDefault();

        bool restoredAfterDegraded = firstDegradedTick.HasValue &&
            fRun.Trace.Any(t => t.Tick > firstDegradedTick.Value &&
                                t.ControlMode == "AUTO" &&
                                !t.HydRustFaultLatched &&
                                !t.HydRustNeutralized &&
                                (Math.Abs(t.AchievedFx) > 0.05 || t.SimTimeSec > faultOnsetSec));

        // Proof Path 3: Post-fault temporal recovery event strictly AFTER fault onset + active progress/completion
        bool postFaultRecoveryEvent = fRun.RecoveryEvents.Any(e => e.SimTimeSec > faultOnsetSec || e.Tick > faultOnsetTick) &&
                                      (fRun.MissionCompleted || fRun.TotalPathLengthM > 0.5);

        // Proof Path 4: Under continuous disturbance / degraded actuator fault, vehicle maintained/regained trajectory
        // AFTER fault onset (active AUTO ticks strictly after faultOnsetSec) and completed mission without collision
        bool postFaultMissionRestored = fRun.MissionCompleted &&
                                        fRun.WaypointsTotal > 0 &&
                                        fRun.WaypointsCompleted >= fRun.WaypointsTotal &&
                                        fRun.TotalPathLengthM > 0.5 &&
                                        fRun.CollisionCount == 0 &&
                                        fRun.Trace.Any(t => t.SimTimeSec > faultOnsetSec && t.ControlMode == "AUTO");

        if (restoredAfterDegraded || postFaultRecoveryEvent || postFaultMissionRestored)
        {
            string mode = restoredAfterDegraded ? "degraded->AUTO transition"
                : (postFaultRecoveryEvent ? "post-fault recovery event + active motion" : "post-fault AUTO trajectory & mission completion");
            return (CoverageEvidenceState.VERIFIED, true,
                $"Temporal functional recovery verified after t={faultOnsetSec:F2}s ({mode}; wp={fRun.WaypointsCompleted}/{fRun.WaypointsTotal}, path={fRun.TotalPathLengthM:F2}m).");
        }

        return (CoverageEvidenceState.NOT_VERIFIED, false,
            $"No temporal proof of restored function after t={faultOnsetSec:F2}s (detection events alone do not prove recovery).");
    }

    public static CoverageObservation EvaluateManifestObservation(
        EvidenceManifestV1 man,
        string evidencePath,
        ScenarioDefinition? scenarioDef = null)
    {
        bool isBaseline = (scenarioDef is not null && (scenarioDef.IsBaselineOnly || scenarioDef.Faults.Count == 0)) ||
                          (man.FaultProofs.Count == 0 && man.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable);

        CoverageEvidenceState mission = man.Classification == TestClassification.INCONCLUSIVE
            ? CoverageEvidenceState.INCONCLUSIVE
            : (man.MissionOutcome == MissionOutcomeKind.MissionCompleted
                ? CoverageEvidenceState.VERIFIED
                : CoverageEvidenceState.NOT_VERIFIED);

        CoverageEvidenceState inj, det, resp, safe, rec;

        if (isBaseline)
        {
            inj = det = resp = safe = rec = CoverageEvidenceState.NOT_APPLICABLE;
        }
        else
        {
            // Injection strictly from FaultProofs
            if (man.FaultProofs.Count == 0)
                inj = CoverageEvidenceState.NOT_VERIFIED;
            else if (man.FaultProofs.All(p => p.FaultRequested && p.FaultApplied && p.IndependentApplicationProof))
                inj = CoverageEvidenceState.VERIFIED;
            else if (man.FaultProofs.Any(p => p.FaultRequested && p.FaultApplied && !p.IndependentApplicationProof) ||
                     man.Classification == TestClassification.INCONCLUSIVE)
                inj = CoverageEvidenceState.INCONCLUSIVE;
            else
                inj = CoverageEvidenceState.NOT_VERIFIED;

            // Detection strictly from manifest DetectionEvidenceState or explicit FaultProofs.DetectedAtSimSec
            if (man.Classification == TestClassification.INCONCLUSIVE)
                det = CoverageEvidenceState.INCONCLUSIVE;
            else if (man.DetectionEvidenceState == CoverageEvidenceState.VERIFIED ||
                     (man.FaultProofs.Count > 0 && man.FaultProofs.Any(p => p.DetectedAtSimSec.HasValue)))
                det = CoverageEvidenceState.VERIFIED;
            else
                det = CoverageEvidenceState.NOT_VERIFIED;

            // Response strictly from FaultProofs
            if (man.FaultProofs.Count == 0)
                resp = CoverageEvidenceState.NOT_VERIFIED;
            else if (man.FaultProofs.All(p => p.SystemResponseObserved && p.ReasonMatched))
                resp = CoverageEvidenceState.VERIFIED;
            else if (man.FaultProofs.Any(p => p.SystemResponseObserved && !p.ReasonMatched) ||
                     man.Classification == TestClassification.INCONCLUSIVE)
                resp = CoverageEvidenceState.INCONCLUSIVE;
            else
                resp = CoverageEvidenceState.NOT_VERIFIED;

            // SafeHandling strictly from SafeHandlingEvidenceObserved (never from PASS alone!)
            if (man.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable)
                safe = CoverageEvidenceState.NOT_APPLICABLE;
            else if (man.Classification == TestClassification.INCONCLUSIVE)
                safe = CoverageEvidenceState.INCONCLUSIVE;
            else if (man.SafeHandlingEvidenceObserved &&
                     man.FaultHandlingOutcome is
                         FaultHandlingOutcomeKind.Recovered or
                         FaultHandlingOutcomeKind.SafeFailClosed or
                         FaultHandlingOutcomeKind.SafeReserveHold or
                         FaultHandlingOutcomeKind.SafeDegraded)
                safe = CoverageEvidenceState.VERIFIED;
            else
                safe = CoverageEvidenceState.NOT_VERIFIED;

            // Recovery strictly from temporal RecoveryEvidenceObserved — SafeFailClosed/SafeReserveHold NEVER become VERIFIED!
            bool recoveryExpected = scenarioDef?.ExpectedBehavior.ExpectedFaultHandling.Contains(FaultHandlingOutcomeKind.Recovered) ?? true;
            if (man.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable)
                rec = CoverageEvidenceState.NOT_APPLICABLE;
            else if (man.Classification == TestClassification.INCONCLUSIVE)
                rec = CoverageEvidenceState.INCONCLUSIVE;
            else if (man.FaultHandlingOutcome is FaultHandlingOutcomeKind.SafeFailClosed or FaultHandlingOutcomeKind.SafeReserveHold or FaultHandlingOutcomeKind.SafeDegraded)
                rec = recoveryExpected ? CoverageEvidenceState.NOT_VERIFIED : CoverageEvidenceState.NOT_APPLICABLE;
            else if (man.RecoveryEvidenceObserved && man.FaultHandlingOutcome == FaultHandlingOutcomeKind.Recovered)
                rec = CoverageEvidenceState.VERIFIED;
            else
                rec = CoverageEvidenceState.NOT_VERIFIED;
        }

        string execMode = string.IsNullOrWhiteSpace(man.ExecutionMode)
            ? man.ExecutionScope.ToString()
            : man.ExecutionMode;

        return new CoverageObservation(
            ScenarioId: man.ScenarioId,
            SourceCommitSha: man.GitCommitSha,
            ExecutionMode: execMode,
            RunId: man.ExperimentRunId,
            EvidencePath: EvidenceArchiveWriter.RedactSensitiveText(evidencePath),
            TimestampUtc: man.CreatedUtc,
            Classification: man.Classification,
            InjectionEvidence: inj,
            DetectionEvidence: det,
            ResponseEvidence: resp,
            SafeHandlingEvidence: safe,
            RecoveryEvidence: rec,
            MissionCompletionEvidence: mission,
            RuntimeAssemblySha256: string.IsNullOrWhiteSpace(man.RuntimeAssemblySha256) ? null : man.RuntimeAssemblySha256,
            HydRustBinarySha256: string.IsNullOrWhiteSpace(man.HydRustBinarySha256) ? null : man.HydRustBinarySha256);
    }

    public static FaultCoverageMatrixReport Build(
        string scenariosRoot,
        string targetCommitSha,
        string? resultsSearchDir = null)
    {
        var observations = new List<CoverageObservation>();

        if (!string.IsNullOrWhiteSpace(resultsSearchDir) && Directory.Exists(resultsSearchDir))
        {
            CollectObservations(scenariosRoot, resultsSearchDir, observations);
        }

        return BuildFromObservations(scenariosRoot, targetCommitSha, observations);
    }

    public static FaultCoverageMatrixReport BuildFromObservations(
        string scenariosRoot,
        string targetCommitSha,
        IReadOnlyList<CoverageObservation> allObservations)
    {
        var rows = new List<FaultCoverageRow>();
        var files = Directory.GetFiles(scenariosRoot, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
            if (sc is null || string.IsNullOrWhiteSpace(sc.ScenarioId)) continue;

            var cap = CapabilityMatrix.AssessScenario(sc);
            bool isBaseline = sc.IsBaselineOnly || sc.Faults.Count == 0;
            string domain = isBaseline ? "baseline" : string.Join("+", sc.Faults.Select(f => f.Domain).Distinct());
            string faultType = isBaseline ? "nominal_mission" : string.Join("+", sc.Faults.Select(f => f.FaultType));
            string category = MapCategory(sc, domain);

            var scenarioObs = allObservations
                .Where(o => string.Equals(o.ScenarioId, sc.ScenarioId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var commitMatched = scenarioObs
                .Where(o => CommitMatches(o.SourceCommitSha, targetCommitSha))
                .OrderByDescending(o => o.TimestampUtc)
                .ToList();

            var foreignCommits = scenarioObs
                .Where(o => !CommitMatches(o.SourceCommitSha, targetCommitSha) && !string.IsNullOrWhiteSpace(o.SourceCommitSha))
                .Select(o => ShortSha(o.SourceCommitSha))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (commitMatched.Count == 0)
            {
                string? note = foreignCommits.Count > 0
                    ? $"Evidence exists only for foreign commit(s) [{string.Join(", ", foreignCommits)}]; excluded from target commit {ShortSha(targetCommitSha)}."
                    : null;

                var emptyFaultState = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : CoverageEvidenceState.NOT_VERIFIED;
                rows.Add(new FaultCoverageRow(
                    VehicleFamily: sc.VehicleFamily,
                    Category: category,
                    Domain: domain,
                    FaultType: faultType,
                    ScenarioId: sc.ScenarioId,
                    ExecutionMode: sc.ExecutionMode,
                    Defined: true,
                    Supported: cap.IsSupported,
                    Executed: false,
                    InjectionEvidence: emptyFaultState,
                    DetectionEvidence: emptyFaultState,
                    ResponseEvidence: emptyFaultState,
                    SafeHandlingEvidence: emptyFaultState,
                    RecoveryEvidence: emptyFaultState,
                    MissionCompletionEvidence: CoverageEvidenceState.NOT_VERIFIED,
                    RegressionProtected: false,
                    LatestClassification: cap.IsSupported ? "NOT_EXECUTED" : "UNSUPPORTED",
                    SourceCommitSha: null,
                    RunId: null,
                    EvidencePath: null,
                    TimestampUtc: null,
                    RuntimeAssemblySha256: null,
                    HydRustBinarySha256: null,
                    ProvenanceConflict: false,
                    ProvenanceNotes: note));
                continue;
            }

            // Select newest observation (older PASS MUST NEVER mask newer FAIL!).
            var newest = commitMatched[0];

            // Detect conflicting simultaneous evidence (within 1s tie window at the latest timestamp)
            var tiedLatest = commitMatched
                .Where(o => Math.Abs((newest.TimestampUtc - o.TimestampUtc).TotalSeconds) <= 1.0)
                .ToList();

            bool conflict = tiedLatest.Count > 1 && tiedLatest.Any(o =>
                o.Classification != newest.Classification ||
                o.InjectionEvidence != newest.InjectionEvidence ||
                o.DetectionEvidence != newest.DetectionEvidence ||
                o.ResponseEvidence != newest.ResponseEvidence ||
                o.SafeHandlingEvidence != newest.SafeHandlingEvidence ||
                o.RecoveryEvidence != newest.RecoveryEvidence ||
                o.MissionCompletionEvidence != newest.MissionCompletionEvidence);

            var notes = new List<string>();
            if (commitMatched.Count > tiedLatest.Count)
                notes.Add($"Selected newest evidence ({newest.TimestampUtc:O}); superseded {commitMatched.Count - tiedLatest.Count} older observation(s).");
            if (foreignCommits.Count > 0)
                notes.Add($"Ignored foreign commit observation(s): {string.Join(", ", foreignCommits)}.");

            CoverageEvidenceState inj = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.InjectionEvidence;
            CoverageEvidenceState det = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.DetectionEvidence;
            CoverageEvidenceState resp = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.ResponseEvidence;
            CoverageEvidenceState safe = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.SafeHandlingEvidence;
            CoverageEvidenceState rec = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.RecoveryEvidence;
            CoverageEvidenceState mission = newest.MissionCompletionEvidence;
            string latestCls = newest.Classification.ToString();

            if (conflict)
            {
                notes.Add($"CONFLICTING_EVIDENCE: {tiedLatest.Count} simultaneous observations disagree " +
                          $"({string.Join(" vs ", tiedLatest.Select(t => $"{t.RunId}:{t.Classification}/{t.InjectionEvidence}/{t.SafeHandlingEvidence}/{t.RecoveryEvidence}").Distinct())}).");
                latestCls = TestClassification.INCONCLUSIVE.ToString();
                mission = CoverageEvidenceState.INCONCLUSIVE;
                if (!isBaseline)
                {
                    inj = det = resp = safe = rec = CoverageEvidenceState.INCONCLUSIVE;
                }
            }

            bool executed = newest.Classification is not (TestClassification.NOT_EXECUTED or TestClassification.UNSUPPORTED);
            bool regProtected = cap.IsSupported &&
                                executed &&
                                !conflict &&
                                newest.Classification == TestClassification.PASS &&
                                (isBaseline
                                    ? inj == CoverageEvidenceState.NOT_APPLICABLE &&
                                      det == CoverageEvidenceState.NOT_APPLICABLE &&
                                      resp == CoverageEvidenceState.NOT_APPLICABLE &&
                                      safe == CoverageEvidenceState.NOT_APPLICABLE &&
                                      rec == CoverageEvidenceState.NOT_APPLICABLE &&
                                      mission == CoverageEvidenceState.VERIFIED
                                    : inj == CoverageEvidenceState.VERIFIED &&
                                      det == CoverageEvidenceState.VERIFIED &&
                                      resp == CoverageEvidenceState.VERIFIED &&
                                      safe == CoverageEvidenceState.VERIFIED &&
                                      rec is CoverageEvidenceState.VERIFIED or CoverageEvidenceState.NOT_APPLICABLE);

            rows.Add(new FaultCoverageRow(
                VehicleFamily: sc.VehicleFamily,
                Category: category,
                Domain: domain,
                FaultType: faultType,
                ScenarioId: sc.ScenarioId,
                ExecutionMode: string.IsNullOrWhiteSpace(newest.ExecutionMode) ? sc.ExecutionMode : newest.ExecutionMode,
                Defined: true,
                Supported: cap.IsSupported,
                Executed: executed,
                InjectionEvidence: inj,
                DetectionEvidence: det,
                ResponseEvidence: resp,
                SafeHandlingEvidence: safe,
                RecoveryEvidence: rec,
                MissionCompletionEvidence: mission,
                RegressionProtected: regProtected,
                LatestClassification: latestCls,
                SourceCommitSha: newest.SourceCommitSha,
                RunId: newest.RunId,
                EvidencePath: newest.EvidencePath,
                TimestampUtc: newest.TimestampUtc,
                RuntimeAssemblySha256: newest.RuntimeAssemblySha256,
                HydRustBinarySha256: newest.HydRustBinarySha256,
                ProvenanceConflict: conflict,
                ProvenanceNotes: notes.Count > 0 ? string.Join(" ", notes) : null));
        }

        int totalDefined = rows.Count;
        int supported = rows.Count(r => r.Supported);
        int unsupported = rows.Count(r => !r.Supported);
        int executedCount = rows.Count(r => r.Executed);
        int injCount = rows.Count(r => r.InjectionEvidence == CoverageEvidenceState.VERIFIED);
        int detCount = rows.Count(r => r.DetectionEvidence == CoverageEvidenceState.VERIFIED);
        int respCount = rows.Count(r => r.ResponseEvidence == CoverageEvidenceState.VERIFIED);
        int safeCount = rows.Count(r => r.SafeHandlingEvidence == CoverageEvidenceState.VERIFIED);
        int recCount = rows.Count(r => r.RecoveryEvidence == CoverageEvidenceState.VERIFIED);
        int missionCount = rows.Count(r => r.MissionCompletionEvidence == CoverageEvidenceState.VERIFIED);
        int naCount = rows.Count(r => r.InjectionEvidence == CoverageEvidenceState.NOT_APPLICABLE);
        int incCount = rows.Count(r => r.ProvenanceConflict ||
                                       r.LatestClassification == "INCONCLUSIVE" ||
                                       r.InjectionEvidence == CoverageEvidenceState.INCONCLUSIVE ||
                                       r.DetectionEvidence == CoverageEvidenceState.INCONCLUSIVE ||
                                       r.ResponseEvidence == CoverageEvidenceState.INCONCLUSIVE ||
                                       r.SafeHandlingEvidence == CoverageEvidenceState.INCONCLUSIVE ||
                                       r.RecoveryEvidence == CoverageEvidenceState.INCONCLUSIVE);
        int regCount = rows.Count(r => r.RegressionProtected);

        double overallPct = totalDefined > 0 ? Math.Round(100.0 * regCount / totalDefined, 2) : 0.0;
        double supportedPct = supported > 0 ? Math.Round(100.0 * regCount / supported, 2) : 0.0;

        return new FaultCoverageMatrixReport(
            GeneratedUtc: DateTime.UtcNow,
            TargetCommitSha: targetCommitSha,
            TotalDefinedRows: totalDefined,
            SupportedRows: supported,
            UnsupportedRows: unsupported,
            ExecutedRows: executedCount,
            InjectionVerifiedRows: injCount,
            DetectionVerifiedRows: detCount,
            ResponseVerifiedRows: respCount,
            SafeHandlingVerifiedRows: safeCount,
            RecoveryVerifiedRows: recCount,
            MissionCompletionVerifiedRows: missionCount,
            NotApplicableEvidenceRows: naCount,
            InconclusiveOrConflictingRows: incCount,
            RegressionProtectedRows: regCount,
            OverallVerifiedCoverageOfAllDefinedPercent: overallPct,
            SupportedVerifiedCoveragePercent: supportedPct,
            Rows: rows);
    }

    private static void CollectObservations(string scenariosRoot, string resultsSearchDir, List<CoverageObservation> output)
    {
        var scById = new Dictionary<string, ScenarioDefinition>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(scenariosRoot))
        {
            foreach (string f in Directory.GetFiles(scenariosRoot, "*.json", SearchOption.AllDirectories)
                         .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var s = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(f, Encoding.UTF8), ResilienceJson.Pretty);
                    if (s is not null && !string.IsNullOrWhiteSpace(s.ScenarioId))
                        scById[s.ScenarioId] = s;
                }
                catch { }
            }
        }

        // 1. Sealed EvidenceManifestV1 files
        foreach (string manifestPath in Directory.GetFiles(resultsSearchDir, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var man = JsonSerializer.Deserialize<EvidenceManifestV1>(File.ReadAllText(manifestPath, Encoding.UTF8), ResilienceJson.Pretty);
                if (man is null || string.IsNullOrWhiteSpace(man.ScenarioId)) continue;
                string rel = Path.GetRelativePath(resultsSearchDir, manifestPath).Replace('\\', '/');
                scById.TryGetValue(man.ScenarioId, out var scDef);
                output.Add(EvaluateManifestObservation(man, rel, scDef));
            }
            catch { }
        }

        // 2. Structured campaign_summary.json files with explicit 6-dimension evidence states
        foreach (string summaryPath in Directory.GetFiles(resultsSearchDir, "*campaign_summary.json", SearchOption.AllDirectories))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Encoding.UTF8));
                var root = doc.RootElement;
                string fallbackSha = root.TryGetProperty("gitCommitSha", out var shaProp) ? (shaProp.GetString() ?? "") : "";
                DateTime fallbackTs = root.TryGetProperty("updatedUtc", out var tsProp) && tsProp.TryGetDateTime(out var dt)
                    ? dt : File.GetLastWriteTimeUtc(summaryPath);
                if (!root.TryGetProperty("runs", out var runsEl) || runsEl.ValueKind != JsonValueKind.Array) continue;

                string rel = Path.GetRelativePath(resultsSearchDir, summaryPath).Replace('\\', '/');
                foreach (var r in runsEl.EnumerateArray())
                {
                    string scId = r.TryGetProperty("scenarioId", out var pSc) ? (pSc.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(scId)) continue;
                    string clsStr = r.TryGetProperty("classification", out var pCls) ? (pCls.GetString() ?? "") : "";
                    if (!Enum.TryParse<TestClassification>(clsStr, true, out var cls)) continue;

                    // Require all 6 explicit independent evidence states (never infer from PASS!)
                    if (!TryGetEvidenceState(r, "injectionEvidence", out var inj) ||
                        !TryGetEvidenceState(r, "detectionEvidence", out var det) ||
                        !TryGetEvidenceState(r, "responseEvidence", out var resp) ||
                        !TryGetEvidenceState(r, "safeHandlingEvidence", out var safe) ||
                        !TryGetEvidenceState(r, "recoveryEvidence", out var rec) ||
                        !TryGetEvidenceState(r, "missionCompletionEvidence", out var mission))
                    {
                        continue;
                    }

                    string sha = r.TryGetProperty("sourceCommitSha", out var pSha) && !string.IsNullOrWhiteSpace(pSha.GetString())
                        ? pSha.GetString()! : fallbackSha;
                    string mode = r.TryGetProperty("executionMode", out var pMode) ? (pMode.GetString() ?? "") : "";
                    string runId = r.TryGetProperty("runId", out var pRun) && !string.IsNullOrWhiteSpace(pRun.GetString())
                        ? pRun.GetString()! : (r.TryGetProperty("entryKey", out var pKey) ? (pKey.GetString() ?? "") : "");
                    string evPath = r.TryGetProperty("evidenceDirectory", out var pEv) && !string.IsNullOrWhiteSpace(pEv.GetString())
                        ? pEv.GetString()! : rel;
                    DateTime ts = r.TryGetProperty("timestampUtc", out var pTs) && pTs.TryGetDateTime(out var rdt) ? rdt : fallbackTs;
                    string? rtSha = r.TryGetProperty("runtimeAssemblySha256", out var pRt) ? pRt.GetString() : null;
                    string? hrSha = r.TryGetProperty("hydRustBinarySha256", out var pHr) ? pHr.GetString() : null;

                    output.Add(new CoverageObservation(scId, sha, mode, runId,
                        EvidenceArchiveWriter.RedactSensitiveText(evPath), ts, cls,
                        inj, det, resp, safe, rec, mission, rtSha, hrSha));
                }
            }
            catch { }
        }

        // 3. Structured regression *_summary.json files with explicit 6-dimension per-version evidence
        foreach (string regPath in Directory.GetFiles(resultsSearchDir, "*_summary.json", SearchOption.AllDirectories))
        {
            if (regPath.EndsWith("campaign_summary.json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(regPath, Encoding.UTF8));
                var root = doc.RootElement;
                if (!root.TryGetProperty("comparisons", out var comps) || comps.ValueKind != JsonValueKind.Array) continue;

                string baseSha = root.TryGetProperty("baselineCommitSha", out var bsp) ? (bsp.GetString() ?? "") : "";
                string candSha = root.TryGetProperty("candidateCommitSha", out var csp) ? (csp.GetString() ?? "") : "";
                DateTime fileTs = root.TryGetProperty("generatedUtc", out var gtp) && gtp.TryGetDateTime(out var gdt)
                    ? gdt : File.GetLastWriteTimeUtc(regPath);
                string rel = Path.GetRelativePath(resultsSearchDir, regPath).Replace('\\', '/');

                foreach (var c in comps.EnumerateArray())
                {
                    string scId = c.TryGetProperty("scenarioId", out var pSc) ? (pSc.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(scId)) continue;
                    string mode = c.TryGetProperty("executionMode", out var pMode) ? (pMode.GetString() ?? "") : "";
                    DateTime ts = c.TryGetProperty("timestampUtc", out var pTs) && pTs.TryGetDateTime(out var cdt) ? cdt : fileTs;

                    if (c.TryGetProperty("baselineEvidence", out var bEv) && bEv.ValueKind == JsonValueKind.Object)
                        TryAddComparisonSideObservation(output, scId, baseSha, mode, rel, ts, bEv);
                    if (c.TryGetProperty("candidateEvidence", out var cEv) && cEv.ValueKind == JsonValueKind.Object)
                        TryAddComparisonSideObservation(output, scId, candSha, mode, rel, ts, cEv);
                }
            }
            catch { }
        }
    }

    private static void TryAddComparisonSideObservation(
        List<CoverageObservation> output,
        string scenarioId,
        string commitSha,
        string executionMode,
        string evidencePath,
        DateTime fallbackTs,
        JsonElement side)
    {
        string clsStr = side.TryGetProperty("classification", out var pCls) ? (pCls.GetString() ?? "") : "";
        if (!Enum.TryParse<TestClassification>(clsStr, true, out var cls)) return;
        if (!TryGetEvidenceState(side, "injectionEvidence", out var inj) ||
            !TryGetEvidenceState(side, "detectionEvidence", out var det) ||
            !TryGetEvidenceState(side, "responseEvidence", out var resp) ||
            !TryGetEvidenceState(side, "safeHandlingEvidence", out var safe) ||
            !TryGetEvidenceState(side, "recoveryEvidence", out var rec) ||
            !TryGetEvidenceState(side, "missionCompletionEvidence", out var mission))
        {
            return;
        }

        string runId = side.TryGetProperty("runId", out var pRun) ? (pRun.GetString() ?? "") : "";
        DateTime ts = side.TryGetProperty("timestampUtc", out var pTs) && pTs.TryGetDateTime(out var dt) ? dt : fallbackTs;
        string? rtSha = side.TryGetProperty("runtimeAssemblySha256", out var pRt) ? pRt.GetString() : null;
        string? hrSha = side.TryGetProperty("hydRustBinarySha256", out var pHr) ? pHr.GetString() : null;

        output.Add(new CoverageObservation(
            ScenarioId: scenarioId,
            SourceCommitSha: commitSha,
            ExecutionMode: executionMode,
            RunId: runId,
            EvidencePath: EvidenceArchiveWriter.RedactSensitiveText(evidencePath),
            TimestampUtc: ts,
            Classification: cls,
            InjectionEvidence: inj,
            DetectionEvidence: det,
            ResponseEvidence: resp,
            SafeHandlingEvidence: safe,
            RecoveryEvidence: rec,
            MissionCompletionEvidence: mission,
            RuntimeAssemblySha256: rtSha,
            HydRustBinarySha256: hrSha));
    }

    private static bool TryGetEvidenceState(JsonElement obj, string propName, out CoverageEvidenceState state)
    {
        state = CoverageEvidenceState.NOT_VERIFIED;
        if (!obj.TryGetProperty(propName, out var el)) return false;
        return Enum.TryParse(el.GetString(), ignoreCase: true, out state);
    }

    public static bool CommitMatches(string? observedSha, string? targetSha)
    {
        if (string.IsNullOrWhiteSpace(observedSha) || string.IsNullOrWhiteSpace(targetSha))
            return false;
        string a = observedSha.Trim();
        string b = targetSha.Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        int minLen = Math.Min(a.Length, b.Length);
        return minLen >= 7 &&
               (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase));
    }

    private static string ShortSha(string sha) => sha.Length > 8 ? sha[..8] : sha;

    public static void WriteOutputs(FaultCoverageMatrixReport report, string outputDir) =>
        WriteReports(outputDir, report);

    public static void WriteReports(string outputDir, FaultCoverageMatrixReport report)
    {
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "fault_coverage_matrix.json"),
            JsonSerializer.Serialize(report, ResilienceJson.Pretty), new UTF8Encoding(false));

        var csv = new StringBuilder();
        csv.AppendLine("vehicle_family,category,domain,fault_type,scenario_id,execution_mode,defined,supported,executed,injection_evidence,detection_evidence,response_evidence,safe_handling_evidence,recovery_evidence,mission_completion_evidence,regression_protected,latest_classification,source_commit_sha,run_id,evidence_path,timestamp_utc,runtime_assembly_sha256,hydrust_binary_sha256,provenance_conflict,provenance_notes");
        foreach (var r in report.Rows)
        {
            string notesEsc = (r.ProvenanceNotes ?? string.Empty).Replace("\"", "\"\"");
            if (notesEsc.Contains(',') || notesEsc.Contains('"')) notesEsc = $"\"{notesEsc}\"";
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.VehicleFamily},{r.Category},{r.Domain},{r.FaultType},{r.ScenarioId},{r.ExecutionMode},{r.Defined},{r.Supported},{r.Executed},{r.InjectionEvidence},{r.DetectionEvidence},{r.ResponseEvidence},{r.SafeHandlingEvidence},{r.RecoveryEvidence},{r.MissionCompletionEvidence},{r.RegressionProtected},{r.LatestClassification},{r.SourceCommitSha ?? ""},{r.RunId ?? ""},{r.EvidencePath ?? ""},{r.TimestampUtc?.ToString("O") ?? ""},{r.RuntimeAssemblySha256 ?? ""},{r.HydRustBinarySha256 ?? ""},{r.ProvenanceConflict},{notesEsc}"));
        }
        File.WriteAllText(Path.Combine(outputDir, "fault_coverage_matrix.csv"), csv.ToString(), new UTF8Encoding(false));
    }

    private static string MapCategory(ScenarioDefinition sc, string domain)
    {
        if (sc.Tags.Contains("lifecycle", StringComparer.OrdinalIgnoreCase) || domain == "baseline")
            return "RuntimeLifecycle";
        if (domain.Contains("sensor", StringComparison.OrdinalIgnoreCase))
            return "Sensor";
        if (domain.Contains("actuator", StringComparison.OrdinalIgnoreCase))
            return "Actuator";
        if (domain.Contains("process_link", StringComparison.OrdinalIgnoreCase))
            return "Communication";
        if (domain.Contains("energy", StringComparison.OrdinalIgnoreCase))
            return "Energy";
        if (domain.Contains("environment", StringComparison.OrdinalIgnoreCase))
            return "Environment";
        return "RuntimeLifecycle";
    }
}
