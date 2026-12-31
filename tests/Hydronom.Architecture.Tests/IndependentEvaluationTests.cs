using System.Text.RegularExpressions;
using Xunit;

namespace Hydronom.Architecture.Tests;

/// <summary>The truth of a scenario judges a finished run. Nothing that decides may know it, the criteria or the judge.</summary>
public sealed class IndependentEvaluationTests
{
    [Theory]
    [InlineData("Hydronom.Core")]
    [InlineData("Hydronom.Runtime")]
    [InlineData("Hydronom.GroundStation")]
    [InlineData("Hydronom.AI")]
    [InlineData("Hydronom.Contracts")]
    public void Deciding_code_knows_neither_the_scenario_truth_nor_the_evaluator(string project)
    {
        string folder = Path.Combine(ArchitectureTestHelper.FindRepositoryRoot(), "src", project);
        var forbidden = new Regex(@"\b(FleetScenario|FleetAcceptance|SharedMarineWorld|MissionEvaluat\w*|RunEvidence)\b");
        string[] found = [.. Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => forbidden.IsMatch(File.ReadAllText(f))).Select(f => Path.GetRelativePath(folder, f))];
        Assert.True(found.Length == 0, $"{project} refers to the truth or its judge in {string.Join(", ", found)}");
    }

    [Fact]
    public void Evaluator_gets_only_the_record_of_a_run()
    {
        string folder = Path.Combine(ArchitectureTestHelper.FindRepositoryRoot(), "src", "Hydronom.FleetSim", "Evaluation");
        var live = new Regex(@"\b(CooperativeOperation|SharedMarineWorld|FleetChannel|VehicleProcess|FleetRun|FleetVehicleAgent)\b");
        foreach (string file in Directory.EnumerateFiles(folder, "*.cs")) Assert.False(live.IsMatch(File.ReadAllText(file)), Path.GetFileName(file));
    }
}
