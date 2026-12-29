using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.State;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Time;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Telemetry;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-S01 dual state source separation tests (Truth vs Estimated Decision View).
/// Proves:
/// 1. In EstimatedOnly mode, mission execution advances using ONLY accepted estimates with DecisionTruthReadCount == 0.
/// 2. Every decision step records explicit EstimationRevision or an explicit rejection code.
/// 3. Missing or stale estimates NEVER fall back to SimulationTruth.
/// 4. TruthAccessForbiddingReader throws UnauthorizedTruthAccessException on any forbidden decision truth access.
/// 5. Read-only referee reads truth without mutating state or incrementing decision truth access counters.
/// </summary>
public sealed class DualStateSourceBoundaryTests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EstimatedOnlyPolicy_RejectsMissingOrStaleEstimate_AndNeverTouchesTruth()
    {
        var registry = new DualStateSourceRegistry(
            policy: DecisionStateSourcePolicy.EstimatedOnly,
            throwOnDecisionTruthRead: true);

        var truthState = VehicleState.Zero with { Position = new Vec3(5.0, 1.0, 0.0) };
        registry.PublishTruth(truthState, FixedEpochUtc, "digest-abc");

        // 1. No accepted estimate yet -> explicit rejection, zero truth reads
        bool okMissing = registry.TryReadForDecision(1, FixedEpochUtc, TimeSpan.FromMilliseconds(500), out _, out var provMissing);
        Assert.False(okMissing);
        Assert.False(provMissing.Accepted);
        Assert.Equal("ESTIMATED_STATE_UNAVAILABLE", provMissing.ReasonCode);
        Assert.Null(provMissing.EstimationRevision);
        Assert.Equal(0, registry.DecisionTruthReadCount);

        // 2. Publish accepted estimate with measurable offset from truth (simulated sensor/fusion noise)
        var estState = VehicleState.Zero with { Position = new Vec3(4.85, 1.05, 0.0) };
        registry.PublishAcceptedEstimate(42, estState, FixedEpochUtc, confidence: 0.92, estimatorId: "ekf-v1");

        bool okFresh = registry.TryReadForDecision(2, FixedEpochUtc.AddMilliseconds(100), TimeSpan.FromMilliseconds(500), out var readState, out var provFresh);
        Assert.True(okFresh);
        Assert.True(provFresh.Accepted);
        Assert.Equal(42L, provFresh.EstimationRevision);
        Assert.Equal("ekf-v1", provFresh.EstimatorId);
        Assert.Equal(estState.Position, readState.Position);
        Assert.Equal(0, registry.DecisionTruthReadCount);
        Assert.Equal(1, registry.DecisionEstimateReadCount);

        // 3. Estimate becomes stale -> explicit rejection, NEVER falls back to truth!
        bool okStale = registry.TryReadForDecision(3, FixedEpochUtc.AddSeconds(2), TimeSpan.FromMilliseconds(500), out _, out var provStale);
        Assert.False(okStale);
        Assert.Equal("ESTIMATED_STATE_STALE_OR_INVALID", provStale.ReasonCode);
        Assert.Equal(("STALE", 2000.0, 500.0, 42L), (provStale.Rejection, provStale.StateAgeMs, provStale.MaxStateAgeMs, provStale.EstimationRevision));
        Assert.Equal(0, registry.DecisionTruthReadCount);

        // 4. Read-only referee inspects truth error without affecting decision truth read counter
        ISimulationTruthReferee referee = registry;
        var truthSnapshot = referee.ReadTruthSnapshot();
        Assert.NotNull(truthSnapshot);
        Assert.Equal(truthState.Position, truthSnapshot!.State.Position);
        Assert.Equal(1, referee.RefereeReadCount);
        Assert.Equal(0, registry.DecisionTruthReadCount);

        // 5. Negative counter-example: TruthAccessForbiddingReader throws immediately when accessed
        var guard = new TruthAccessForbiddingReader();
        Assert.Throws<UnauthorizedTruthAccessException>(() => guard.ReadTruthSnapshot());
        Assert.Equal(1, guard.ForbiddenAttemptCount);
    }

    /// <summary>The decision evidence names the original measurement with its own time, and nothing that is missing is filled in.</summary>
    [Fact]
    public void OperationalEstimate_KeepsMeasurementIdentityRatesAndTime()
    {
        var registry = new DualStateSourceRegistry(DecisionStateSourcePolicy.EstimatedOnly);
        var gps = new FusionObservation("s-7", "gps0", "gps", SensorDataKind.Gps, FixedEpochUtc.AddMilliseconds(-400), null);
        var evidence = new FusionTemporalEvidence(FusionInputDomain.ProceduralSimulation, FixedEpochUtc, FixedEpochUtc.AddMilliseconds(-400), FixedEpochUtc,
            new(FusionComponentMode.Held, gps), default, default, default, default, default, default, default);
        var state = VehicleOperationalState.CreateInitial("v") with
        {
            TimestampUtc = FixedEpochUtc, SourceKind = VehicleStateSourceKind.CSharpEstimator, Confidence = 0.9, TemporalEvidence = evidence,
            Attitude = VehicleAttitude.Zero with { RollRateDegSec = 12, PitchRateDegSec = -7 }
        };
        Assert.NotNull(registry.PublishAcceptedOperationalEstimate(3, state));
        Assert.True(registry.TryReadForDecision(1, FixedEpochUtc.AddMilliseconds(50), TimeSpan.FromMilliseconds(500), out var read, out var source));
        Assert.Equal((12.0, -7.0), (read.AngularVelocity.X, read.AngularVelocity.Y));
        Assert.Equal((3L, 50.0), (source.EstimationRevision, source.StateAgeMs));
        Assert.Equal(gps, source.Evidence!.Value.HorizontalPosition.Observation);
        Assert.Null(source.Evidence.Value.VerticalPosition.Observation);

        Assert.False(registry.TryReadForDecision(2, FixedEpochUtc.AddMilliseconds(-1), TimeSpan.FromMilliseconds(500), out _, out var early));
        Assert.Equal("FROM_THE_FUTURE", early.Rejection);
        Assert.Null(registry.PublishAcceptedOperationalEstimate(4, state with { TimestampUtc = default }));
        Assert.Equal(3, registry.CurrentEstimate!.EstimationRevision);
    }

    [Fact]
    public async Task RealRuntimeAutonomyHost_InEstimatedOnlyMode_AdvancesMissionWithZeroDecisionTruthReads()
    {
        var repoRoot = FindRepoRoot();
        var profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var publisher = new NoopTelemetryPublisher();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Simulation:AllowExternalPoseOverride"] = "false",
                ["SensorSource:Type"] = "None",
                ["SensorSource:PreferExternal"] = "false",
                ["MotorController:Type"] = "Mock",
                ["AI:Provider"] = "disabled",
                ["ScenarioRuntime:Enabled"] = "false",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfilesRoot"] = profilesRoot,
                ["VehicleProfile:ProfileId"] = "hydronom_surface_mk1",
                ["VehicleProfile:VehicleId"] = "hydronom-surface-mk1",
                ["Runtime:DecisionStateMode"] = "EstimatedOnly",
                ["Runtime:EnforceMissionObservability"] = "true",
                ["Runtime:TickMs"] = "100",
                ["Runtime:UseSyntheticStateWhenNoExternal"] = "true",
                ["Runtime:Scheduler:AnalysisHz"] = "10",
                ["Runtime:Scheduler:PlanningHz"] = "10",
                ["Runtime:Scheduler:DecisionHz"] = "10",
                ["Runtime:Scheduler:ControlHz"] = "10",
                ["Runtime:Scheduler:ActuatorCommandHz"] = "10",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:TelemetrySummary:LogEvery"] = "100",
                ["Runtime:TelemetrySummary:StateAuthority:MinConfidence"] = "0.45",
                ["Control:Limiter:ThrottleRatePerSec"] = "50.0",
                ["Control:Limiter:RudderRatePerSec"] = "20.0",
                ["Logging:Mode"] = "Compact",
                ["Logging:LoopEvery"] = "100",
                ["Logging:HeartbeatEvery"] = "100"
            })
            .Build();

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false,
            telemetryPublisherOverride: publisher);

        await host.InitializeAsync();
        Assert.Equal(DecisionStateSourcePolicy.EstimatedOnly, host.DualStateSources.Policy);
        Assert.True(host.CommandServer.TryArmDirect());
        host.Tasks.SetTask(new TaskDefinition("est_only_wp", new Vec3(10.0, 0.0, 0.0)));

        // Step 0: before the first telemetry pipeline tick produces an accepted estimate,
        // EstimatedOnly mode must explicitly reject decision rather than touching SimulationTruth!
        var firstStep = await host.StepOnceAsync();
        Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount);

        // Subsequent steps: TelemetryPipeline.StateStore produces accepted estimates and the vehicle advances
        // with ZERO decision reads from SimulationTruth!
        RuntimeAutonomyStepResult? lastStep = firstStep;
        int acceptedEstimatedDecisions = 0;
        for (int i = 0; i < 15; i++)
        {
            lastStep = await host.StepOnceAsync();
            Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount);
            if (lastStep.LastDecisionStateProvenance is { Accepted: true, EstimationRevision: > 0 })
                acceptedEstimatedDecisions++;
        }

        Assert.True(acceptedEstimatedDecisions > 0, "Expected live RuntimeAutonomyHost to make accepted estimated decisions.");
        Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount);
        Assert.True(host.DualStateSources.DecisionEstimateReadCount > 0);
        Assert.True(lastStep!.State.Position.X > 0.01, $"Expected EstimatedOnly mission to advance forward, got X={lastStep.State.Position.X:F4}.");
    }

    private sealed class NoopTelemetryPublisher : IRuntimeTelemetryPublisher
    {
        public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }
}
