using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Sensors.Lidar.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Core.Time;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Sensors.Backends.Sim;
using Hydronom.Runtime.Sensors.Faults;
using Hydronom.Runtime.Sensors.Sim;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;
using Hydronom.Runtime.World.Runtime;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests.Sensors;

/// <summary>
/// P0 verification for scheduled deterministic <see cref="FaultInjectingSensorBackend"/>:
/// covers all 10 fault types, original CaptureUtc timestamp preservation, PreFault/DuringFault/PostFault
/// requested-vs-applied auditing, Profile &amp; Config source parity, deterministic seed repeatability,
/// zero-overhead fault-free passthrough, and fail-closed rejection in non-Sim modes.
/// </summary>
public sealed class ScheduledSensorFaultInjectionTests
{
    private static readonly DateTime EpochUtc = new(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc);

    private static PhysicsTruthState MakeTruth(DateTime utc, double x, double y, double z, double yawDeg, double yawRateDeg = 5.0) =>
        new(
            VehicleId: "mavera-usv-2026",
            TimestampUtc: utc,
            Position: new Vec3(x, y, z),
            Velocity: new Vec3(1.0, 0.2, 0.0),
            Acceleration: Vec3.Zero,
            Orientation: new Orientation(1.5, -0.5, yawDeg),
            AngularVelocityDegSec: new Vec3(0.5, -0.5, yawRateDeg),
            AngularAccelerationDegSec: Vec3.Zero,
            LastAppliedLoads: PhysicsLoads.Zero,
            EnvironmentSummary: "SIM",
            FrameId: "map",
            TraceId: $"truth-{utc.Ticks}");

    [Theory]
    [InlineData("Real")]
    [InlineData("Hardware")]
    [InlineData("Hybrid")]
    [InlineData("Replay")]
    [InlineData("")]
    public void NonSimMode_WithConfiguredSensorFaults_IsRejectedFailClosedAtStartup(string nonSimMode)
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = nonSimMode,
                ["Simulation:SensorFaults:0:FaultId"] = "f_gps_drop",
                ["Simulation:SensorFaults:0:TargetSensor"] = "gps0",
                ["Simulation:SensorFaults:0:FaultType"] = "GpsDropout",
                ["Simulation:SensorFaults:0:StartSimTimeSec"] = "1.0",
                ["Simulation:SensorFaults:0:EndSimTimeSec"] = "2.0"
            })
            .Build();

        var schedule = SensorFaultScheduleConfig.ParseFromConfiguration(cfg);
        Assert.True(schedule.HasRules);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SensorFaultScheduleConfig.ValidateSimulationOnlyModeOrThrow(cfg, schedule));
        Assert.Contains("SENSOR_FAULT_INJECTION_SIM_ONLY", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExternalPoseOverrideInSim_WithConfiguredSensorFaults_IsRejectedFailClosed()
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Simulation:AllowExternalPoseOverride"] = "true",
                ["Simulation:SensorFaults:0:FaultId"] = "f_imu",
                ["Simulation:SensorFaults:0:TargetSensor"] = "imu0",
                ["Simulation:SensorFaults:0:FaultType"] = "ImuStuck",
                ["Simulation:SensorFaults:0:StartSimTimeSec"] = "0.5",
                ["Simulation:SensorFaults:0:EndSimTimeSec"] = "1.5"
            })
            .Build();

        var schedule = SensorFaultScheduleConfig.ParseFromConfiguration(cfg);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SensorFaultScheduleConfig.ValidateSimulationOnlyModeOrThrow(cfg, schedule));
        Assert.Contains("SENSOR_FAULT_INJECTION_SIM_ONLY", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FaultFreeSchedule_ReturnsOriginalBackendInstanceUntouched()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(50));
        var truth = new PhysicsTruthProvider("test");
        var gps = new SimGpsSensor(SimGpsSensorOptions.Default(), new SimSensorClock(clock), truth);

        var wrapped = FaultInjectingSensorBackend.WrapIfTargeted(gps, clock, SensorFaultScheduleConfig.Empty, audit: null);
        Assert.Same(gps, wrapped);
    }

    [Fact]
    public async Task GpsDropout_PreDuringPost_RecordsRequestedVsAppliedAndRecoversCleanly()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test");
        var rule = new ScheduledRuntimeSensorFaultRule("gps_drop", "gps0", ScheduledRuntimeSensorFaultType.GpsDropout, 0.30, 0.60);
        var schedule = new SensorFaultScheduleConfig(new[] { rule }, BaseSeed: 42, AuditOutputPath: null);
        var audit = new SensorFaultAuditRecorder(schedule, "config");

        var opts = SimGpsSensorOptions.Default();
        opts.RandomSeed = 42;
        var backend = FaultInjectingSensorBackend.WrapIfTargeted(
            new SimGpsSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
        await backend.OpenAsync();

        int preDelivered = 0, duringDelivered = 0, postDelivered = 0;
        for (int i = 0; i < 10; i++)
        {
            clock.Step(); // 0.1..1.0 s
            double t = clock.Elapsed.TotalSeconds;
            truth.Publish(MakeTruth(clock.UtcNow, x: t * 2.0, y: 0.0, z: 0.0, yawDeg: 0.0));
            var sample = await backend.ReadAsync();
            if (t < 0.29) { if (sample is not null) preDelivered++; }
            else if (t <= 0.61) { if (sample is not null) duringDelivered++; }
            else { if (sample is not null) postDelivered++; }
        }

        Assert.True(preDelivered > 0);
        Assert.Equal(0, duringDelivered);
        Assert.True(postDelivered > 0);

        var snap = audit.BuildSnapshot(clock.Elapsed.TotalSeconds);
        var lc = Assert.Single(snap.Rules);
        Assert.Equal("gps0", lc.MatchedSensorId);
        Assert.True(lc.PreFaultNormalReadCount > 0);
        Assert.Equal(4, lc.RequestedReadCount); // 0.3, 0.4, 0.5, 0.6
        Assert.Equal(4, lc.AppliedReadCount);
        Assert.True(lc.PostFaultNormalReadCount > 0);
        Assert.True(lc.RecoveredToNormal);
        Assert.NotNull(lc.RecoveredSimTimeSec);
    }

    [Fact]
    public async Task GpsLatency_PreservesOriginalCaptureTimestamp_ReflectsTrueAge_AndRecovers()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test");
        var rule = new ScheduledRuntimeSensorFaultRule(
            "gps_lat", "gps0", ScheduledRuntimeSensorFaultType.GpsLatency,
            StartSimTimeSec: 0.20, EndSimTimeSec: 0.80, LatencySec: 0.30);
        var schedule = new SensorFaultScheduleConfig(new[] { rule }, BaseSeed: 42, AuditOutputPath: null);
        var audit = new SensorFaultAuditRecorder(schedule, "config");

        var opts = SimGpsSensorOptions.Default();
        opts.RandomSeed = 42;
        var backend = FaultInjectingSensorBackend.WrapIfTargeted(
            new SimGpsSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
        await backend.OpenAsync();

        var delayedSamples = new List<(double SimTime, DateTime CaptureUtc, DateTime ReceiveUtc, double AgeMs, double X)>();
        for (int i = 0; i < 12; i++)
        {
            clock.Step(); // 0.1..1.2 s
            double t = clock.Elapsed.TotalSeconds;
            truth.Publish(MakeTruth(clock.UtcNow, x: t * 10.0, y: 0.0, z: 0.0, yawDeg: 0.0));
            var sample = await backend.ReadAsync();
            if (sample is { } s && s.Data is GpsSampleData gps && t >= 0.20 && t <= 0.80)
            {
                Assert.True(s.IsValid, "Delayed sample must remain provenance-valid with preserved CaptureUtc.");
                delayedSamples.Add((t, s.Timing.CaptureUtc, s.Timing.ReceiveUtc, s.Timing.CaptureAgeMs, gps.X ?? double.NaN));
            }
        }

        Assert.NotEmpty(delayedSamples);
        // At simTime=0.50, released sample was captured at simTime=0.20 -> age == 300ms, X ≈ 2.0m (NOT 5.0m!)
        var firstReleased = delayedSamples[0];
        Assert.Equal(0.50, firstReleased.SimTime, 6);
        Assert.Equal(EpochUtc.AddSeconds(0.20), firstReleased.CaptureUtc);
        Assert.Equal(EpochUtc.AddSeconds(0.50), firstReleased.ReceiveUtc);
        Assert.InRange(firstReleased.AgeMs, 299.0, 301.0);
        Assert.InRange(firstReleased.X, 1.0, 3.0);

        var snap = audit.BuildSnapshot(clock.Elapsed.TotalSeconds);
        Assert.True(snap.Rules[0].RecoveredToNormal);
    }

    [Fact]
    public async Task ImuStuck_FreezesReadingsDuringWindow_AndResumesLiveTruthAfterWindow()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test");
        var rule = new ScheduledRuntimeSensorFaultRule("imu_stuck", "imu0", ScheduledRuntimeSensorFaultType.ImuStuck, 0.30, 0.60);
        var schedule = new SensorFaultScheduleConfig(new[] { rule }, BaseSeed: 77, AuditOutputPath: null);
        var audit = new SensorFaultAuditRecorder(schedule, "config");

        var opts = SimImuSensorOptions.Default();
        opts.RandomSeed = 77;
        var backend = FaultInjectingSensorBackend.WrapIfTargeted(
            new SimImuSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
        await backend.OpenAsync();

        var duringYaws = new List<double>();
        double postYaw = 0.0;
        for (int i = 0; i < 10; i++)
        {
            clock.Step();
            double t = clock.Elapsed.TotalSeconds;
            truth.Publish(MakeTruth(clock.UtcNow, x: 0, y: 0, z: 0, yawDeg: t * 90.0));
            var sample = await backend.ReadAsync();
            Assert.NotNull(sample);
            var imu = Assert.IsType<ImuSampleData>(sample!.Value.Data);
            if (t >= 0.29 && t <= 0.61)
                duringYaws.Add(imu.YawDeg ?? double.NaN);
            else if (t > 0.85)
                postYaw = imu.YawDeg ?? double.NaN;
        }

        Assert.Equal(4, duringYaws.Count);
        Assert.All(duringYaws, y => Assert.Equal(duringYaws[0], y, 9));
        Assert.True(Math.Abs(postYaw - duringYaws[0]) > 20.0, $"IMU must recover live yaw after window (frozen={duringYaws[0]:F1}, post={postYaw:F1}).");
        Assert.True(audit.BuildSnapshot().Rules[0].RecoveredToNormal);
    }

    [Fact]
    public async Task ImuBiasDrift_IsDeterministicForSameSeed_AppliesDuringWindow_AndRecovers()
    {
        async Task<double[]> RunOnceAsync(int seed)
        {
            var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
            var truth = new PhysicsTruthProvider("test");
            var rule = new ScheduledRuntimeSensorFaultRule(
                "imu_drift", "imu0", ScheduledRuntimeSensorFaultType.ImuBiasDrift,
                StartSimTimeSec: 0.30, EndSimTimeSec: 0.70,
                ConstantBias: new Vec3(0.0, 0.0, 0.35),
                RandomWalkStdDevPerSqrtSec: new Vec3(0.0, 0.0, 0.12));
            var schedule = new SensorFaultScheduleConfig(new[] { rule }, BaseSeed: seed, AuditOutputPath: null);
            var audit = new SensorFaultAuditRecorder(schedule, "config");

            var opts = SimImuSensorOptions.Default();
            opts.RandomSeed = seed;
            var backend = FaultInjectingSensorBackend.WrapIfTargeted(
                new SimImuSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
            await backend.OpenAsync();

            var gz = new List<double>();
            for (int i = 0; i < 10; i++)
            {
                clock.Step();
                truth.Publish(MakeTruth(clock.UtcNow, x: 0, y: 0, z: 0, yawDeg: 0, yawRateDeg: 0.0));
                var sample = await backend.ReadAsync();
                gz.Add(((ImuSampleData)sample!.Value.Data!).GzRadSec);
            }
            Assert.True(audit.BuildSnapshot().Rules[0].RecoveredToNormal);
            return gz.ToArray();
        }

        var runA = await RunOnceAsync(seed: 1234);
        var runB = await RunOnceAsync(seed: 1234);
        Assert.Equal(runA, runB);
        // PreFault (index 0,1): near 0 rad/s; DuringFault (index 2..6): shifted by >= +0.25 rad/s; PostFault (index 8,9): back near 0!
        Assert.True(Math.Abs(runA[0]) < 0.05);
        Assert.True(runA[4] > 0.20, $"Expected positive gyro bias drift during window, got {runA[4]:F4}");
        Assert.True(Math.Abs(runA[9]) < 0.05, $"Expected return to nominal post-window, got {runA[9]:F4}");
    }

    [Fact]
    public async Task DepthOffset_ShiftsDepthAltitudeAndPressureConsistently_AndRecovers()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test");
        var rule = new ScheduledRuntimeSensorFaultRule(
            "depth_off", "depth0", ScheduledRuntimeSensorFaultType.DepthOffset,
            StartSimTimeSec: 0.30, EndSimTimeSec: 0.50, OffsetMeters: 1.75);
        var schedule = new SensorFaultScheduleConfig(new[] { rule }, BaseSeed: 55, AuditOutputPath: null);
        var audit = new SensorFaultAuditRecorder(schedule, "config");

        var opts = SimDepthSensorOptions.Default();
        opts.RandomSeed = 55;
        var backend = FaultInjectingSensorBackend.WrapIfTargeted(
            new SimDepthSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
        await backend.OpenAsync();

        double preD = 0, duringD = 0, duringP = 0, postD = 0;
        for (int i = 0; i < 8; i++)
        {
            clock.Step();
            double t = clock.Elapsed.TotalSeconds;
            truth.Publish(MakeTruth(clock.UtcNow, x: 0, y: 0, z: -2.0, yawDeg: 0));
            var d = (DepthSampleData)(await backend.ReadAsync())!.Value.Data!;
            if (Math.Abs(t - 0.1) < 1e-6) preD = d.DepthMeters;
            if (Math.Abs(t - 0.4) < 1e-6) { duringD = d.DepthMeters; duringP = d.PressureKPa ?? double.NaN; }
            if (Math.Abs(t - 0.7) < 1e-6) postD = d.DepthMeters;
        }

        Assert.InRange(preD, 1.90, 2.10);
        Assert.InRange(duringD, 3.65, 3.85);
        Assert.InRange(duringP, 101.325 + 3.65 * 9.97, 101.325 + 3.85 * 9.97);
        Assert.InRange(postD, 1.90, 2.10);
        Assert.True(audit.BuildSnapshot().Rules[0].RecoveredToNormal);
    }

    [Fact]
    public async Task Outlier_WrongFrame_StaleMeasurement_LidarEmptyAndPartialScan_AllExecuteAndRecover()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test");
        var world = new RuntimeWorldModel(clock);
        world.Upsert(new HydronomWorldObject { Id = "buoy1", Kind = "obstacle", X = 5.0, Y = 0.0, Z = 0.0, Radius = 0.6, IsActive = true, IsBlocking = true });

        var rules = new[]
        {
            new ScheduledRuntimeSensorFaultRule("gps_out", "gps0", ScheduledRuntimeSensorFaultType.Outlier, 0.20, 0.30, OutlierOffset: new Vec3(45.0, -30.0, 0.0)),
            new ScheduledRuntimeSensorFaultRule("gps_wf", "gps0", ScheduledRuntimeSensorFaultType.WrongFrame, 0.40, 0.50, WrongFrameId: "corrupt_frame"),
            new ScheduledRuntimeSensorFaultRule("gps_stale", "gps0", ScheduledRuntimeSensorFaultType.StaleMeasurement, 0.60, 0.70, StaleAgeMs: 4_500.0),
            new ScheduledRuntimeSensorFaultRule("lid_empty", "lidar0", ScheduledRuntimeSensorFaultType.LidarEmptyScan, 0.20, 0.30),
            new ScheduledRuntimeSensorFaultRule("lid_part", "lidar0", ScheduledRuntimeSensorFaultType.LidarPartialScan, 0.50, 0.60, RetainedFraction: 0.40)
        };
        var schedule = new SensorFaultScheduleConfig(rules, BaseSeed: 99, AuditOutputPath: null);
        var audit = new SensorFaultAuditRecorder(schedule, "config");

        var gpsOpts = SimGpsSensorOptions.Default(); gpsOpts.RandomSeed = 99;
        var lidarOpts = SimLidarBackendOptions.Default(); lidarOpts.RandomSeed = 99; lidarOpts.BeamCount = 61;

        var gps = FaultInjectingSensorBackend.WrapIfTargeted(new SimGpsSensor(gpsOpts, new SimSensorClock(clock), truth), clock, schedule, audit);
        var lidar = FaultInjectingSensorBackend.WrapIfTargeted(new SimLidarBackend(lidarOpts, new SimSensorClock(clock), truth, world), clock, schedule, audit);
        await gps.OpenAsync();
        await lidar.OpenAsync();

        bool sawOutlier = false, sawWrongFrame = false, sawStale = false, sawEmptyLidar = false, sawPartialLidar = false;
        for (int i = 0; i < 10; i++)
        {
            clock.Step();
            double t = clock.Elapsed.TotalSeconds;
            truth.Publish(MakeTruth(clock.UtcNow, x: 1.0, y: 1.0, z: 0.0, yawDeg: 0.0));

            var g = (await gps.ReadAsync())!.Value;
            var l = (await lidar.ReadAsync())!.Value;
            var gData = (GpsSampleData)g.Data!;
            var lData = (LaserScan)l.Data!;

            if (Math.Abs(t - 0.2) < 1e-6 && (gData.X ?? 0.0) > 40.0) sawOutlier = true;
            if (Math.Abs(t - 0.4) < 1e-6 && g.Sensor.FrameId == "corrupt_frame" && !g.MatchesSimulationContext("mavera-usv-2026", "map")) sawWrongFrame = true;
            if (Math.Abs(t - 0.6) < 1e-6 && g.IsStale(2_000.0, clock.UtcNow) && g.Timing.CaptureAgeMs >= 4_499.0) sawStale = true;
            if (Math.Abs(t - 0.2) < 1e-6 && lData.BeamCount == 0 && !l.Quality.Valid) sawEmptyLidar = true;
            if (Math.Abs(t - 0.5) < 1e-6 && lData.BeamCount > 2 && lData.BeamCount < 61) sawPartialLidar = true;
        }

        Assert.True(sawOutlier);
        Assert.True(sawWrongFrame);
        Assert.True(sawStale);
        Assert.True(sawEmptyLidar);
        Assert.True(sawPartialLidar);

        var snap = audit.BuildSnapshot(clock.Elapsed.TotalSeconds);
        Assert.All(snap.Rules, r => Assert.True(r.RecoveredToNormal, $"Rule {r.FaultId} did not recover post-fault."));
    }

    [Fact]
    public async Task ProfileAndConfigSensorSources_ShareFaultInjectingAdapterAndMatchProfileMountIds()
    {
        string repoRoot = FindRepoRoot();
        string profilesRoot = System.IO.Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfilePackageLoader()
            .LoadProfile(System.IO.Path.Combine(profilesRoot, "hydronom_usv_mavera_2026"));

        var gpsMount = mavera.Sensors.ActiveSensors.First(s => s.Kind is Hydronom.Core.Vehicles.Sensors.VehicleSensorKind.Gps or Hydronom.Core.Vehicles.Sensors.VehicleSensorKind.Gnss);
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test");
        var rule = new ScheduledRuntimeSensorFaultRule("prof_gps_drop", gpsMount.Id, ScheduledRuntimeSensorFaultType.GpsDropout, 0.20, 0.40);
        var schedule = new SensorFaultScheduleConfig(new[] { rule }, BaseSeed: 101, AuditOutputPath: null);
        var audit = new SensorFaultAuditRecorder(schedule, "vehicle-profile");

        var sensorRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(
            mavera, truth, worldModel: new RuntimeWorldModel(clock), timeSource: clock,
            randomSeedBase: 101, faultSchedule: schedule, faultAudit: audit);

        await sensorRuntime.StartAsync();
        bool droppedDuring = false, deliveredAfter = false;
        for (int i = 0; i < 6; i++)
        {
            clock.Step();
            double t = clock.Elapsed.TotalSeconds;
            truth.Publish(MakeTruth(clock.UtcNow, x: t, y: 0, z: 0, yawDeg: 0));
            var batch = await sensorRuntime.ReadBatchAsync();
            bool hasGps = batch.Any(s => s.DataKind == Hydronom.Core.Sensors.Common.Models.SensorDataKind.Gps);
            if (Math.Abs(t - 0.3) < 1e-6 && !hasGps) droppedDuring = true;
            if (Math.Abs(t - 0.6) < 1e-6 && hasGps) deliveredAfter = true;
        }
        await sensorRuntime.StopAsync();

        Assert.True(droppedDuring, "Profile-sourced GPS matched by profile mount ID must drop during scheduled fault.");
        Assert.True(deliveredAfter, "Profile-sourced GPS must recover after fault window.");
        Assert.True(audit.BuildSnapshot().Rules[0].RecoveredToNormal);
    }

    [Fact]
    public async Task P05_LatencyFifoExit_DiscardVsDrainPolicies_ReportExactCountsReasonsAndRestorationBoundary()
    {
        // A. DiscardPendingOnFaultEnd: pending FIFO entries are explicitly discarded & counted, live normal flow resumes immediately.
        var clockDiscard = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truthDiscard = new PhysicsTruthProvider("test-discard");
        var ruleDiscard = new ScheduledRuntimeSensorFaultRule(
            "lat_discard", "gps0", ScheduledRuntimeSensorFaultType.GpsLatency, 0.20, 0.50,
            LatencySec: 0.30, LatencyExitPolicy: LatencyQueueExitPolicy.DiscardPendingOnFaultEnd);
        var auditDiscard = new SensorFaultAuditRecorder(new SensorFaultScheduleConfig(new[] { ruleDiscard }, 77, null), "config");
        var optsD = SimGpsSensorOptions.Default(); optsD.RandomSeed = 77;
        var gpsDiscard = FaultInjectingSensorBackend.WrapIfTargeted(new SimGpsSensor(optsD, new SimSensorClock(clockDiscard), truthDiscard), clockDiscard, new SensorFaultScheduleConfig(new[] { ruleDiscard }, 77, null), auditDiscard);
        await gpsDiscard.OpenAsync();

        for (int i = 0; i < 10; i++)
        {
            clockDiscard.Step();
            truthDiscard.Publish(MakeTruth(clockDiscard.UtcNow, x: i + 1, y: 0, z: 0, yawDeg: 0));
            _ = await gpsDiscard.ReadAsync();
        }
        var snapDiscard = auditDiscard.BuildSnapshot(clockDiscard.Elapsed.TotalSeconds);
        var rD = Assert.Single(snapDiscard.Rules);
        Assert.Equal("DiscardPendingOnFaultEnd", rD.LatencyQueueExitPolicy);
        Assert.True(rD.DiscardedReadCount >= 2, $"Expected pending FIFO entries explicitly discarded, got {rD.DiscardedReadCount}.");
        Assert.Contains(rD.DiscardReasons!, r => r.Contains("FIFO_DISCARDED", StringComparison.Ordinal));
        Assert.Equal(0, rD.DrainedPostFaultReadCount);
        Assert.True(rD.SensorDataRestored);
        Assert.Equal(0.60, rD.SensorDataRestoredSimTimeSec!.Value, 6);

        // B. DrainPendingOnFaultEnd: pending FIFO entries drain in chronological order BEFORE SensorDataRestored flips true!
        var clockDrain = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truthDrain = new PhysicsTruthProvider("test-drain");
        var ruleDrain = new ScheduledRuntimeSensorFaultRule(
            "lat_drain", "gps0", ScheduledRuntimeSensorFaultType.GpsLatency, 0.20, 0.50,
            LatencySec: 0.30, LatencyExitPolicy: LatencyQueueExitPolicy.DrainPendingOnFaultEnd);
        var auditDrain = new SensorFaultAuditRecorder(new SensorFaultScheduleConfig(new[] { ruleDrain }, 77, null), "config");
        var optsR = SimGpsSensorOptions.Default(); optsR.RandomSeed = 77;
        var gpsDrain = FaultInjectingSensorBackend.WrapIfTargeted(new SimGpsSensor(optsR, new SimSensorClock(clockDrain), truthDrain), clockDrain, new SensorFaultScheduleConfig(new[] { ruleDrain }, 77, null), auditDrain);
        await gpsDrain.OpenAsync();

        bool restoredDuringDrainWindow = false;
        for (int i = 0; i < 12; i++)
        {
            clockDrain.Step();
            truthDrain.Publish(MakeTruth(clockDrain.UtcNow, x: i + 1, y: 0, z: 0, yawDeg: 0));
            _ = await gpsDrain.ReadAsync();
            if (Math.Abs(clockDrain.Elapsed.TotalSeconds - 0.60) < 1e-6)
            {
                // At t=0.60, FIFO is still draining delayed samples — sensor data MUST NOT be declared restored yet!
                restoredDuringDrainWindow = auditDrain.BuildSnapshot().Rules[0].SensorDataRestored;
            }
        }
        Assert.False(restoredDuringDrainWindow, "DrainPendingOnFaultEnd must not declare SensorDataRestored while delayed FIFO entries are still draining.");
        var snapDrain = auditDrain.BuildSnapshot(clockDrain.Elapsed.TotalSeconds);
        var rR = Assert.Single(snapDrain.Rules);
        Assert.Equal("DrainPendingOnFaultEnd", rR.LatencyQueueExitPolicy);
        Assert.True(rR.DrainedPostFaultReadCount >= 2, $"Expected delayed FIFO entries drained post-fault, got {rR.DrainedPostFaultReadCount}.");
        Assert.True(rR.SensorDataRestored);
        Assert.True(rR.SensorDataRestoredSimTimeSec > 0.60, "Restoration must occur strictly after FIFO drain completes.");
        Assert.Contains(rR.DiscardReasons!, r => r == "LIVE_SAMPLE_SUPERSEDED_DURING_FIFO_DRAIN");
    }

    [Fact]
    public async Task P05_SensorAdapter_NeverClaimsEstimatorOrMissionRecoveryWithoutDownstreamObserver()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var truth = new PhysicsTruthProvider("test-recovery-separation");
        var rule = new ScheduledRuntimeSensorFaultRule("gps_drop_sep", "gps0", ScheduledRuntimeSensorFaultType.GpsDropout, 0.20, 0.30);
        var schedule = new SensorFaultScheduleConfig(new[] { rule }, 55, null);
        var audit = new SensorFaultAuditRecorder(schedule, "config");
        var opts = SimGpsSensorOptions.Default(); opts.RandomSeed = 55;
        var gps = FaultInjectingSensorBackend.WrapIfTargeted(new SimGpsSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
        await gps.OpenAsync();

        for (int i = 0; i < 6; i++)
        {
            clock.Step();
            truth.Publish(MakeTruth(clock.UtcNow, x: i, y: 0, z: 0, yawDeg: 0));
            _ = await gps.ReadAsync();
        }

        // Adapter proved ONLY SensorDataRestored; Estimator & Mission recovery MUST remain false!
        var snapBefore = audit.BuildSnapshot(clock.Elapsed.TotalSeconds);
        var obsBefore = Assert.Single(snapBefore.DownstreamRecovery!);
        Assert.True(obsBefore.SensorDataRestored);
        Assert.False(obsBefore.EstimatorRecoveryObserved);
        Assert.False(obsBefore.MissionRecoveryObserved);
        Assert.True(snapBefore.Rules[0].SuppressedReadCount >= 2);

        // Explicit read-only downstream observation updates ONLY the observed channel
        audit.RecordEstimatorRecoveryObservation("gps_drop_sep", 0.50, "EKF_INNOVATION_CONVERGED");
        audit.RecordMissionRecoveryObservation("gps_drop_sep", 0.70, "WAYPOINT_PROGRESS_RESUMED");
        var obsAfter = Assert.Single(audit.BuildSnapshot(0.70).DownstreamRecovery!);
        Assert.True(obsAfter.EstimatorRecoveryObserved);
        Assert.Equal(0.50, obsAfter.EstimatorRecoverySimTimeSec);
        Assert.True(obsAfter.MissionRecoveryObserved);
        Assert.Equal(0.70, obsAfter.MissionRecoverySimTimeSec);
    }

    [Fact]
    public async Task P05_OverlappingSimultaneousFaults_ComposeDeterministicallyIndependentOfConfigOrder()
    {
        async Task<(double[] Yaws, Hydronom.Contracts.SensorFaultTelemetrySnapshotV1 Snap)> RunOrder(bool reverseOrder)
        {
            var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
            var truth = new PhysicsTruthProvider("test-overlap");
            var drift = new ScheduledRuntimeSensorFaultRule(
                "f_drift", "imu0", ScheduledRuntimeSensorFaultType.ImuBiasDrift, 0.20, 0.60,
                ConstantBias: new Vec3(0.0, 0.0, 4.0));
            var outlier = new ScheduledRuntimeSensorFaultRule(
                "f_outlier", "imu0", ScheduledRuntimeSensorFaultType.Outlier, 0.30, 0.40,
                OutlierOffset: new Vec3(0.0, 0.0, 25.0));

            var rules = reverseOrder ? new[] { outlier, drift } : new[] { drift, outlier };
            var schedule = new SensorFaultScheduleConfig(rules, 123, null);
            var audit = new SensorFaultAuditRecorder(schedule, "config");
            var opts = SimImuSensorOptions.Default(); opts.RandomSeed = 123;
            var imu = FaultInjectingSensorBackend.WrapIfTargeted(new SimImuSensor(opts, new SimSensorClock(clock), truth), clock, schedule, audit);
            await imu.OpenAsync();

            var yaws = new double[8];
            for (int i = 0; i < 8; i++)
            {
                clock.Step();
                truth.Publish(MakeTruth(clock.UtcNow, x: 0, y: 0, z: 0, yawDeg: 10.0));
                var sample = (await imu.ReadAsync())!.Value;
                yaws[i] = ((ImuSampleData)sample.Data!).YawDeg!.Value;
            }
            return (yaws, audit.BuildSnapshot(clock.Elapsed.TotalSeconds));
        }

        var (yawsA, snapA) = await RunOrder(false);
        var (yawsB, snapB) = await RunOrder(true);

        // Exact order-independent deterministic composition!
        for (int i = 0; i < yawsA.Length; i++)
            Assert.Equal(yawsA[i], yawsB[i], 9);

        // At t=0.30..0.40 (indices 2, 3), BOTH drift (+4 deg) AND outlier (+25 deg) apply simultaneously (~39 deg vs ~10 deg)!
        Assert.True(yawsA[2] > 35.0, $"Expected simultaneous drift+outlier > 35 deg, got {yawsA[2]:F2}.");
        Assert.All(snapA.Rules, r => Assert.True(r.SensorDataRestored));
        Assert.All(snapB.Rules, r => Assert.True(r.SensorDataRestored));
    }

    private static string FindRepoRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new System.IO.DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }
}
