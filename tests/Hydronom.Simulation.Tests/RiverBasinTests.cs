using Hydronom.Simulation.Basin;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class RiverBasinTests
{
    private static readonly Lazy<RiverBasin>[] Built = [.. Enumerable.Range(1, 3).Select(s => new Lazy<RiverBasin>(() => new(s)))];
    private static RiverBasin Seed(int s) => Built[s - 1].Value;
    public static TheoryData<int> Seeds => new() { 1, 2, 3 };

    [Fact]
    public void The_same_seed_gives_the_same_land_and_another_seed_another_one()
    {
        var a = Seed(1).Middle();
        var again = new RiverBasin(1);
        Assert.Equal(a.Z, again.Middle().Z);
        Assert.Equal(a.Cover, again.Middle().Cover);
        Assert.Equal(Seed(1).Overview().Z, again.Overview().Z);
        Assert.Equal(Seed(1).MeanFlow(-180, -430), again.MeanFlow(-180, -430));
        Assert.NotEqual(a.Z, Seed(2).Middle().Z);
    }

    [Theory, MemberData(nameof(Seeds))]
    public void One_main_river_takes_up_at_least_six_arms(int seed)
    {
        var b = Seed(seed);
        Assert.Single(b.Rivers, r => r.Joins == "");
        Assert.True(b.Rivers.Count(r => r.Joins != "") >= 6);
        var (min, step, n, z, _) = b.Overview();
        Assert.True(-2 * min >= 12000 - 1 && step * (n - 1) >= 12000 - step);
        Assert.True(z.Max() - z.Min() > 500, "There are mountains around the basin.");
    }

    [Theory, MemberData(nameof(Seeds))]
    public void Water_and_land_agree_everywhere_in_the_middle(int seed)
    {
        var b = Seed(seed);
        for (double y = -880; y <= 880; y += 8)
            for (double x = -880; x <= 880; x += 8)
            {
                double z = b.GroundZ(x, y);
                if (z < -0.6) Assert.Equal(BasinCover.Water, b.CoverAt(x, y));
                if (z > 0.6) Assert.NotEqual(BasinCover.Water, b.CoverAt(x, y));
                var (e, north) = b.MeanFlow(x, y);
                if (z > 1.5) Assert.True(Math.Sqrt(e * e + north * north) < 0.12, $"Water flows over land at {x},{y}.");
            }
    }

    [Theory, MemberData(nameof(Seeds))]
    public void The_main_river_carries_its_own_water_above_the_arms_and_all_of_it_below(int seed)
    {
        // Above the first confluence and below the last one, across the whole width.
        var b = Seed(seed);
        double Through(double s)
        {
            var p = b.OnRiver("Birleşen Irmak", s);
            double sum = 0;
            for (double v = -120; v <= 120; v += 1)
            {
                double x = p.X - p.Ty * v, y = p.Y + p.Tx * v, depth = -b.GroundZ(x, y);
                if (depth <= 0) continue;
                var (e, n) = b.MeanFlow(x, y);
                sum += depth * (e * p.Tx + n * p.Ty);
            }
            return sum;
        }
        double Of(string name) => b.Rivers.First(r => r.Name == name).DischargeM3s;
        // The two great arms join between the sections. The flow is laid out on a grid of 6 m, so it keeps the volume to about a sixth.
        double whole = Of("Birleşen Irmak"), before = whole - Of("Kuzey Kolu") - Of("Doğu Kolu");
        Assert.InRange(Through(-350) / before, 0.84, 1.16);
        Assert.InRange(Through(850) / whole, 0.84, 1.16);
    }

    [Theory, MemberData(nameof(Seeds))]
    public void A_wheeled_vehicle_can_drive_around_the_basin_on_roads(int seed)
    {
        var b = Seed(seed);
        Assert.Equal(4, b.Bridges.Count);
        foreach (var road in b.Roads)
            for (int i = 0; i + 1 < road.Line.Length; i++)
            {
                double[] p = road.Line[i], q = road.Line[i + 1];
                double d = Math.Sqrt(Math.Pow(q[0] - p[0], 2) + Math.Pow(q[1] - p[1], 2));
                if (Math.Abs(p[0]) > 800 || Math.Abs(p[1]) > 800 || d < 1) continue;
                double zp = b.GroundZ(p[0], p[1]), zq = b.GroundZ(q[0], q[1]);
                Assert.True(zp > 0.3, $"{road.Id} is under water at {p[0]:F0},{p[1]:F0}.");
                Assert.True(Math.Abs(zq - zp) / d < 0.2, $"{road.Id} climbs {Math.Abs(zq - zp) / d:P0} at {p[0]:F0},{p[1]:F0}.");
            }
        // Every bridge reaches from land to land and has water below its middle.
        foreach (var bridge in b.Bridges)
        {
            Assert.True(b.GroundZ(bridge.X, bridge.Y) < -1);
            foreach (int side in new[] { -1, 1 })
                Assert.True(b.GroundZ(bridge.X + side * bridge.AlongX * (bridge.HalfLengthM - 1), bridge.Y + side * bridge.AlongY * (bridge.HalfLengthM - 1)) > 1);
        }
    }

    [Fact]
    public void Two_passages_lead_around_the_island_and_one_of_them_is_too_shallow_for_a_boat()
    {
        var b = Seed(1);
        double Deepest(string place)
        {
            var p = b.Places.First(q => q.Name == place);
            double z = 0;
            for (double a = 0; a < 2 * Math.PI; a += 0.2) for (double r = 0; r < 14; r += 2) z = Math.Min(z, b.GroundZ(p.X + r * Math.Cos(a), p.Y + r * Math.Sin(a)));
            return -z;
        }
        Assert.True(Deepest("Darboğaz") > 3);
        Assert.InRange(Deepest("Kayalık Geçit"), 0.2, 2.5);
    }
}
