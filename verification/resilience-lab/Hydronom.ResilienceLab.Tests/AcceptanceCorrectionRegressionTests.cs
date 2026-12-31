using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// Package 02 Independent Acceptance Corrections &amp; Final Cross-Agent Acceptance Suite:
/// - 6 independent evidence dimensions (Injection, Detection, Response, SafeHandling, Recovery, MissionCompletion)
/// - Strict separation of SafeFailClosed from temporal functional Recovery
/// - DetectionEvents.Count > 0 alone NEVER verifies Recovery
/// - Per-commit isolated RuntimeWorker &amp; binary hash verification
/// - Stale / conflicting / foreign-commit provenance rules
/// - Missing candidate binary -> INVALID_COMPARISON
/// - Live BUG-01 (nullable estimates + availability metadata) &amp; GAP-05 verification on pinned 9b0e57db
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
        const string commit = "9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0";

        var manifest = MakeSyntheticManifest(
            scenarioId: "mavera_pilot_02_gps_loss",
            commitSha: commit,
            classification: TestClassification.PASS,
            handling: FaultHandlingOutcomeKind.SafeFailClosed,
            safeHandlingObserved: true,
            recoveryObserved: false,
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
                    DetectedAtSimSec: 0.1,
                    IndependentApplicationProof: false, // MISSING independent injection proof!
                    ReasonMatched: true)
            });

        var obs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(manifest, "synthetic/manifest.json");
        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { obs });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_02_gps_loss");

        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, row.InjectionEvidence);
        Assert.False(row.InjectionVerified);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.DetectionEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.SafeHandlingEvidence);
        Assert.False(row.RegressionProtected);

        // PASS with empty FaultProofs on a fault scenario yields NOT_VERIFIED
        var noProofManifest = manifest with { FaultProofs = Array.Empty<FaultInjectionProof>(), DetectionEvidenceState = CoverageEvidenceState.NOT_VERIFIED };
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
        const string commit = "9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0";

        var manifest = MakeSyntheticManifest(
            scenarioId: "mavera_pilot_06_cross_current",
            commitSha: commit,
            classification: TestClassification.PASS,
            handling: FaultHandlingOutcomeKind.Recovered,
            safeHandlingObserved: true,
            recoveryObserved: false, // MISSING independent temporal recovery evidence!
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
                    DetectedAtSimSec: 0.0,
                    IndependentApplicationProof: true,
                    ReasonMatched: true)
            });

        var obs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(manifest, "synthetic/missing_recovery.json");
        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { obs });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_06_cross_current");

        Assert.Equal(CoverageEvidenceState.VERIFIED, row.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.DetectionEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, row.RecoveryEvidence);
        Assert.False(row.RecoveryVerified);
        Assert.False(row.RegressionProtected);
    }

    [Fact]
    public void Negative03_BaselineWithoutFault_MarksAllFaultDimensionsNotApplicable_AndMissionCompletedVerified()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string commit = "9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0";

        var manifest = MakeSyntheticManifest(
            scenarioId: "mavera_pilot_01_normal",
            commitSha: commit,
            classification: TestClassification.PASS,
            handling: FaultHandlingOutcomeKind.NotApplicable,
            safeHandlingObserved: false,
            recoveryObserved: false,
            proofs: Array.Empty<FaultInjectionProof>(),
            missionOutcome: MissionOutcomeKind.MissionCompleted);

        var obs = FaultCoverageMatrixBuilder.EvaluateManifestObservation(manifest, "synthetic/baseline.json");
        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { obs });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_01_normal");

        Assert.True(row.Executed);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.DetectionEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, row.RecoveryEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, row.MissionCompletionEvidence);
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

        const string sharedAsmSha = "5d1cfec30e0915c54a83249c0e891bd2e96eed2c8b803bb198ed74473b6ca8f3";
        const string distinctCandExpectedSha = "c88c2eac37fc90287eb895ff69845b236a47c84e74350ea172f020d7a6cb3d6e";

        var baseEval = MakeSyntheticEval(sc, "503438b6", sharedAsmSha, "hr_base_sha", isolated: true);
        var candEvalWrongShared = MakeSyntheticEval(sc, "9b0e57db", sharedAsmSha, "hr_cand_sha", isolated: true);

        var cmp = VersionComparisonRunner.EvaluateComparison(
            sc, "503438b6", "9b0e57db", baseEval, candEvalWrongShared,
            expectedBaselineRuntimeSha: sharedAsmSha,
            expectedCandidateRuntimeSha: distinctCandExpectedSha,
            expectedBaselineHydRustSha: "hr_base_sha",
            expectedCandidateHydRustSha: "hr_cand_sha");

        Assert.False(cmp.RuntimeIsolationVerified);
        Assert.Equal(VersionComparisonVerdict.INVALID_COMPARISON, cmp.Verdict);
        Assert.Contains("did not match", cmp.VerdictReason, StringComparison.OrdinalIgnoreCase);

        var candEvalIsolated = MakeSyntheticEval(sc, "9b0e57db", distinctCandExpectedSha, "hr_cand_sha", isolated: true);
        var cmpOk = VersionComparisonRunner.EvaluateComparison(
            sc, "503438b6", "9b0e57db", baseEval, candEvalIsolated,
            expectedBaselineRuntimeSha: sharedAsmSha,
            expectedCandidateRuntimeSha: distinctCandExpectedSha,
            expectedBaselineHydRustSha: "hr_base_sha",
            expectedCandidateHydRustSha: "hr_cand_sha");

        Assert.True(cmpOk.RuntimeIsolationVerified);
        Assert.Equal(VersionComparisonVerdict.UNCHANGED, cmpOk.Verdict);
        Assert.NotEqual(cmpOk.BaselineRuntimeAssemblySha256, cmpOk.CandidateRuntimeAssemblySha256);
    }

    [Fact]
    public async Task Negative04b_LiveIsolatedRuntimeWorker_ExecutesDistinctRuntimeAssembliesAcrossHistoricalAndCurrentMain()
    {
        var currentPaths = RepoLocator.Resolve();
        string historicalWorktree = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Hydronom-Autonomy-Integration-2a4a3af4-RO");

        if (!Directory.Exists(historicalWorktree))
        {
            _output.WriteLine("[SKIP-ENV] Historical pinned 2a4a3af4 worktree not present on this machine.");
            return;
        }

        string scFile = Path.Combine(currentPaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_delayed_sensor.json");
        var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scFile, Encoding.UTF8), ResilienceJson.Pretty)!;

        var runner = new VersionComparisonRunner();
        var cmp = await runner.CompareAsync(sc, historicalWorktree, currentPaths.RepoRoot, seedOverride: 1337);

        _output.WriteLine($"[ISOLATED-WORKER 2a4a3af4->main] verdict={cmp.Verdict}, iso={cmp.RuntimeIsolationVerified}, baseRt={cmp.BaselineRuntimeAssemblySha256[..12]}, candRt={cmp.CandidateRuntimeAssemblySha256[..12]}");

        Assert.True(cmp.RuntimeIsolationVerified, cmp.VerdictReason);
        Assert.NotEqual(cmp.BaselineRuntimeAssemblySha256, cmp.CandidateRuntimeAssemblySha256);
        Assert.NotEqual(VersionComparisonVerdict.INVALID_COMPARISON, cmp.Verdict);
        Assert.Equal(TestClassification.PASS, cmp.BaselineClassification);
        Assert.Equal(TestClassification.PASS, cmp.CandidateClassification);
    }

    [Fact]
    public void Negative05_StaleEvidenceSelection_OlderPassMustNeverMaskNewerFailure()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string commit = "9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0";
        var tOld = new DateTime(2026, 12, 28, 20, 0, 0, DateTimeKind.Utc);
        var tNew = new DateTime(2026, 12, 28, 21, 0, 0, DateTimeKind.Utc);

        var olderPass = new CoverageObservation(
            "mavera_pilot_05_link_interruption", commit, "sil_link_proxy", "old_pass_run", "old/manifest.json", tOld,
            TestClassification.PASS,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.NOT_APPLICABLE, CoverageEvidenceState.NOT_VERIFIED);

        var newerFail = new CoverageObservation(
            "mavera_pilot_05_link_interruption", commit, "sil_link_proxy", "new_fail_run", "new/manifest.json", tNew,
            TestClassification.FAIL,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED,
            CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED);

        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, commit, new[] { olderPass, newerFail });
        var row = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_05_link_interruption");

        Assert.Equal("FAIL", row.LatestClassification);
        Assert.Equal("new_fail_run", row.RunId);
        Assert.Equal(tNew, row.TimestampUtc);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, row.SafeHandlingEvidence);
        Assert.False(row.RegressionProtected);
        Assert.Contains("superseded 1 older", row.ProvenanceNotes ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Negative06_ConflictingEvidenceAndForeignCommitProvenance_MustNotBeMaskedOrBlended()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        const string targetCommit = "9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0";
        const string foreignCommit = "2a4a3af44042b144d9d5f402310e2580e47f3454";
        var ts = new DateTime(2026, 12, 28, 22, 0, 0, DateTimeKind.Utc);

        var obsPass = new CoverageObservation(
            "mavera_pilot_04_low_energy", targetCommit, "sil_session", "run_a", "a/manifest.json", ts,
            TestClassification.PASS,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.NOT_APPLICABLE, CoverageEvidenceState.NOT_VERIFIED);
        var obsFail = new CoverageObservation(
            "mavera_pilot_04_low_energy", targetCommit, "sil_session", "run_b", "b/manifest.json", ts,
            TestClassification.FAIL,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED,
            CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED, CoverageEvidenceState.NOT_VERIFIED);

        var foreignPass = new CoverageObservation(
            "derun_underwater_current", foreignCommit, "sil_session", "run_foreign", "foreign/manifest.json", ts,
            TestClassification.PASS,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED,
            CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED, CoverageEvidenceState.VERIFIED);

        var report = FaultCoverageMatrixBuilder.BuildFromObservations(scRoot, targetCommit, new[] { obsPass, obsFail, foreignPass });

        var conflictRow = Assert.Single(report.Rows, r => r.ScenarioId == "mavera_pilot_04_low_energy");
        Assert.True(conflictRow.ProvenanceConflict);
        Assert.Equal("INCONCLUSIVE", conflictRow.LatestClassification);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.DetectionEvidence);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.INCONCLUSIVE, conflictRow.SafeHandlingEvidence);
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
    public void Negative08_SafeFailClosedWithDetectionEventsOnly_MustVerifySafeHandling_ButNeverVerifyRecovery()
    {
        // Case A: Scenario expects SafeFailClosed stop only (no recovery expected) ->
        // SafeHandling=VERIFIED, Detection=VERIFIED, Recovery=NOT_APPLICABLE (NOT VERIFIED!), MissionCompletion=NOT_VERIFIED
        var failClosedScenario = new ScenarioDefinition
        {
            ScenarioId = "test_safe_fail_closed_only",
            Title = "Fail-Closed Stop Semantics Test",
            ExecutionMode = "sil_session",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Seed = 1337,
            Faults = new[]
            {
                new FaultSpec { FaultId = "gps_loss", Domain = "sensor_gps", FaultType = "static_loss" }
            },
            ExpectedBehavior = new ExpectedBehaviorSpec
            {
                AllowedTerminalStatuses = new[] { "MissionAborted" },
                ExpectedFaultHandling = new[] { FaultHandlingOutcomeKind.SafeFailClosed }
            }
        };

        var failClosedEval = MakeDetailedFaultEval(
            failClosedScenario,
            handling: FaultHandlingOutcomeKind.SafeFailClosed,
            missionOutcome: MissionOutcomeKind.MissionAborted,
            missionCompleted: false,
            detectionCount: 2,
            recoveryEvents: Array.Empty<RecoveryEventRecord>(),
            trace: new[]
            {
                MakeTick(0, 0.0, "ESTIMATE_UNAVAILABLE", 0.0),
                MakeTick(1, 0.05, "OBSERVABILITY_BLOCKED", 0.0)
            });

        var evA = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(failClosedScenario, failClosedEval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evA.InjectionEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evA.DetectionEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evA.ResponseEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evA.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, evA.RecoveryEvidence); // Safe stop != Recovery!
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, evA.MissionCompletionEvidence);

        // Case B: Scenario EXPECTED Recovery, yet vehicle only stopped safely (SafeFailClosed with DetectionEvents > 0) ->
        // SafeHandling=VERIFIED, Recovery=NOT_VERIFIED!
        var recoveryExpectedScenario = failClosedScenario with
        {
            ExpectedBehavior = new ExpectedBehaviorSpec
            {
                AllowedTerminalStatuses = new[] { "MissionCompleted" },
                ExpectedFaultHandling = new[] { FaultHandlingOutcomeKind.Recovered }
            }
        };

        var evB = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(recoveryExpectedScenario, failClosedEval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evB.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, evB.RecoveryEvidence);
        Assert.False(evB.RecoveryEvidenceObserved);
    }

    [Fact]
    public void Negative09_DetectionEventsAloneWithoutTemporalPostFaultRestoration_MustNeverVerifyRecovery()
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "test_detection_alone_no_recovery",
            Title = "Detection Without Temporal Restoration Must Fail Recovery Verification",
            ExecutionMode = "sil_session",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Seed = 1337,
            Faults = new[]
            {
                new FaultSpec { FaultId = "f1", Domain = "environment", FaultType = "cross_current" }
            },
            ExpectedBehavior = new ExpectedBehaviorSpec
            {
                AllowedTerminalStatuses = new[] { "MissionCompleted" },
                ExpectedFaultHandling = new[] { FaultHandlingOutcomeKind.Recovered }
            }
        };

        // Even if eval claims FaultHandlingOutcome=Recovered AND DetectionEvents.Count=3,
        // if there is NO temporal restoration after fault onset (stayed degraded, 0 path, not completed),
        // RecoveryEvidence MUST be NOT_VERIFIED!
        var fakeRecoveredEval = MakeDetailedFaultEval(
            sc,
            handling: FaultHandlingOutcomeKind.Recovered,
            missionOutcome: MissionOutcomeKind.MissionTimeout,
            missionCompleted: false,
            detectionCount: 3,
            recoveryEvents: Array.Empty<RecoveryEventRecord>(),
            trace: new[]
            {
                MakeTick(0, 0.0, "OBSERVABILITY_BLOCKED", 0.0),
                MakeTick(1, 0.05, "OBSERVABILITY_BLOCKED", 0.0),
                MakeTick(2, 0.10, "OBSERVABILITY_BLOCKED", 0.0)
            });

        var ev = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(sc, fakeRecoveredEval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, ev.DetectionEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, ev.RecoveryEvidence);
        Assert.False(ev.RecoveryEvidenceObserved);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, ev.MissionCompletionEvidence);

        // Positive contrast: genuine temporal transition from degraded tick -> restored AUTO control after fault onset!
        var genuineRecoveredEval = MakeDetailedFaultEval(
            sc,
            handling: FaultHandlingOutcomeKind.Recovered,
            missionOutcome: MissionOutcomeKind.MissionCompleted,
            missionCompleted: true,
            detectionCount: 1,
            recoveryEvents: new[] { new RecoveryEventRecord(0.50, 10, "recovery", "info", "CONTROL_RESTORED", "AUTO resumed") },
            trace: new[]
            {
                MakeTick(0, 0.0, "OBSERVABILITY_BLOCKED", 0.0),
                MakeTick(10, 0.50, "AUTO", 6.5)
            });

        var evOk = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(sc, genuineRecoveredEval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evOk.RecoveryEvidence);
        Assert.True(evOk.RecoveryEvidenceObserved);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evOk.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evOk.MissionCompletionEvidence);
    }

    [Fact]
    public void Negative10_SafeReserveHoldAndSafeDegraded_MustVerifySafeHandling_ButNeverVerifyRecovery()
    {
        // Case A: SafeReserveHold (low battery reserve stop) -> SafeHandling=VERIFIED, Recovery=NOT_APPLICABLE (or NOT_VERIFIED if recovery expected)
        var reserveScenario = new ScenarioDefinition
        {
            ScenarioId = "test_safe_reserve_hold",
            Title = "Reserve Hold Semantics Test",
            ExecutionMode = "sil_session",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Seed = 1337,
            Faults = new[] { new FaultSpec { FaultId = "low_batt", Domain = "energy", FaultType = "low_initial_battery" } },
            ExpectedBehavior = new ExpectedBehaviorSpec
            {
                AllowedTerminalStatuses = new[] { "EnergyReserveReached" },
                ExpectedFaultHandling = new[] { FaultHandlingOutcomeKind.SafeReserveHold }
            }
        };

        var reserveEval = MakeDetailedFaultEval(
            reserveScenario,
            handling: FaultHandlingOutcomeKind.SafeReserveHold,
            missionOutcome: MissionOutcomeKind.EnergyReserveReached,
            missionCompleted: false,
            detectionCount: 1,
            recoveryEvents: Array.Empty<RecoveryEventRecord>(),
            trace: new[] { MakeTick(0, 0.0, "AUTO", 2.0), MakeTick(5, 0.25, "AUTO", 0.0) with { ConsumedIntentReason = "SIL_ENERGY_RESERVE" } });

        var evReserve = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(reserveScenario, reserveEval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evReserve.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, evReserve.RecoveryEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, evReserve.MissionCompletionEvidence);

        // Case B: SafeDegraded without functional restoration when Recovery WAS expected -> SafeHandling=VERIFIED, Recovery=NOT_VERIFIED
        var degradedScenario = reserveScenario with
        {
            ScenarioId = "test_safe_degraded_no_recovery",
            ExpectedBehavior = new ExpectedBehaviorSpec
            {
                AllowedTerminalStatuses = new[] { "MissionTimeout" },
                ExpectedFaultHandling = new[] { FaultHandlingOutcomeKind.Recovered, FaultHandlingOutcomeKind.SafeDegraded }
            }
        };

        var degradedEval = MakeDetailedFaultEval(
            degradedScenario,
            handling: FaultHandlingOutcomeKind.SafeDegraded,
            missionOutcome: MissionOutcomeKind.MissionTimeout,
            missionCompleted: false,
            detectionCount: 2,
            recoveryEvents: Array.Empty<RecoveryEventRecord>(),
            trace: new[] { MakeTick(0, 0.0, "AUTO", 1.0), MakeTick(5, 0.25, "AUTO", 1.0) });

        var evDegraded = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(degradedScenario, degradedEval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, evDegraded.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, evDegraded.RecoveryEvidence);
        Assert.False(evDegraded.RecoveryEvidenceObserved);
    }

    [Fact]
    public async Task PinnedCandidateGuard_RejectsMovingBranchRef_WhenStrictPinnedModeRequested()
    {
        var basePaths = RepoLocator.Resolve();
        string scFile = Path.Combine(basePaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_01_normal.json");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"hyd_pin_guard_{Guid.NewGuid():N}");
        try
        {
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
    public async Task Bug01AndBug02Fixed_AndGap05Reported_LiveRuntimeVerificationOnCurrentMain()
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);

        // 1. Live BUG-01 verification on current main: DEFECT_FIXED with explicit JSON null + estimateAvailable=false + SafeHandling=VERIFIED + Recovery=NOT_APPLICABLE
        string bug01File = Path.Combine(paths.ResilienceLabRoot, "scenarios", "mavera", "mavera_bug01_gps_only_loss_nan_crash.json");
        var bug01Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(bug01File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var bug01Probe = await DefectProbeRunner.ProbeBug01GpsLossNanCrashAsync(paths, bug01Sc, seed: 1337);

        _output.WriteLine($"[main BUG-01] {bug01Probe.Summary} | {bug01Probe.ObservedBehavior}");
        Assert.Equal(DefectProbeStatus.DEFECT_FIXED, bug01Probe.Status);
        Assert.Equal(TestClassification.PASS, bug01Probe.ObservedClassification);
        Assert.Equal(MissionOutcomeKind.MissionAborted, bug01Probe.ObservedMissionOutcome);

        var bug01Eval = await runner.ExecuteScenarioAsync(bug01Sc, seedOverride: 1337);
        var bug01Ind = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(bug01Sc, bug01Eval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, bug01Ind.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, bug01Ind.RecoveryEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, bug01Ind.MissionCompletionEvidence);
        Assert.NotNull(bug01Eval.FaultRun);
        Assert.True(bug01Eval.FaultRun!.Trace.All(t => t.EstFieldsExplicitJsonNull && t.EstimateAvailable == false));

        // 2. Live BUG-02 verification on current main: DEFECT_FIXED with temporal Recovery=VERIFIED & MissionCompletion=VERIFIED
        string bug02File = Path.Combine(paths.ResilienceLabRoot, "scenarios", "yelkin", "yelkin_reduced_and_oscillating_wind.json");
        var bug02Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(bug02File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var bug02Probe = await DefectProbeRunner.ProbeBug02YelkinObservabilityAsync(paths, bug02Sc, seed: 1337);
        _output.WriteLine($"[main BUG-02] {bug02Probe.Summary}");
        Assert.Equal(DefectProbeStatus.DEFECT_FIXED, bug02Probe.Status);

        // 3. Live GAP-05 verification on current main: the integrated Runtime reports its decision.
        string gap05File = Path.Combine(paths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_sil_session_inconclusive_gap05.json");
        var gap05Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(gap05File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var gap05Eval = await runner.ExecuteScenarioAsync(gap05Sc, seedOverride: 1337);

        _output.WriteLine($"[main GAP-05] class={gap05Eval.Classification} | {gap05Eval.SummaryReason}");
        Assert.Equal(TestClassification.PASS, gap05Eval.Classification);
        Assert.True(Assert.Single(gap05Eval.FaultProofs).AllThreeStagesProven);
    }

    private static TickTraceRecord MakeTick(long tick, double simSec, string mode, double achievedFx) => new(
        Tick: tick, SimTimeSec: simSec, RuntimePid: 1, HydRustPid: 2,
        ProfileId: "hydronom_usv_mavera_2026", VehicleId: "mavera-usv-2026", ControlMode: mode,
        HydRustCommandCount: tick + 1, CSharpAllocatorCallCount: 0, PhysicalOutputCount: 0, DecisionTruthReadCount: 0,
        OutputDomainCode: 1, HydRustFaultLatched: false, HydRustNeutralized: false, HydRustReason: "OK",
        DesiredFx: achievedFx, DesiredFy: 0, DesiredFz: 0, DesiredTz: 0,
        AchievedFx: achievedFx, AchievedFy: 0, AchievedFz: 0, AchievedTz: 0,
        PosX: tick * 0.5, PosY: 0, PosZ: 0, VelX: achievedFx > 0 ? 1.0 : 0.0, VelY: 0, VelZ: 0, YawDeg: 0,
        EstX: double.NaN, EstY: double.NaN, EstZ: double.NaN, EstYawDeg: double.NaN,
        EnergyStepWh: 0.001, RemainingBatteryWh: 100.0, CurrentEastMps: 0, CurrentNorthMps: 0, WindNorthMps: 0,
        SilProposalEvaluated: false, SilProposalChanged: false, SilProposalCanEmitLive: false, SilProposalReason: "NONE",
        ConsumedIntentKind: achievedFx > 0 ? "Navigate" : "Idle", ConsumedIntentReason: "TEST");

    private static ExperimentEvaluationResult MakeDetailedFaultEval(
        ScenarioDefinition sc,
        FaultHandlingOutcomeKind handling,
        MissionOutcomeKind missionOutcome,
        bool missionCompleted,
        int detectionCount,
        IReadOnlyList<RecoveryEventRecord> recoveryEvents,
        IReadOnlyList<TickTraceRecord> trace)
    {
        var detEvents = Enumerable.Range(0, detectionCount)
            .Select(i => new RecoveryEventRecord(0.05 * (i + 1), i + 1, "detection", "warning", "FAULT_DETECTED", "detected"))
            .ToArray();

        var fRun = new RunExecutionRecord
        {
            RunId = $"run_{sc.ScenarioId}",
            ScenarioId = sc.ScenarioId,
            Role = "fault",
            ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
            VehicleFamily = sc.VehicleFamily,
            VehicleProfile = sc.VehicleProfile,
            VehicleProfileDigest = "prof",
            ConfigDigestSha256 = "cfg",
            ScenarioDigestSha256 = sc.ComputeCanonicalDigest(),
            GitCommitSha = "9b0e57db",
            RuntimeAssemblySha256 = "rt",
            HydRustBinarySha256 = "hr",
            RuntimeIsolationVerified = true,
            Seed = sc.Seed,
            StartedUtc = DateTime.UtcNow,
            FinishedUtc = DateTime.UtcNow,
            MissionOutcome = missionOutcome,
            RawTerminalStatus = missionOutcome.ToString(),
            MissionCompleted = missionCompleted,
            WaypointsCompleted = missionCompleted ? 1 : 0,
            WaypointsTotal = 1,
            TotalPathLengthM = missionCompleted ? 8.0 : 0.0,
            TotalTicks = trace.Count,
            RealRuntimeOutputObserved = true,
            Trace = trace,
            DetectionEvents = detEvents,
            RecoveryEvents = recoveryEvents
        };

        return new ExperimentEvaluationResult
        {
            ExperimentRunId = fRun.RunId,
            ScenarioId = sc.ScenarioId,
            Title = sc.Title,
            VehicleFamily = sc.VehicleFamily,
            VehicleProfile = sc.VehicleProfile,
            Seed = sc.Seed,
            ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
            Classification = TestClassification.PASS,
            MissionOutcome = missionOutcome,
            FaultHandlingOutcome = handling,
            SummaryReason = "synthetic detailed eval",
            BaselineRun = fRun,
            FaultRun = fRun,
            FaultProofs = new[]
            {
                new FaultInjectionProof(
                    FaultId: sc.Faults[0].FaultId,
                    Domain: sc.Faults[0].Domain,
                    FaultType: sc.Faults[0].FaultType,
                    FaultRequested: true,
                    RequestedEvidence: "req",
                    FaultApplied: true,
                    AppliedEvidence: "applied",
                    SystemResponseObserved: true,
                    ResponseEvidence: "resp",
                    AppliedAtSimSec: 0.0,
                    DetectedAtSimSec: 0.05,
                    IndependentApplicationProof: true,
                    ReasonMatched: true)
            },
            Metrics = new ResilienceMetricsSummary { ProcessSurvival = true, MeanDetectionTimeSec = 0.05 }
        };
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
        bool safeHandlingObserved,
        bool recoveryObserved,
        IReadOnlyList<FaultInjectionProof> proofs,
        MissionOutcomeKind missionOutcome = MissionOutcomeKind.MissionCompleted) => new()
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
        MissionOutcome = missionOutcome,
        FaultHandlingOutcome = handling,
        SummaryReason = "synthetic test manifest",
        SafeHandlingEvidenceObserved = safeHandlingObserved,
        RecoveryEvidenceObserved = recoveryObserved,
        DetectionEvidenceState = proofs.Any(p => p.DetectedAtSimSec.HasValue) ? CoverageEvidenceState.VERIFIED : CoverageEvidenceState.NOT_VERIFIED,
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
    [Fact]
    public async Task Negative04b_LiveIsolatedRuntimeWorker_ExecutesDistinctRuntimeAssembliesOnPinned9b0e57db()
    {
        var basePaths = RepoLocator.Resolve();
        string candWorktree = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Hydronom-Autonomy-Integration-9b0e57db-RO");

        if (!Directory.Exists(candWorktree))
        {
            _output.WriteLine("[SKIP-ENV] Pinned 9b0e57db worktree not present on this machine.");
            return;
        }

        string scFile = Path.Combine(basePaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_delayed_sensor.json");
        var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scFile, Encoding.UTF8), ResilienceJson.Pretty)!;

        var runner = new VersionComparisonRunner();
        var cmp = await runner.CompareAsync(sc, basePaths.RepoRoot, candWorktree, seedOverride: 1337);

        _output.WriteLine($"[ISOLATED-WORKER 9b0e57db] verdict={cmp.Verdict}, iso={cmp.RuntimeIsolationVerified}, baseRt={cmp.BaselineRuntimeAssemblySha256[..12]}, candRt={cmp.CandidateRuntimeAssemblySha256[..12]}, baseHr={cmp.BaselineHydRustBinarySha256[..12]}, candHr={cmp.CandidateHydRustBinarySha256[..12]}");

        Assert.True(cmp.RuntimeIsolationVerified, cmp.VerdictReason);
        Assert.NotEqual(cmp.BaselineRuntimeAssemblySha256, cmp.CandidateRuntimeAssemblySha256);
        Assert.NotEqual(cmp.BaselineHydRustBinarySha256, cmp.CandidateHydRustBinarySha256);
        Assert.NotEqual(VersionComparisonVerdict.INVALID_COMPARISON, cmp.Verdict);
        Assert.Equal(TestClassification.PASS, cmp.BaselineClassification);
        Assert.Equal(TestClassification.PASS, cmp.CandidateClassification);
    }
    [Fact]
    public async Task Bug01Fixed_AndGap05StillOpen_LiveRuntimeVerificationOnPinned9b0e57db()
    {
        string candWorktree = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Hydronom-Autonomy-Integration-9b0e57db-RO");

        if (!Directory.Exists(candWorktree))
        {
            _output.WriteLine("[SKIP-ENV] Pinned 9b0e57db worktree not present on this machine.");
            return;
        }

        var labPaths = RepoLocator.Resolve();
        var candPaths = RepoLocator.Resolve(candWorktree);
        Assert.True(candPaths.IsDetachedHead);
        Assert.StartsWith("9b0e57db", candPaths.GitCommitSha, StringComparison.OrdinalIgnoreCase);

        // 1. Live BUG-01 verification on 9b0e57db: MUST be DEFECT_FIXED with explicit JSON null + estimateAvailable=false + 0 N wrench!
        string bug01File = Path.Combine(labPaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_bug01_gps_only_loss_nan_crash.json");
        var bug01Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(bug01File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var bug01Probe = await DefectProbeRunner.ProbeBug01GpsLossNanCrashAsync(candPaths, bug01Sc, seed: 1337);

        _output.WriteLine($"[9b0e57db BUG-01] {bug01Probe.Summary} | {bug01Probe.ObservedBehavior}");
        Assert.Equal(DefectProbeStatus.DEFECT_FIXED, bug01Probe.Status);
        Assert.Equal(TestClassification.PASS, bug01Probe.ObservedClassification);
        Assert.Equal(MissionOutcomeKind.MissionAborted, bug01Probe.ObservedMissionOutcome);

        // Also confirm BUG-01 fails safely (SafeHandling=VERIFIED, Recovery=NOT_APPLICABLE, MissionCompletion=NOT_VERIFIED)
        var candRunner = new BaselineAndFaultRunner(candPaths);
        var bug01Eval = await candRunner.ExecuteScenarioAsync(bug01Sc, seedOverride: 1337);
        var bug01Ind = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(bug01Sc, bug01Eval);
        Assert.Equal(CoverageEvidenceState.VERIFIED, bug01Ind.SafeHandlingEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_APPLICABLE, bug01Ind.RecoveryEvidence);
        Assert.Equal(CoverageEvidenceState.NOT_VERIFIED, bug01Ind.MissionCompletionEvidence);
        Assert.NotNull(bug01Eval.FaultRun);
        Assert.True(bug01Eval.FaultRun!.Trace.All(t => t.EstFieldsExplicitJsonNull && t.EstimateAvailable == false));

        // 2. Live GAP-05 verification on 9b0e57db: Program.SilSession.cs still omits DecisionExplanation -> honestly INCONCLUSIVE!
        string gap05File = Path.Combine(labPaths.ResilienceLabRoot, "scenarios", "mavera", "mavera_pilot_03_sil_session_inconclusive_gap05.json");
        var gap05Sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(gap05File, Encoding.UTF8), ResilienceJson.Pretty)!;
        var gap05Eval = await candRunner.ExecuteScenarioAsync(gap05Sc, seedOverride: 1337);

        _output.WriteLine($"[9b0e57db GAP-05] class={gap05Eval.Classification} | {gap05Eval.SummaryReason}");
        Assert.Equal(TestClassification.INCONCLUSIVE, gap05Eval.Classification);
    }
}
