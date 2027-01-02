using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Models;
using Hydronom.Core.Planning.Planners;
using Hydronom.Core.World.Models;
using Xunit;

namespace Hydronom.Core.Tests.Planning;

/// <summary>The way around obstacles. Each case is a defect that was measured on the real Runtime before the route search existed.</summary>
public sealed class ObstacleRouteTests
{
    private const double Hull = 0.7, Margin = 1.25, Tolerance = 0.75;
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ObstacleRoute Find((double, double) goal, IReadOnlyList<RouteObstacle> obstacles, IReadOnlyList<(double X, double Y)>? previous = null) =>
        ObstacleRouteFinder.Find((0, 0), goal, Tolerance, obstacles, Hull, Margin, previous);

    private static double HullClearance(IReadOnlyList<(double X, double Y)> points, IEnumerable<RouteObstacle> obstacles)
    {
        double least = double.PositiveInfinity;
        var (x, y) = (0.0, 0.0);
        foreach (var p in points)
        {
            for (int i = 0; i <= 200; i++)
            {
                double px = x + (p.X - x) * i / 200, py = y + (p.Y - y) * i / 200;
                foreach (var o in obstacles) least = Math.Min(least, Math.Sqrt((px - o.X) * (px - o.X) + (py - o.Y) * (py - o.Y)) - o.RadiusM - Hull);
            }
            (x, y) = p;
        }
        return least;
    }

    private static RouteObstacle[] Wall(double x, double from, double to) =>
        Enumerable.Range(0, (int)((to - from) / 1.5) + 1).Select(i => new RouteObstacle($"w{i}", x, from + i * 1.5, 1)).ToArray();

    [Fact]
    public void FreeWay_IsTheStraightLine()
    {
        var route = Find((20, 0), [new("far", 10, 8, 1)]);
        Assert.Equal(RouteStatus.Direct, route.Status);
        Assert.Single(route.Points);
    }

    [Fact]
    public void Wall_IsPassedAtItsEnd()
    {
        var wall = Wall(12, -6, 6);
        var route = Find((24, 0), wall);
        Assert.Equal(RouteStatus.Around, route.Status);
        Assert.True(HullClearance(route.Points, wall) >= ObstacleRouteFinder.SmallestMarginM - 1e-6);
    }

    /// <summary>A local minimum: the direct way leads into a U, and the way out starts by going back.</summary>
    [Fact]
    public void Pocket_IsLeftBackwards()
    {
        RouteObstacle[] pocket = [.. Wall(6, -4.5, 4.5), .. Enumerable.Range(0, 5).SelectMany(i => new RouteObstacle[] { new($"a{i}", 6 - i * 1.5, 6, 1), new($"b{i}", 6 - i * 1.5, -6, 1) })];
        var route = Find((16, 0), pocket);
        Assert.Equal(RouteStatus.Around, route.Status);
        Assert.True(HullClearance(route.Points, pocket) >= ObstacleRouteFinder.SmallestMarginM - 1e-6);
        Assert.Contains(route.Points, p => p.X < 1);
    }

    [Fact]
    public void ClosedRing_HasNoRoute_AndNamesAnObstacle()
    {
        var ring = Enumerable.Range(0, 24).Select(i => new RouteObstacle($"r{i}", 7 * Math.Cos(i * Math.PI / 12), 7 * Math.Sin(i * Math.PI / 12), 1)).ToArray();
        var route = Find((20, 0), ring);
        Assert.Equal(RouteStatus.NoRoute, route.Status);
        Assert.False(route.Found);
        Assert.StartsWith("r", route.BlockedBy);
        Assert.Empty(route.Points);
    }

    [Fact]
    public void CoveredTarget_IsOccupied_NotMovedAside()
    {
        var route = Find((15, 0), [new("z", 15, 0, 2)]);
        Assert.Equal(RouteStatus.TargetOccupied, route.Status);
        Assert.Equal("z", route.BlockedBy);
        Assert.Equal("TARGET_OCCUPIED:z", ObstacleAwareGlobalPlanner.Reason(route));
    }

    [Fact]
    public void SameInput_GivesTheSameRoute()
    {
        var wall = Wall(12, -5, 6);
        Assert.Equal(Find((24, 0), wall).Points, Find((24, 0), wall).Points);
    }

    /// <summary>Two ways of nearly equal length must not alternate while the vehicle drifts from one side to the other.</summary>
    [Fact]
    public void Planner_KeepsItsSide_WhenBothSidesAreAlmostEqual()
    {
        var planner = new ObstacleAwareGlobalPlanner();
        var obstacle = new HydronomWorldObject { Id = "o", Kind = "obstacle", X = 10, Radius = 1.5, IsBlocking = true };
        var revisions = new HashSet<int>();
        var sides = new HashSet<int>();
        for (int i = 0; i < 40; i++)
        {
            var path = planner.PlanGlobal(Context(new Vec3(i * 0.1, i % 2 == 0 ? 0.15 : -0.15, 0), new Vec3(20, 0, 0), default, obstacle));
            Assert.True(path.IsValid);
            Assert.Equal(RouteStatus.Around, path.Route!.Status);
            revisions.Add(path.Route.Revision);
            sides.Add(Math.Sign(path.Points[1].Position.Y));
        }
        Assert.Single(revisions);
        Assert.Single(sides);
    }

    /// <summary>The corners around a slowly moving obstacle move with it. That is no reason to change the side.</summary>
    [Fact]
    public void Planner_KeepsItsSide_WhileOvertaking()
    {
        var planner = new ObstacleAwareGlobalPlanner();
        int revision = 0;
        for (int i = 0; i < 60; i++)
        {
            var ahead = new HydronomWorldObject { Id = "m", Kind = "obstacle", X = 6 + 0.025 * i, Radius = 1, VelocityX = 0.25, ObservedUtc = Now, IsBlocking = true };
            var path = planner.PlanGlobal(Context(new Vec3(i * 0.02, i % 2 == 0 ? 0.05 : -0.05, 0), new Vec3(22, 0, 0), new Vec3(0.2, 0, 0), ahead));
            revision = path.Route!.Revision;
        }
        Assert.Equal(1, revision);
    }

    /// <summary>The old planner drove in front of a crossing obstacle and was hit by it.</summary>
    [Fact]
    public void CrossingObstacle_IsPassedBehind()
    {
        var crossing = new HydronomWorldObject { Id = "m", Kind = "obstacle", X = 12, Y = -6, Radius = 1, VelocityY = 0.6, ObservedUtc = Now, IsBlocking = true };
        var path = new ObstacleAwareGlobalPlanner().PlanGlobal(Context(Vec3.Zero, new Vec3(22, 0, 0), new Vec3(1.2, 0, 0), crossing));
        Assert.Equal(RouteStatus.Around, path.Route!.Status);
        Assert.True(path.Points.Skip(1).SkipLast(1).All(p => p.Position.Y < 0), "The obstacle goes to +Y, so behind it is -Y.");
    }

    /// <summary>A wreck lies a little to the left of the way, so the shorter way around it is on the right. There the river bank begins.</summary>
    [Fact]
    public void WayAround_TakesTheSideThatHasWater()
    {
        var wreck = new HydronomWorldObject { Id = "o", Kind = "obstacle", X = 10, Y = 0.6, Radius = 1.5, IsBlocking = true };
        PlannedPath Plan(Func<double, double, double>? water) => new ObstacleAwareGlobalPlanner().PlanGlobal(Context(Vec3.Zero, new Vec3(20, 0, 0), default, wreck) with { WaterBelowM = water });
        double Side(PlannedPath p) => p.Points.Skip(1).SkipLast(1).Average(q => q.Position.Y);
        double Bank(double x, double y) => 1.6 + 0.8 * y; // Less than 0.4 m to the right of -1.5 m.
        Assert.True(Side(Plan(null)) < 0);
        Assert.True(Side(Plan((_, _) => 5)) < 0);
        var wet = Plan(Bank);
        Assert.True(Side(wet) > 0);
        Assert.True(wet.Points.All(p => Bank(p.Position.X, p.Position.Y) > 0.4));
        // Water on neither side: the plan is no worse than without that knowledge.
        Assert.Equal(Plan(null).Points.Select(p => p.Position), Plan((_, _) => 0.1).Points.Select(p => p.Position));
    }

    /// <summary>Something lies on a bridge. Wheels cannot go around it through the river, so there is no way; on open ground there is one.</summary>
    [Theory]
    [InlineData(3.8, false)]
    [InlineData(9.0, true)]
    public void WayAround_DoesNotLeaveABridge(double halfWidthM, bool goesAround)
    {
        var slide = new HydronomWorldObject { Id = "slide", Kind = "obstacle", X = 40, Y = 0, Radius = 2.5, IsBlocking = true };
        var path = new ObstacleAwareGlobalPlanner().PlanGlobal(Context(Vec3.Zero, new Vec3(80, 0, 0), default, slide) with { WaterBelowM = (_, y) => Math.Abs(y) < halfWidthM ? 10 : double.NegativeInfinity });
        Assert.Equal(goesAround ? RouteStatus.Around : RouteStatus.NoRoute, path.Route!.Status);
        Assert.Equal(goesAround, path.IsValid);
        if (!goesAround) Assert.Equal("slide", path.Route.BlockedBy);
        Assert.All(path.Points, p => Assert.True(Math.Abs(p.Position.Y) < halfWidthM));
    }

    [Fact]
    public void WayOutOfASafetyDistance_NeverLeadsOnABank()
    {
        double Bank(double x, double y) => -0.65 * x - 0.5;
        // The wreck lies to the west and straight away from it is the bank in the east.
        var away = DepthRule.AwayOverWater(new(-4.5, 0, 0), 1, 0, 2.5, Bank);
        Assert.NotNull(away);
        Assert.True(away.Value.X > -0.11 && Math.Abs(away.Value.Y) > 0.9, $"{away}");
        Assert.Equal((-1.0, 0.0), DepthRule.AwayOverWater(new(-4.5, 0, 0), -1, 0, 2.5, Bank));
        Assert.Null(DepthRule.AwayOverWater(new(-4.5, 0, 0), 1, 0, 2.5, (_, _) => 0.2));
    }

    [Fact]
    public void NoRoute_GivesAnInvalidPlanWithTheReason()
    {
        var path = new ObstacleAwareGlobalPlanner().PlanGlobal(Context(Vec3.Zero, new Vec3(15, 0, 0), default,
            new HydronomWorldObject { Id = "z", Kind = "no_go_zone", X = 15, Radius = 3, IsBlocking = true }));
        Assert.False(path.IsValid);
        Assert.Empty(path.Points);
        Assert.Equal("TARGET_OCCUPIED:z", path.Summary);
    }

    [Theory]
    [InlineData(10, 0, 1.0, 8.0)]    // 10 - 1 radius - 0.7 hull - 0.3 reserve
    [InlineData(10, 5, 1.0, null)]   // passes beside it
    [InlineData(-10, 0, 1.0, null)]  // behind the vehicle
    [InlineData(10, 0, 0.0, null)]   // stands still
    public void StopRule_MeasuresTheWayToContactOnThePresentCourse(double x, double y, double speed, double? expected)
    {
        var state = VehicleState.Zero with { LinearVelocity = new Vec3(speed, 0, 0) };
        var distance = ObstacleStopRule.DistanceToContactM(state, Hull, [new HydronomWorldObject { Id = "o", Kind = "obstacle", X = x, Y = y, Radius = 1, IsBlocking = true }], Now);
        if (expected is null) Assert.Null(distance);
        else Assert.Equal(expected.Value, distance!.Value, 6);
    }

    [Fact]
    public void StopRule_AnApproachingObstacleLeavesLessWay()
    {
        var state = VehicleState.Zero with { LinearVelocity = new Vec3(1, 0, 0) };
        var comes = new HydronomWorldObject { Id = "o", Kind = "obstacle", X = 10, Radius = 1, VelocityX = -1, ObservedUtc = Now, IsBlocking = true };
        Assert.Equal(4.0, ObstacleStopRule.DistanceToContactM(state, Hull, [comes], Now)!.Value, 6);
    }

    private static PlanningContext Context(Vec3 at, Vec3 target, Vec3 velocity, params HydronomWorldObject[] objects) => new()
    {
        TimestampUtc = Now,
        VehicleState = VehicleState.Zero with { Position = at, LinearVelocity = velocity },
        Goal = new PlanningGoal { GoalId = "g", TargetPosition = target, AcceptanceRadiusMeters = Tolerance, DesiredCruiseSpeedMps = 1.2 },
        WorldObjects = objects,
        VehicleRadiusMeters = Hull,
        SafetyMarginMeters = Margin,
        MaxPlanSpeedMps = 1.5
    };
}
