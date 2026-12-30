using Hydronom.FleetSim.Evaluation;
using Xunit;
using Mission = Hydronom.FleetSim.Evaluation.AssistanceComparison.Mission;

namespace Hydronom.FleetSim.Tests;

public sealed class AssistanceComparisonTests
{
    private static Mission Of(int seed, bool help, double? wh, string map = "m") => new($"{map}-{seed}-{help}", map, seed, "Shadow", help, false, "c", "MissionCompleted", "MissionCompleted", "", [("Wh", wh)]);

    [Fact]
    public void Pairs_share_the_case_and_a_mission_alone_is_no_pair()
    {
        var pairs = AssistanceComparison.Pairs([Of(1, true, 5), Of(2, true, 9), Of(1, false, 7), Of(1, false, 1, "other")]);
        var pair = Assert.Single(pairs);
        Assert.Equal(("m-1-False", "m-1-True"), (pair.Off.RunId, pair.On.RunId));
        Assert.Equal(new AssistanceComparison.Difference(1, -2, -2, 1, 0, 0), AssistanceComparison.Differences(pairs)["Wh"]);
    }

    [Fact]
    public void Same_case_twice_is_refused() =>
        Assert.Contains("the same case", Assert.Throws<InvalidDataException>(() => AssistanceComparison.Pairs([Of(1, true, 5), Of(1, true, 6)])).Message);

    [Fact]
    public void Measure_that_one_side_does_not_have_is_no_difference_and_no_zero()
    {
        var pairs = AssistanceComparison.Pairs([Of(1, true, 5), Of(1, false, null), Of(2, true, 4), Of(2, false, 4), Of(3, true, 8), Of(3, false, 1)]);
        Assert.Equal(new AssistanceComparison.Difference(2, 3.5, 3.5, 0, 1, 1), AssistanceComparison.Differences(pairs)["Wh"]);
        Assert.Empty(AssistanceComparison.Differences(AssistanceComparison.Pairs([Of(1, true, null), Of(1, false, null)])));
    }

    [Fact]
    public void Percentile_is_a_sample_and_nothing_without_samples()
    {
        double[] values = [.. Enumerable.Range(1, 200).Select(i => (double)i)];
        Assert.Equal((100d, 190d, 198d), (AssistanceComparison.Percentile(values, .5)!.Value, AssistanceComparison.Percentile(values, .95)!.Value, AssistanceComparison.Percentile(values, .99)!.Value));
        Assert.Equal(7, AssistanceComparison.Percentile([7], .99));
        Assert.Null(AssistanceComparison.Percentile([], .5));
    }
}
