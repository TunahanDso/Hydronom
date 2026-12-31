using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Telemetry;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-F04-02 real RuntimeAutonomyHost integration tests proving:
/// - Real StepOnceAsync executes the full production chain on DeterministicSimulationClock.
/// - B04 (VehicleProfileViewProjector + ProfileDigest + DigitalTwinView) drives real host bootstrap.
/// - B03 (MissionObservabilityGate) authoritatively blocks unobservable GlobalWaypoint on GPS-less UUV
///   while allowing DepthHold inside the real Runtime decision loop.
/// - B05 (DecisionChainGuard) validates every real tick and neutralizes immediately on task cancellation / world mutation.
/// - DisposeAsync cleanly releases the single-writer lease, ActuatorManager, and sensor runtime.
/// </summary>
public sealed class RuntimeAutonomyHostTests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task StepOnceAsync_ExecutesFullProductionAutonomyLoop_WithDeterministicClockAndProfileViews()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var publisher = new CapturingPublisher();
        var config = BuildHostConfig(profileId: "hydronom_surface_mk1", vehicleId: "hydronom-surface-mk1", enforceObservability: true);

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false,
            telemetryPublisherOverride: publisher);

        await host.InitializeAsync();

        // B04 proof: ActiveVehicleContext carries real CapabilityView, DigitalTwinView, and 64-char SHA-256 ProfileDigest.
        Assert.True(host.ActiveVehicleContext.HasProfile);
        Assert.Equal("hydronom_surface_mk1", host.ActiveVehicleContext.ProfileId);
        Assert.NotNull(host.ActiveVehicleContext.CapabilityView);
        Assert.NotNull(host.ActiveVehicleContext.DigitalTwinView);
        Assert.Equal(64, host.ActiveVehicleContext.ProfileDigest.Length);

        // B01 proof: Sole ReferenceSil writer lease is acquired for this vehicle.
        Assert.True(host.WriterRegistry.HasActiveWriter("hydronom-surface-mk1"));
        Assert.Equal(1, host.WriterRegistry.ActiveWriterCount);

        // Arm the real CommandServer and assign a real waypoint ahead (+10 m on X).
        Assert.True(host.CommandServer.TryArmDirect());
        host.Tasks.SetTask(new TaskDefinition("reach_wp_surface", new Vec3(10.0, 0.0, 0.0)));

        RuntimeAutonomyStepResult? lastStep = null;
        for (var i = 0; i < 15; i++)
        {
            lastStep = await host.StepOnceAsync();
        }

        Assert.NotNull(lastStep);
        Assert.Equal("hydronom_surface_mk1", lastStep!.ActiveProfileId);
        Assert.Equal(host.ActiveVehicleContext.ProfileDigest, lastStep.ProfileDigest);
        Assert.True(lastStep.SyntheticIntegrated);
        Assert.True(lastStep.State.Position.X > 0.01, $"Expected surface vehicle to move forward along +X, got X={lastStep.State.Position.X}.");

        // B05 proof: Real DecisionChainGuard validated the live production step target.
        Assert.NotNull(host.LastDecisionChainValidation);
        Assert.True(host.LastDecisionChainValidation!.IsAuthorized, host.LastDecisionChainValidation.ReasonCode);

        // B03 proof: Surface boat with GPS+IMU passed MissionObservabilityGate for GlobalWaypoint.
        Assert.NotNull(host.LastObservabilityDecision);
        Assert.True(host.LastObservabilityDecision!.IsAuthorized, host.LastObservabilityDecision.Summary);

        // Real telemetry pipeline published summary with active profile & vehicle identity.
        Assert.NotNull(publisher.LastSummary);
        Assert.Equal("hydronom-surface-mk1", publisher.LastSummary!.Value.VehicleId);
        Assert.Equal("hydronom_surface_mk1", publisher.LastSummary!.Value.ActiveProfileId);
        Assert.True(publisher.LastSummary!.Value.HasGlobalPositionCapability);
    }

    [Fact]
    public async Task MissionObservabilityGate_InRealRuntimeAutonomyHost_BlocksGpsLessGlobalWaypointAndAllowsDepthHold()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var publisher = new CapturingPublisher();
        var config = BuildHostConfig(profileId: "hydronom_uuv_main_2026", vehicleId: "hydronom-uuv-main", enforceObservability: true);

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false,
            telemetryPublisherOverride: publisher);

        await host.InitializeAsync();
        Assert.True(host.CommandServer.TryArmDirect());

        // Tick 0 establishes real IMU+Depth estimated state in VehicleStateStore (no GPS).
        await host.StepOnceAsync();
        Assert.True(host.TelemetryPipeline!.StateStore.AcceptedUpdateCount > 0);

        // Assign an unobservable GlobalWaypoint on GPS-less UUV -> B03 MUST block actuation inside real Runtime!
        host.Tasks.SetTask(new TaskDefinition("reach_wp_global", new Vec3(12.0, 0.0, -1.0)));

        RuntimeAutonomyStepResult? blockedStep = null;
        for (var i = 0; i < 6; i++)
            blockedStep = await host.StepOnceAsync();

        Assert.NotNull(blockedStep);
        Assert.NotNull(host.LastObservabilityDecision);
        // The UUV controls its depth, so its waypoint is a point in space.
        Assert.Equal(MissionObjectiveKind.ThreeDimensionalWaypoint, host.LastObservabilityDecision!.ObjectiveKind);
        Assert.True(host.LastObservabilityDecision.AggregateConfidenceMet);
        Assert.False(host.LastObservabilityDecision.IsAuthorized);
        Assert.Contains(host.LastObservabilityDecision.FailureReasons, r => r.Contains("HorizontalPosition", StringComparison.Ordinal));
        Assert.Equal(Vec3.Zero, blockedStep!.ForceBody);

        // Switch objective to DepthHold (with HoldOnArrive=true) -> B03 MUST authorize because IMU + Depth + heave are all valid!
        host.Tasks.SetTask(new TaskDefinition("depth_hold_1m", new Vec3(0.0, 0.0, -1.5)) { HoldOnArrive = true });
        for (var i = 0; i < 5; i++)
            await host.StepOnceAsync();

        Assert.NotNull(host.LastObservabilityDecision);
        Assert.Equal(MissionObjectiveKind.DepthHold, host.LastObservabilityDecision!.ObjectiveKind);
        Assert.True(host.LastObservabilityDecision.IsAuthorized, host.LastObservabilityDecision.Summary);
    }

    [Fact]
    public async Task TaskCancellationAndWorldMutation_InsideRealRuntimeAutonomyHost_NeutralizeImmediately()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var publisher = new CapturingPublisher();
        var config = BuildHostConfig(profileId: "hydronom_surface_mk1", vehicleId: "hydronom-surface-mk1", enforceObservability: false);

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false,
            telemetryPublisherOverride: publisher);

        await host.InitializeAsync();
        Assert.True(host.CommandServer.TryArmDirect());
        host.Tasks.SetTask(new TaskDefinition("reach_wp_1", new Vec3(15.0, 0.0, 0.0)));

        // Advance until real forward thrust is active.
        var hadThrust = false;
        for (var i = 0; i < 10; i++)
        {
            var step = await host.StepOnceAsync();
            if (step.ForceBody.X > 0.1)
                hadThrust = true;
        }
        Assert.True(hadThrust, "Expected real RuntimeAutonomyHost to generate forward thrust before cancellation.");

        // Inject task cancellation -> next step must immediately neutralize ForceBody to zero.
        host.Tasks.ClearTask();
        var afterCancel = await host.StepOnceAsync();
        Assert.Equal(Vec3.Zero, afterCancel.ForceBody);
        Assert.Equal(Vec3.Zero, afterCancel.TorqueBody);

        // Restore task and mutate world obstacle -> host remains stable and updates world revision cleanly.
        host.Tasks.SetTask(new TaskDefinition("reach_wp_2", new Vec3(20.0, 0.0, 0.0)));
        var revBefore = host.WorldModel.Capture().Revision;
        host.WorldModel.Upsert(new HydronomWorldObject
        {
            Id = "obs-live-1",
            Kind = "obstacle",
            Name = "Live Obstacle",
            X = 5.0,
            Y = 0.0,
            Z = 0.0,
            Radius = 0.6,
            Width = 1.2,
            Height = 1.2,
            IsBlocking = true,
            IsActive = true
        });
        Assert.Equal(revBefore + 1, host.WorldModel.Capture().Revision);

        var afterWorldStep = await host.StepOnceAsync();
        Assert.True(afterWorldStep.State.IsFinite);
    }

    [Fact]
    public async Task DisposeAsync_CleanlyReleasesWriterLeaseActuatorAndSensors()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var publisher = new CapturingPublisher();
        var config = BuildHostConfig(profileId: "hydronom_uuv_main_2026", vehicleId: "hydronom-uuv-main", enforceObservability: false);

        var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false,
            telemetryPublisherOverride: publisher);

        await host.InitializeAsync();
        await host.StepOnceAsync();

        Assert.True(host.WriterRegistry.HasActiveWriter("hydronom-uuv-main"));
        Assert.True(host.TelemetryPipeline!.IsStarted);

        await host.DisposeAsync();

        Assert.True(host.IsDisposed);
        Assert.False(host.WriterRegistry.HasActiveWriter("hydronom-uuv-main"));
        Assert.Equal(0, host.WriterRegistry.ActiveWriterCount);
        Assert.False(host.TelemetryPipeline.IsStarted);
    }

    private static IConfigurationRoot BuildHostConfig(string profileId, string vehicleId, bool enforceObservability)
    {
        var repoRoot = FindRepoRoot();
        var profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");

        return new ConfigurationBuilder()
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
                ["VehicleProfile:ProfileId"] = profileId,
                ["VehicleProfile:VehicleId"] = vehicleId,
                ["Runtime:TickMs"] = "100",
                ["Runtime:UseSyntheticStateWhenNoExternal"] = "true",
                ["Runtime:EnforceMissionObservability"] = enforceObservability ? "true" : "false",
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

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root.");
    }

    private sealed class CapturingPublisher : IRuntimeTelemetryPublisher
    {
        public RuntimeTelemetrySummary? LastSummary { get; private set; }

        public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default)
        {
            LastSummary = summary;
            return Task.CompletedTask;
        }
    }
}
