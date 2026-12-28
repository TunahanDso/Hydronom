using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// P1 Verification Tests — HYD-RL-16 (Failure Timeline), HYD-RL-17 (Determinism Verification),
/// HYD-RL-18 (Resource &amp; Performance Monitoring), HYD-RL-19 (Scenario Inventory).
/// </summary>
public sealed class P1DiagnosticsAndDeterminismTests
{
    private readonly ITestOutputHelper _output;

    public P1DiagnosticsAndDeterminismTests(ITestOutputHelper output) => _output = output;

    private static ScenarioDefinition LoadScenario(ResolvedRepoPaths paths, string rel)
    {
        string full = Path.Combine(paths.ResilienceLabRoot, "scenarios", rel);
        return JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(full, Encoding.UTF8), ResilienceJson.Pretty)!;
    }

    [Fact]
    public async Task HydRl16_FailureTimeline_CapturesCausalSequenceWithoutFabricatingMissingEvents()
    {
        var paths = RepoLocator.Resolve();
        var sc = LoadScenario(paths, "mavera/mavera_pilot_05_link_interruption.json");
        var runner = new BaselineAndFaultRunner(paths);
        string tempArchive = Path.Combine(Path.GetTempPath(), $"hyd_tl_{Guid.NewGuid():N}");

        try
        {
            var eval = await runner.ExecuteScenarioAsync(sc, evidenceRootDir: tempArchive, seedOverride: 1337);
            Assert.Equal(TestClassification.PASS, eval.Classification);

            var timeline = FailureTimelineBuilder.Build(eval);
            Assert.Equal(FailureTimelineV1.CurrentSchemaId, timeline.SchemaId);
            Assert.Contains(timeline.Events, e => e.EventType == "FaultRequested");
            Assert.Contains(timeline.Events, e => e.EventType == "FaultApplied" && e.EvidenceSource == "LinkProxyEventLog");
            Assert.Contains(timeline.Events, e => e.EventType == "FirstHealthDegradation");
            Assert.Contains(timeline.Events, e => e.EventType == "MissionTerminalState");
            // Link interruption fails closed and does NOT recover -> RecoveryComplete MUST NOT be fabricated!
            Assert.DoesNotContain(timeline.Events, e => e.EventType == "RecoveryComplete");

            // Sealed archive must include failure_timeline.json and verify SHA-256 cleanly
            Assert.True(File.Exists(Path.Combine(eval.EvidenceDirectory!, "failure_timeline.json")));
            var (valid, errors, _) = EvidenceArchiveWriter.VerifyArchive(eval.EvidenceDirectory!);
            Assert.True(valid, string.Join("; ", errors));

            _output.WriteLine($"HYD-RL-16 Timeline events ({timeline.Events.Count}): {string.Join(" -> ", timeline.Events.Select(e => $"{e.EventType}@{e.Tick}"))}");
        }
        finally
        {
            try { if (Directory.Exists(tempArchive)) Directory.Delete(tempArchive, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("mavera/mavera_pilot_01_normal.json")]
    [InlineData("mavera/mavera_pilot_06_cross_current.json")]
    [InlineData("derun/derun_underwater_current.json")]
    [InlineData("arazi/arazi_ground_slip.json")]
    public async Task HydRl17_DeterminismVerifier_ConfirmsBitExactReproducibilityAcrossFamilies(string relScenario)
    {
        var paths = RepoLocator.Resolve();
        var sc = LoadScenario(paths, relScenario);
        var verifier = new DeterminismVerifier(paths);

        var report = await verifier.VerifyAsync(sc, repetitions: 2, seedOverride: 1337);
        _output.WriteLine($"[HYD-RL-17 {sc.ScenarioId}] {report.Summary}");

        Assert.True(report.IsDeterministic, report.Summary);
        Assert.True(report.TerminalStateIdentical);
        Assert.True(report.TickCountIdentical);
        Assert.Null(report.FirstDivergenceTick);
        Assert.Equal(2, report.SeparatedNonDeterministicFields.Count);
        Assert.NotEqual(report.SeparatedNonDeterministicFields[0].RunId, report.SeparatedNonDeterministicFields[1].RunId);
    }

    [Fact]
    public void HydRl17_DeterminismVerifier_PinpointsFirstDivergentTickAndComponent()
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "det_div_unit",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(5, 0, 0) } }
        };

        var t0 = new TickTraceRecord(0, 0.05, 100, 101, sc.VehicleProfile, "v", "AUTO", 1, 0, 0, 0, 1, false, false, "OK", 10, 0, 0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.001, 50, 0, 0, 0, false, false, false, "NONE", "Navigate", "OK");
        var t1a = t0 with { Tick = 1, SimTimeSec = 0.10, AchievedFx = 10.0 };
        var t1b = t0 with { Tick = 1, SimTimeSec = 0.10, AchievedFx = 12.5 };

        var e1 = MakeStubEval(sc, new[] { t0, t1a });
        var e2 = MakeStubEval(sc, new[] { t0, t1b });

        var report = DeterminismVerifier.CompareEvaluations(sc, new[] { e1, e2 });
        Assert.False(report.IsDeterministic);
        Assert.Equal(1L, report.FirstDivergenceTick);
        Assert.Equal("HydRustVirtualActuator", report.FirstDivergenceComponent);
        Assert.Equal("AchievedForceN", report.FirstDivergenceChannel);
    }

    [Fact]
    public async Task HydRl18_ResourceAndPerformanceMonitor_CapturesRealProcessMetricsAndLatencies()
    {
        var paths = RepoLocator.Resolve();
        var sc = LoadScenario(paths, "mavera/mavera_pilot_06_cross_current.json");
        var runner = new BaselineAndFaultRunner(paths);

        var eval = await runner.ExecuteScenarioAsync(sc, seedOverride: 1337);
        Assert.Equal(TestClassification.PASS, eval.Classification);
        Assert.NotNull(eval.FaultRun?.ResourceMetrics);

        var rm = eval.FaultRun!.ResourceMetrics!;
        _output.WriteLine($"[HYD-RL-18] samples={rm.SampleCount} peakWS={rm.WorkingSetBytesPeak / (1024.0 * 1024.0):F1}MB wall={rm.WallRuntimeDurationSec:F2}s sim={rm.SimulationDurationSec:F2}s rtf={rm.RealTimeFactor:F1}x p50={rm.TickLatencyP50Ms:F4}ms p95={rm.TickLatencyP95Ms:F4}ms p99={rm.TickLatencyP99Ms:F4}ms orphans={rm.OrphanProcessCount}");

        Assert.Equal("System.Diagnostics.Process", rm.MeasurementSource);
        Assert.True(rm.WallRuntimeDurationSec > 0.0);
        Assert.True(rm.SimulationDurationSec > 0.0);
        Assert.True(rm.RealTimeFactor > 0.0);
        Assert.Equal(0, rm.OrphanProcessCount);
        Assert.NotNull(rm.TickLatencyP50Ms);
        Assert.NotNull(rm.TickLatencyP95Ms);
        Assert.NotNull(rm.TickLatencyP99Ms);
        Assert.True(rm.TickLatencyP99Ms >= rm.TickLatencyP50Ms);
    }

    [Fact]
    public void HydRl19_ScenarioInventory_CategorizesAllScenariosHonestly()
    {
        var paths = RepoLocator.Resolve();
        var inv = RegressionCampaignRunner.BuildInventory(Path.Combine(paths.ResilienceLabRoot, "scenarios"));

        Assert.True(inv.Count >= 29);
        Assert.Contains(inv, i => i.Category == ScenarioInventoryCategory.ProductionSil);
        Assert.Contains(inv, i => i.Category == ScenarioInventoryCategory.Unsupported);
        Assert.Contains(inv, i => i.Category == ScenarioInventoryCategory.Blocked);
    }

    private static ExperimentEvaluationResult MakeStubEval(ScenarioDefinition sc, IReadOnlyList<TickTraceRecord> trace) => new()
    {
        ExperimentRunId = $"det_{Guid.NewGuid():N}",
        ScenarioId = sc.ScenarioId,
        Title = sc.Title,
        VehicleFamily = sc.VehicleFamily,
        VehicleProfile = sc.VehicleProfile,
        Seed = 1337,
        ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
        Classification = TestClassification.PASS,
        MissionOutcome = MissionOutcomeKind.MissionCompleted,
        FaultHandlingOutcome = FaultHandlingOutcomeKind.NotApplicable,
        SummaryReason = "OK",
        Metrics = new ResilienceMetricsSummary { ProcessSurvival = true },
        BaselineRun = new RunExecutionRecord
        {
            RunId = $"r_{Guid.NewGuid():N}",
            ScenarioId = sc.ScenarioId,
            Role = "baseline",
            ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
            VehicleFamily = sc.VehicleFamily,
            VehicleProfile = sc.VehicleProfile,
            VehicleProfileDigest = "d",
            ConfigDigestSha256 = "c",
            ScenarioDigestSha256 = "s",
            GitCommitSha = "sha",
            Seed = 1337,
            StartedUtc = DateTime.UtcNow,
            FinishedUtc = DateTime.UtcNow,
            MissionOutcome = MissionOutcomeKind.MissionCompleted,
            RawTerminalStatus = "MissionCompleted",
            TotalTicks = trace.Count,
            Trace = trace,
            RealRuntimeOutputObserved = true
        }
    };
}
