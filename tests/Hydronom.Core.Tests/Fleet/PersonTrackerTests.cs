using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public sealed class PersonTrackerTests
{
    /// <summary>Forty looks at somebody who lay at the bank outweigh three at the same one on the river. Whoever wants to help has to follow the three.</summary>
    [Fact]
    public void Who_was_carried_on_is_followed_and_not_the_place_where_they_lay()
    {
        var t = new PersonTracker();
        for (int i = 0; i < 40; i++) t.Add(new($"a{i}", "x", "surface-camera", i, 100, 100, 1, 1.2), "x");
        for (int i = 0; i < 4; i++) t.Add(new($"b{i}", "x", "surface-camera", 60 + i, 112 + 0.6 * i, 100, 1, 1.2), "x");
        Assert.InRange(t.Near(105, 100, 40, 64)!.At(64).X, 99, 101);
        Assert.InRange(t.Latest(105, 100, 40, 64, 0.8)!.At(64).X, 111, 116);
        Assert.Null(t.Latest(400, 100, 40, 64, 0.8));
    }

    private static PersonReport Look(string id, double t, double x, double y, string by = "demirag", string sensor = "aerial-camera", double std = 1.5, double odds = 1.5) => new(id, by, sensor, t, x, y, std, odds);

    [Fact]
    public void A_report_that_arrives_twice_counts_once()
    {
        var k = new PersonTracker();
        var p = k.Add(Look("a", 1, 10, 10), "m")!;
        double odds = p.LogOdds, std = p.StdM;
        Assert.Null(k.Add(Look("a", 1, 10, 10), "m"));
        Assert.Equal((odds, std, 1), (p.LogOdds, p.StdM, k.Doubles));
    }

    [Fact]
    public void One_sensor_alone_has_a_limit_and_another_kind_lifts_it()
    {
        var k = new PersonTracker();
        for (int i = 0; i < 40; i++) k.Add(Look($"a{i}", i, 10, 10), "m");
        Assert.Equal(PersonTracker.MaxPerSensor, k.People[0].LogOdds, 6);
        k.Add(Look("b", 41, 10, 10, "arazi", "ground-camera"), "m");
        Assert.True(k.People[0].LogOdds > PersonTracker.MaxPerSensor + 1);
        Assert.Equal(2, k.People[0].SeenBy.Count);
    }

    [Fact]
    public void Two_people_stay_two_and_looks_against_one_do_not_hurt_the_other()
    {
        var k = new PersonTracker();
        for (int i = 0; i < 5; i++) { k.Add(Look($"a{i}", i, 0, 0), "m"); k.Add(Look($"b{i}", i, 60, 0, odds: -1), "m"); }
        Assert.Equal(2, k.People.Count);
        Assert.True(k.Near(0, 0, 10, 5)!.LogOdds > PersonTracker.Likely);
        Assert.True(k.Near(60, 0, 10, 5)!.LogOdds < 0);
    }

    [Fact]
    public void The_drift_of_a_swimmer_is_learned_and_its_doubt_grows_while_nobody_looks()
    {
        var k = new PersonTracker();
        var random = new Random(4);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        for (int t = 0; t <= 60; t += 2) k.Add(Look($"s{t}", t, 0.5 * t + Gauss(), -0.2 * t + Gauss(), std: 1), "m");
        var p = Assert.Single(k.People);
        Assert.InRange(p.East, 0.42, 0.58);
        Assert.InRange(p.North, -0.28, -0.12);
        var (x, y) = p.At(120);
        Assert.True(Math.Sqrt(Math.Pow(x - 60, 2) + Math.Pow(y + 24, 2)) < 3 * p.StdAt(120));
        Assert.True(p.StdAt(120) > 2 * p.StdAt(60));
    }
}
