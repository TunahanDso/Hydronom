using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

/// <summary>Ways over closed ground: around it, over a bridge from end to end, and from the middle of a bridge.</summary>
public sealed class WayMapTests
{
    /// <summary>A river of 40 m width runs through the middle from north to south. One bridge leads over it.</summary>
    private static WayMap River(bool bridge = true) => new(200, 4, (x, _) => Math.Abs(x) < 20 ? double.PositiveInfinity : 1, 0,
        bridge ? [new(-27, 60, 27, 60, 4.5, 0.5)] : null);

    [Fact]
    public void Without_a_bridge_nobody_gets_to_the_other_bank()
    {
        var there = River(false).To(100, 0);
        Assert.Null(there.Seconds(-100, 0));
        Assert.Null(there.Path(-100, 0));
        Assert.NotNull(there.Seconds(100, 80));
    }

    [Fact]
    public void A_way_over_the_bridge_goes_exactly_along_its_line()
    {
        var path = River().To(100, 0).Path(-100, 0)!;
        int head = Array.FindIndex(path, p => p.X == -27 && p.Y == 60);
        Assert.True(head >= 0, string.Join(' ', path));
        Assert.Equal((27.0, 60.0), path[head + 1]);
        Assert.Equal(100, path[^1].X, 6);
    }

    [Theory]
    [InlineData(-10, -100, -27)] // Nearer to the west end, and the goal is there as well.
    [InlineData(-10, 100, 27)]
    public void From_the_middle_of_a_bridge_it_goes_on_to_the_end_that_leads_to_the_goal(double x, double goalX, double firstX)
    {
        var map = River();
        var to = map.To(goalX, 60);
        Assert.Equal(firstX, to.Path(x, 60.5)![0].X, 6);
        Assert.NotNull(to.Seconds(x, 60.5));
        // The same question the other way round: what can somebody on the bridge reach?
        var here = map.To(x, 60.5);
        Assert.Equal(to.Seconds(x, 60.5)!.Value, here.Seconds(goalX, 60)!.Value, 0);
    }

    [Fact]
    public void Who_is_far_beside_the_middle_of_a_bridge_goes_back_to_it_first()
    {
        var way = River().To(100, 60).Path(-15, 62.5)!;
        Assert.Equal((-5, 60), (Math.Round(way[0].X, 6), Math.Round(way[0].Y, 6)));
        Assert.Equal((27, 60), (Math.Round(way[1].X, 6), Math.Round(way[1].Y, 6)));
    }

    [Fact]
    public void Who_begins_his_way_beside_the_head_of_a_bridge_enters_it_in_line()
    {
        var way = River().To(100, 60).Path(-28, 61.9)!;
        Assert.Equal((-17, 60), (Math.Round(way[0].X, 6), Math.Round(way[0].Y, 6)));
        Assert.Equal((27, 60), (Math.Round(way[1].X, 6), Math.Round(way[1].Y, 6)));
        Assert.Equal(27, River().To(100, 60).Path(-28, 60.4)![0].X, 6);
    }

    [Fact]
    public void Somebody_beside_the_bridge_in_the_water_is_not_on_it()
    {
        // Wide enough that neither bank is near.
        var map = new WayMap(200, 4, (x, _) => Math.Abs(x) < 50 ? double.PositiveInfinity : 1, 0, [new(-57, 60, 57, 60, 4.5, 0.5)]);
        Assert.NotNull(map.To(100, 0).Seconds(0, 62));
        Assert.Null(map.To(100, 0).Seconds(0, 30));
    }

    [Fact]
    public void A_straight_line_over_closed_ground_is_not_free()
    {
        var map = new WayMap(100, 4, (x, y) => x is > 0 and < 12 && y < 20 ? double.PositiveInfinity : 1);
        Assert.False(map.FreeLine(-40, 0, 40, 0));
        Assert.True(map.FreeLine(-40, 40, 40, 40));
        foreach (var (a, b) in Pairs(map.To(40, 0).Path(-40, 0)!, (-40, 0))) Assert.True(map.FreeLine(a.X, a.Y, b.X, b.Y), $"{a} {b}");
    }

    [Fact]
    public void The_nearest_place_with_a_way_is_on_the_right_bank()
    {
        // A person at the water's edge on the west bank. The east bank is nearer, but nobody comes from there.
        var map = River(false);
        var from = map.To(-100, 0);
        Assert.True(from.Nearest(-12, 0, 40)!.Value.X < 0);
        Assert.Null(from.Nearest(60, 0, 30));
    }

    [Fact]
    public void A_dear_way_is_left_for_a_longer_cheap_one()
    {
        var map = new WayMap(100, 4, (_, y) => Math.Abs(y) < 8 ? 8 : 1);
        var path = map.To(80, 0).Path(-80, 0)!;
        Assert.Contains(path, p => Math.Abs(p.Y) >= 8);
    }

    private static IEnumerable<((double X, double Y) A, (double X, double Y) B)> Pairs((double X, double Y)[] path, (double X, double Y) from)
    {
        foreach (var p in path) { yield return (from, p); from = p; }
    }
}
