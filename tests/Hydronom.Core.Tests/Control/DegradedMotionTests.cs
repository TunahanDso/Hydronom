using System.Diagnostics;
using Hydronom.Core.Control.Degraded;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Core.Tests.Control;

/// <summary>A boat with two thrusters astern that loses one of them. The numbers are those of a real profile, but nothing in the code knows the boat.</summary>
public sealed class DegradedMotionTests(ITestOutputHelper output)
{
    private static readonly PlanarHull Hull = new(16.5, 2.25, 6.2, 11.8, 19.5, 38.0, 3.4, 6.2);
    private static readonly LevelThruster[] Pair = [new(-0.58, 0.26, 1, 0, -18, 32), new(-0.58, -0.26, 1, 0, -18, 32)];

    [Fact]
    public void Two_working_thrusters_can_steer_and_one_cannot()
    {
        Assert.True(LevelAuthority.Of(Pair, [1, 1]).CanSteer);
        foreach (double[] shares in new double[][] { [0, 1], [1, 0] })
        {
            var a = LevelAuthority.Of(Pair, shares);
            Assert.False(a.CanSteer);
            Assert.Equal(32, a.MaxSurgeN, 3);
            Assert.Equal(0, a.FreeMomentPortNm, 3);
            Assert.Equal(0, a.FreeMomentStarboardNm, 3);
        }
    }

    [Fact]
    public void A_good_boat_without_reverse_thrust_can_steer_although_it_cannot_turn_on_the_spot()
    {
        LevelThruster[] oneWay = [new(-0.58, 0.26, 1, 0, 0, 32), new(-0.58, -0.26, 1, 0, 0, 32)];
        var a = LevelAuthority.Of(oneWay, [1, 1]);
        Assert.Equal((true, 64.0, 0.0), (a.CanSteer, Math.Round(a.StraightSurgeN, 6), Math.Round(a.FreeMomentPortNm, 6)));
        Assert.False(LevelAuthority.Of(oneWay, [1, 0]).CanSteer);
        Assert.True(LevelAuthority.Of(oneWay, [1, 0.5]).CanSteer);
    }

    [Theory]
    [InlineData(0.75)]
    [InlineData(0.5)]
    [InlineData(0.25)]
    public void A_partial_loss_leaves_the_boat_steerable(double left)
    {
        var a = LevelAuthority.Of(Pair, [left, 1]);
        output.WriteLine($"{left}: {a}");
        Assert.True(a.CanSteer);
        // On the spot the weaker side limits both: its reverse or its forward thrust, at 2 x 0.26 m.
        Assert.Equal(0.52 * 18 * left, a.FreeMomentPortNm, 1);
        Assert.Equal(0.52 * Math.Min(18, 32 * left), a.FreeMomentStarboardNm, 1);
    }

    private static (PlanarState End, double Clearance) Drive(double[] shares, double goalX, double goalY, PlanarThreat? boat, PlanarDisturbance wind, double seconds, double yaw = 0)
    {
        // The limiter of the boat lets the thrust change by 40 N in a second.
        var planner = new DegradedMotionPlanner(Hull, Pair) { ThrustPerS = 40 };
        var s = new PlanarState(0, 0, yaw, 0, 0, 0);
        double least = double.PositiveInfinity;
        for (double t = 0; t < seconds; t += DegradedMotionPlanner.SegmentS)
        {
            PlanarThreat[] seen = boat is { } b ? [b with { X = b.X + b.Vx * t, Y = b.Y + b.Vy * t }] : [];
            planner.Plan(t, s, goalX, goalY, seen, shares, wind);
            for (int i = 0; i < 10; i++)
            {
                var (fx, fy, m) = planner.Advance(0.05, shares);
                s = Hull.Step(s, fx, fy, m, wind, 0.05);
                if (seen.Length > 0)
                {
                    double dt = (i + 1) * 0.05, dx = seen[0].X + seen[0].Vx * dt - s.X, dy = seen[0].Y + seen[0].Vy * dt - s.Y;
                    least = Math.Min(least, Math.Sqrt(dx * dx + dy * dy) - seen[0].RadiusM);
                }
            }
        }
        return (s, least);
    }

    /// <summary>The state in which the boat of the matrix ran onto the islet: it drifted for minutes, grazing the shore, and its place lay far to the side.</summary>
    [Theory]
    [InlineData(0, 76)]
    [InlineData(1, 76)]
    [InlineData(0, 50)]
    [InlineData(1, 50)]
    public void Boat_with_one_thruster_does_not_graze_the_islet_beside_its_drift(int dead, double metresBefore)
    {
        double[] shares = [1, 1];
        shares[dead] = 0;
        var wind = new PlanarDisturbance(6, 6);
        var planner = new DegradedMotionPlanner(Hull, Pair) { ThrustPerS = 40 };
        var s = new PlanarState(-0.454 * metresBefore, -0.891 * metresBefore, 1.85, 0.25, 0.1, 0);
        double least = double.PositiveInfinity;
        for (double t = 0; t < 4 * metresBefore; t += DegradedMotionPlanner.SegmentS)
        {
            double gx = -195 - s.X, gy = 17 - s.Y, far = Math.Sqrt(gx * gx + gy * gy) / 25;
            planner.Plan(t, s, s.X + gx / far, s.Y + gy / far, [new(0, 0, 0, 0, 14.8)], shares, wind);
            for (int i = 0; i < 10; i++)
            {
                var (fx, fy, m) = planner.Advance(0.05, shares);
                s = Hull.Step(s, fx, fy, m, wind, 0.05);
            }
            least = Math.Min(least, Math.Sqrt(s.X * s.X + s.Y * s.Y) - 14.8);
        }
        output.WriteLine($"dead {dead} from {metresBefore} m: {least:F1} m");
        Assert.True(least > 2, $"{least}");
    }

    [Fact]
    public void Drift_follows_the_length_of_the_hull()
    {
        var planner = new DegradedMotionPlanner(Hull, Pair);
        foreach (double yaw in new[] { 0, 0.8, 1.6, 3 })
        {
            // The same as letting the hull go for a while.
            var s = new PlanarState(0, 0, yaw, 0, 0, 0);
            for (int i = 0; i < 1200; i++) s = Hull.Step(s, 0, 0, 0, new(6, 6), 0.05);
            var (x, y) = planner.DriftOf(new(0, 0, yaw, 0, 0, 0), new(6, 6));
            Assert.Equal(s.Vx, x, 3);
            Assert.Equal(s.Vy, y, 3);
        }
    }

    [Fact]
    public void The_order_never_changes_faster_than_the_limiter_allows_and_always_fits_the_drive_that_is_left()
    {
        double[] shares = [0, 1];
        var planner = new DegradedMotionPlanner(Hull, Pair) { ThrustPerS = 40 };
        planner.Reset([12, 30]);
        var s = new PlanarState(0, 0, 0, 1, 0, 0);
        double last = 30;
        for (int k = 0; k < 40; k++)
        {
            planner.Plan(k * 0.5, s, -20, 5, [], shares, new(6, 6));
            for (int i = 0; i < 10; i++)
            {
                var (fx, fy, m) = planner.Advance(0.05, shares);
                Assert.True(Math.Abs(fx - last) <= 40 * 0.05 + 1e-9, $"{last} -> {fx}");
                Assert.Equal(Pair[1].ArmM * fx, m, 9);
                (last, s) = (fx, Hull.Step(s, fx, fy, m, new(6, 6), 0.05));
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void With_one_thruster_the_boat_still_gets_to_a_place_in_calm_water(int dead)
    {
        double[] shares = [1, 1];
        shares[dead] = 0;
        var (end, _) = Drive(shares, 6, 0, null, default, 60);
        output.WriteLine($"{end}");
        Assert.True(Math.Sqrt((end.X - 6) * (end.X - 6) + end.Y * end.Y) < 3, $"{end}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void With_one_thruster_the_boat_leaves_the_course_of_another_boat(int dead)
    {
        double[] shares = [1, 1];
        shares[dead] = 0;
        // Straight at the boat with 4.5 m/s, seen 19 s before.
        var boat = new PlanarThreat(-85.5, 0, 4.5, 0, 2.8);
        var (_, clear) = Drive(shares, 0, 0, boat, default, 25);
        output.WriteLine($"dead {dead}: {clear:F2} m");
        Assert.True(clear > 0, $"{clear}");
    }

    /// <summary>The wind and the boat of the mission in which the old control was run over: 19 s of warning, 6 N of wind from the south-west.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void In_wind_the_boat_also_gets_out_of_the_way(int dead)
    {
        double[] shares = [1, 1];
        shares[dead] = 0;
        double worst = double.PositiveInfinity;
        for (int from = 0; from < 8; from++)
        {
            double a = from * Math.PI / 4;
            var boat = new PlanarThreat(-85.5 * Math.Cos(a), -85.5 * Math.Sin(a), 4.5 * Math.Cos(a), 4.5 * Math.Sin(a), 2.8);
            var (_, clear) = Drive(shares, 0, 0, boat, new(6.4, 6.4), 25, -2);
            output.WriteLine($"dead {dead} boat from {from * 45 + 180}: {clear:F2} m");
            worst = Math.Min(worst, clear);
        }
        Assert.True(worst > 0, $"{worst}");
    }

    /// <summary>Wind and current carry the boat onto an islet that lies far ahead on its drift. Sideways it gains only a few metres in the time of one plan.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 4)]
    [InlineData(1, -4)]
    public void Boat_with_one_thruster_clears_an_islet_that_lies_on_its_drift(int dead, double aside)
    {
        double[] shares = [1, 1];
        shares[dead] = 0;
        var wind = new PlanarDisturbance(6.4, 6.4);
        var (dx, dy) = new DegradedMotionPlanner(Hull, Pair).DriftOf(default, wind);
        double v = Math.Sqrt(dx * dx + dy * dy), ux = dx / v, uy = dy / v;
        var islet = new PlanarThreat(90 * ux - aside * uy, 90 * uy + aside * ux, 0, 0, 9);
        // It would run onto it if nobody drove.
        Assert.True(Math.Abs(aside) < islet.RadiusM);
        double seconds = 260 / v; // Twice the time in which the drift alone would bring it there.
        var (end, clear) = Drive(shares, 0, 0, islet, wind, seconds);
        output.WriteLine($"dead {dead} aside {aside}: drift {v:F2} m/s, {seconds:F0} s, clear {clear:F2} m, end {end}");
        Assert.True(clear > 1, $"{clear}");
    }

    [Fact]
    public void The_same_state_gives_the_same_plan_in_the_time_of_a_control_step()
    {
        PlanarThreat[] boats = [new(-85, 0, 4.5, 0, 2.8), new(40, 40, 0, 0, 2), new(-30, 10, 0, 0, 2)];
        var state = new PlanarState(0, 0, 1, 0.3, 0.1, 0.2);
        DegradedPlan One() => new DegradedMotionPlanner(Hull, Pair).Plan(0, state, 5, 5, boats, [0, 1], default);
        Assert.Equal(One(), One());
        var planner = new DegradedMotionPlanner(Hull, Pair);
        long began = Stopwatch.GetTimestamp();
        for (int i = 0; i < 20; i++) planner.Plan(i * 0.5, state, 5, 5, boats, [0, 1], default);
        double ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds / 20;
        output.WriteLine($"{ms:F2} ms per plan");
        Assert.True(ms < 40, $"{ms}");
    }
}
