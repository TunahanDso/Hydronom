using Hydronom.Core.Control;
using Hydronom.Core.Control.Degraded;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules.Control;
using Xunit;

namespace Hydronom.Core.Tests.Control;

/// <summary>The ranges and gains of the controller were made for boats of 20 kg. A hull of 320 kg needs more moment and a calmer hand; the light ones keep theirs.</summary>
public sealed class HeavyHullTests
{
    private const double I = 640, DragL = 170, DragQ = 260;
    private static readonly ControlDynamicsAdaptation Heavy = ControlDynamicsAdaptation.Disabled with
        { SurgeMassKg = 320, SurgeDragLinear = 22, SurgeDragQuadratic = 32, YawInertiaKgM2 = I, YawDragLinear = DragL, YawDragQuadratic = DragQ };
    private static readonly ControlDynamicsAdaptation Light = ControlDynamicsAdaptation.Disabled with
        { SurgeMassKg = 16.5, SurgeDragLinear = 6.2, SurgeDragQuadratic = 11.8, YawInertiaKgM2 = 2.25, YawDragLinear = 3.4, YawDragQuadratic = 6.2 };

    private static PlatformControlModule Control(ControlDynamicsAdaptation hull, double surgeN, double yawNm)
    {
        var c = new PlatformControlModule();
        c.SetDynamicsModel(hull);
        c.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
        {
            PositiveSurgeAuthority = surgeN, NegativeSurgeAuthority = 0.6 * surgeN, PositiveYawAuthority = yawNm, NegativeYawAuthority = yawNm, HasReverseAuthority = true, ReverseConfidence = 1,
            CanGenerateYawMoment = true
        });
        return c;
    }

    /// <summary>Turns from north to a new heading while it holds its place. The drives follow the order as fast as the limiter lets them.</summary>
    private static (double SettledS, double SwingDeg, double MostNm) Turn(ControlDynamicsAdaptation hull, double surgeN, double yawNm, double byDeg)
    {
        var control = Control(hull, surgeN, yawNm);
        var intent = new ControlIntent(ControlIntentKind.HoldPosition, Vec3.Zero, byDeg, 0, 0, 0, true, true, true, 0, "test");
        double yaw = 0, rate = 0, given = 0, act = 0, settled = 0, most = 0, low = double.MaxValue, high = double.MinValue;
        const double dt = 0.05;
        for (int k = 0; k < 60 / dt; k++)
        {
            var state = VehicleState.Zero with { Orientation = new Orientation(0, 0, yaw * 180 / Math.PI), AngularVelocity = new Vec3(0, 0, rate * 180 / Math.PI) };
            double order = control.Update(intent, state, dt).Command.Tz, step = Math.Max(15, yawNm) * dt;
            given += Math.Clamp(order - given, -step, step);
            act += (given - act) * dt / 0.25;
            most = Math.Max(most, Math.Abs(order));
            rate += dt * (act - hull.YawDragLinear * rate - hull.YawDragQuadratic * rate * Math.Abs(rate)) / hull.YawInertiaKgM2;
            yaw += dt * rate;
            double deg = yaw * 180 / Math.PI;
            if (Math.Abs(deg - byDeg) > 3) settled = k * dt;
            if (k * dt > 40) (low, high) = (Math.Min(low, deg), Math.Max(high, deg));
        }
        return (settled, high - low, most);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(90)]
    [InlineData(-150)]
    public void A_heavy_hull_turns_in_reasonable_time_and_comes_to_rest(double byDeg)
    {
        var (settled, swing, most) = Turn(Heavy, 380, 300, byDeg);
        Assert.InRange(settled, 0.5, Math.Abs(byDeg) / 15 + 8);
        Assert.True(swing < 1, $"swings by {swing:F1} degrees");
        Assert.InRange(most, 50, 300);
    }

    [Fact]
    public void A_light_hull_keeps_the_general_bound_and_the_quick_response()
    {
        var (_, swing, most) = Turn(Light, 64, 13, 90);
        Assert.InRange(most, 4, 8.0001);
        Assert.True(swing < 1);
        // 4 rad/s, critically damped, as before.
        double e = 0.05, w = 0.02, wanted = 0.5 * 4 * e;
        Assert.Equal(2 * 4 * 2.25 * (wanted - w) + (3.4 + 6.2 * wanted) * wanted, TurnModel.MomentNm(e, w, 2.25, 8, 3.4, 6.2), 9);
    }

    /// <summary>A boat that comes in at 1.5 m/s has to go to a place behind it. The way it still runs ahead, and where its bow points in the end.</summary>
    private static (double RunsM, double YawDeg, double EndX) GoesBack(bool backwards)
    {
        var control = Control(Heavy, 380, 190);
        var hull = new PlanarHull(320, I, 22, 32, 130, 320, DragL, DragQ);
        var s = new PlanarState(0, 0, 0, 1.5, 0, 0);
        double most = 0, thrust = 0, moment = 0;
        for (int k = 0; k < 12 * 20; k++)
        {
            var target = new Vec3(-8, 0.5, 0);
            var intent = new ControlIntent(ControlIntentKind.Navigate, target, Math.Atan2(target.Y - s.Y, target.X - s.X) * 180 / Math.PI, 1.2, 0, 0, false, true, true, 0, "test") { Backwards = backwards };
            var state = VehicleState.Zero with { Position = new Vec3(s.X, s.Y, 0), LinearVelocity = new Vec3(s.Vx, s.Vy, 0), Orientation = new Orientation(0, 0, s.Yaw * 180 / Math.PI), AngularVelocity = new Vec3(0, 0, s.Rate * 180 / Math.PI) };
            var order = control.Update(intent, state, 0.05).Command;
            (thrust, moment) = (thrust + (Math.Clamp(order.Fx, -220, 380) - thrust) * 0.05 / 0.25, moment + (Math.Clamp(order.Tz, -190, 190) - moment) * 0.05 / 0.25);
            s = hull.Step(s, thrust, 0, moment, new(0, 0), 0.05);
            most = Math.Max(most, s.X);
        }
        return (most, s.Yaw * 180 / Math.PI, s.X);
    }

    [Fact]
    public void Astern_a_boat_stops_sooner_than_in_a_turn_and_keeps_its_bow()
    {
        var astern = GoesBack(true);
        var turning = GoesBack(false);
        Assert.InRange(astern.RunsM, 0.5, 2.6);
        Assert.True(astern.RunsM < 0.7 * turning.RunsM, $"astern {astern.RunsM:F1} m, in a turn {turning.RunsM:F1} m");
        Assert.InRange(Math.Abs(astern.YawDeg), 0, 25);
        Assert.True(astern.EndX < -3, $"ends at {astern.EndX:F1}");
    }

    /// <summary>
    /// A boat that cannot push sideways comes to a place in a river and stays there. Greatest distance from the place after it has arrived, and the greatest way that
    /// it runs past it on the side it comes from.
    /// </summary>
    private static (double ArrivedS, double WorstM) StaysInCurrent(double east, double north, double fromDeg)
    {
        var control = new PlatformControlModule { CompensatesDrift = true };
        control.SetDynamicsModel(Heavy with { SurgeForceLimitN = 323 });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
        {
            PositiveSurgeAuthority = 380, NegativeSurgeAuthority = 220, PositiveYawAuthority = 190, NegativeYawAuthority = 190, HasReverseAuthority = true, ReverseConfidence = 1, CanGenerateYawMoment = true
        });
        var hull = new PlanarHull(320, I, 22, 32, 130, 320, DragL, DragQ);
        double a = fromDeg * Math.PI / 180, arrived = double.NaN, worst = 0, thrust = 0, moment = 0;
        var s = new PlanarState(-25 * Math.Cos(a), -25 * Math.Sin(a), a, 0.8 * Math.Cos(a), 0.8 * Math.Sin(a), 0);
        for (int k = 0; k < 240 * 20; k++)
        {
            double far = Math.Sqrt(s.X * s.X + s.Y * s.Y), bearing = Math.Atan2(-s.Y, -s.X) * 180 / Math.PI;
            var intent = far > 1.5
                ? new ControlIntent(ControlIntentKind.Navigate, Vec3.Zero, bearing, 0.5, 0, 0, false, true, true, 0, "test") { DistanceToStopM = far }
                : new ControlIntent(ControlIntentKind.HoldPosition, Vec3.Zero, 0, 0, 0, 0, true, true, true, 0, "test");
            var state = VehicleState.Zero with { Position = new Vec3(s.X, s.Y, 0), LinearVelocity = new Vec3(s.Vx, s.Vy, 0), Orientation = new Orientation(0, 0, s.Yaw * 180 / Math.PI), AngularVelocity = new Vec3(0, 0, s.Rate * 180 / Math.PI) };
            var order = control.Update(intent, state, 0.05).Command;
            (thrust, moment) = (thrust + (Math.Clamp(order.Fx, -220, 380) - thrust) * 0.05 / 0.25, moment + (Math.Clamp(order.Tz, -190, 190) - moment) * 0.05 / 0.25);
            var through = hull.Step(s with { Vx = s.Vx - east, Vy = s.Vy - north }, thrust, 0, moment, new(0, 0), 0.05);
            s = through with { X = through.X + 0.05 * east, Y = through.Y + 0.05 * north, Vx = through.Vx + east, Vy = through.Vy + north };
            if (double.IsNaN(arrived) && far < 1.5) arrived = k * 0.05;
            if (!double.IsNaN(arrived)) worst = Math.Max(worst, far);
        }
        return (arrived, worst);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(-0.9, 0, 0)]
    [InlineData(0.9, 0, 0)]
    [InlineData(0, 0.9, 0)]
    [InlineData(-0.5, -0.75, 26)]
    [InlineData(-0.5, -0.75, 150)]
    [InlineData(0.6, -0.6, 90)]
    public void In_a_current_a_boat_stays_where_it_was_sent_with_its_bow_against_the_water(double east, double north, double fromDeg)
    {
        var (arrived, worst) = StaysInCurrent(east, north, fromDeg);
        Assert.InRange(arrived, 1, 200);
        // The place beside a bank has a hull's radius of room, no more.
        Assert.True(worst < 2.5, $"arrived after {arrived:F0} s, then went {worst:F1} m away");
    }

    /// <summary>
    /// The way leads down the river, the bow points up it, and the guidance waits for the turn before it asks for speed. A vehicle that held itself against the water
    /// meanwhile never turned: it hung at one place for five minutes, until a trunk came down the river.
    /// </summary>
    [Theory]
    [InlineData(false, 1.0)]
    [InlineData(true, 1.0)]
    [InlineData(false, 0.5)]
    [InlineData(true, 0.5)]
    public void Whoever_goes_down_the_river_does_not_hang_in_it(bool sideways, double current)
    {
        var control = new PlatformControlModule { CompensatesDrift = true };
        control.SetDynamicsModel(Heavy with { SurgeForceLimitN = 323 });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
        {
            PositiveSurgeAuthority = 380, NegativeSurgeAuthority = 220, PositiveYawAuthority = 190, NegativeYawAuthority = 190, HasReverseAuthority = true, ReverseConfidence = 1, CanGenerateYawMoment = true, CanGenerateLateralForce = sideways
        });
        var hull = new PlanarHull(320, I, 22, 32, 130, 320, DragL, DragQ);
        var s = new PlanarState(60, 0, 0, 0, 0, 0);
        double thrust = 0, moment = 0, there = double.NaN;
        for (int k = 0; k < 300 * 20 && double.IsNaN(there); k++)
        {
            double bearing = Math.Atan2(-s.Y, -s.X) * 180 / Math.PI, yaw = s.Yaw * 180 / Math.PI, off = Math.Abs(Math.IEEERemainder(bearing - yaw, 360)), far = Math.Sqrt(s.X * s.X + s.Y * s.Y);
            var intent = new ControlIntent(ControlIntentKind.Navigate, Vec3.Zero, bearing, off > 40 ? 0.12 : 0.7, 0, 0, false, true, true, 0, "test") { DistanceToStopM = far };
            var state = VehicleState.Zero with { Position = new Vec3(s.X, s.Y, 0), LinearVelocity = new Vec3(s.Vx, s.Vy, 0), Orientation = new Orientation(0, 0, yaw), AngularVelocity = new Vec3(0, 0, s.Rate * 180 / Math.PI) };
            var order = control.Update(intent, state, 0.05).Command;
            (thrust, moment) = (thrust + (Math.Clamp(order.Fx, -220, 380) - thrust) * 0.2, moment + (Math.Clamp(order.Tz, -190, 190) - moment) * 0.2);
            var through = hull.Step(s with { Vx = s.Vx + current }, thrust, 0, moment, new(0, 0), 0.05);
            s = through with { X = through.X - 0.05 * current, Vx = through.Vx - current };
            if (far < 12) there = k * 0.05;
        }
        Assert.InRange(there, 1, 120);
    }

    /// <summary>
    /// A rock lies beside the boat and the water sets slowly onto it. The guard names the way out: away from the rock, with the end of the boat that already points there. The boat took
    /// the water for the wrong side, kept its heading and was carried onto the rock in ten seconds (pilot of 6cc88866, C-normal-s23).
    /// </summary>
    [Theory]
    [InlineData(102, 0.10, 197)]
    [InlineData(102, 0.18, 236)]
    [InlineData(60, 0.25, 180)]
    [InlineData(-100, 0.25, 180)]
    [InlineData(0, 0.25, 180)]
    [InlineData(180, 0.25, 180)]
    public void Whoever_backs_away_from_a_rock_counts_the_water_on_the_right_side(double yawDeg, double set, double towardsDeg)
    {
        double east = set * Math.Cos(towardsDeg * Math.PI / 180), north = set * Math.Sin(towardsDeg * Math.PI / 180);
        var control = new PlatformControlModule { CompensatesDrift = true };
        control.AssumeDrift(new Vec3(east, north, 0));
        control.SetDynamicsModel(Heavy with { SurgeForceLimitN = 323 });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
        {
            PositiveSurgeAuthority = 380, NegativeSurgeAuthority = 220, PositiveYawAuthority = 190, NegativeYawAuthority = 190, HasReverseAuthority = true, ReverseConfidence = 1, CanGenerateYawMoment = true
        });
        var hull = new PlanarHull(320, I, 22, 32, 130, 320, DragL, DragQ);
        var s = new PlanarState(0, 0, yawDeg * Math.PI / 180, east, north, 0);
        double rockX = -3.7, rockY = 1.0, began = Math.Sqrt(rockX * rockX + rockY * rockY), nearest = began, far = began, thrust = 0, moment = 0;
        for (int k = 0; k < 40 * 20; k++)
        {
            double yaw = s.Yaw * 180 / Math.PI, awayX = s.X - rockX, awayY = s.Y - rockY;
            far = Math.Sqrt(awayX * awayX + awayY * awayY);
            nearest = Math.Min(nearest, far);
            double along = (Math.Cos(s.Yaw) * awayX + Math.Sin(s.Yaw) * awayY) / far, heading = Math.Atan2(awayY, awayX) * 180 / Math.PI + (along < 0 ? 180 : 0);
            double speed = WayOutRule.SpeedMps(along, 1, true, -(east * awayX + north * awayY) / far);
            var intent = new ControlIntent(ControlIntentKind.AvoidObstacle, new(s.X + 1.75 * awayX / far, s.Y + 1.75 * awayY / far, 0), heading, speed, 0, 0, true, true, along < 0, 1, "GEOM_ESCAPE_RECOVERY:test");
            var state = VehicleState.Zero with { Position = new Vec3(s.X, s.Y, 0), LinearVelocity = new Vec3(s.Vx, s.Vy, 0), Orientation = new Orientation(0, 0, yaw), AngularVelocity = new Vec3(0, 0, s.Rate * 180 / Math.PI) };
            var order = control.Update(intent, state, 0.05).Command;
            (thrust, moment) = (thrust + (Math.Clamp(order.Fx, -220, 380) - thrust) * 0.2, moment + (Math.Clamp(order.Tz, -190, 190) - moment) * 0.2);
            var through = hull.Step(s with { Vx = s.Vx - east, Vy = s.Vy - north }, thrust, 0, moment, new(0, 0), 0.05);
            s = through with { X = through.X + 0.05 * east, Y = through.Y + 0.05 * north, Vx = through.Vx + east, Vy = through.Vy + north };
        }
        // Side on, the turn comes first and the water has the boat meanwhile: that is the room with which the guard has to begin.
        Assert.True(nearest > began - Math.Max(0.2, 6.3 * set), $"came {began - nearest:F2} m nearer");
        Assert.True(far > began + 2, $"is {far - began:F2} m farther away after 40 s");
    }

    [Theory]
    [InlineData(1.0, 0.25, 0.2, 0.2, true)]
    [InlineData(1.0, 0.10, 0.2, 0.2, false)] // There is still time.
    [InlineData(1.0, 0.25, -0.1, 0.2, false)] // It is leaving already.
    [InlineData(1.0, 0.25, 0.2, 1.2, false)] // It passes by, and steering holds it off.
    [InlineData(0.3, 0.0, 0.2, 0.2, false)] // Still water: the guard for posts is enough.
    public void The_way_out_begins_while_there_is_room_for_the_turn(double clearance, double set, double closing, double speed, bool begins) =>
        Assert.Equal(begins, WayOutRule.BeginsNow(clearance, set, closing, speed));

    /// <summary>The boat leaves the fast water in the middle of a river: over ground it slows down, and no drive is to blame.</summary>
    private static ActuatorHealthEstimator River(double flowChange, double share, int seed, out bool alarm)
    {
        var hull = new PlanarHull(320, I, 22, 32, 130, 320, DragL, DragQ);
        LevelThruster[] pair = [new(-1.9, 1.0, 1, 0, -110, 190), new(-1.9, -1.0, 1, 0, -110, 190)];
        var estimate = new ActuatorHealthEstimator(hull, pair) { FlowChangeMps = flowChange };
        var random = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        var s = new PlanarState(0, 0, 0, 0, 0, 0);
        alarm = false;
        for (int k = 0; k < 200 * 20; k++)
        {
            double t = k * 0.05, course = 0.5 * Math.Sin(t / 14), east = t % 80 < 40 ? 0 : -1.2 * Math.Min(1, (t % 80 - 40) / 8), north = 0.4 * Math.Sin(t / 20);
            double u = Math.Cos(s.Yaw) * (s.Vx - east) + Math.Sin(s.Yaw) * (s.Vy - north), surge = Math.Clamp(110 + 300 * (1.7 - u), -200, 340);
            double moment = TurnModel.MomentNm(Math.IEEERemainder(course - s.Yaw, 2 * Math.PI), s.Rate, I, 166, DragL, DragQ);
            double[] order = [Math.Clamp(surge / 2 - moment / 2, -110, 190), Math.Clamp(surge / 2 + moment / 2, -110, 190)], given = [.. order];
            if (t > 60) given[0] *= share;
            // The hull moves with the water: what it feels is the speed through it.
            var through = hull.Step(s with { Vx = s.Vx - east, Vy = s.Vy - north }, given[0] + given[1], 0, given[1] - given[0], new(0, 0), 0.05);
            s = through with { Vx = through.Vx + east, Vy = through.Vy + north };
            estimate.Observe(s with { Vx = s.Vx + 0.03 * Gauss(), Vy = s.Vy + 0.03 * Gauss(), Rate = s.Rate + 0.008 * Gauss() }, order, true, 0.05);
            if (share == 1 && !estimate.AllGood) alarm = true;
        }
        return estimate;
    }

    [Fact]
    public void A_changing_current_is_no_lost_drive()
    {
        for (int seed = 1; seed <= 6; seed++) { River(0.1, 1, seed, out bool alarm); Assert.False(alarm, $"seed {seed}"); }
    }

    [Fact]
    public void A_dead_drive_is_still_found_in_a_river()
    {
        for (int seed = 1; seed <= 6; seed++) Assert.InRange(River(0.1, 0, seed, out _).Of(0).Share, -0.1, 0.3);
    }
}
