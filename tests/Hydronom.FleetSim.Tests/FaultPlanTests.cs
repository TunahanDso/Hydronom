using System.Text.Json;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>The plans with faults: what goes wrong is drawn from the seed before the flight, and every fault has a target that exists.</summary>
public sealed class FaultPlanTests
{
    [Fact]
    public void The_same_seed_draws_the_same_faults()
    {
        var (a, b) = (ConfluenceCampaigns.Mixed([1, 2, 3, 4, 5], null), ConfluenceCampaigns.Mixed([1, 2, 3, 4, 5], null));
        Assert.Equal(15, a.Length);
        Assert.Equal(JsonSerializer.Serialize(a.Select(r => r.Events)), JsonSerializer.Serialize(b.Select(r => r.Events)));
        Assert.All(a, r => Assert.InRange(r.Events.Length, 5, 7));
        Assert.Equal(15, a.Select(r => JsonSerializer.Serialize(r.Events)).Distinct().Count());
    }

    [Fact]
    public void Every_fault_meets_a_vehicle_of_the_basin_and_every_run_has_a_name_of_its_own()
    {
        CampaignRun[] runs = [.. ConfluenceCampaigns.Mixed([1, 2, 3, 4, 5], null), .. ConfluenceCampaigns.Sensors([1, 2, 3, 4]), .. ConfluenceCampaigns.Scarce([1, 2, 3, 4])];
        var ids = ConfluenceScenario.Build(1, "normal").Vehicles.Select(v => v.Id).ToHashSet();
        Assert.Equal(runs.Length, runs.Select(r => r.Id).Distinct().Count());
        Assert.All(runs.SelectMany(r => r.Events), e => Assert.True(e.Kind == "RfOutage" ? e.Target is null : ids.Contains(e.Target!.Split('/')[0]), $"{e.Kind} {e.Target}"));
        Assert.Equal((36, 24), (ConfluenceCampaigns.Sensors([1, 2, 3, 4]).Length, ConfluenceCampaigns.Scarce([1, 2, 3, 4]).Length));
    }
}
