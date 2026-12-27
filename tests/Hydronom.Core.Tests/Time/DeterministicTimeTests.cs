using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.Time;
using Xunit;

namespace Hydronom.Core.Tests.Time;

public sealed class DeterministicTimeTests
{
    private static readonly DateTime FixedEpochUtc = new(2025, 6, 15, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FixedStepAdvancement_IsExactOverOneThousandStepsWithoutDrift()
    {
        var clock = new DeterministicSimulationClock(
            epochUtc: FixedEpochUtc,
            fixedStep: TimeSpan.FromMilliseconds(10));

        Assert.Equal(FixedEpochUtc, clock.UtcNow);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
        Assert.Equal(0L, clock.StepIndex);
        Assert.Equal(0L, clock.MonotonicTicks);

        for (int i = 1; i <= 1000; i++)
        {
            var snap = clock.Step();
            Assert.True(snap.IsValid);
            Assert.Equal(i, snap.StepIndex);
            Assert.Equal(TimeSpan.FromMilliseconds(10 * i), snap.Elapsed);
            Assert.Equal(FixedEpochUtc.AddMilliseconds(10 * i), snap.TimestampUtc);
        }

        Assert.Equal(TimeSpan.FromSeconds(10), clock.Elapsed);
        Assert.Equal(FixedEpochUtc.AddSeconds(10), clock.UtcNow);
        Assert.Equal(1000L, clock.StepIndex);

        var bulkClock = new DeterministicSimulationClock(
            epochUtc: FixedEpochUtc,
            fixedStep: TimeSpan.FromMilliseconds(10));
        var bulkSnap = bulkClock.AdvanceSteps(1000);
        Assert.Equal(clock.CaptureSnapshot(), bulkSnap);
    }

    [Fact]
    public void IdenticalInitialConditionsAndReset_ReproduceBitForBitIdenticalTimeSequence()
    {
        var clockA = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(20));
        var clockB = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(20));

        var seqA = RunMixedSequence(clockA);
        var seqB = RunMixedSequence(clockB);
        Assert.Equal(seqA, seqB);

        var resetSnap = clockA.Reset();
        Assert.Equal(FixedEpochUtc, resetSnap.TimestampUtc);
        Assert.Equal(TimeSpan.Zero, resetSnap.Elapsed);
        Assert.Equal(0L, resetSnap.StepIndex);

        var seqAfterReset = RunMixedSequence(clockA);
        Assert.Equal(seqA, seqAfterReset);
    }

    [Fact]
    public void PauseAndResume_FreezeTimelineAndRejectAdvancementWhilePaused()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(25));
        var beforePause = clock.Step();

        var paused = clock.Pause();
        Assert.True(paused.IsPaused);
        Assert.True(clock.IsPaused);
        Assert.Equal(beforePause.TimestampUtc, paused.TimestampUtc);
        Assert.Equal(beforePause.MonotonicTicks, paused.MonotonicTicks);

        Assert.Throws<InvalidOperationException>(() => clock.Step());
        Assert.Throws<InvalidOperationException>(() => clock.Step(TimeSpan.FromMilliseconds(5)));
        Assert.Throws<InvalidOperationException>(() => clock.StepSeconds(0.01));
        Assert.Throws<InvalidOperationException>(() => clock.AdvanceSteps(2));
        Assert.Throws<InvalidOperationException>(() => clock.AdvanceTo(FixedEpochUtc.AddSeconds(1)));
        Assert.Throws<InvalidOperationException>(() => clock.AdvanceToElapsed(TimeSpan.FromSeconds(1)));

        // Frozen state must remain untouched after rejected attempts.
        Assert.Equal(beforePause.TimestampUtc, clock.UtcNow);
        Assert.Equal(1L, clock.StepIndex);

        var resumed = clock.Resume();
        Assert.False(resumed.IsPaused);
        Assert.Equal(beforePause.TimestampUtc, resumed.TimestampUtc);

        var afterResume = clock.Step();
        Assert.Equal(FixedEpochUtc.AddMilliseconds(50), afterResume.TimestampUtc);
        Assert.Equal(2L, afterResume.StepIndex);

        var startPausedClock = new DeterministicSimulationClock(FixedEpochUtc, startPaused: true);
        Assert.True(startPausedClock.IsPaused);
        Assert.Throws<InvalidOperationException>(() => startPausedClock.Step());
    }

    [Fact]
    public void MonotonicDuration_IsStrictlyNonDecreasingAndRejectsOutOfRangeStartTicks()
    {
        var simClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(50));
        var t0 = simClock.MonotonicTicks;
        simClock.Step();
        var t1 = simClock.MonotonicTicks;
        simClock.StepSeconds(0.15);
        var t2 = simClock.MonotonicTicks;

        Assert.True(t0 < t1 && t1 < t2);
        Assert.Equal(TimeSpan.FromMilliseconds(200), simClock.MeasureElapsed(t0));
        Assert.Equal(TimeSpan.FromMilliseconds(150), simClock.MeasureElapsed(t1));
        Assert.Equal(TimeSpan.Zero, simClock.MeasureElapsed(t2));
        Assert.Throws<ArgumentOutOfRangeException>(() => simClock.MeasureElapsed(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => simClock.MeasureElapsed(t2 + 1));

        var systemClock = new SystemTimeSource();
        var sysStart = systemClock.MonotonicTicks;
        Assert.True(systemClock.MonotonicFrequency > 0);
        Assert.True(systemClock.MeasureElapsed(sysStart) >= TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => systemClock.MeasureElapsed(-1));

        // Strict monotonic UTC helper must strictly increase even across rapid consecutive reads without sleep.
        var previousUtc = systemClock.NextStrictMonotonicUtc();
        for (int i = 0; i < 500; i++)
        {
            var nextUtc = systemClock.NextStrictMonotonicUtc();
            Assert.Equal(DateTimeKind.Utc, nextUtc.Kind);
            Assert.True(nextUtc > previousUtc, $"Expected strict monotonic increase at iteration {i}.");
            previousUtc = nextUtc;
        }
    }

    [Fact]
    public void InvalidTimeStepsAndConfigurations_AreExplicitlyRejected()
    {
        // Invalid domain / epoch / fixed step in constructor.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(10), TimeDomainKind.RealUtc));
        Assert.Throws<ArgumentException>(() =>
            new DeterministicSimulationClock(new DateTime(2025, 6, 15, 8, 0, 0, DateTimeKind.Local)));
        Assert.Throws<ArgumentException>(() =>
            new DeterministicSimulationClock(new DateTime(2025, 6, 15, 8, 0, 0, DateTimeKind.Unspecified)));
        Assert.Throws<ArgumentException>(() =>
            new DeterministicSimulationClock(default(DateTime)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DeterministicSimulationClock(FixedEpochUtc, DeterministicSimulationClock.MaxSingleStep + TimeSpan.FromTicks(1)));

        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(10));

        // Invalid Step(TimeSpan)
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Step(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Step(TimeSpan.FromMilliseconds(-10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Step(DeterministicSimulationClock.MaxSingleStep + TimeSpan.FromSeconds(1)));

        // Invalid StepSeconds(double)
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.StepSeconds(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.StepSeconds(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.StepSeconds(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.StepSeconds(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.StepSeconds(double.NegativeInfinity));

        // Invalid AdvanceSteps
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceSteps(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceSteps(-5));

        // Clock must remain completely unchanged at initial epoch after all rejected calls.
        Assert.Equal(FixedEpochUtc, clock.UtcNow);
        Assert.Equal(0L, clock.StepIndex);
    }

    [Fact]
    public void RealUtcAndSimulationAndReplayDomains_AreStrictlySeparated()
    {
        ITimeSource realClock = new SystemTimeSource();
        var realSnap = realClock.CaptureSnapshot();
        Assert.Equal(TimeDomainKind.RealUtc, realClock.Domain);
        Assert.True(realClock.IsRealWallClock);
        Assert.NotNull(realClock.RealWallClockUtc);
        Assert.True(realSnap.IsValid);
        Assert.True(realSnap.IsRealWallClock);
        Assert.Equal(realSnap.TimestampUtc, realSnap.RealWallClockUtc);

        ITimeSource simClock = new DeterministicSimulationClock(FixedEpochUtc);
        var simSnap = simClock.CaptureSnapshot();
        Assert.Equal(TimeDomainKind.Simulation, simClock.Domain);
        Assert.False(simClock.IsRealWallClock);
        Assert.Null(simClock.RealWallClockUtc);
        Assert.True(simSnap.IsValid);
        Assert.True(simSnap.IsSimulated);
        Assert.False(simSnap.IsRealWallClock);
        Assert.Null(simSnap.RealWallClockUtc);

        ITimeSource replayClock = DeterministicSimulationClock.CreateReplay(FixedEpochUtc);
        var replaySnap = replayClock.CaptureSnapshot();
        Assert.Equal(TimeDomainKind.Replay, replayClock.Domain);
        Assert.False(replayClock.IsRealWallClock);
        Assert.Null(replayClock.RealWallClockUtc);
        Assert.True(replaySnap.IsValid);
        Assert.True(replaySnap.IsReplay);
        Assert.False(replaySnap.IsRealWallClock);
        Assert.Null(replaySnap.RealWallClockUtc);
    }

    [Fact]
    public void ReplayClock_AdvancesAcrossHistoricalArchiveTimestampsIndependentOfWallClock()
    {
        var archiveStart = new DateTime(2024, 3, 10, 14, 30, 0, DateTimeKind.Utc);
        var replay = DeterministicSimulationClock.CreateReplay(archiveStart);

        var t1 = archiveStart.AddMilliseconds(120);
        var t2 = archiveStart.AddMilliseconds(350);
        var t3 = archiveStart.AddSeconds(5);

        var s1 = replay.AdvanceTo(t1);
        Assert.Equal(t1, s1.TimestampUtc);
        Assert.Equal(TimeSpan.FromMilliseconds(120), s1.Elapsed);
        Assert.Equal(1L, s1.StepIndex);
        Assert.Null(s1.RealWallClockUtc);

        // Idempotent AdvanceTo(current) keeps state unchanged without spurious step increment.
        var same = replay.AdvanceTo(t1);
        Assert.Equal(s1, same);

        var s2 = replay.AdvanceTo(t2);
        Assert.Equal(t2, s2.TimestampUtc);
        Assert.Equal(2L, s2.StepIndex);

        var s3 = replay.AdvanceToElapsed(TimeSpan.FromSeconds(5));
        Assert.Equal(t3, s3.TimestampUtc);
        Assert.Equal(3L, s3.StepIndex);

        // Backward replay timestamp or non-UTC target must be rejected.
        Assert.Throws<ArgumentOutOfRangeException>(() => replay.AdvanceTo(t2));
        Assert.Throws<ArgumentOutOfRangeException>(() => replay.AdvanceToElapsed(TimeSpan.FromSeconds(4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => replay.AdvanceToElapsed(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentException>(() => replay.AdvanceTo(new DateTime(2024, 3, 10, 14, 35, 0, DateTimeKind.Local)));
    }

    [Fact]
    public void DeterministicClock_MaintainsSensorFreshnessFusionEvidenceAndAuthorityCoherence()
    {
        // Historical epoch far in the past proves zero dependence on wall-clock DateTime.UtcNow.
        var clock = new DeterministicSimulationClock(
            epochUtc: new DateTime(2024, 7, 1, 6, 0, 0, DateTimeKind.Utc),
            fixedStep: TimeSpan.FromMilliseconds(100));

        var estimator = new CapabilityDrivenStateEstimator();
        var authority = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        var current = VehicleOperationalState.CreateInitial("hydronom-uuv-main") with
        {
            TimestampUtc = clock.UtcNow.AddSeconds(-1)
        };

        // Tick 1 at t = +100ms
        clock.Step();
        var batch1 = CreateDeterministicGpsImuBatch(clock, seq: 1, x: 1.0, y: 2.0, z: -0.5, yawDeg: 30.0, traceId: "det-truth-1");
        var context1 = FusionContext.Create("hydronom-uuv-main", clock, frameId: "map", maxSampleAgeMs: 500.0);
        var fused1 = estimator.Fuse(batch1, context1);

        Assert.NotNull(fused1);
        Assert.True(fused1!.Value.TemporalEvidence is { } ev1 && ev1.IsValidFor(clock.UtcNow));
        Assert.Equal(clock.UtcNow, fused1.Value.TimestampUtc);
        Assert.Equal(clock.UtcNow, estimator.LastDiagnostics.TimestampUtc);

        var gpsImuEstimator = new GpsImuStateEstimator();
        var gpsImuFused = gpsImuEstimator.Fuse(batch1, context1);
        Assert.NotNull(gpsImuFused);
        Assert.Equal(clock.UtcNow, gpsImuEstimator.LastDiagnostics.TimestampUtc);

        var candidate1 = fused1.Value.ToCandidate(VehicleStateSourceKind.CSharpFusion, "DET_TICK_1");

        var res1 = authority.Evaluate(current, candidate1, utcNow: clock.UtcNow);
        Assert.True(res1.Accepted);
        Assert.Equal(clock.UtcNow, res1.EvaluatedUtc);
        current = res1.StateAfter;

        // Rejected authority evaluation must also stamp EvaluatedUtc with the active deterministic clock, not wall clock.
        var rejectedFuture = authority.Evaluate(
            current,
            candidate1 with { TimestampUtc = clock.UtcNow.AddMilliseconds(50) },
            utcNow: clock.UtcNow);
        Assert.False(rejectedFuture.Accepted);
        Assert.Equal(clock.UtcNow, rejectedFuture.EvaluatedUtc);

        // Tick 2 at t = +200ms (100ms later -> fresh, strictly monotonic)
        clock.Step();
        var batch2 = CreateDeterministicGpsImuBatch(clock, seq: 2, x: 1.2, y: 2.0, z: -0.5, yawDeg: 31.0, traceId: "det-truth-2");
        var context2 = FusionContext.Create("hydronom-uuv-main", clock, frameId: "map", maxSampleAgeMs: 500.0);
        var fused2 = estimator.Fuse(batch2, context2);

        Assert.NotNull(fused2);
        Assert.Equal(clock.UtcNow, fused2!.Value.TimestampUtc);
        Assert.Equal(clock.UtcNow, estimator.LastDiagnostics.TimestampUtc);
        Assert.False(batch2[0].IsStale(500.0, clock.UtcNow));

        // Advancing clock by 600ms without new samples causes batch2 to become stale deterministically!
        clock.Step(TimeSpan.FromMilliseconds(600));
        Assert.True(batch2[0].IsStale(500.0, clock.UtcNow));
        var staleContext = FusionContext.Create("hydronom-uuv-main", clock, frameId: "map", maxSampleAgeMs: 500.0);
        var staleFused = estimator.Fuse(batch2, staleContext);
        Assert.Null(staleFused);
        Assert.Equal(clock.UtcNow, estimator.LastDiagnostics.TimestampUtc);
    }

    [Fact]
    public void TelemetryUtcContract_RemainsValidUtcWithoutWallClockLeakageAcrossDomains()
    {
        var simClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(50));
        simClock.Step();
        var snap = simClock.CaptureSnapshot();

        // Telemetry wire timestamps remain DateTimeKind.Utc (Offset == TimeSpan.Zero),
        // while RealWallClockUtc stays null to preserve domain honesty.
        Assert.Equal(DateTimeKind.Utc, snap.TimestampUtc.Kind);
        Assert.Null(snap.RealWallClockUtc);

        var observedOffset = new DateTimeOffset(snap.TimestampUtc, TimeSpan.Zero);
        var status = new Hydronom.Contracts.RuntimeStatusV1
        {
            SchemaVersion = Hydronom.Contracts.RuntimeStatusV1.Version,
            ObservedUtc = observedOffset,
            RuntimeConnected = true,
            LastIngressUtc = observedOffset,
            LastVehicleTelemetryUtc = observedOffset,
            ObservedVehicleId = "hydronom-uuv-main",
            ReceivedMessages = 1,
            RuntimeSensorHealthy = true,
            LastRuntimeSensorObservationUtc = observedOffset
        };
        Assert.True(status.IsValid());
    }

    private static TimeStampSnapshot[] RunMixedSequence(DeterministicSimulationClock clock)
    {
        var list = new List<TimeStampSnapshot>
        {
            clock.CaptureSnapshot(),
            clock.Step(),
            clock.Step(TimeSpan.FromMilliseconds(35)),
            clock.StepSeconds(0.05),
            clock.Pause(),
            clock.Resume(),
            clock.AdvanceSteps(3)
        };
        return list.ToArray();
    }

    private static IReadOnlyList<SensorSample> CreateDeterministicGpsImuBatch(
        DeterministicSimulationClock clock,
        long seq,
        double x,
        double y,
        double z,
        double yawDeg,
        string traceId)
    {
        var captureUtc = clock.UtcNow;
        var timing = SensorTiming.FromCapture(captureUtc, clock, targetRateHz: 10.0, effectiveRateHz: 10.0);
        var provenance = new SimObservationProvenance("hydronom-uuv-main", "map", traceId, captureUtc);

        var gps = SensorSample.Create(
            sensor: SensorIdentity.Create("gps0", "sim_gps", SensorDataKind.Gps, "gps_link"),
            source: SensorSourceInfo.Sim("sim_gps") with { Endpoint = "physics_truth" },
            sequence: seq,
            dataKind: SensorDataKind.Gps,
            data: new GpsSampleData(41.0, 29.0, z, x, y, z, 1.0, yawDeg, 0.8, 3, 12),
            quality: SensorQuality.Good(SensorBackendKind.Sim, "sim_gps", simulated: true, confidence: 0.95),
            timing: timing) with { SimulationProvenance = provenance };

        var imu = SensorSample.Create(
            sensor: SensorIdentity.Create("imu0", "sim_imu", SensorDataKind.Imu, "imu_link"),
            source: SensorSourceInfo.Sim("sim_imu") with { Endpoint = "physics_truth" },
            sequence: seq,
            dataKind: SensorDataKind.Imu,
            data: new ImuSampleData(0, 0, -9.81, 0, 0, 0, null, null, null, 0, 0, yawDeg, 25.0),
            quality: SensorQuality.Good(SensorBackendKind.Sim, "sim_imu", simulated: true, confidence: 0.95),
            timing: timing) with { SimulationProvenance = provenance };

        return new[] { gps, imu };
    }
}
