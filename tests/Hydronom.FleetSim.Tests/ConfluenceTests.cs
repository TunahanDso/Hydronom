using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Basin;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>The river basin as a scenario and as a world: the same for the same seed, solvable, and with rules that hold for everybody.</summary>
public sealed class ConfluenceTests
{
    private static readonly Dictionary<(int, string), Lazy<FleetScenario>> Built = (from s in new[] { 1, 2, 3 } from v in ConfluenceScenario.Variants select (s, v)).ToDictionary(k => k, k => new Lazy<FleetScenario>(() => ConfluenceScenario.Build(k.s, k.v)));
    private static FleetScenario Scenario(int seed, string variant) => Built[(seed, variant)].Value;
    public static IEnumerable<object[]> All => Built.Keys.Select(k => new object[] { k.Item1, k.Item2 });

    [Fact]
    public void The_same_seed_gives_the_same_disaster_and_another_seed_another_one()
    {
        string Text(FleetScenario s) => JsonSerializer.Serialize(new { s.Sites, s.Calls, s.Events, s.Solids, s.Vehicles, s.Basin });
        Assert.Equal(Text(Scenario(1, "storm")), Text(ConfluenceScenario.Build(1, "storm")));
        Assert.NotEqual(Text(Scenario(1, "storm")), Text(Scenario(2, "storm")));
        Assert.NotEqual(Text(Scenario(1, "storm")), Text(Scenario(1, "normal")));
    }

    /// <summary>A viewer draws the land from this output. It must be the land on which the vehicles were.</summary>
    [Fact]
    public void The_land_for_a_viewer_is_the_land_of_the_mission()
    {
        var land = FleetLand.Of(1);
        var scene = new RiverBasin(1);
        static int Height(FleetLandGridV1 g, int i, int j) => BitConverter.ToInt32(g.HeightsCm, 4 * (j * g.N + i));
        foreach (var g in new[] { land.Near, land.Far })
        {
            Assert.Equal((4 * g.N * g.N, g.N * g.N), (g.HeightsCm.Length, g.Cover.Length));
            for (int j = 0; j < g.N; j += 23)
                for (int i = 0; i < g.N; i += 23)
                    // Each grid where it is the one that counts. On the line between them both do.
                    if (Math.Max(Math.Abs(g.MinM + i * g.StepM), Math.Abs(g.MinM + j * g.StepM)) is var far && (g == land.Near ? far < RiverBasin.FineHalfM : far > RiverBasin.FineHalfM))
                        Assert.Equal(scene.GroundZ(g.MinM + i * g.StepM, g.MinM + j * g.StepM), Height(g, i, j) / 100.0, 0.011);
        }
        double fastest = 0;
        for (int k = 0; k < land.Flow.EastNorthMmps.Length; k += 4)
            fastest = Math.Max(fastest, Math.Sqrt(Math.Pow(BitConverter.ToInt16(land.Flow.EastNorthMmps, k), 2) + Math.Pow(BitConverter.ToInt16(land.Flow.EastNorthMmps, k + 2), 2)) / 1000);
        Assert.InRange(fastest, 0.3, 3);
    }

    [Theory, MemberData(nameof(All))]
    public void Every_disaster_is_valid_and_has_people_a_false_call_and_supplies(int seed, string variant)
    {
        var s = Scenario(seed, variant);
        s.Validate();
        int people = s.Sites.Count(q => q.Person);
        Assert.InRange(people, 3, 12);
        Assert.Contains(s.Calls, c => c.SiteId is null);
        Assert.All(s.Calls.Where(c => c.SiteId is not null), c => Assert.Contains(s.Sites, q => q.Person && q.Id == c.SiteId));
        Assert.True(s.Supplies.Sum(k => k.Kits) >= people);
        Assert.Equal(4, s.Vehicles.Length);
        // A call names the place with an error: whoever goes there still has to look.
        Assert.All(s.Calls, c => Assert.True(c.StdM >= 5));
    }

    [Theory, MemberData(nameof(All))]
    public void The_road_leads_onto_each_bridge_without_a_step(int seed, string variant)
    {
        var s = Scenario(seed, variant);
        var w = World(s);
        foreach (var b in s.Land!.Bridges)
        {
            if (!w.Stands(b.Id)) continue;
            foreach (int end in new[] { -1, 1 })
                foreach (double side in new[] { -1.0, 0, 1.0 })
                {
                    double? before = null;
                    for (double u = b.HalfLengthM + 9; u > 0; u -= 0.4)
                    {
                        double x = b.X + end * u * b.AlongX - side * b.AlongY, y = b.Y + end * u * b.AlongY + side * b.AlongX;
                        double z = w.Support(new(x, y, (before ?? s.GroundZ(x, y)) + 0.2), out _);
                        if (before is { } last) Assert.True(Math.Abs(z - last) < 0.16, $"{b.Id} end {end}: step of {z - last:F2} m {u:F1} m from the middle");
                        before = z;
                    }
                    Assert.Equal(b.DeckZ, before!.Value, 0);
                }
        }
    }

    private static VehicleTruth Still(double x, double y, double z = 0) => new(new(x, y, z), Vec3.Zero, 0, 1, 0.5, false);

    private static SharedMarineWorld World(FleetScenario s)
    {
        var w = new SharedMarineWorld(s, 1);
        w.Advance(0.05, s.Vehicles.ToDictionary(v => v.Id, v => Still(v.X, v.Y, v.Z)));
        return w;
    }

    [Fact]
    public void A_kit_changes_hands_only_near_a_person_at_rest_for_ten_seconds()
    {
        var s = Scenario(1, "normal");
        var person = s.Sites.First(q => q is { Person: true, Drifts: false, WalksForS: 0, AppearsAtS: 0, AppearsWith: null });
        var (id, other) = (ConfluenceScenario.Arazi, ConfluenceScenario.Mavera);
        double? Given(double away, double speed, string[]? orders, double seconds)
        {
            var w = World(s);
            for (double t = 0.1; t < seconds; t += 0.05)
            {
                var truth = s.Vehicles.ToDictionary(v => v.Id, v => Still(v.X, v.Y, v.Z));
                truth[id] = Still(person.X + away, person.Y) with { Velocity = new(speed, 0, 0) };
                w.Advance(t, truth);
                w.HandOver(id, orders);
            }
            Assert.True(w.Deliveries.Count <= 1);
            Assert.Equal(s.Supplies.First(q => q.VehicleId == id).Kits - w.Deliveries.Count, w.KitsOf(id));
            Assert.Equal(s.Supplies.First(q => q.VehicleId == other).Kits, w.KitsOf(other));
            return w.Deliveries.FirstOrDefault()?.AtS;
        }
        Assert.InRange(Given(8, 0, ["supply:a"], 14)!.Value, 10, 10.4);
        Assert.Null(Given(8, 0, ["supply:a"], 9.5));
        Assert.Null(Given(14, 0, ["supply:a"], 14));
        Assert.Null(Given(8, 0.7, ["supply:a"], 14));
        Assert.Null(Given(8, 0, null, 14));
    }

    [Fact]
    public void Nobody_drives_over_a_bridge_that_fell()
    {
        var s = Scenario(1, "normal");
        var w = World(s);
        var b = s.Land!.Bridges.First(q => q.Id == "kirik-kopru");
        Assert.False(w.Stands(b.Id));
        Assert.True(w.Support(new(b.X, b.Y, b.DeckZ), out _) < 0);
    }
}
