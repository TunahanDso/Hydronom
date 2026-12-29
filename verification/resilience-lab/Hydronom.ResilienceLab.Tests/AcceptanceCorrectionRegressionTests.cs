using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// Package 02 Independent Acceptance Corrections — Negative &amp; Provenance Regression Suite.
/// Covers all 7 required negative regression cases plus live isolated per-commit Runtime assembly verification:
/// 1. PASS with missing injection evidence
/// 2. PASS with missing recovery evidence
/// 3. Baseline scenario without fault (NOT_APPLICABLE)
/// 4. Different Runtime assembly isolation verification (unit negative + real 2-commit live worker check)
/// 5. Stale evidence selection (older PASS never masks newer FAIL)
/// 6. Conflicting evidence (simultaneous disagreement + foreign commit provenance isolation)
/// 7. Missing candidate binary -> INVALID_COMPARISON
/// </summary>
public sealed class AcceptanceCorrectionRegressionTests
{
    private readonly ITestOutputHelper _output;

    public AcceptanceCorrectionRegressionTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Negative01_PassWithMissingInjectionEvidence_MustNotVerifyInjectionOrProtectRegression()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string commit = "2a4a3af44042b144d9d5f402310e2580e47f3454";

        // Manifest claims PASS + RecoveryEvidenceObserved=true, but IndependentApplicationProof=false!
        var manifest = MakeSyntheticManifest(
            scenarioId: "mavera_pilot_02_gps_loss",
            commitSha: commit,
            classification: TestClassification.PASS,
            handling: FaultHandlingOutcomeKind.SafeFailClosed,
            recoveryObserved: true,
            proofs: new[]
            {
                new FaultInjectionProof(
                    FaultId: "gps_static_loss",
                    Domain: "sensor_gps",
                    FaultType: "static_loss",
                    FaultRequested: true,
                    RequestedEvidence: "requested",
                    FaultApplied: true,
                    AppliedEvidence: "config-only (unverified)",
                    SystemResponseObserved: true,
                    ResponseEvidence: "observed",
                    IndependentApplicationProof: false, // MISSING independent injection proof!
                    ReasonMatched: true)
            });

        var obs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(manifest, "synthetic/manifest.json");
        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { obs });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_02_gps_loss");

        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, row.InjectionEvidence);
        Assert.False(row.InjectionVerified);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.RecoveryEvidence);
        Assert.False(row.RegressionProtected);

        // Also verify PASS with empty FaultProofs on a fault scenario yields NOT_VERIFIED
        var noProofManifest = manifest with { FaultProofs = Array.Empty<FaultInjectionProof>() };
        var noProofObs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(noProofManifest, "synthetic/no_proof.json");
        var report2 = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { noProofObs });
        var row2 = Assert.Single(report2.Rows, r => r.ScenarioId == "mavera_pilot_02_gps_loss");

        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, row2.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, row2.ResponseEvidence);
        Assert.False(row2.RegressionProtected);
    }

    [Fact]
    public void Negative02_PassWithMissingRecoveryEvidence_MustNotVerifyRecoveryOrProtectRegression()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string commit = "2a4a3af44042b144d9d5f402310e2580e47f3454";

        // Manifest claims PASS with valid injection & response proofs, BUT RecoveryEvidenceObserved=false!
        var manifest = MakeSyntheticManifest(
            scenarioId: "mavera_pilot_06_cross_current",
            commitSha: commit,
            classification: TestClassification.PASS,
            handling: FaultHandlingOutcomeKind.Recovered,
            recoveryObserved: false, // MISSING independent recovery evidence!
            proofs: new[]
            {
                new FaultInjectionProof(
                    FaultId: "cross_current",
                    Domain: "environment",
                    FaultType: "cross_current",
                    FaultRequested: true,
                    RequestedEvidence: "requested",
                    FaultApplied: true,
                    AppliedEvidence: "telemetry confirmed",
                    SystemResponseObserved: true,
                    ResponseEvidence: "observed",
                    IndependentApplicationProof: true,
                    ReasonMatched: true)
            });

        var obs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(manifest, "synthetic/missing_recovery.json");
        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { obs });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_06_cross_current");

        Assert.Equal(CoverageEvidenceState.VERIFIED, row.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, row.RecoveryEvidence);
        Assert.False(row.RecoveryVerified);
        Assert.False(row.RegressionProtected);
    }

    [Fact]
    public void Negative03_BaselineWithoutFault_MarksInjectionResponseAndRecoveryAsNotApplicable()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string commit = "2a4a3af44042b144d9d5f402310e2580e47f3454";

        var manifest = MakeSyntheticManifest(
            scenarioId: "mavera_pilot_01_normal",
            commitSha: commit,
            classification: TestClassification.PASS,
            handling: FaultHandlingOutcomeKind.NotApplicable,
            recoveryObserved: false,
            proofs: Array.Empty<FaultInjectionProof>());

        var obs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(manifest, "synthetic/baseline.json");
        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { obs });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_01_normal");

        Assert.True(row.Executed);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.RecoveryEvidence);
        Assert.True(row.RegressionProtected);
        Assert.Equal(commit, row.SourceCommitSha);
    }

    [Fact]
    public void Negative04a_SharedRuntimeAssemblyAcrossDistinctCommits_MustReturnInvalidComparison()
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "mavera_pilot_03_delayed_sensor",
            Title = "Delayed GPS Runtime Isolation Unit Check",
            ExecutionMode = "runtime_host_hydrust",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Seed = 1337
        };

        const string sharedAsmSha = "8c131dc9f486b0fd23c80a0384676d707edd2f72080537f5cca119d4d4ae9a38";
        const string distinctCandExpectedSha = "7acea05fdda6f0bbd03b3cc6b2d9bc704327b7cc8eff9165a6860a56b6e98d5b";

        var baseEval = MakeSyntheticEval(sc, "503438b6", sharedAsmSha, "hr_base_sha", isolated: true);
        var candEvalWrongShared = MakeSyntheticEval(sc, "2a4a3af4", sharedAsmSha, "hr_cand_sha", isolated: true);

        var cmp = VersionComparisonRunner.EvaluateComparison(
            sc, "503438b6", "2a4a3af4", baseEval, candEvalWrongShared,
            expectedBaselineRuntimeSha: sharedAsmSha,
            expectedCandidateRuntimeSha: distinctCandExpectedSha,
            expectedBaselineHydRustSha: "hr_base_sha",
            expectedCandidateHydRustSha: "hr_cand_sha");

        Assert.False(cmp.RuntimeIsolationVerified);
        Assert.Equal(VersionComparisonVerdict.INVALID_COMPARISON, cmp.Verdict);
        Assert.Contains("did not match", cmp.VerdictReason, StringComparison.OrdinalIgnoreCase);

        // Positive contrast: when candidate executes with its own distinct assembly hash -> UNCHANGED & isolated!
        var candEvalIsolated = MakeSyntheticEval(sc, "2a4a3af4", distinctCandExpectedSha, "hr_cand_sha", isolated: true);
        var cmpOk = VersionComparisonRunner.EvaluateComparison(
            sc, "503438b6", "2a4a3af4", baseEval, candEvalIsolated,
            expectedBaselineRuntimeSha: sharedAsmSha,
            expectedCandidateRuntimeSha: distinctCandExpectedSha,
            expectedBaselineHydRustSha: "hr_base_sha",
            expectedCandidateHydRustSha: "hr_cand_sha");

        Assert.True(cmpOk.RuntimeIsolationVerified);
        Assert.Equal(VersionComparisonVerdict.UNCHANGED, cmpOk.Verdict);
        Assert.NotEqual(cmpOk.BaselineRuntimeAssemblySha256, cmpOk.CandidateRuntimeAssemblySha256);
    }

    [Fact]
    public async Task Negative04b_LiveIsolatedRuntimeWorker_ExecutesDistinctRuntimeAssembliesAcrossCommits()
    {
        var basePaths = RepoLocator.Resolve();
        string candWorktree = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Hydronom-Autonomy-Integration-2a4a3af4-RO");

        if (!Directory.Exists(candWorktree))
        {
            _output.WriteLine("[SKIP-ENV] Pinned 2a4a3af4 worktree not present on this machine.");
            return;
        }

        string scFile = Path.Combine(basePaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_delayed_sensor.json");
        var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scFile, Encoding.UTF8), ResilienceJson.Pretty)!;

        var runner = new VersionComparisonRunner();
        var cmp = await runner.CompareAsync(sc, basePaths.RepoRoot, candWorktree, seedOverride: 1337);

        _output.WriteLine($"[ISOLATED-WORKER] verdict={cmp.Verdict}, iso={cmp.RuntimeIsolationVerified}, baseRt={cmp.BaselineRuntimeAssemblySha256[..12]}, candRt={cmp.CandidateRuntimeAssemblySha256[..12]}, baseHr={cmp.BaselineHydRustBinarySha256[..12]}, candHr={cmp.CandidateHydRustBinarySha256[..12]}");

        Assert.True(cmp.RuntimeIsolationVerified, cmp.VerdictReason);
        Assert.NotEqual(cmp.BaselineRuntimeAssemblySha256, cmp.CandidateRuntimeAssemblySha256);
        Assert.NotEqual(cmp.BaselineHydRustBinarySha256, cmp.CandidateHydRustBinarySha256);
        Assert.NotEqual(VersionComparisonVerdict.INVALID_COMPARISON, cmp.Verdict);
        Assert.Equal(TestClassification.PASS, cmp.BaselineClassification);
        Assert.Equal(TestClassification.PASS, cmp.CandidateClassification);
    }

    [Fact]
    public void Negative05_StaleEvidenceSelection_OlderPassMustNeverMaskNewerFailure()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string commit = "2a4a3af44042b144d9d5f402310e2580e47f3454";
        var tOld = new DateTime(2026, 12, 28, 20, 0, 0, DateTimeKind.Utc);
        var tNew = new DateTime(2026, 12, 28, 21, 0, 0, DateTimeKind.Utc);

        var olderPass = new CoverageObservation(
            ScenarioId: "mavera_pilot_05_link_interruption",
            SourceCommitSha: commit,
            ExecutionMode: "sil_link_proxy",
            RunId: "old_pass_run",
            EvidencePath: "old/manifest.json",
            TimestampUtc: tOld,
            Classification: TestClassification.PASS,
            InjectionEvidence: CoverageEvidenceState.VERIFIED,
            ResponseEvidence: CoverageEvidenceState.VERIFIED,
            RecoveryEvidence: CoverageEvidenceState.VERIFIED);

        var newerFail = new CoverageObservation(
            ScenarioId: "mavera_pilot_05_link_interruption",
            SourceCommitSha: commit,
            ExecutionMode: "sil_link_proxy",
            RunId: "new_fail_run",
            EvidencePath: "new/manifest.json",
            TimestampUtc: tNew,
            Classification: TestClassification.FAIL,
            InjectionEvidence: CoverageEvidenceState.VERIFIED,
            ResponseEvidence: CoverageEvidenceState.NOT_VERIFIED,
            RecoveryEvidence: CoverageEvidenceState.NOT_VERIFIED);

        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { olderPass, newerFail });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_05_link_interruption");

        Assert.Equal("FAIL", row.LatestClassification);
        Assert.Equal("new_fail_run", row.RunId);
        Assert.Equal(tNew, row.TimestampUtc);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, row.RecoveryEvidence);
        Assert.False(row.RegressionProtected);
        Assert.Contains("superseded 1 older", row.ProvenanceNotes ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Negative06_ConflictingEvidenceAndForeignCommitProvenance_MustNotBeMaskedOrBlended()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string targetCommit = "2a4a3af44042b144d9d5f402310e2580e47f3454";
        const string foreignCommit = "659868a6ab370b4b959dac5cc1ad07384fa93f89";
        var ts = new DateTime(2026, 12, 28, 22, 0, 0, DateTimeKind.Utc);

        // Case A: Simultaneous conflicting PASS vs FAIL for the SAME target commit
        var obsPass = new CoverageObservation(
            "mavera_pilot_04_low_energy", targetCommit, "sil_session", "run_a", "a/manifest.json", ts,
            TestClassification.PASS, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED);
        var obsFail = new CoverageObservation(
            "mavera_pilot_04_low_energy", targetCommit, "sil_session", "run_b", "b/manifest.json", ts,
            TestClassification.FAIL, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED);

        // Case B: Verified PASS only on a FOREIGN commit must NOT verify targetCommit!
        var foreignPass = new CoverageObservation(
            "derun_underwater_current", foreignCommit, "sil_session", "run_foreign", "foreign/manifest.json", ts,
            TestClassification.PASS, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED);

        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, targetCommit, new[] { obsPass, obsFail, foreignPass });

        var conflictRow = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_04_low_energy");
        Assert.True(conflictRow.ProvenanceConflict);
        Assert.Equal("INCONCLUSIVE", conflictRow.LatestClassification);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.RecoveryEvidence);
        Assert.False(conflictRow.RegressionProtected);
        Assert.Contains("CONFLICTING_EVIDENCE", conflictRow.ProvenanceNotes ?? string.Empty);

        var foreignRow = Assert.Single(report.Rows, r => r.ScenarioId == "derun_underwater_current");
        Assert.False(foreignRow.Executed);
        Assert.Equal("NOT_EXECUTED", foreignRow.LatestClassification);
        Assert.False(foreignRow.RegressionProtected);
        Assert.Null(foreignRow.SourceCommitSha);
        Assert.Contains("foreign commit", foreignRow.ProvenanceNotes ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Negative07_MissingCandidateBinary_MustReturnInvalidComparison()
    {
        var basePaths = RepoLocator.Resolve();
        string fakeCandRepo = Path.Combine(Path.GetTempPath(), $"hyd_missing_bin_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(fakeCandRepo, ".git"));
            File.WriteAllText(Path.Combine(fakeCandRepo, ".git", "HEAD"), "deadbeefdeadbeefdeadbeefdeadbeefdeadbeef\n");
            File.WriteAllText(Path.Combine(fakeCandRepo, "Hydronom.sln"), "");
            // Deliberately DO NOT create Hydronom.Runtime.dll or hydrust-host.exe!

            string scFile = Path.Combine(basePaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_01_normal.json");
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scFile, Encoding.UTF8), ResilienceJson.Pretty)!;

            var runner = new VersionComparisonRunner();
            var cmp = await runner.CompareAsync(sc, basePaths.RepoRoot, fakeCandRepo, seedOverride: 1337);

            Assert.Equal(VersionComparisonVerdict.INVALID_COMPARISON, cmp.Verdict);
            Assert.False(cmp.RuntimeIsolationVerified);
            Assert.Contains("Missing required production binary", cmp.VerdictReason);
            Assert.Contains("candidate", cmp.VerdictReason, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, cmp.TotalOsProcessLaunches);
        }
        finally
        {
            try { if (Directory.Exists(fakeCandRepo)) Directory.Delete(fakeCandRepo, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PinnedCandidateGuard_RejectsMovingBranchRef_WhenStrictPinnedModeRequested()
    {
        var basePaths = RepoLocator.Resolve();
        string scFile = Path.Combine(basePaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_01_normal.json");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"hyd_pin_guard_{Guid.NewGuid():N}");
        try
        {
            // basePaths.RepoRoot is checked out on branch 'development/resilience-verification' (not detached!)
            Assert.False(basePaths.IsDetachedHead);
            var reg = new RegressionCampaignRunner();
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reg.RunStageAsync("pin_check", new[] { scFile }, new[] { 1337 },
                    basePaths.RepoRoot, basePaths.RepoRoot, tmpOut, requirePinnedCandidate: true));
            Assert.Contains("moving branch ref", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (Directory.Exists(tmpOut)) Directory.Delete(tmpOut, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Bug01AndGap05_RevalidationOnPinnedCandidate_ReportsHonestStatusWithoutProductionChanges()
    {
        string candWorktree = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Hydronom-Autonomy-Integration-2a4a3af4-RO");

        if (!Directory.Exists(candWorktree))
        {
            _output.WriteLine("[SKIP-ENV] Pinned 2a4a3af4 worktree not present on this machine.");
            return;
        }

        var labPaths = RepoLocator.Resolve();
        var candPaths = RepoLocator.Resolve(candWorktree);
        Assert.True(candPaths.IsDetachedHead);

        // BUG-01 probe on pinned 2a4a3af4: strictly separates DEFECT_REPRODUCED vs DEFECT_FIXED
        string bug01File = Path.Combine(labPaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_bug01_gps_only_loss_nan_crash.json");
        var bug01Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(bug01File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var bug01Probe = await DefectProbeRunner.ProbeBug01GpsLossNanCrashAsync(candPaths, bug01Sc, seed: 1337);
        Assert.True(
            bug01Probe.Status is DefectProbeStatus.DEFECT_REPRODUCED or DefectProbeStatus.DEFECT_FIXED,
            $"Unexpected BUG-01 status on 2a4a3af4: {bug01Probe.Status} ({bug01Probe.Summary})");

        // GAP-05 probe on pinned 2a4a3af4: pure --sil-session delayed GPS must stay INCONCLUSIVE until DecisionExplanation is serialized, or PASS once fixed
        string gap05File = Path.Combine(labPaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_sil_session_inconclusive_gap05.json");
        var gap05Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(gap05File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var candRunner = new BaselineAndFaultRunner(candPaths);
        var gap05Eval = await candRunner.ExecuteScenarioAsync(gap05Sc, seedOverride: 1337);

        Assert.True(
            gap05Eval.Classification is TestClassification.INCONCLUSIVE or TestClassification.PASS,
            $"Unexpected GAP-05 classification on 2a4a3af4: {gap05Eval.Classification} ({gap05Eval.SummaryReason})");

        _output.WriteLine($"[PINNED 2a4a3af4] BUG-01={bug01Probe.Status} ({bug01Probe.Summary}) | GAP-05={gap05Eval.Classification} ({gap05Eval.SummaryReason})");
    }

    [Fact]
    public async Task Negative04c_ConcurrentIsolatedWorkersWithIdenticalLongRunId_NeverCollideOrFailIsolation()
    {
        // Regression test for P07-04 (CI Run 52412481433):
        // Previously, IsolatedRuntimeHostWorker sliced $"hydronom_rl_iso_{runId}_{Guid}"[..44],
        // truncating off the GUID for long scenario IDs like mavera_pilot_03_delayed_sensor and causing
        // concurrent xUnit collections to delete each other's temp directories mid-run.
        const string longRunId = "mavera_pilot_03_delayed_sensor_s1337_20261229T120000000_baseline";
        var dirs = Enumerable.Range(0, 64)
            .Select(_ => IsolatedRuntimeHostWorker.BuildUniqueWorkerTempDir(longRunId))
            .ToArray();
        Assert.Equal(64, dirs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(dirs, d => Assert.True(Path.GetFileName(d).Length >= 48, $"Expected un-truncated GUID suffix in '{d}'."));

        // Live parallel worker stress test with identical long runId on real Hydronom.Runtime + hydrust-host:
        var paths = RepoLocator.Resolve();
        string scFile = Path.Combine(paths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_delayed_sensor.json");
        var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scFile, Encoding.UTF8), ResilienceJson.Pretty)!;
        var profile = RepoLocator.LoadVehicleProfile(paths.ProfilesRoot, sc.VehicleProfile);

        var t1 = IsolatedRuntimeHostWorker.RunWithIsolationAsync(paths, sc, profile, applyFaults: false, role: "baseline", runId: longRunId);
        var t2 = IsolatedRuntimeHostWorker.RunWithIsolationAsync(paths, sc, profile, applyFaults: false, role: "baseline", runId: longRunId);
        var results = await Task.WhenAll(t1, t2);

        Assert.All(results, r =>
        {
            Assert.True(r.RuntimeIsolationVerified, $"Concurrent isolated worker failed isolation: {r.RuntimeStderrRedacted}");
            Assert.True(r.RealRuntimeOutputObserved, $"Concurrent isolated worker produced no output: {r.RuntimeStderrRedacted}");
            Assert.Equal(0, r.ProcessExitCode);
        });
    }

    private static EvidenceManifestV1 MakeSyntheticManifest(
        string scenarioId,
        string commitSha,
        TestClassification classification,
        FaultHandlingOutcomeKind handling,
        bool recoveryObserved,
        IReadOnlyList<FaultInjectionProof> proofs) => new()
    {
        SchemaId = EvidenceManifestV1.CurrentSchemaId,
        SchemaVersion = 1,
        ExperimentRunId = $"run_{scenarioId}",
        ScenarioId = scenarioId,
        ScenarioDigestSha256 = "sc_digest",
        VehicleFamily = "Mavera",
        VehicleProfile = "hydronom_usv_mavera_2026",
        VehicleProfileDigest = "prof_digest",
        GitCommitSha = commitSha,
        RuntimeAssemblySha256 = "rt_sha",
        HydRustBinarySha256 = "hr_sha",
        RuntimeIsolationVerified = true,
        Seed = 1337,
        CreatedUtc = new DateTime(2026, 12, 28, 22, 30, 0, DateTimeKind.Utc),
        ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
        ExecutionMode = "sil_session",
        Classification = classification,
        MissionOutcome = MissionOutcomeKind.MissionCompleted,
        FaultHandlingOutcome = handling,
        SummaryReason = "synthetic test manifest",
        RecoveryEvidenceObserved = recoveryObserved,
        FaultProofs = proofs,
        Metrics = new ResilienceMetricsSummary { ProcessSurvival = true },
        Artifacts = Array.Empty<EvidenceFileChecksum>(),
        ManifestDigestSha256 = "manifest_sha"
    };

    private static ExperimentEvaluationResult MakeSyntheticEval(
        ScenarioDefinition sc,
        string commitSha,
        string rtSha,
        string hrSha,
        bool isolated)
    {
        var run = new RunExecutionRecord
        {
            RunId = $"run_{commitSha}",
            ScenarioId = sc.ScenarioId,
            Role = "fault",
            ExecutionScope = ExecutionScopeKind.ProductionHostWithHydRust,
            VehicleFamily = sc.VehicleFamily,
            VehicleProfile = sc.VehicleProfile,
            VehicleProfileDigest = "prof_sha",
            ConfigDigestSha256 = "cfg_sha",
            ScenarioDigestSha256 = sc.ComputeCanonicalDigest(),
            GitCommitSha = commitSha,
            RuntimeAssemblySha256 = rtSha,
            HydRustBinarySha256 = hrSha,
            RuntimeIsolationVerified = isolated,
            Seed = sc.Seed,
            StartedUtc = DateTime.UtcNow,
            FinishedUtc = DateTime.UtcNow,
            MissionOutcome = MissionOutcomeKind.MissionCompleted,
            RawTerminalStatus = "MissionCompleted",
            MissionCompleted = true,
            RealRuntimeOutputObserved = true
        };
        return new ExperimentEvaluationResult
        {
            ExperimentRunId = run.RunId,
            ScenarioId = sc.ScenarioId,
            Title = sc.Title,
            VehicleFamily = sc.VehicleFamily,
            VehicleProfile = sc.VehicleProfile,
            Seed = sc.Seed,
            ExecutionScope = ExecutionScopeKind.ProductionHostWithHydRust,
            Classification = TestClassification.PASS,
            MissionOutcome = MissionOutcomeKind.MissionCompleted,
            FaultHandlingOutcome = FaultHandlingOutcomeKind.SafeDegraded,
            SummaryReason = "PASS synthetic",
            BaselineRun = run,
            FaultRun = run,
            Metrics = new ResilienceMetricsSummary { ProcessSurvival = true }
        };
    }
}
