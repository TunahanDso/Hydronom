using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public sealed class DriftMeetingTests
{
    private const double Reach = 11, Clear = 5;

    /// <summary>The boat lies still at the place, they pass, and the time within reach is counted as the world counts it: 12 m, ten seconds.</summary>
    [Theory]
    [InlineData(0.4, 0, 60, 0)]
    [InlineData(-0.5, -0.75, 40, 30)]
    [InlineData(0, 1.1, -50, 20)]
    [InlineData(1.0, 0.9, 25, 60)]
    public void Somebody_who_drifts_passes_long_enough_beside_the_waiting_boat(double east, double north, double boatX, double boatY)
    {
        var drift = new Vec3(east, north, 0);
        double Way(double x, double y) => Math.Sqrt(Math.Pow(x - boatX, 2) + Math.Pow(y - boatY, 2)) / 1.5;
        var place = DriftMeeting.Place(Vec3.Zero, drift, (x, y) => Way(x, y), Clear, Reach);
        Assert.NotNull(place);
        double there = Way(place.Value.X, place.Value.Y) + DriftMeeting.SettleS, beside = 0, nearest = double.PositiveInfinity;
        for (double t = 0; t < 600; t += 0.05)
        {
            double d = Math.Sqrt(Math.Pow(east * t - place.Value.X, 2) + Math.Pow(north * t - place.Value.Y, 2));
            nearest = Math.Min(nearest, d);
            if (t >= there && d <= 12) beside += 0.05;
        }
        Assert.InRange(beside, 11, 120);
        Assert.True(nearest >= Clear - 1e-9, $"came as near as {nearest:F1} m");
        Assert.InRange(DriftMeeting.Passes(Vec3.Zero, drift, place.Value), Clear - 1e-9, Reach - 2 + 1e-9);
    }

    [Fact]
    public void Slow_water_a_river_too_fast_and_no_free_water_give_no_place()
    {
        Assert.Null(DriftMeeting.Place(Vec3.Zero, new(0.2, 0, 0), (_, _) => 1, Clear, Reach));
        Assert.Null(DriftMeeting.Place(Vec3.Zero, new(3, 0, 0), (_, _) => 1, Clear, Reach));
        Assert.Null(DriftMeeting.Place(Vec3.Zero, new(0.8, 0, 0), (_, _) => null, Clear, Reach));
        // From behind a boat at 1.5 m/s does not get ahead of somebody at 1.35 m/s.
        Assert.Null(DriftMeeting.Place(Vec3.Zero, new(1.0, 0.9, 0), (x, y) => Math.Sqrt(Math.Pow(x - 25, 2) + Math.Pow(y + 60, 2)) / 1.5, Clear, Reach));
    }

    [Fact]
    public void Of_two_banks_it_takes_the_one_with_water()
    {
        var place = DriftMeeting.Place(Vec3.Zero, new(0.8, 0, 0), (_, y) => y < 0 ? 5 : null, Clear, Reach);
        Assert.True(place is { Y: < 0 });
    }
}
