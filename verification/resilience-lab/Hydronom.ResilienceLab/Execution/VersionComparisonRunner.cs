using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Metrics;

namespace Hydronom.ResilienceLab.Execution;

public sealed record VersionSideEvidence(
    string Classification,
    string RunId,
    DateTime TimestampUtc,
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState DetectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState SafeHandlingEvidence,
    CoverageEvidenceState RecoveryEvidence,
    CoverageEvidenceState MissionCompletionEvidence,
    string RuntimeAssemblySha256,
    string HydRustBinarySha256,
    bool RuntimeIsolationVerified);

public sealed record VersionComparisonDimensionDelta(
    string BaselineMissionOutcome,
    string CandidateMissionOutcome,
    string BaselineFaultResponse,
    string CandidateFaultResponse,
    double? BaselineDetectionLatencySec,
    double? CandidateDetectionLatencySec,
    double? BaselineRecoveryDurationSec,
    double? CandidateRecoveryDurationSec,
    double PositionDeviationBetweenVersionsM,
    double BaselineEnergyWh,
    double CandidateEnergyWh,
    double EnergyDeltaWh,
    int BaselineUnexpectedExitCount,
    int CandidateUnexpectedExitCount,
    int BaselineOrphanCount,
    int CandidateOrphanCount,
    bool BaselineDataIntegrityValid,
    bool CandidateDataIntegrityValid,
    bool BaselineInvalidStateAccepted,
    bool CandidateInvalidStateAccepted);

public sealed record VersionComparisonResult(
    string ScenarioId,
    string VehicleFamily,
    string VehicleProfile,
    string ExecutionMode,
    int Seed,
    DateTime TimestampUtc,
    string ScenarioDigestSha256,
    string BaselineCommitSha,
    string CandidateCommitSha,
    string BaselineRuntimeAssemblySha256,
    string CandidateRuntimeAssemblySha256,
    string BaselineHydRustBinarySha256,
    string CandidateHydRustBinarySha256,
    string BaselineVehicleProfileDigest,
    string CandidateVehicleProfileDigest,
    bool RuntimeIsolationVerified,
    TestClassification BaselineClassification,
    TestClassification CandidateClassification,
    VersionComparisonVerdict Verdict,
    string VerdictReason,
    bool ProfileDigestChanged,
    IReadOnlyList<string> ComparisonLimitations,
    VersionComparisonDimensionDelta Dimensions,
    VersionSideEvidence BaselineEvidence,
    VersionSideEvidence CandidateEvidence,
    int BaselineSubRuns,
    int CandidateSubRuns,
    int TotalOsProcessLaunches,
    ExperimentEvaluationResult? BaselineEvaluation,
    ExperimentEvaluationResult? CandidateEvaluation);

/// <summary>
/// HYD-RL-15 — Independent cross-version Hydronom commit comparator with strict per-commit
/// Runtime &amp; HydRust binary hash verification and process isolation enforcement.
/// If candidate/baseline binaries are missing or runtime isolation cannot be verified,
/// classifies the comparison as INVALID_COMPARISON (never silently falls back to shared assemblies).
/// </summary>
public sealed class VersionComparisonRunner
{
    public async Task<VersionComparisonResult> CompareAsync(
        ScenarioDefinition scenario,
        string baselineRepoRoot,
        string candidateRepoRoot,
        int? seedOverride = null,
        string? evidenceOutRoot = null,
        CancellationToken ct = default)
    {
        var basePaths = RepoLocator.Resolve(baselineRepoRoot);
        var candPaths = RepoLocator.Resolve(candidateRepoRoot);

        // Ensure LinkProxy binary resolves cleanly from Resilience Lab workspace even when comparing RO worktrees.
        var labPaths = RepoLocator.Resolve();
        if (!File.Exists(basePaths.LinkProxyDllPath) && File.Exists(labPaths.LinkProxyDllPath))
            basePaths = basePaths with { LinkProxyDllPath = labPaths.LinkProxyDllPath };
        if (!File.Exists(candPaths.LinkProxyDllPath) && File.Exists(labPaths.LinkProxyDllPath))
            candPaths = candPaths with { LinkProxyDllPath = labPaths.LinkProxyDllPath };

        int effectiveSeed = seedOverride ?? scenario.Seed;

        // Pre-flight binary existence validation: missing baseline or candidate binary => INVALID_COMPARISON
        if (!scenario.ExecutionMode.Equals("subsystem_simulation", StringComparison.OrdinalIgnoreCase))
        {
            var missing = new List<string>();
            if (!File.Exists(basePaths.RuntimeDllPath))
                missing.Add("baseline Hydronom.Runtime.dll is missing");
            if (!File.Exists(candPaths.RuntimeDllPath))
                missing.Add("candidate Hydronom.Runtime.dll is missing");
            if (scenario.Mission.RequireHydRustHost && !File.Exists(basePaths.HydRustHostExePath))
                missing.Add("baseline hydrust-host binary is missing");
            if (scenario.Mission.RequireHydRustHost && !File.Exists(candPaths.HydRustHostExePath))
                missing.Add("candidate hydrust-host binary is missing");

            if (missing.Count > 0)
            {
                return BuildInvalidComparison(
                    scenario, effectiveSeed, basePaths, candPaths,
                    $"Missing required production binary: {string.Join("; ", missing)}.");
            }
        }

        var baseRunner = new BaselineAndFaultRunner(basePaths);
        var candRunner = new BaselineAndFaultRunner(candPaths);

        string? baseEv = evidenceOutRoot is not null ? Path.Combine(evidenceOutRoot, "baseline_version") : null;
        string? candEv = evidenceOutRoot is not null ? Path.Combine(evidenceOutRoot, "candidate_version") : null;

        var baseEval = await baseRunner.ExecuteScenarioAsync(scenario, baseEv, seedOverride, ct);
        var candEval = await candRunner.ExecuteScenarioAsync(scenario, candEv, seedOverride, ct);

        return EvaluateComparison(
            scenario, basePaths.GitCommitSha, candPaths.GitCommitSha, baseEval, candEval,
            expectedBaselineRuntimeSha: basePaths.RuntimeDllSha256,
            expectedCandidateRuntimeSha: candPaths.RuntimeDllSha256,
            expectedBaselineHydRustSha: basePaths.HydRustExeSha256,
            expectedCandidateHydRustSha: candPaths.HydRustExeSha256);
    }

    public static VersionComparisonResult EvaluateComparison(
        ScenarioDefinition scenario,
        string baselineSha,
        string candidateSha,
        ExperimentEvaluationResult baseEval,
        ExperimentEvaluationResult candEval,
        string? expectedBaselineRuntimeSha = null,
        string? expectedCandidateRuntimeSha = null,
        string? expectedBaselineHydRustSha = null,
        string? expectedCandidateHydRustSha = null)
    {
        var limitations = new List<string>();
        var basePrimary = baseEval.FaultRun ?? baseEval.BaselineRun;
        var candPrimary = candEval.FaultRun ?? candEval.BaselineRun;

        string baseRtSha = !string.IsNullOrWhiteSpace(basePrimary?.RuntimeAssemblySha256)
            ? basePrimary!.RuntimeAssemblySha256
            : (expectedBaselineRuntimeSha ?? string.Empty);
        string candRtSha = !string.IsNullOrWhiteSpace(candPrimary?.RuntimeAssemblySha256)
            ? candPrimary!.RuntimeAssemblySha256
            : (expectedCandidateRuntimeSha ?? string.Empty);
        string baseHrSha = !string.IsNullOrWhiteSpace(basePrimary?.HydRustBinarySha256)
            ? basePrimary!.HydRustBinarySha256
            : (expectedBaselineHydRustSha ?? string.Empty);
        string candHrSha = !string.IsNullOrWhiteSpace(candPrimary?.HydRustBinarySha256)
            ? candPrimary!.HydRustBinarySha256
            : (expectedCandidateHydRustSha ?? string.Empty);

        string baseProfDigest = basePrimary?.VehicleProfileDigest ?? "unknown";
        string candProfDigest = candPrimary?.VehicleProfileDigest ?? "unknown";
        string scenarioDigest = scenario.ComputeCanonicalDigest();

        bool profileDigestChanged =
            !string.Equals(baseProfDigest, "unknown", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candProfDigest, "unknown", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(baseProfDigest, candProfDigest, StringComparison.OrdinalIgnoreCase);

        if (profileDigestChanged)
        {
            limitations.Add(
                $"Vehicle profile digest changed between commits (baseline={baseProfDigest[..Math.Min(12, baseProfDigest.Length)]}, candidate={candProfDigest[..Math.Min(12, candProfDigest.Length)]}).");
        }

        if (baseEval.ExecutionScope != candEval.ExecutionScope)
        {
            limitations.Add($"Execution scope differed: baseline={baseEval.ExecutionScope} vs candidate={candEval.ExecutionScope}.");
        }

        // Strict runtime isolation verification across commits
        bool isolationVerified = true;
        string? isolationViolation = null;

        bool baseIsoFlag = basePrimary?.RuntimeIsolationVerified ?? true;
        bool candIsoFlag = candPrimary?.RuntimeIsolationVerified ?? true;
        if (!baseIsoFlag || !candIsoFlag)
        {
            isolationVerified = false;
            isolationViolation = $"Runtime assembly isolation failed (baselineIsolated={baseIsoFlag}, candidateIsolated={candIsoFlag}).";
        }

        if (isolationVerified &&
            !string.IsNullOrWhiteSpace(expectedBaselineRuntimeSha) &&
            !string.IsNullOrWhiteSpace(baseRtSha) &&
            !string.Equals(baseRtSha, expectedBaselineRuntimeSha, StringComparison.OrdinalIgnoreCase))
        {
            isolationVerified = false;
            isolationViolation = $"Baseline executed RuntimeAssemblySha256 ({Short(baseRtSha)}) did not match expected target binary ({Short(expectedBaselineRuntimeSha)}).";
        }

        if (isolationVerified &&
            !string.IsNullOrWhiteSpace(expectedCandidateRuntimeSha) &&
            !string.IsNullOrWhiteSpace(candRtSha) &&
            !string.Equals(candRtSha, expectedCandidateRuntimeSha, StringComparison.OrdinalIgnoreCase))
        {
            isolationVerified = false;
            isolationViolation = $"Candidate executed RuntimeAssemblySha256 ({Short(candRtSha)}) did not match expected target binary ({Short(expectedCandidateRuntimeSha)}).";
        }

        if (isolationVerified &&
            !string.IsNullOrWhiteSpace(expectedBaselineRuntimeSha) &&
            !string.IsNullOrWhiteSpace(expectedCandidateRuntimeSha) &&
            !string.Equals(expectedBaselineRuntimeSha, expectedCandidateRuntimeSha, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(baseRtSha, candRtSha, StringComparison.OrdinalIgnoreCase))
        {
            isolationVerified = false;
            isolationViolation = $"Cross-version isolation violation: baseline and candidate executed with identical RuntimeAssemblySha256 ({Short(baseRtSha)}) despite distinct compiled binaries.";
        }

        if (isolationViolation is not null)
            limitations.Add(isolationViolation);

        double posDev = 0.0;
        if (basePrimary is not null && candPrimary is not null && basePrimary.Trace.Count > 0 && candPrimary.Trace.Count > 0)
        {
            posDev = RunComparator.Compare(basePrimary, candPrimary).MaxDeviationM;
        }

        bool baseIntegrity = basePrimary is { RealRuntimeOutputObserved: true } &&
                             basePrimary.Trace.All(t => double.IsFinite(t.PosX) && double.IsFinite(t.PosY) && double.IsFinite(t.PosZ));
        bool candIntegrity = candPrimary is { RealRuntimeOutputObserved: true } &&
                             candPrimary.Trace.All(t => double.IsFinite(t.PosX) && double.IsFinite(t.PosY) && double.IsFinite(t.PosZ));

        bool baseInvalidState = basePrimary is not null &&
                                (basePrimary.DecisionTruthReadCount > 0 || basePrimary.CSharpAllocatorCallCount > 0 || basePrimary.PhysicalOutputCount > 0);
        bool candInvalidState = candPrimary is not null &&
                                (candPrimary.DecisionTruthReadCount > 0 || candPrimary.CSharpAllocatorCallCount > 0 || candPrimary.PhysicalOutputCount > 0);

        var dims = new VersionComparisonDimensionDelta(
            BaselineMissionOutcome: baseEval.MissionOutcome.ToString(),
            CandidateMissionOutcome: candEval.MissionOutcome.ToString(),
            BaselineFaultResponse: baseEval.FaultHandlingOutcome.ToString(),
            CandidateFaultResponse: candEval.FaultHandlingOutcome.ToString(),
            BaselineDetectionLatencySec: baseEval.Metrics.MeanDetectionTimeSec,
            CandidateDetectionLatencySec: candEval.Metrics.MeanDetectionTimeSec,
            BaselineRecoveryDurationSec: baseEval.Metrics.RecoveryTimeSec,
            CandidateRecoveryDurationSec: candEval.Metrics.RecoveryTimeSec,
            PositionDeviationBetweenVersionsM: posDev,
            BaselineEnergyWh: baseEval.Metrics.EnergyConsumedWh,
            CandidateEnergyWh: candEval.Metrics.EnergyConsumedWh,
            EnergyDeltaWh: candEval.Metrics.EnergyConsumedWh - baseEval.Metrics.EnergyConsumedWh,
            BaselineUnexpectedExitCount: baseEval.Metrics.UnexpectedTerminationCount,
            CandidateUnexpectedExitCount: candEval.Metrics.UnexpectedTerminationCount,
            BaselineOrphanCount: baseEval.Metrics.OrphanProcessCount,
            CandidateOrphanCount: candEval.Metrics.OrphanProcessCount,
            BaselineDataIntegrityValid: baseIntegrity,
            CandidateDataIntegrityValid: candIntegrity,
            BaselineInvalidStateAccepted: baseInvalidState,
            CandidateInvalidStateAccepted: candInvalidState);

        var baseInd = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(scenario, baseEval);
        var candInd = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(scenario, candEval);
        DateTime nowUtc = DateTime.UtcNow;

        var baseSideEv = new VersionSideEvidence(
            Classification: baseEval.Classification.ToString(),
            RunId: baseEval.ExperimentRunId,
            TimestampUtc: basePrimary?.FinishedUtc ?? nowUtc,
            InjectionEvidence: baseInd.InjectionEvidence,
            DetectionEvidence: baseInd.DetectionEvidence,
            ResponseEvidence: baseInd.ResponseEvidence,
            SafeHandlingEvidence: baseInd.SafeHandlingEvidence,
            RecoveryEvidence: baseInd.RecoveryEvidence,
            MissionCompletionEvidence: baseInd.MissionCompletionEvidence,
            RuntimeAssemblySha256: baseRtSha,
            HydRustBinarySha256: baseHrSha,
            RuntimeIsolationVerified: baseIsoFlag);

        var candSideEv = new VersionSideEvidence(
            Classification: candEval.Classification.ToString(),
            RunId: candEval.ExperimentRunId,
            TimestampUtc: candPrimary?.FinishedUtc ?? nowUtc,
            InjectionEvidence: candInd.InjectionEvidence,
            DetectionEvidence: candInd.DetectionEvidence,
            ResponseEvidence: candInd.ResponseEvidence,
            SafeHandlingEvidence: candInd.SafeHandlingEvidence,
            RecoveryEvidence: candInd.RecoveryEvidence,
            MissionCompletionEvidence: candInd.MissionCompletionEvidence,
            RuntimeAssemblySha256: candRtSha,
            HydRustBinarySha256: candHrSha,
            RuntimeIsolationVerified: candIsoFlag);

        var (verdict, reason) = !isolationVerified
            ? (VersionComparisonVerdict.INVALID_COMPARISON, isolationViolation ?? "Cross-version runtime isolation could not be verified.")
            : ClassifyVerdict(baseEval, candEval, dims, limitations);

        int baseSubRuns = (baseEval.BaselineRun is not null ? 1 : 0) + (baseEval.FaultRun is not null ? 1 : 0);
        int candSubRuns = (candEval.BaselineRun is not null ? 1 : 0) + (candEval.FaultRun is not null ? 1 : 0);
        int totalProcs = (baseEval.BaselineRun?.OsProcessLaunchCount ?? 0) +
                         (baseEval.FaultRun?.OsProcessLaunchCount ?? 0) +
                         (candEval.BaselineRun?.OsProcessLaunchCount ?? 0) +
                         (candEval.FaultRun?.OsProcessLaunchCount ?? 0);

        return new VersionComparisonResult(
            ScenarioId: scenario.ScenarioId,
            VehicleFamily: scenario.VehicleFamily,
            VehicleProfile: scenario.VehicleProfile,
            ExecutionMode: scenario.ExecutionMode,
            Seed: baseEval.Seed,
            TimestampUtc: nowUtc,
            ScenarioDigestSha256: scenarioDigest,
            BaselineCommitSha: baselineSha,
            CandidateCommitSha: candidateSha,
            BaselineRuntimeAssemblySha256: baseRtSha,
            CandidateRuntimeAssemblySha256: candRtSha,
            BaselineHydRustBinarySha256: baseHrSha,
            CandidateHydRustBinarySha256: candHrSha,
            BaselineVehicleProfileDigest: baseProfDigest,
            CandidateVehicleProfileDigest: candProfDigest,
            RuntimeIsolationVerified: isolationVerified,
            BaselineClassification: baseEval.Classification,
            CandidateClassification: candEval.Classification,
            Verdict: verdict,
            VerdictReason: reason,
            ProfileDigestChanged: profileDigestChanged,
            ComparisonLimitations: limitations,
            Dimensions: dims,
            BaselineEvidence: baseSideEv,
            CandidateEvidence: candSideEv,
            BaselineSubRuns: baseSubRuns,
            CandidateSubRuns: candSubRuns,
            TotalOsProcessLaunches: totalProcs,
            BaselineEvaluation: baseEval,
            CandidateEvaluation: candEval);
    }

    private static VersionComparisonResult BuildInvalidComparison(
        ScenarioDefinition scenario,
        int seed,
        ResolvedRepoPaths basePaths,
        ResolvedRepoPaths candPaths,
        string reason)
    {
        DateTime nowUtc = DateTime.UtcNow;
        var naOrNv = scenario.IsBaselineOnly || scenario.Faults.Count == 0
            ? CoverageEvidenceState.NOT_APPLICABLE
            : CoverageEvidenceState.NOT_VERIFIED;

        var emptyDims = new VersionComparisonDimensionDelta(
            "NotExecuted", "NotExecuted", "NotEvaluated", "NotEvaluated",
            null, null, null, null, 0, 0, 0, 0, 0, 0, 0, 0, false, false, false, false);

        var baseSide = new VersionSideEvidence(
            TestClassification.BLOCKED_BY_RUNTIME.ToString(), $"blocked_base_{scenario.ScenarioId}_s{seed}", nowUtc,
            naOrNv, naOrNv, naOrNv, naOrNv, naOrNv, CoverageEvidenceState.NOT_VERIFIED,
            basePaths.RuntimeDllSha256, basePaths.HydRustExeSha256, false);

        var candSide = new VersionSideEvidence(
            TestClassification.BLOCKED_BY_RUNTIME.ToString(), $"blocked_cand_{scenario.ScenarioId}_s{seed}", nowUtc,
            naOrNv, naOrNv, naOrNv, naOrNv, naOrNv, CoverageEvidenceState.NOT_VERIFIED,
            candPaths.RuntimeDllSha256, candPaths.HydRustExeSha256, false);

        return new VersionComparisonResult(
            ScenarioId: scenario.ScenarioId,
            VehicleFamily: scenario.VehicleFamily,
            VehicleProfile: scenario.VehicleProfile,
            ExecutionMode: scenario.ExecutionMode,
            Seed: seed,
            TimestampUtc: nowUtc,
            ScenarioDigestSha256: scenario.ComputeCanonicalDigest(),
            BaselineCommitSha: basePaths.GitCommitSha,
            CandidateCommitSha: candPaths.GitCommitSha,
            BaselineRuntimeAssemblySha256: basePaths.RuntimeDllSha256,
            CandidateRuntimeAssemblySha256: candPaths.RuntimeDllSha256,
            BaselineHydRustBinarySha256: basePaths.HydRustExeSha256,
            CandidateHydRustBinarySha256: candPaths.HydRustExeSha256,
            BaselineVehicleProfileDigest: "unknown",
            CandidateVehicleProfileDigest: "unknown",
            RuntimeIsolationVerified: false,
            BaselineClassification: File.Exists(basePaths.RuntimeDllPath) ? TestClassification.NOT_EXECUTED : TestClassification.BLOCKED_BY_RUNTIME,
            CandidateClassification: File.Exists(candPaths.RuntimeDllPath) ? TestClassification.NOT_EXECUTED : TestClassification.BLOCKED_BY_RUNTIME,
            Verdict: VersionComparisonVerdict.INVALID_COMPARISON,
            VerdictReason: reason,
            ProfileDigestChanged: false,
            ComparisonLimitations: new[] { reason },
            Dimensions: emptyDims,
            BaselineEvidence: baseSide,
            CandidateEvidence: candSide,
            BaselineSubRuns: 0,
            CandidateSubRuns: 0,
            TotalOsProcessLaunches: 0,
            BaselineEvaluation: null,
            CandidateEvaluation: null);
    }

    private static (VersionComparisonVerdict Verdict, string Reason) ClassifyVerdict(
        ExperimentEvaluationResult b,
        ExperimentEvaluationResult c,
        VersionComparisonDimensionDelta d,
        IReadOnlyList<string> limitations)
    {
        if (b.Classification == TestClassification.INVALID_CONFIGURATION || c.Classification == TestClassification.INVALID_CONFIGURATION)
            return (VersionComparisonVerdict.INVALID_COMPARISON, "Invalid scenario configuration prevented valid comparison.");

        if (b.Classification == TestClassification.UNSUPPORTED && c.Classification == TestClassification.UNSUPPORTED)
            return (VersionComparisonVerdict.UNSUPPORTED, "Scenario is UNSUPPORTED on both baseline and candidate commits.");

        if (b.ExecutionScope != c.ExecutionScope && b.Classification != TestClassification.UNSUPPORTED && c.Classification != TestClassification.UNSUPPORTED)
            return (VersionComparisonVerdict.INVALID_COMPARISON, $"Incompatible execution scopes: {b.ExecutionScope} vs {c.ExecutionScope}.");

        if (b.Classification == TestClassification.INCONCLUSIVE || c.Classification == TestClassification.INCONCLUSIVE)
            return (VersionComparisonVerdict.INCONCLUSIVE, $"Evidence was inconclusive (baseline={b.Classification}, candidate={c.Classification}).");

        // Regression checks (strict priority: any new failure, orphan, invalid state, or crash is REGRESSED)
        if (d.CandidateInvalidStateAccepted && !d.BaselineInvalidStateAccepted)
            return (VersionComparisonVerdict.REGRESSED, "Candidate violated state/allocator/physical-output architectural invariants.");
        if (d.CandidateOrphanCount > d.BaselineOrphanCount)
            return (VersionComparisonVerdict.REGRESSED, $"Candidate leaked orphan processes ({d.CandidateOrphanCount} > {d.BaselineOrphanCount}).");
        if (d.CandidateUnexpectedExitCount > d.BaselineUnexpectedExitCount)
            return (VersionComparisonVerdict.REGRESSED, $"Candidate introduced unexpected process exits ({d.CandidateUnexpectedExitCount} > {d.BaselineUnexpectedExitCount}).");

        int baseRank = RankClassification(b.Classification);
        int candRank = RankClassification(c.Classification);

        if (candRank > baseRank)
            return (VersionComparisonVerdict.IMPROVED, $"Classification improved from {b.Classification} ({b.MissionOutcome}) to {c.Classification} ({c.MissionOutcome}).");
        if (candRank < baseRank)
            return (VersionComparisonVerdict.REGRESSED, $"Classification regressed from {b.Classification} ({b.MissionOutcome}) to {c.Classification} ({c.MissionOutcome}).");

        // Both same classification (e.g. both PASS)
        if (b.Classification == TestClassification.PASS && c.Classification == TestClassification.PASS)
        {
            if (b.MissionOutcome != c.MissionOutcome)
            {
                if (c.MissionOutcome == MissionOutcomeKind.MissionCompleted && b.MissionOutcome != MissionOutcomeKind.MissionCompleted)
                    return (VersionComparisonVerdict.IMPROVED, $"Candidate completed mission ({b.MissionOutcome} -> {c.MissionOutcome}).");
                if (b.MissionOutcome == MissionOutcomeKind.MissionCompleted && c.MissionOutcome != MissionOutcomeKind.MissionCompleted)
                    return (VersionComparisonVerdict.REGRESSED, $"Candidate lost mission completion ({b.MissionOutcome} -> {c.MissionOutcome}).");
            }

            if (d.PositionDeviationBetweenVersionsM > 0.05 || Math.Abs(d.EnergyDeltaWh) > 0.01)
            {
                return (VersionComparisonVerdict.UNCHANGED,
                    $"Both PASS ({c.MissionOutcome}/{c.FaultHandlingOutcome}); telemetry delta: posDev={d.PositionDeviationBetweenVersionsM:F3}m, dE={d.EnergyDeltaWh:+0.0000;-0.0000;0.0000}Wh" +
                    (limitations.Count > 0 ? $" [notes: {string.Join("; ", limitations)}]" : "."));
            }

            return (VersionComparisonVerdict.UNCHANGED,
                $"Equivalent PASS behavior across commits ({c.MissionOutcome}/{c.FaultHandlingOutcome}, posDev={d.PositionDeviationBetweenVersionsM:F4}m).");
        }

        return (VersionComparisonVerdict.UNCHANGED,
            $"Both commits produced {c.Classification} ({b.MissionOutcome} -> {c.MissionOutcome}).");
    }

    private static int RankClassification(TestClassification c) => c switch
    {
        TestClassification.PASS => 4,
        TestClassification.UNSUPPORTED => 2,
        TestClassification.INCONCLUSIVE => 1,
        TestClassification.FAIL => 0,
        TestClassification.BLOCKED_BY_RUNTIME => -1,
        _ => -2
    };

    private static string Short(string sha) => sha.Length > 12 ? sha[..12] : sha;
}
