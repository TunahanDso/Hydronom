using Hydronom.FleetAcceptance;
using Xunit;

namespace Hydronom.FleetAcceptance.Tests;

[Collection("live-fleet")]
public class LiveAcceptanceTests
{
    private static readonly Lazy<LiveBag> Bag = new(CreateBag);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    public async Task Acceptance_case_runs_against_real_processes(int number)
    {
        if (Environment.GetEnvironmentVariable("ORION_SKIP_LIVE") == "1") return;
        RepoPaths.Find(AppContext.BaseDirectory).EnsureBuilt();
        var bag = Bag.Value;
        var cse = CaseCatalog.All.Single(c => c.Number == number);
        var result = await bag.Runner.RunAsync(cse);
        Assert.True(result.Status is "Passed" or "Blocked", $"{result.Id} {result.Status}: {result.Evidence} {result.BlockedReason}");
        if (number is 15 or 20)
            Assert.NotEqual("MissionCompleted", result.Verdict?.StationDeclared == "MissionCompleted" && result.Verdict.FalseCompletion ? "MissionCompleted" : result.Status == "Failed" ? "Failed" : "ok");
        if (number == 20)
        {
            Assert.Equal("Passed", result.Status);
            Assert.NotEqual("MissionCompleted", result.Verdict!.Result);
        }
        if (number == 15 && result.Status == "Passed")
            Assert.Equal("MissionCompleted", result.Verdict!.Result);
    }

    private static bool LiveEnabled()
    {
        try
        {
            RepoPaths.Find(AppContext.BaseDirectory).EnsureBuilt();
            return Environment.GetEnvironmentVariable("ORION_SKIP_LIVE") != "1";
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static LiveBag CreateBag()
    {
        var paths = RepoPaths.Find(AppContext.BaseDirectory);
        string work = Path.Combine(Path.GetTempPath(), "orion-live-" + Guid.NewGuid().ToString("N"));
        var live = new LiveCampaign(paths, work);
        return new LiveBag(new CaseRunner(paths, live), live);
    }

    private sealed record LiveBag(CaseRunner Runner, LiveCampaign Live);
}

[CollectionDefinition("live-fleet", DisableParallelization = true)]
public class LiveFleetCollection;
