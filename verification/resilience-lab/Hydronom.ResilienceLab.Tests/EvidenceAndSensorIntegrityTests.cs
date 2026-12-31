using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// HYD-RL-13 (Evidence Correctness) &amp; HYD-RL-14 (Sensor Configuration Integrity &amp; Defect Lifecycle Separation).
/// </summary>
public sealed class EvidenceAndSensorIntegrityTests
{
    private readonly ITestOutputHelper _output;

    public EvidenceAndSensorIntegrityTests(ITestOutputHelper output) => _output = output;

    private static ScenarioDefinition LoadScenario(ResolvedRepoPaths paths, string rel)
    {
        string full = Path.Combine(paths.ResilienceLabRoot, "scenarios", rel);
        return JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(full, Encoding.UTF8), ResilienceJson.Pretty)!;
    }

    [Fact]
    public async Task HydRl13_DelayedObservationViaPureSilSession_RequiresIndependentEvidence()
    {
        var paths = RepoLocator.Resolve();
        var sc = LoadScenario(paths, "mavera/mavera_pilot_03_sil_session_inconclusive_gap05.json");
        var runner = new BaselineAndFaultRunner(paths);

        var res = await runner.ExecuteScenarioAsync(sc, seedOverride: 1337);
        _output.WriteLine($"[HYD-RL-13 GAP-05] class={res.Classification} reason={res.SummaryReason}");

        Assert.Equal(TestClassification.PASS, res.Classification);
        var proof = Assert.Single(res.FaultProofs);
        Assert.True(proof.AllThreeStagesProven);
        Assert.Contains("Stale observation age", proof.ObservedReason ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(FaultHandlingOutcomeKind.SafeReserveHold, res.FaultHandlingOutcome);

        // Same trajectory without reason telemetry: configuration alone never proves rejection.
        var legacy = res.FaultRun! with { Trace = res.FaultRun!.Trace.Select(t =>
            t with { SilProposalExplanation = null, SilProposalReason = "NONE" }).ToArray() };
        var proofs = BaselineAndFaultRunner.BuildFaultProofs(sc, res.BaselineRun!, legacy);
        var missing = Assert.Single(proofs);
        Assert.False(missing.IndependentApplicationProof);
        Assert.False(missing.ReasonMatched);
        Assert.Equal("ConfigOnlyUnverified", missing.EvidenceSource);
        var metrics = Hydronom.ResilienceLab.Metrics.RecoveryMetricsCalculator.Compute(sc, res.BaselineRun!, legacy, proofs);
        Assert.Equal(TestClassification.INCONCLUSIVE,
            BaselineAndFaultRunner.EvaluateOutcome(sc, res.BaselineRun!, legacy, proofs, metrics).Classification);
    }

    [Fact]
    public async Task HydRl13_DelayedObservationViaRuntimeHostHydRust_MatchesExactStaleAgeRejectionExplanation()
    {
        var paths = RepoLocator.Resolve();
        var sc = LoadScenario(paths, "mavera/mavera_pilot_03_delayed_sensor.json");
        var runner = new BaselineAndFaultRunner(paths);

        var res = await runner.ExecuteScenarioAsync(sc, seedOverride: 1337);
        _output.WriteLine($"[HYD-RL-13 Host] class={res.Classification} scope={res.ExecutionScope} proofs={res.FaultProofs.Count()} reason={res.SummaryReason}");
        foreach (var proof in res.FaultProofs)
            _output.WriteLine($"Applied={proof.AppliedEvidence} | Response={proof.ResponseEvidence}");

        Assert.Equal(TestClassification.PASS, res.Classification);
        Assert.Equal(ExecutionScopeKind.ProductionHostWithHydRust, res.ExecutionScope);
        Assert.Single(res.FaultProofs);
        Assert.True(res.FaultProofs[0].AllThreeStagesProven);
        Assert.True(res.FaultProofs[0].IndependentApplicationProof);
        Assert.True(res.FaultProofs[0].ReasonMatched);
        Assert.Equal("PredictiveDecisionExplanation", res.FaultProofs[0].EvidenceSource);
        Assert.Contains("Stale observation age", res.FaultProofs[0].ObservedReason ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HydRl14_AllFiveMaveraSensorConfigurations_DistinguishOriginalVsAuxiliaryModifiedProfiles()
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);

        // 1. Original profile, GPS active -> OriginalProfile, ProfileModifiedFromOriginal=false
        var r1 = await runner.ExecuteScenarioAsync(LoadScenario(paths, "mavera/mavera_sensor_cfg_01_original_gps_active.json"));
        Assert.Equal(TestClassification.PASS, r1.Classification);
        Assert.Equal(ProfileConfigurationMode.OriginalProfile, r1.ProfileConfigMode);
        Assert.False(r1.ProfileModifiedFromOriginal);
        Assert.Empty(r1.AddedAuxiliarySensors);
        Assert.Empty(r1.RemovedSensors);

        // 2. Original profile, GPS disabled (no auxiliary Depth added) -> ModifiedSensorDisabled, ProfileModifiedFromOriginal=false
        var r2 = await runner.ExecuteScenarioAsync(LoadScenario(paths, "mavera/mavera_sensor_cfg_02_original_gps_disabled.json"));
        Assert.Equal(TestClassification.PASS, r2.Classification);
        Assert.Equal(ProfileConfigurationMode.ModifiedSensorDisabled, r2.ProfileConfigMode);
        Assert.False(r2.ProfileModifiedFromOriginal);
        Assert.Empty(r2.AddedAuxiliarySensors);
        Assert.Contains("sim_gps", r2.RemovedSensors);

        // 3. GPS disabled + Auxiliary Depth enabled -> ModifiedAuxiliarySensorAdded, ProfileModifiedFromOriginal=true!
        var r3 = await runner.ExecuteScenarioAsync(LoadScenario(paths, "mavera/mavera_sensor_cfg_03_gps_disabled_aux_depth_enabled.json"));
        Assert.Equal(TestClassification.PASS, r3.Classification);
        Assert.Equal(ProfileConfigurationMode.ModifiedAuxiliarySensorAdded, r3.ProfileConfigMode);
        Assert.True(r3.ProfileModifiedFromOriginal);
        Assert.Contains("sim_depth", r3.AddedAuxiliarySensors);
        Assert.Contains("sim_gps", r3.RemovedSensors);

        // 4. GPS and Depth both disabled
        var r4 = await runner.ExecuteScenarioAsync(LoadScenario(paths, "mavera/mavera_sensor_cfg_04_gps_and_depth_disabled.json"));
        Assert.Equal(TestClassification.PASS, r4.Classification);
        Assert.Equal(ProfileConfigurationMode.ModifiedSensorDisabled, r4.ProfileConfigMode);
        Assert.False(r4.ProfileModifiedFromOriginal);

        // 5. All measurements unavailable -> zero actuation, ESTIMATE_UNAVAILABLE
        var r5 = await runner.ExecuteScenarioAsync(LoadScenario(paths, "mavera/mavera_sensor_cfg_05_all_measurements_unavailable.json"));
        Assert.Equal(TestClassification.PASS, r5.Classification);
        Assert.Equal(ProfileConfigurationMode.ModifiedSensorDisabled, r5.ProfileConfigMode);
        Assert.Contains("sim_gps", r5.RemovedSensors);
        Assert.Contains("sim_imu", r5.RemovedSensors);
        Assert.All(r5.FaultRun!.Trace, t => Assert.Equal(0.0, t.AchievedFx, 6));

        _output.WriteLine($"HYD-RL-14 5-config matrix verified: cfg1={r1.ProfileConfigMode}, cfg2={r2.ProfileConfigMode}, cfg3={r3.ProfileConfigMode}(aux={string.Join(",", r3.AddedAuxiliarySensors)}), cfg4={r4.ProfileConfigMode}, cfg5={r5.ProfileConfigMode}.");
    }

    [Fact]
    public async Task HydRl14_DefectProbeSeparation_ReportsExactStatusWithoutPermanentBrokenPass()
    {
        var paths = RepoLocator.Resolve();
        var bug01Sc = LoadScenario(paths, "mavera/mavera_bug01_gps_only_loss_nan_crash.json");
        var probe01 = await DefectProbeRunner.ProbeBug01GpsLossNanCrashAsync(paths, bug01Sc);
        _output.WriteLine(probe01.Summary);
        // Must clearly resolve to either DEFECT_REPRODUCED or DEFECT_FIXED (never INCONCLUSIVE)
        Assert.True(probe01.Status is DefectProbeStatus.DEFECT_REPRODUCED or DefectProbeStatus.DEFECT_FIXED, probe01.Summary);

        var yelkinSc = LoadScenario(paths, "yelkin/yelkin_reduced_and_oscillating_wind.json");
        var probe02 = await DefectProbeRunner.ProbeBug02YelkinObservabilityAsync(paths, yelkinSc);
        _output.WriteLine(probe02.Summary);
        Assert.True(probe02.Status is DefectProbeStatus.DEFECT_REPRODUCED or DefectProbeStatus.DEFECT_FIXED, probe02.Summary);
    }
}
