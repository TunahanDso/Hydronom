using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Modules;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Sensors.Lidar.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.Time;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Networking;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Telemetry;
using Hydronom.Studio.Client;
using HydronomOps.Gateway.Domain;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Services.Mapping;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-F04-03 — Mandatory End-to-End Autonomy Acceptance Tests (Part 1, Reference SIL Scope: Scenarios 1–4):
///   ACC-E2E-01: Successful multi-waypoint mission execution through full RuntimeAutonomyHost + Telemetry + Gateway mapping.
///   ACC-E2E-02: Invalid sensor data rejection (NaN/Inf, future timestamp, wrong vehicle/frame, bad LaserScan, skew).
///   ACC-E2E-03: Stale telemetry handling across PerceptionValidation, SimulationActuationGate, CDSE held-expiry, and Gateway.
///   ACC-E2E-04: Safety constraint enforcement (E-Stop, Disarm, manual lease timeout, SafetyLimiter, invalid dt, NaN wrench).
///
/// Scope note: Passing these Reference SIL gates verifies C# Runtime autonomy integration and does NOT
/// claim physical hardware readiness or HydRust Host acceptance.
/// </summary>
[CollectionDefinition("RuntimeAutonomyHost", DisableParallelization = true)]
public sealed class RuntimeAutonomyHostCollection { }

[Collection("RuntimeAutonomyHost")]
public sealed class AutonomyAcceptancePart1Tests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Acc_E2E_01_SuccessfulMissionExecution_ThroughFullRuntimeAndGatewayPipeline()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var publisher = new RecordingTelemetryPublisher();
        var config = BuildHostConfig("hydronom_surface_mk1", "hydronom-surface-mk1");

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false,
            telemetryPublisherOverride: publisher);

        await host.InitializeAsync();
        Assert.True(host.CommandServer.TryArmDirect());

        var wp1 = new Vec3(4.0, 0.0, 0.0);
        var wp2 = new Vec3(8.0, 1.0, 0.0);
        host.Tasks.SetTask(TaskDefinition.Route("acc_e2e_01_route", new[] { wp1, wp2 }));

        RuntimeAutonomyStepResult? lastStep = null;
        bool reachedWp1 = false;
        bool completedMission = false;

        for (int i = 0; i < 300; i++)
        {
            lastStep = await host.StepOnceAsync();
            if (!reachedWp1 && (lastStep.State.Position - wp1).Length < 1.5)
                reachedWp1 = true;

            if (!host.Tasks.Snapshot().HasActiveTask)
            {
                completedMission = true;
                break;
            }
        }

        Assert.NotNull(lastStep);
        Assert.True(reachedWp1, $"Expected vehicle to pass waypoint 1 ({wp1}), final pos={lastStep!.State.Position}.");
        Assert.True(completedMission, $"Expected multi-waypoint mission to complete cleanly, final pos={lastStep.State.Position}.");
        double finalDist = (lastStep.State.Position - wp2).Length;
        Assert.True(finalDist < 2.0, $"Final distance to wp2 was {finalDist:F2} m (final pos={lastStep.State.Position}).");

        // Verify fusion VehicleStateStore accepted updates
        Assert.NotNull(host.TelemetryPipeline);
        Assert.True(host.TelemetryPipeline!.StateStore.AcceptedUpdateCount > 0);

        // Verify published RuntimeTelemetrySummary carries simulated provenance & temporal evidence
        Assert.NotEmpty(publisher.Summaries);
        var lastSummary = publisher.Summaries[^1];
        Assert.Equal("hydronom_surface_mk1", lastSummary.ActiveProfileId);
        Assert.Equal("hydronom-surface-mk1", lastSummary.VehicleId);
        Assert.True(lastSummary.AllSensorsSimulated == true);
        Assert.NotNull(lastSummary.TemporalEvidence);
        Assert.True(lastSummary.AcceptedStateUpdateCount > 0);

        // Verify Gateway projection preserves simulated provenance without fabrication
        var summaryJson = JsonSerializer.SerializeToElement(lastSummary, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var mapper = new RuntimeToGatewayMapper(new FixedGatewayClock(lastSummary.TimestampUtc));
        var mapped = mapper.MapSensorStateFromRuntimeSummary(summaryJson);
        Assert.True(mapped.IsSimulated);
        Assert.False(mapped.IsReplay);
        Assert.True(mapped.IsHealthy);
    }

    [Fact]
    public void Acc_E2E_02_InvalidSensorDataRejection_PreservesLastValidOperationalState()
    {
        const string vehicleId = "hydronom-uuv-acc";
        const string frameId = "map";
        var t0 = FixedEpochUtc;

        var estimator = new CapabilityDrivenStateEstimator();
        var clock = new DeterministicSimulationClock(t0, TimeSpan.FromMilliseconds(100));
        var store = new VehicleStateStore(vehicleId, timeSource: clock);
        var authority = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary with { MinConfidence = 0.45 });

        // 1. Ingest a valid IMU + GPS + Depth cohort -> accepted
        var validImu = CreateImuSample("imu_0", "imu_link", t0, rollDeg: 1.0, pitchDeg: -0.5, yawDeg: 45.0, seq: 1);
        var validGps = CreateGpsSample("gps_0", "gps_link", t0, x: 10.0, y: 20.0, seq: 1);
        var validDepth = CreateDepthSample("depth_0", "depth_link", t0, depthM: 2.5, seq: 1);

        var ctx0 = new FusionContext(vehicleId, t0, frameId, MaxSampleAgeMs: 500.0, TraceId: "acc-02-t0");
        var cand0 = estimator.Estimate(new[] { validImu, validGps, validDepth }, ctx0);
        Assert.NotNull(cand0);

        var eval0 = authority.Evaluate(store.Current, cand0!.Value, t0);
        Assert.True(eval0.Accepted, eval0.Reason);
        var baselineState = eval0.StateAfter;
        Assert.Equal(10.0, baselineState.Pose.X, precision: 6);
        Assert.Equal(20.0, baselineState.Pose.Y, precision: 6);

        // 2. NaN/Inf IMU and GPS samples -> rejected by estimator (returns null)
        var t1 = t0.AddMilliseconds(100);
        var ctx1 = new FusionContext(vehicleId, t1, frameId, MaxSampleAgeMs: 500.0, TraceId: "acc-02-t1");
        var nanImu = CreateImuSample("imu_0", "imu_link", t1, rollDeg: double.NaN, pitchDeg: 0.0, yawDeg: 45.0, seq: 2);
        var infGps = CreateGpsSample("gps_0", "gps_link", t1, x: double.PositiveInfinity, y: 21.0, seq: 2);
        Assert.Null(estimator.Fuse(new[] { nanImu, infGps }, ctx1));

        // 3. Future timestamp (> context TimestampUtc) -> rejected by cohort selector
        var futureGps = CreateGpsSample("gps_0", "gps_link", t1.AddSeconds(30), x: 999.0, y: 999.0, seq: 3);
        Assert.Null(estimator.Fuse(new[] { futureGps }, ctx1));

        // 4. Out-of-cohort excessive timestamp skew (> MaxInterSampleSkewMs = 250 ms)
        var staleImu = CreateImuSample("imu_0", "imu_link", t0.AddSeconds(-10), rollDeg: 0.0, pitchDeg: 0.0, yawDeg: 90.0, seq: 4);
        Assert.Null(estimator.Fuse(new[] { staleImu }, ctx1));

        // 5. Wrong VehicleId candidate -> rejected by StateAuthorityManager, baseline state preserved!
        var wrongVehicleCand = cand0.Value with { VehicleId = "wrong-vehicle", TimestampUtc = t1 };
        var wrongVehicleEval = authority.Evaluate(baselineState, wrongVehicleCand, t1);
        Assert.False(wrongVehicleEval.Accepted);
        var stateAfterReject = wrongVehicleEval.StateAfter;

        // 6. Malformed LaserScan (NaN/negative ranges -> NearestRangeMeters is null / invalid beams filtered)
        var badScan = new LaserScan(
            AngleMinDeg: double.NaN,
            AngleMaxDeg: 90.0,
            AngleIncrementDeg: 1.0,
            RangeMinMeters: 0.2,
            RangeMaxMeters: 20.0,
            RangesMeters: new[] { -1.0, double.NaN, double.PositiveInfinity },
            Points: Array.Empty<LidarPoint2D>(),
            ObstacleHints: Array.Empty<LidarObstacleHint>(),
            TimestampUtc: t1);
        Assert.Null(badScan.NearestRangeMeters);

        // Verify previous valid operational state was NEVER corrupted
        Assert.Equal(baselineState.Pose.X, stateAfterReject.Pose.X, precision: 9);
        Assert.Equal(baselineState.Pose.Y, stateAfterReject.Pose.Y, precision: 9);
    }

    [Fact]
    public void Acc_E2E_03_StaleTelemetryHandling_NeutralizesActuationExpiresHeldFusionAndFlagsGateway()
    {
        var t0 = FixedEpochUtc;
        long tick0 = Stopwatch.GetTimestamp();

        // 1. Control state aged beyond MaxControlAgeMs (500 ms) -> SimulationActuationGate immediately neutralizes
        using var actuatorManager = new ActuatorManager();
        var limiter = new SafetyLimiter(100, 100);
        var gate = new SimulationActuationGate(limiter, actuatorManager, 1500, 1000);
        var controlState = new SimulationControlState("stale-test-veh", false);
        controlState.CommitSynthetic(VehicleState.Zero, t0);

        var authority = new ControlAuthoritySnapshot(1, true, false, false, tick0, tick0, CommandServer.ManualDriveState.Zero);
        var cmd = new DecisionCommand(20.0, 0.0);
        var candidate = new AutomaticControlCandidate(cmd, 1, tick0, tick0);

        var freshApply = gate.Tick(authority, controlState.Current, candidate, cmd, tick0, t0, 0.1, true);
        Assert.Equal("ACTUATOR_COMMAND_APPLIED", freshApply.Reason);
        Assert.NotEqual(Vec3.Zero, freshApply.WrenchState.LinearForce);

        // Advance time by 750 ms (> MaxControlAgeMs = 500 ms) without refreshing control state
        var tStale = t0.AddMilliseconds(750);
        var staleResult = gate.Tick(authority, controlState.Current, candidate, cmd, tick0, tStale, 0.1, true);
        Assert.Equal("CONTROL_STATE_UNAVAILABLE", staleResult.Reason);
        Assert.True(staleResult.LimitReport.Output.IsZero);
        Assert.Equal(Vec3.Zero, staleResult.WrenchState.LinearForce);
        Assert.All(actuatorManager.Thrusters, thr => Assert.Equal(0.0, thr.Current));

        // 2. PerceptionValidation rejects stale state/external sample
        Assert.False(PerceptionValidation.TryEvidence(controlState.Current, null, false, 300, tStale, tick0, out _));

        // 3. Held fusion horizontal component transitions to Unavailable after MaxSampleAgeMs
        var estimator = new CapabilityDrivenStateEstimator();
        var ctx0 = new FusionContext("stale-test-veh", t0, "map", MaxSampleAgeMs: 500.0, TraceId: "acc-03-t0");
        var fused0 = estimator.Fuse(new[]
        {
            CreateImuSample("imu_0", "imu_link", t0, 0, 0, 10, seq: 1),
            CreateGpsSample("gps_0", "gps_link", t0, 5.0, 6.0, seq: 1)
        }, ctx0);
        Assert.NotNull(fused0);
        Assert.Equal(FusionComponentMode.Measured, fused0!.Value.TemporalEvidence!.Value.HorizontalPosition.Mode);

        // 200 ms later with IMU only -> Held
        var tHeld = t0.AddMilliseconds(200);
        var fusedHeld = estimator.Fuse(new[]
        {
            CreateImuSample("imu_0", "imu_link", tHeld, 0, 0, 11, seq: 2)
        }, new FusionContext("stale-test-veh", tHeld, "map", MaxSampleAgeMs: 500.0, TraceId: "acc-03-held"));
        Assert.NotNull(fusedHeld);
        Assert.Equal(FusionComponentMode.Held, fusedHeld!.Value.TemporalEvidence!.Value.HorizontalPosition.Mode);

        // 700 ms after last GPS (> MaxSampleAgeMs = 500 ms) with IMU only -> HorizontalPosition becomes Unavailable!
        var tExpired = t0.AddMilliseconds(700);
        var fusedExpired = estimator.Fuse(new[]
        {
            CreateImuSample("imu_0", "imu_link", tExpired, 0, 0, 12, seq: 3)
        }, new FusionContext("stale-test-veh", tExpired, "map", MaxSampleAgeMs: 500.0, TraceId: "acc-03-exp"));
        Assert.NotNull(fusedExpired);
        Assert.Equal(FusionComponentMode.Unavailable, fusedExpired!.Value.TemporalEvidence!.Value.HorizontalPosition.Mode);

        // 4. Gateway / Studio observation freshness distinguishes stale and future samples
        var nowDto = new DateTimeOffset(t0, TimeSpan.Zero);
        var emptyStatus = RuntimeStatusV1Endpoints.Project(new VehicleAggregateState(), nowDto);
        var staleStatus = emptyStatus with { RuntimeConnected = true, LastIngressUtc = nowDto.AddSeconds(-6) };
        Assert.Contains("stale", RuntimeObservation.LinkLabel(staleStatus), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ObservationFreshness.Unknown, RuntimeObservation.Freshness(nowDto, nowDto.AddSeconds(2)));
    }

    [Fact]
    public async Task Acc_E2E_04_SafetyConstraintEnforcement_EstopDisarmManualLeaseLimiterInvalidDtAndNanWrench()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var config = BuildHostConfig("hydronom_surface_mk1", "hydronom-surface-safety");

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false);

        await host.InitializeAsync();
        Assert.True(host.CommandServer.TryArmDirect());
        host.Tasks.SetTask(new TaskDefinition("safety_wp", new Vec3(20.0, 0.0, 0.0)));

        // Step until active thrust is generated
        RuntimeAutonomyStepResult? moving = null;
        for (int i = 0; i < 8; i++)
            moving = await host.StepOnceAsync();
        Assert.NotNull(moving);
        Assert.True(moving!.ForceBody.Length > 0.1, "Expected nonzero propulsion force before E-Stop.");

        // 1. Trigger E-Stop -> immediate neutralization & task revocation
        host.CommandServer.TriggerEmergencyStopDirect();
        var estopStep = await host.StepOnceAsync();
        Assert.Equal(Vec3.Zero, estopStep.ForceBody);
        Assert.Equal(Vec3.Zero, estopStep.TorqueBody);
        Assert.All(host.ActuatorManager.Thrusters, t => Assert.Equal(0.0, t.Current));
        Assert.False(host.Tasks.Snapshot().HasActiveTask);

        // Arming while E-Stop latched MUST fail
        Assert.False(host.CommandServer.TryArmDirect());

        // Clearing E-Stop leaves vehicle DISARMED until explicit Arm
        host.CommandServer.ClearEmergencyStopDirect();
        Assert.False(host.CommandServer.GetControlAuthority().Armed);

        // 2. Re-arm, assign task, verify motion, then DISARM -> immediate neutralization
        Assert.True(host.CommandServer.TryArmDirect());
        host.Tasks.SetTask(new TaskDefinition("safety_wp_2", new Vec3(20.0, 0.0, 0.0)));
        for (int i = 0; i < 6; i++)
            moving = await host.StepOnceAsync();
        Assert.True(moving!.ForceBody.Length > 0.1);

        host.CommandServer.DisarmDirect();
        var disarmedStep = await host.StepOnceAsync();
        Assert.Equal(Vec3.Zero, disarmedStep.ForceBody);
        Assert.All(host.ActuatorManager.Thrusters, t => Assert.Equal(0.0, t.Current));

        // 3. SafetyLimiter absolute + rate clamping
        var limiter = new SafetyLimiter(throttleRatePerSec: 50.0, rudderRatePerSec: 20.0);
        limiter.SetAxisAbsoluteLimits(enabled: true, fx: 25.0, tz: 10.0);
        _ = limiter.LimitAdvanced(DecisionCommand.Zero, dtSeconds: 0.1);
        var limited = limiter.LimitAdvanced(new DecisionCommand(500.0, 200.0), dtSeconds: 0.1);
        Assert.True(limited.Output.Fx <= 5.5 && limited.Output.Fx > 0.0, $"Expected rate-clamped Fx <= 5.5 N, got {limited.Output.Fx}.");
        Assert.True(limited.Output.Tz <= 2.5 && limited.Output.Tz > 0.0, $"Expected rate-clamped Tz <= 2.5 Nm, got {limited.Output.Tz}.");
        Assert.True(limited.Flags.Any);
        for (int i = 0; i < 20; i++)
            limited = limiter.LimitAdvanced(new DecisionCommand(500.0, 200.0), dtSeconds: 0.1);
        Assert.True(limited.Output.Fx <= 25.0 + 1e-6, $"Expected absolute-clamped Fx <= 25 N, got {limited.Output.Fx}.");
        Assert.True(limited.Output.Tz <= 10.0 + 1e-6, $"Expected absolute-clamped Tz <= 10 Nm, got {limited.Output.Tz}.");

        // 4. SimulationActuationGate rejects manual lease expiry, dt > 0.25s, and NaN wrench
        using var gateActuators = new ActuatorManager();
        var gate = new SimulationActuationGate(limiter, gateActuators, 1500, 1000);
        var owner = new SimulationControlState("gate-safety", false);
        var t0 = FixedEpochUtc;
        long tick = Stopwatch.GetTimestamp();
        owner.CommitSynthetic(VehicleState.Zero, t0);

        var auth = new ControlAuthoritySnapshot(1, true, false, false, tick, tick, CommandServer.ManualDriveState.Zero);
        var validCand = new AutomaticControlCandidate(new DecisionCommand(10, 0), 1, tick, tick);

        var badDt = gate.Tick(auth, owner.Current, validCand, new DecisionCommand(10, 0), tick, t0, 0.40, true);
        Assert.Equal("INVALID_CONTROL_DT", badDt.Reason);
        Assert.True(badDt.LimitReport.Output.IsZero);

        var nanCand = validCand with { Command = new DecisionCommand(double.NaN, 0) };
        var nanRes = gate.Tick(auth, owner.Current, nanCand, new DecisionCommand(10, 0), tick, t0, 0.1, true);
        Assert.Equal("INVALID_WRENCH", nanRes.Reason);
        Assert.True(nanRes.LimitReport.Output.IsZero);

        var expiredManualAuth = auth with { ManualMode = true, ManualTick = 0 };
        var manualRes = gate.Tick(expiredManualAuth, owner.Current, null, new DecisionCommand(10, 0), tick, t0, 0.1, true);
        Assert.Equal("MANUAL_LEASE_EXPIRED", manualRes.Reason);
        Assert.True(manualRes.LimitReport.Output.IsZero);
    }

    private static SensorSample CreateImuSample(string sensorId, string frameId, DateTime utc, double rollDeg, double pitchDeg, double yawDeg, long seq)
    {
        var identity = SensorIdentity.Create(sensorId, "sim_imu", SensorDataKind.Imu, frameId, "Acc IMU");
        var source = SensorSourceInfo.Sim("sim_imu");
        var data = new ImuSampleData(0, 0, 9.81, 0, 0, 0, null, null, null, rollDeg, pitchDeg, yawDeg, 20.0);
        var timing = SensorTiming.FromCapture(utc, utc, utc, 10.0, 10.0);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_imu", simulated: true, confidence: 0.95);
        return SensorSample.Create(identity, source, seq, SensorDataKind.Imu, data, quality, timing, "acc_imu", "acc-imu");
    }

    private static SensorSample CreateGpsSample(string sensorId, string frameId, DateTime utc, double x, double y, long seq)
    {
        var identity = SensorIdentity.Create(sensorId, "sim_gps", SensorDataKind.Gps, frameId, "Acc GPS");
        var source = SensorSourceInfo.Sim("sim_gps");
        var data = new GpsSampleData(41.0, 29.0, 0.0, x, y, 0.0, 0.0, 0.0, 0.8, 3, 12);
        var timing = SensorTiming.FromCapture(utc, utc, utc, 10.0, 10.0);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_gps", simulated: true, confidence: 0.90);
        return SensorSample.Create(identity, source, seq, SensorDataKind.Gps, data, quality, timing, "acc_gps", "acc-gps");
    }

    private static SensorSample CreateDepthSample(string sensorId, string frameId, DateTime utc, double depthM, long seq)
    {
        var identity = SensorIdentity.Create(sensorId, "sim_depth", SensorDataKind.Depth, frameId, "Acc Depth");
        var source = SensorSourceInfo.Sim("sim_depth");
        var data = new DepthSampleData(depthM, 101.3 + depthM * 9.81, null, 18.0, true);
        var timing = SensorTiming.FromCapture(utc, utc, utc, 10.0, 10.0);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_depth", simulated: true, confidence: 0.95);
        return SensorSample.Create(identity, source, seq, SensorDataKind.Depth, data, quality, timing, "acc_depth", "acc-depth");
    }

    private static IConfiguration BuildHostConfig(string profileId, string vehicleId)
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
                ["Runtime:EnforceMissionObservability"] = "true",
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
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private sealed class FixedGatewayClock(DateTime utcNow) : ISystemClock
    {
        public DateTime UtcNow => utcNow;
    }

    private sealed class RecordingTelemetryPublisher : IRuntimeTelemetryPublisher
    {
        public List<RuntimeTelemetrySummary> Summaries { get; } = new();

        public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default)
        {
            Summaries.Add(summary);
            return Task.CompletedTask;
        }
    }
}
