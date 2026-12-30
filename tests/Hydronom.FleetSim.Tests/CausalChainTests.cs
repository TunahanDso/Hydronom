using Hydronom.Contracts;
using Hydronom.FleetSim.Evaluation;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public sealed class CausalChainTests
{
    [Fact]
    public void Chain_names_each_link_and_says_what_is_missing()
    {
        CausalWrenchV1 asked = new(60, 0, 0, 0, 0, 4), given = new(44, 0, 0, 0, 0, 4);
        FleetCausalTraceV1 t = new("usv:1200", 1200, 60, [new("position", "Measured", "gps-88", "gps0", 59.9), new("velocity", "Unavailable", null, null, null)], new(7, 59.95, 1, 2, 0, 90, 1.5, 0.6),
            new("Approach", null, "contact:x in 20 s at 3.0 m", 0.7, false), new("verify:M1", 2, "FleetApproach"), new("AUTO", "NAVIGATE", 10, 20, 1.6), asked, given, ["RateLimitedFx"],
            new(1200, true, [22, 22], 3, 0, 41, [1, 0.5]), given, new("usv:1180", 1, -0.1, 3, 1.5));
        string text = CausalChain.Text(t);
        string[] order = ["sensor ", "state ", "decision ", "task ", "guidance ", "request ", "limiter ", "allocation ", "output ", "motion "];
        int at = -1;
        foreach (string link in order) { int next = text.IndexOf("  " + link, StringComparison.Ordinal); Assert.True(next > at, link); at = next; }
        foreach (string s in (string[])["gps-88", "velocity: Unavailable", "(not acted on)", "RateLimitedFx", "command 1200", "drives give 1 0.5", "since usv:1180"]) Assert.Contains(s, text);
        Assert.Contains("motion      no earlier one", CausalChain.Text(t with { Motion = null }));
        Assert.Contains("allocation  none", CausalChain.Text(t with { Allocation = null }));
    }

    [Fact]
    public void Record_without_chains_is_told_apart()
    {
        string folder = Directory.CreateTempSubdirectory("hydronom-trace-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "frames.jsonl"), """{"T":1,"Vehicles":[{"Id":"usv","Detail":{"TimeS":1}}]}""" + "\n");
            var to = new StringWriter();
            Assert.Equal(1, CausalChain.Print(folder, "usv", 0, 5, to));
            Assert.Contains("No chain", to.ToString());
        }
        finally { Directory.Delete(folder, true); }
    }
}
