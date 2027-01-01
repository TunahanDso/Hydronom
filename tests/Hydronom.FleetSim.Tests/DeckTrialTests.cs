using System.Text.Json;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public sealed class DeckTrialTests
{
    public static TheoryData<string> Names() => [.. DeckTrialScenario.Conditions.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_condition_is_a_valid_scenario_with_both_vehicles_and_no_word_about_a_meeting(string name)
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var s = DeckTrialScenario.Build(seed, name);
            s.Validate();
            Assert.Equal([ConfluenceScenario.Demirag, ConfluenceScenario.Mavera], s.Vehicles.Select(v => v.Id));
            Assert.All(s.Vehicles, v => Assert.True(v.StartWh > 0 && v.StartWh <= v.BatteryWh));
            var boat = s.Vehicles[1];
            Assert.True(boat.HomeIsStart); // The referee asks whether it ends where it began, so nobody may send it somewhere else.
            Assert.True(s.Land!.GroundZ(boat.X, boat.Y) < -1.6, $"the boat begins aground at ({boat.X}, {boat.Y})");
            Assert.All(s.Calls, c => { Assert.Null(c.SiteId); Assert.DoesNotContain("Mavera", c.Text); });
            Assert.Equal(JsonSerializer.Serialize(s), JsonSerializer.Serialize(DeckTrialScenario.Build(seed, name)));
        }
    }

    [Fact]
    public void Campaign_has_more_than_sixty_landings_and_groups_that_share_their_seeds()
    {
        var decks = ConfluenceCampaigns.Decks([1, 2, 3, 4], null);
        Assert.True(decks.Length >= 60);
        Assert.Equal(decks.Length, decks.Select(r => r.Id).Distinct().Count());
        var all = ConfluenceCampaigns.Operations([1, 2], null, null);
        Assert.Equal(24, all.Length);
        foreach (var pair in all.GroupBy(r => (r.Seed, r.Options[1]))) Assert.Equal(["Energy", "Independent", "Sharing", "Support"], pair.Select(r => r.Options[3]).Order(StringComparer.Ordinal));
    }
}
