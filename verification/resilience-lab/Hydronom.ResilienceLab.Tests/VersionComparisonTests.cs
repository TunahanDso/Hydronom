using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// HYD-RL-15 — Cross-version Hydronom commit comparison tests (verdict taxonomy + live main vs autonomy-integration check).
/// </summary>
public sealed class VersionComparisonTests
{
    private readonly ITestOutputHelper _output;

    public VersionComparisonTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(TestClassification.FAIL, TestClassification.PASS, VersionComparisonVerdict.IMPROVED)]
    [InlineData(TestClassification.PASS, TestClassification.FAIL, VersionComparisonVerdict.REGRESSED)]
    [InlineData(TestClassification.PASS, TestClassification.PASS, VersionComparisonVerdict.UNCHANGED)]
    [InlineData(TestClassification.PASS, TestClassification.INCONCLUSIVE, VersionComparisonVerdict.INCONCLUSIVE)]
    [InlineData(TestClassification.UNSUPPORTED, TestClassification.UNSUPPORTED, VersionComparisonVerdict.UNSUPPORTED)]
    [InlineData(TestClassification.INVALID_CONFIGURATION, TestClassification.PASS, VersionComparisonVerdict.INVALID_COMPARISON)]
    public void EvaluateComparison_ProducesExactRequiredVerdictTaxonomy(
        TestClassification baseCls,
        TestClassification candCls,
        VersionComparisonVerdict expectedVerdict)
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "ver_tax",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(5, 0, 0) } }
        };

        var bEval = StubEval(sc, baseCls, MissionOutcomeKind.MissionCompleted);
        var cEval = StubEval(sc, candCls, MissionOutcomeKind.MissionCompleted);

        var cmp = VersionComparisonRunner.EvaluateComparison(sc, "503438b6", "659868a6", bEval, cEval);
        Assert.Equal(expectedVerdict, cmp.Verdict);
    }

    [Fact]
    public async Task LiveCrossVersionComparison_MainVsAutonomyIntegration_DetectsYelkinImprovement()
    {
        var mainPaths = RepoLocator.Resolve();
        string candRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Hydronom-Autonomy-Integration-RO");
        if (!Directory.Exists(candRoot))
            return; // Skip only if optional RO worktree is absent on another developer machine.

        string scPath = Path.Combine(mainPaths.ResilienceLabRoot, "scenarios", "yelkin", "yelkin_reduced_and_oscillating_wind.json");
        var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scPath, Encoding.UTF8), ResilienceJson.Pretty)!;

        var comparator = new VersionComparisonRunner();
        var result = await comparator.CompareAsync(sc, mainPaths.RepoRoot, candRoot, seedOverride: 1337);
        _output.WriteLine($"[HYD-RL-15 Yelkin] {result.BaselineCommitSha[..8]}({result.BaselineClassification}) -> {result.CandidateCommitSha[..8]}({result.CandidateClassification}) => {result.Verdict}: {result.VerdictReason}");

        Assert.Equal(VersionComparisonVerdict.IMPROVED, result.Verdict);
        Assert.Equal(TestClassification.PASS, result.CandidateClassification);
        Assert.Equal(0, result.Dimensions.CandidateOrphanCount);
    }

    private static ExperimentEvaluationResult StubEval(ScenarioDefinition sc, TestClassification cls, MissionOutcomeKind mo) => new()
    {
        ExperimentRunId = $"stub_{cls}",
        ScenarioId = sc.ScenarioId,
        Title = sc.Title,
        VehicleFamily = sc.VehicleFamily,
        VehicleProfile = sc.VehicleProfile,
        Seed = 1337,
        ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
        Classification = cls,
        MissionOutcome = mo,
        FaultHandlingOutcome = cls == TestClassification.PASS ? FaultHandlingOutcomeKind.Recovered : FaultHandlingOutcomeKind.NotEvaluated,
        SummaryReason = cls.ToString(),
        Metrics = new ResilienceMetricsSummary { ProcessSurvival = cls == TestClassification.PASS }
    };
}
