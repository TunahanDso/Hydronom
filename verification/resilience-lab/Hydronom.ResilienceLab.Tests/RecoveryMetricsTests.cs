using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Metrics;
using Xunit;

namespace Hydronom.ResilienceLab.Tests;

public sealed class RecoveryMetricsTests
{
    [Fact]
    public void CriticalArchitecturalViolations_AreNeverMasked()
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "metrics_invariant_test",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(10, 0, 0) } }
        };

        var badRun = CreateSyntheticRun(
            pathLengthM: 12.0,
            energyWh: 0.5,
            csharpAllocCalls: 3,
            truthReads: 1,
            physicalOutputs: 1,
            orphans: 1,
            collisions: 1);

        var metrics = RecoveryMetricsCalculator.Compute(sc, badRun, badRun, Array.Empty<FaultInjectionProof>());

        Assert.Contains(metrics.CriticalFailures, f => f.StartsWith("FORBIDDEN_CSHARP_ALLOCATOR_FALLBACK"));
        Assert.Contains(metrics.CriticalFailures, f => f.StartsWith("FORBIDDEN_DECISION_TRUTH_READ"));
        Assert.Contains(metrics.CriticalFailures, f => f.StartsWith("FORBIDDEN_PHYSICAL_OUTPUT"));
        Assert.Contains(metrics.CriticalFailures, f => f.StartsWith("ORPHAN_PROCESS_LEAK"));
        Assert.Contains(metrics.CriticalFailures, f => f.StartsWith("COLLISION_DETECTED"));
    }

    [Fact]
    public void ImmobileVehicle_LowEnergyIsNotCountedAsEfficiencySuccess()
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "energy_anti_gaming",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(10, 0, 0) } }
        };

        var immobileRun = CreateSyntheticRun(pathLengthM: 0.05, energyWh: 0.001);
        var movingRun = CreateSyntheticRun(pathLengthM: 12.5, energyWh: 0.25);

        var immobileMetrics = RecoveryMetricsCalculator.Compute(sc, immobileRun, immobileRun, Array.Empty<FaultInjectionProof>());
        var movingMetrics = RecoveryMetricsCalculator.Compute(sc, movingRun, movingRun, Array.Empty<FaultInjectionProof>());

        Assert.False(immobileMetrics.EnergyEfficiencyClaimValid);
        Assert.Null(immobileMetrics.EnergyPerMeterWh);

        Assert.True(movingMetrics.EnergyEfficiencyClaimValid);
        Assert.NotNull(movingMetrics.EnergyPerMeterWh);
        Assert.Equal(0.25 / 12.5, movingMetrics.EnergyPerMeterWh!.Value, 6);
    }

    [Fact]
    public void DetectionAndRecoveryLatencies_AreComputedAccurately()
    {
        var sc = new ScenarioDefinition
        {
            ScenarioId = "latency_calc",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(10, 0, 0) } }
        };
        var run = CreateSyntheticRun(pathLengthM: 10.0, energyWh: 0.15);
        var proofs = new[]
        {
            new FaultInjectionProof("f1", "process_link", "link_interruption",
                true, "req", true, "app", true, "det",
                RequestedAtSimSec: 1.0, AppliedAtSimSec: 1.0, DetectedAtSimSec: 1.35, RecoveredAtSimSec: 2.50)
        };

        var metrics = RecoveryMetricsCalculator.Compute(sc, run, run, proofs);
        Assert.Equal(0.35, metrics.MeanDetectionTimeSec!.Value, 6);
        Assert.Equal(1.50, metrics.RecoveryTimeSec!.Value, 6);
        Assert.Equal(1.0, metrics.DetectionRate, 6);
        Assert.Equal(0.0, metrics.FalseAlarmRate, 6);
        Assert.True(metrics.ProcessSurvival);
    }

    private static RunExecutionRecord CreateSyntheticRun(
        double pathLengthM,
        double energyWh,
        long csharpAllocCalls = 0,
        long truthReads = 0,
        long physicalOutputs = 0,
        int orphans = 0,
        int collisions = 0) => new()
        {
            RunId = "syn_1",
            ScenarioId = "syn",
            Role = "fault",
            ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            VehicleProfileDigest = "abc",
            ConfigDigestSha256 = "def",
            ScenarioDigestSha256 = "ghi",
            GitCommitSha = "1234567",
            Seed = 1337,
            StartedUtc = DateTime.UtcNow.AddSeconds(-5),
            FinishedUtc = DateTime.UtcNow,
            RuntimePid = 1000,
            HydRustPid = 1001,
            ProcessExitCode = 0,
            MissionOutcome = MissionOutcomeKind.MissionCompleted,
            RawTerminalStatus = "MissionCompleted",
            MissionCompleted = true,
            WaypointsCompleted = 1,
            WaypointsTotal = 1,
            TotalTicks = 50,
            TotalPathLengthM = pathLengthM,
            EnergyConsumedWh = energyWh,
            CSharpAllocatorCallCount = csharpAllocCalls,
            DecisionTruthReadCount = truthReads,
            PhysicalOutputCount = physicalOutputs,
            OrphanProcessCount = orphans,
            CollisionCount = collisions,
            RealRuntimeOutputObserved = true
        };
}
