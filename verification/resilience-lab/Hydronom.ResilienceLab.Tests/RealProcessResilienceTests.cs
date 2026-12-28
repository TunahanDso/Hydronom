using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// HYD-RL-02..12 — Real Multi-Process Production Integration Verification Tests.
/// Every test launches real separate <c>Hydronom.Runtime.dll</c> + <c>hydrust-host</c> OS processes
/// (and controlled local LinkProxy where applicable), validates 3-stage fault proof, zero C# fallback,
/// zero truth reads, zero physical outputs, and zero orphan process leaks.
/// </summary>
public sealed class RealProcessResilienceTests
{
    private readonly ITestOutputHelper _output;

    public RealProcessResilienceTests(ITestOutputHelper output) => _output = output;

    private static ScenarioDefinition LoadScenario(ResolvedRepoPaths paths, string relPath)
    {
        string full = Path.Combine(paths.ResilienceLabRoot, "scenarios", relPath);
        return JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(full, Encoding.UTF8), ResilienceJson.Pretty)
            ?? throw new InvalidOperationException($"Failed to parse {full}");
    }

    [Theory]
    [InlineData("mavera/mavera_pilot_01_normal.json")]
    [InlineData("mavera/mavera_pilot_02_gps_loss.json")]
    [InlineData("mavera/mavera_pilot_03_delayed_sensor.json")]
    [InlineData("mavera/mavera_pilot_04_low_energy.json")]
    [InlineData("mavera/mavera_pilot_05_link_interruption.json")]
    [InlineData("mavera/mavera_pilot_06_cross_current.json")]
    [InlineData("mavera/mavera_pilot_07_shutdown_restart.json")]
    public async Task MaveraPilotScenarios_PassRealTwoProcessVerificationAndSealEvidence(string relScenario)
    {
        var paths = RepoLocator.Resolve();
        var scenario = LoadScenario(paths, relScenario);
        var runner = new BaselineAndFaultRunner(paths);
        string tempArchiveRoot = Path.Combine(Path.GetTempPath(), $"hydronom_rl_e2e_{Guid.NewGuid():N}");

        try
        {
            var res = await runner.ExecuteScenarioAsync(scenario, evidenceRootDir: tempArchiveRoot, seedOverride: 1337);
            _output.WriteLine($"[{scenario.ScenarioId}] class={res.Classification} scope={res.ExecutionScope} mission={res.MissionOutcome} handling={res.FaultHandlingOutcome} reason={res.SummaryReason}");
            foreach (var p in res.FaultProofs)
                _output.WriteLine($"   proof[{p.FaultId}]: req={p.FaultRequested} app={p.FaultApplied} ({p.AppliedEvidence}) obs={p.SystemResponseObserved} ({p.ResponseEvidence})");

            Assert.Equal(TestClassification.PASS, res.Classification);
            Assert.All(res.FaultProofs, p => Assert.True(p.AllThreeStagesProven, $"{p.FaultId}: {p.AppliedEvidence} | {p.ResponseEvidence}"));
            Assert.Equal(0, res.Metrics.OrphanProcessCount);
            Assert.Empty(res.Metrics.CriticalFailures);

            // Verify sealed archive integrity
            Assert.NotNull(res.EvidenceDirectory);
            var (valid, errors, manifest) = EvidenceArchiveWriter.VerifyArchive(res.EvidenceDirectory!);
            Assert.True(valid, string.Join("; ", errors));
            Assert.NotNull(manifest);
        }
        finally
        {
            try { if (Directory.Exists(tempArchiveRoot)) Directory.Delete(tempArchiveRoot, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("mavera/mavera_link_latency_timeout.json")]
    [InlineData("mavera/mavera_link_packet_corruption.json")]
    [InlineData("mavera/mavera_actuator_asymmetric_degradation.json")]
    [InlineData("mavera/mavera_multi_current_and_low_energy.json")]
    [InlineData("mavera/mavera_multi_current_and_asymmetric_actuator.json")]
    public async Task AdvancedLinkActuatorAndMultiFaultScenarios_PassRealProcessVerification(string relScenario)
    {
        var paths = RepoLocator.Resolve();
        var scenario = LoadScenario(paths, relScenario);
        var runner = new BaselineAndFaultRunner(paths);

        var res = await runner.ExecuteScenarioAsync(scenario, seedOverride: 1337);
        _output.WriteLine($"[{scenario.ScenarioId}] class={res.Classification} mission={res.MissionOutcome} handling={res.FaultHandlingOutcome} reason={res.SummaryReason}");

        Assert.Equal(TestClassification.PASS, res.Classification);
        Assert.All(res.FaultProofs, p => Assert.True(p.AllThreeStagesProven));
        Assert.Equal(0, res.Metrics.OrphanProcessCount);
    }

    [Theory]
    [InlineData("derun/derun_underwater_current.json")]
    [InlineData("arazi/arazi_ground_slip.json")]
    [InlineData("demirag/demirag_crosswind_and_payload.json")]
    public async Task AdditionalVehicleFamilies_PassRealProcessEnvironmentalVerification(string relScenario)
    {
        var paths = RepoLocator.Resolve();
        var scenario = LoadScenario(paths, relScenario);
        var runner = new BaselineAndFaultRunner(paths);

        var res = await runner.ExecuteScenarioAsync(scenario, seedOverride: 1337);
        _output.WriteLine($"[{scenario.ScenarioId} | {scenario.VehicleFamily}] class={res.Classification} mission={res.MissionOutcome} handling={res.FaultHandlingOutcome} reason={res.SummaryReason}");

        Assert.Equal(TestClassification.PASS, res.Classification);
        Assert.All(res.FaultProofs, p => Assert.True(p.AllThreeStagesProven));
        Assert.Equal(0, res.Metrics.OrphanProcessCount);
    }

    [Fact]
    public async Task ProductionBug01_Reproducer_GpsLossWithoutDepth_DetectsRuntimeNanSerializationCrash()
    {
        // Confirms real production bug in Program.SilSession.cs:453 without masking it as PASS!
        var paths = RepoLocator.Resolve();
        var scenario = LoadScenario(paths, "mavera/mavera_bug01_gps_only_loss_nan_crash.json");
        var runner = new BaselineAndFaultRunner(paths);

        var res = await runner.ExecuteScenarioAsync(scenario, seedOverride: 1337);
        _output.WriteLine($"[BUG-01] class={res.Classification} reason={res.SummaryReason}");
        Assert.Equal(TestClassification.BLOCKED_BY_RUNTIME, res.Classification);
        Assert.NotNull(res.FaultRun);
        Assert.Contains("SIL-SESSION FAILED", res.FaultRun!.RuntimeStderrRedacted, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, res.Metrics.OrphanProcessCount);
    }

    [Fact]
    public async Task ProductionBug02_YelkinObservabilityOnMain_AbortsOnTick1_NeverFalselyPasses()
    {
        // On main (503438b6), MissionObservabilityGate rejects thrusterless Yelkin on Tick 1 (fixed on development/autonomy-integration).
        var paths = RepoLocator.Resolve();
        var scenario = LoadScenario(paths, "yelkin/yelkin_reduced_and_oscillating_wind.json");
        var runner = new BaselineAndFaultRunner(paths);

        var res = await runner.ExecuteScenarioAsync(scenario, seedOverride: 1337);
        _output.WriteLine($"[BUG-02 Yelkin on main] class={res.Classification} mission={res.MissionOutcome} reason={res.SummaryReason}");
        Assert.NotEqual(TestClassification.PASS, res.Classification);
        Assert.Equal(MissionOutcomeKind.MissionAborted, res.MissionOutcome);
        Assert.Equal(0, res.Metrics.OrphanProcessCount);
    }

    [Fact]
    public async Task DeterministicReplayAndArchiveComparison_ReproduceIdenticalMaveraBaseline()
    {
        var paths = RepoLocator.Resolve();
        var scenario = LoadScenario(paths, "mavera/mavera_pilot_01_normal.json");
        var runner = new BaselineAndFaultRunner(paths);
        string tempRoot = Path.Combine(Path.GetTempPath(), $"hydronom_rl_replay_{Guid.NewGuid():N}");

        try
        {
            var res = await runner.ExecuteScenarioAsync(scenario, evidenceRootDir: tempRoot, seedOverride: 2026);
            Assert.Equal(TestClassification.PASS, res.Classification);
            Assert.NotNull(res.EvidenceDirectory);

            var replay = await EvidenceReplayer.ReplayArchiveAsync(res.EvidenceDirectory!, paths, verifyOnly: false);
            Assert.True(replay.IntegrityValid);
            Assert.True(replay.DeterministicMatch, string.Join("; ", replay.Notes));
            Assert.True(replay.MaxPositionDivergenceM < 1e-6, $"Expected deterministic replay <1e-6m, got {replay.MaxPositionDivergenceM:E3}m");

            string exportDir = Path.Combine(tempRoot, "exported");
            int exported = EvidenceReplayer.ExportArchives(tempRoot, exportDir, "all");
            Assert.Equal(1, exported);
            Assert.True(File.Exists(Path.Combine(exportDir, "resilience_export.csv")));
            Assert.True(File.Exists(Path.Combine(exportDir, "resilience_intelligence_lab_bundle.json")));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
