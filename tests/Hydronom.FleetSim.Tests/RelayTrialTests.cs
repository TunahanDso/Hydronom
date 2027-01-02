using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public sealed class RelayTrialTests
{
    public static TheoryData<string> Names() => [.. RelayTrialScenario.Conditions.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_condition_is_a_valid_scenario_that_tells_nobody_to_relay(string name)
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var s = RelayTrialScenario.Build(seed, name);
            s.Validate();
            Assert.All(s.Calls, c => Assert.DoesNotContain("röle", c.Text, StringComparison.OrdinalIgnoreCase));
            Assert.All(s.Vehicles.Where(v => v.Id == ConfluenceScenario.Mavera), v => Assert.True(s.Land!.GroundZ(v.X, v.Y) < -1.6));
            Assert.Equal(JsonSerializer.Serialize(s), JsonSerializer.Serialize(RelayTrialScenario.Build(seed, name)));
        }
    }

    [Fact]
    public void Campaign_has_more_than_thirty_trials()
    {
        var runs = ConfluenceCampaigns.Relays([1, 2, 3, 4], null, null);
        Assert.True(runs.Length >= 30);
        Assert.Equal(runs.Length, runs.Select(r => r.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0.3, false)]
    public void A_weak_antenna_shortens_the_range_both_ways(double share, bool heard)
    {
        var channel = new FleetChannel(new Dictionary<string, FleetLinkSpec> { ["rf"] = new("air", 2000, 57600, 3e8, 0, 0, 0, 0, 0, "") }, 1);
        channel.Place("a", new Vec3(0, 0, 2), ["rf"]);
        channel.Place("b", new Vec3(700, 0, 2), ["rf"]);
        channel.RangeShare["a"] = share;
        int arrived = 0;
        for (int i = 0; i < 40; i++)
        {
            channel.Send(new(i % 2 == 0 ? "a" : "b", i % 2 == 0 ? "b" : "a", "rf", 1, 50, "", i, $"m-{i}", "T"));
            arrived += channel.Advance(i + 0.9).Count;
        }
        if (heard) Assert.InRange(arrived, 34, 40); else Assert.Equal(0, arrived);
    }

    [Fact]
    public void Pauses_count_only_what_is_longer_than_usual()
    {
        var (silent, longest) = RelayRecords.Pauses([10, 20, 60, 70], 0, 80);
        Assert.Equal(25, silent, 9);
        Assert.Equal(40, longest, 9);
    }
}
