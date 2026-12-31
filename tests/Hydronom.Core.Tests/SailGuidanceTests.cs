using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>The sail plan must never ask for a heading that the sail cannot drive, except while it turns through the wind.</summary>
public sealed class SailGuidanceTests
{
    private const double NoGo = 40.0;
    private static readonly WindObservation FromNorth = new(90.0, 5.0, DateTime.UnixEpoch, "wind");

    private static VehicleState At(double x, double y, double yawDeg, double surge) => VehicleState.Zero with
    {
        Position = new Vec3(x, y, 0),
        Orientation = new Orientation(0, 0, yawDeg),
        LinearVelocity = new Vec3(Math.Cos(yawDeg * Math.PI / 180) * surge, Math.Sin(yawDeg * Math.PI / 180) * surge, 0)
    };

    private static double ToWind(double headingDeg) => Math.IEEERemainder(headingDeg - FromNorth.FromDeg, 360.0);

    [Theory]
    [InlineData(10, 0)]
    [InlineData(-6, -8)]
    [InlineData(0, -10)]
    public void ReachableTarget_IsSailedToDirectly(double x, double y)
    {
        double bearing = Math.Atan2(y, x) * 180 / Math.PI;
        var plan = new SailGuidance().Resolve(At(0, 0, bearing, 1.0), new Vec3(x, y, 0), FromNorth, NoGo);
        Assert.Equal(SailManeuver.Direct, plan.Maneuver);
        Assert.Equal(0.0, Math.IEEERemainder(plan.HeadingDeg - bearing, 360.0), 6);
    }

    /// <summary>The sailing boat hit a wall because it follows its tack, not the route, while it sails upwind.</summary>
    [Fact]
    public void TackThatEndsAtAnObstacle_IsLeftInTime()
    {
        var target = new Vec3(0, 30, 0);
        var free = new SailGuidance().Resolve(At(0, 0, 42, 1.0), target, FromNorth, NoGo, _ => 50, 6);
        double course = FromNorth.FromDeg + free.Side * 48;
        double Way(double c) => Math.Abs(Math.IEEERemainder(c - course, 360)) < 20 ? 4 : 50;
        Assert.Equal(-free.Side, new SailGuidance().Resolve(At(0, 0, 42, 1.0), target, FromNorth, NoGo, Way, 6).Side);
        // With room left, or with no better side, it stays on its tack.
        Assert.Equal(free.Side, new SailGuidance().Resolve(At(0, 0, 42, 1.0), target, FromNorth, NoGo, Way, 3).Side);
        Assert.Equal(free.Side, new SailGuidance().Resolve(At(0, 0, 42, 1.0), target, FromNorth, NoGo, _ => 4, 6).Side);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(5, 20)]
    [InlineData(-5, 20)]
    [InlineData(20, 22)]
    public void UpwindTarget_KeepsTheHeadingOutsideTheNoGoZone(double x, double y)
    {
        var plan = new SailGuidance().Resolve(At(0, 0, 0, 1.0), new Vec3(x, y, 0), FromNorth, NoGo);
        Assert.InRange(Math.Abs(ToWind(plan.HeadingDeg)), NoGo + SailGuidance.NoGoMarginDeg - 1e-9, 180.0);
    }

    [Fact]
    public void TurnThroughTheWind_NeedsSpeed()
    {
        // Heading 40 deg, target on the other tack at 170 deg: the short turn crosses the wind.
        var target = new Vec3(-20, 3.5, 0);
        var fast = new SailGuidance().Resolve(At(0, 0, 40, 1.0), target, FromNorth, NoGo);
        var slow = new SailGuidance().Resolve(At(0, 0, 40, 0.3), target, FromNorth, NoGo);
        Assert.Equal(SailManeuver.Tack, fast.Maneuver);
        Assert.True(Math.IEEERemainder(fast.HeadingDeg - 40, 360) > 0);
        Assert.Equal(SailManeuver.Wear, slow.Maneuver);
        Assert.True(Math.IEEERemainder(slow.HeadingDeg - 40, 360) < 0);
    }

    [Theory]
    [InlineData(0.0, 1)]
    [InlineData(-0.2, -1)]
    public void VehicleInIrons_FallsOff_WithTheRudderReversedAstern(double surge, int expected)
    {
        // Heading 70 deg is 20 deg clockwise of the wind, so the nearer way out is clockwise.
        var plan = new SailGuidance().Resolve(At(0, 0, 70, surge), new Vec3(0, 20, 0), FromNorth, NoGo);
        Assert.Equal(SailManeuver.EscapeIrons, plan.Maneuver);
        Assert.Equal(-expected, Math.Sign(Math.IEEERemainder(plan.HeadingDeg - 70, 360)));
    }

    [Fact]
    public void UnusableWind_IsRefused() => Assert.Throws<ArgumentException>(() =>
        new SailGuidance().Resolve(VehicleState.Zero, new Vec3(1, 0, 0), new WindObservation(double.NaN, 5, DateTime.UnixEpoch, "wind"), NoGo));
}
