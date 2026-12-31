using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Xunit;

namespace Hydronom.Core.Tests.Safety;

public sealed class SafetyLimiterAndStateAuthorityTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SafetyLimiter_SanitizesNonFiniteInputsClampsRatesAbsoluteLimitsAndResetsHistory()
    {
        var limiter = new SafetyLimiter(throttleRatePerSec: 10.0, rudderRatePerSec: 5.0);
        limiter.SetTurnAssist(enabled: false);
        limiter.SetAxisDeadbands(fx: 0.1, fy: 0.1, fz: 0.1, tx: 0.1, ty: 0.1, tz: 0.1);
        limiter.SetAxisAbsoluteLimits(enabled: true, fx: 5.0, fy: 4.0, fz: 4.0, tx: 2.0, ty: 2.0, tz: 3.0);

        // Non-finite inputs must be sanitized to zero and flagged.
        var nanReport = limiter.LimitAdvanced(new DecisionCommand(double.NaN, double.PositiveInfinity, 0, 0, 0, double.NegativeInfinity), 0.1);
        Assert.True(nanReport.Flags.InvalidFx);
        Assert.True(nanReport.Flags.InvalidFy);
        Assert.True(nanReport.Flags.InvalidTz);
        Assert.Equal(0.0, nanReport.Output.Fx, 12);
        Assert.Equal(0.0, nanReport.Output.Fy, 12);
        Assert.Equal(0.0, nanReport.Output.Tz, 12);

        // Deadband holds previous output (0.0) when delta < 0.1.
        var deadbandReport = limiter.LimitAdvanced(new DecisionCommand(0.05, 0, 0, 0, 0, 0), 0.1);
        Assert.True(deadbandReport.Flags.DeadbandedFx);
        Assert.Equal(0.0, deadbandReport.Output.Fx, 12);

        // Rate limit: 10 N/s * 0.1 s = 1.0 N max change from 0.0 -> 1.0 N.
        var rateReport = limiter.LimitAdvanced(new DecisionCommand(8.0, 0, 0, 0, 0, 0), 0.1);
        Assert.True(rateReport.Flags.RateLimitedFx);
        Assert.Equal(1.0, rateReport.Output.Fx, 12);

        // Invalid dt (> 0.25s) must be clamped and flagged.
        var clampedDtReport = limiter.LimitAdvanced(new DecisionCommand(20.0, 0, 0, 0, 0, 0), 1.0);
        Assert.True(clampedDtReport.Flags.DtClamped);
        Assert.Equal(0.25, clampedDtReport.DtUsed, 12);
        Assert.Equal(3.5, clampedDtReport.Output.Fx, 12);

        // Reset clears history so next step goes straight to absolute cap (5.0 N) without rate lag.
        limiter.Reset();
        var absReport = limiter.LimitAdvanced(new DecisionCommand(12.0, 0, 0, 0, 0, -9.0), 0.1);
        Assert.True(absReport.Flags.AbsoluteLimitedFx);
        Assert.True(absReport.Flags.AbsoluteLimitedTz);
        Assert.False(absReport.Flags.RateLimitedFx);
        Assert.Equal(5.0, absReport.Output.Fx, 12);
        Assert.Equal(-3.0, absReport.Output.Tz, 12);
    }

    [Fact]
    public void StateAuthorityManager_KeepsTheLastPlaceWhenNobodyMeasuresItAndTakesTheHeightThatIsMeasured()
    {
        var manager = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        var initial = VehicleOperationalState.CreateInitial("vtol") with { TimestampUtc = BaseUtc.AddSeconds(-5) };
        var current = manager.Evaluate(initial, MakeCandidate("vtol", BaseUtc, 180.0, -90.0, 40.0, VehicleStateSourceKind.CSharpFusion, 0.9, "map"), BaseUtc).StateAfter;

        var at = BaseUtc.AddMilliseconds(100);
        var seen = new FusionComponentEvidence(FusionComponentMode.Measured, new FusionObservation("s", "imu0", "imu0", SensorDataKind.Imu, at, null));
        var blind = MakeCandidate("vtol", at, 0.0, 0.0, 39.8, VehicleStateSourceKind.CSharpFusion, 0.9, "map") with
        {
            TemporalEvidence = new FusionTemporalEvidence(FusionInputDomain.Physical, at, at, at, default, seen, seen, seen, seen, default, default, seen)
        };
        var kept = manager.Evaluate(current, blind, at);
        Assert.True(kept.Accepted, kept.Reason);
        Assert.Equal((180.0, -90.0, 39.8), (kept.StateAfter.Pose.X, kept.StateAfter.Pose.Y, kept.StateAfter.Pose.Z));

        // The same zero with evidence is a jump, and stays refused.
        var jump = blind with { TemporalEvidence = blind.TemporalEvidence!.Value with { HorizontalPosition = seen } };
        Assert.Equal(StateUpdateDecision.RejectedTeleportDetected, manager.Evaluate(current, jump, at).Decision);
    }

    [Theory]
    [InlineData(45, false, 60, true)] // Drifted for 45 s without satellites: it can be there.
    [InlineData(45, true, 60, false)] // The same, but the place was measured and refused all the time: still a jump.
    [InlineData(1, false, 60, false)]
    [InlineData(45, false, 900, false)] // No drift is that fast.
    public void StateAuthorityManager_TakesTheFirstNewPlaceAfterBlindnessOnlyIfTheVehicleCanHaveDriftedThere(int blindS, bool refused, double moved, bool taken)
    {
        var manager = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        var state = VehicleOperationalState.CreateInitial("vtol") with { TimestampUtc = BaseUtc.AddSeconds(-5) };
        StateUpdateCandidate At(DateTime at, double x, bool place)
        {
            var seen = new FusionComponentEvidence(FusionComponentMode.Measured, new FusionObservation("s", "imu0", "imu0", SensorDataKind.Imu, at, null));
            return MakeCandidate("vtol", at, x, 0, 40, VehicleStateSourceKind.CSharpFusion, 0.9, "map") with
            {
                HorizontalRefused = refused, TemporalEvidence = new FusionTemporalEvidence(FusionInputDomain.Physical, at, at, at, place ? seen : default, seen, seen, seen, seen, default, default, seen)
            };
        }
        state = manager.Evaluate(state, At(BaseUtc, 0, true), BaseUtc).StateAfter;
        var now = BaseUtc;
        for (int i = 0; i < blindS * 10; i++)
        {
            now = now.AddMilliseconds(100);
            var held = manager.Evaluate(state, At(now, 0, false), now);
            Assert.True(held.Accepted, held.Reason);
            state = held.StateAfter;
        }
        now = now.AddMilliseconds(100);
        var back = manager.Evaluate(state, At(now, moved, true), now);
        Assert.Equal(taken, back.Accepted);
        if (taken) Assert.Equal((moved, 0.0), (back.StateAfter.Pose.X, back.StateAfter.HorizontalBlindS));
    }

    [Theory]
    [InlineData(120, 75, true, true)] // A boat with a compass only: without satellites none of its estimates is good enough, and none comes through.
    [InlineData(0.5, 75, true, false)]
    [InlineData(120, 2000, true, false)] // No drift is that fast.
    [InlineData(120, 75, false, false)] // Nobody can say what was measured in between.
    public void StateAuthorityManager_TakesTheFirstPlaceAfterATimeInWhichNoEstimateCameThrough(double silentS, double moved, bool evidence, bool taken)
    {
        var manager = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        StateUpdateCandidate At(DateTime at, double x)
        {
            var seen = new FusionComponentEvidence(FusionComponentMode.Measured, new FusionObservation("s", "gps0", "gps0", SensorDataKind.Gps, at, null));
            return MakeCandidate("usv", at, x, 0, 0, VehicleStateSourceKind.CSharpFusion, 0.9, "map") with
            {
                TemporalEvidence = evidence ? new FusionTemporalEvidence(FusionInputDomain.Physical, at, at, at, seen, seen, seen, seen, seen, default, default, seen) : null
            };
        }
        var state = manager.Evaluate(VehicleOperationalState.CreateInitial("usv") with { TimestampUtc = BaseUtc.AddSeconds(-5) }, At(BaseUtc, 0), BaseUtc).StateAfter;
        var now = BaseUtc.AddSeconds(silentS);
        Assert.Equal(taken, manager.Evaluate(state, At(now, moved), now).Accepted);
    }

    [Fact]
    public void StateAuthorityManager_EnforcesSourceFreshnessMonotonicityFrameAndTeleportGuards()
    {
        var manager = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        var initial = VehicleOperationalState.CreateInitial("hydronom-uuv-main") with
        {
            TimestampUtc = BaseUtc.AddSeconds(-5)
        };

        var firstCandidate = MakeCandidate(
            vehicleId: "hydronom-uuv-main",
            timestampUtc: BaseUtc,
            x: 10.0,
            y: 2.0,
            z: -1.0,
            source: VehicleStateSourceKind.CSharpFusion,
            confidence: 0.9,
            frameId: "map");

        // Initial acquisition from authorized fusion source succeeds.
        var accepted = manager.Evaluate(initial, firstCandidate, utcNow: BaseUtc.AddMilliseconds(50));
        Assert.True(accepted.Accepted);
        Assert.Equal(StateUpdateDecision.Accepted, accepted.Decision);
        var current = accepted.StateAfter;

        // Unauthorized PhysicsTruth source under CSharpPrimary must be rejected.
        var unauthorized = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), 10.1, 2.0, -1.0, VehicleStateSourceKind.PhysicsTruth, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.False(unauthorized.Accepted);
        Assert.Equal(StateUpdateDecision.RejectedSourceNotAuthorized, unauthorized.Decision);

        // Vehicle ID mismatch must be rejected.
        var wrongVehicle = manager.Evaluate(
            current,
            MakeCandidate("other-vehicle", BaseUtc.AddMilliseconds(100), 10.1, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedVehicleMismatch, wrongVehicle.Decision);

        // Frame mismatch must be rejected.
        var wrongFrame = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), 10.1, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "odom"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedFrameMismatch, wrongFrame.Decision);

        // Non-monotonic timestamp (<= current) must be rejected as stale.
        var nonMonotonic = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc, 10.0, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedStaleTimestamp, nonMonotonic.Decision);

        // Future timestamp (> utcNow) must be rejected as invalid data.
        var future = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(500), 10.1, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedInvalidData, future.Decision);

        // Stale candidate (> MaxStateAgeMs = 1000ms) must be rejected.
        var stale = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), 10.1, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(1500));
        Assert.Equal(StateUpdateDecision.RejectedStaleTimestamp, stale.Decision);

        // NaN pose must be rejected as invalid data even though Sanitized() would zero NaN.
        var nanPose = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), double.NaN, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedInvalidData, nanPose.Decision);

        // Teleport jump (> MaxTeleportDistanceMeters = 25m) must be rejected.
        var teleport = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), 60.0, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedTeleportDetected, teleport.Decision);

        // Physically impossible speed (10m in 0.1s = 100 m/s > 25 m/s) must be rejected.
        var impossibleSpeed = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), 20.0, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.95, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.Equal(StateUpdateDecision.RejectedPhysicallyImpossible, impossibleSpeed.Decision);

        // Plausible incremental update succeeds.
        var plausible = manager.Evaluate(
            current,
            MakeCandidate("hydronom-uuv-main", BaseUtc.AddMilliseconds(100), 10.2, 2.0, -1.0, VehicleStateSourceKind.CSharpFusion, 0.92, "map"),
            utcNow: BaseUtc.AddMilliseconds(150));
        Assert.True(plausible.Accepted);
        Assert.Equal(10.2, plausible.StateAfter.Pose.X, 12);
    }

    private static StateUpdateCandidate MakeCandidate(
        string vehicleId,
        DateTime timestampUtc,
        double x,
        double y,
        double z,
        VehicleStateSourceKind source,
        double confidence,
        string frameId)
    {
        return new StateUpdateCandidate(
            CandidateId: Guid.NewGuid().ToString("N"),
            VehicleId: vehicleId,
            TimestampUtc: timestampUtc,
            Pose: new VehiclePose(x, y, z, 0.0, frameId),
            Twist: VehicleTwist.Zero,
            Attitude: VehicleAttitude.Zero,
            SourceKind: source,
            Confidence: confidence,
            FrameId: frameId,
            Reason: "UNIT_TEST",
            InputSampleIds: Array.Empty<string>(),
            TraceId: "trace-unit-test");
    }
}
