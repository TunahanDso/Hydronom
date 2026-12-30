using Hydronom.Core.Fleet.Operation;
using Hydronom.GroundStation.Operations;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public partial class CooperationTests
{
    /// <summary>The diver has done its work in the east. A mark far in the west is confirmed, and the boat is on its way to check one right beside the diver.</summary>
    private static Paper WorkFarAwayAndACheckCloseBy(double wh)
    {
        var p = new Paper { Wh = wh };
        p.Fleet["uuv"] = p.Fleet["uuv"] with { At = new(100, 90, -9) };
        p.Fleet["usv"] = p.Fleet["usv"] with { At = new(-190, 0, 0) };
        p.Run(10);
        p.Mark(-200, 0);
        p.Run(1);
        p.Mark(120, 100);
        p.Run(4);
        Assert.Equal(-200, Assert.Single(p.Op.Tasks, t => t.Kind == "verify" && t.Owner == "usv").Target.X);
        p.Finish("usv", x: -200, y: 0);
        p.Run(20);
        return p;
    }

    private static IEnumerable<string> Inspections(Paper p) => p.Orders.Where(o => o.CommandType == "AssignMission" && o.Args["missionType"] == "inspect").Select(o => o.Args["targetX"]);

    [Fact]
    public void Diver_waits_for_a_check_close_by_when_leaving_would_cost_a_second_way()
    {
        var p = WorkFarAwayAndACheckCloseBy(150);
        Assert.Empty(Inspections(p));
        Assert.Contains(p.Op.Events, e => e.Kind == "tour" && e.Text.Contains("waits for", StringComparison.Ordinal));
        p.Finish("usv", x: 120, y: 100);
        p.Run(5);
        Assert.Equal(["120"], Inspections(p));
        p.Finish("uuv", x: 120, y: 100);
        p.Run(5);
        Assert.Equal(["120", "-200"], Inspections(p));
    }

    [Fact]
    public void Wait_ends_when_the_check_finds_nothing_or_takes_too_long()
    {
        var p = WorkFarAwayAndACheckCloseBy(150);
        p.Finish("usv", "refuted", 120, 100);
        p.Run(5);
        Assert.Equal(["-200"], Inspections(p));
        p = WorkFarAwayAndACheckCloseBy(150);
        p.Run(230);
        Assert.Equal(["-200"], Inspections(p));
    }

    [Fact]
    public void Work_refused_for_energy_is_asked_once_more_after_each_other_work_and_no_more_than_that()
    {
        var p = new Paper();
        p.Run(10);
        string? no = null;
        bool Takes(string v, string id) => !id.StartsWith("inspect:", StringComparison.Ordinal) || (no ??= id) != id;
        foreach (double x in new[] { 100.0, 140 }) { p.Mark(x); p.Run(3, Takes); p.Finish("usv", x: x); }
        p.Run(300, Takes);
        Assert.Single(p.Orders, o => o.Args.GetValueOrDefault("missionId") == no); // Asked for five minutes, once.
        var other = p.Op.Tasks.Single(t => t.Kind == "inspect" && t.Id != no);
        Assert.Equal("uuv", other.Owner);
        p.Finish("uuv", x: other.Target.X);
        p.Run(300, Takes);
        Assert.Equal(2, p.Orders.Count(o => o.Args.GetValueOrDefault("missionId") == no));
        Assert.Equal(OperationTaskState.Ready, p.Op.Tasks.Single(t => t.Id == no).State);
    }

    [Fact]
    public void Station_plans_with_the_time_that_the_work_really_took()
    {
        var p = new Paper { Wh = 150 };
        p.Run(10);
        double Planned(double x)
        {
            p.Mark(x);
            p.Run(3);
            p.Finish("usv", x: x);
            p.Run(4);
            double s = double.Parse(p.Orders.Last(o => o.CommandType == "AssignMission" && o.Args["missionType"] == "inspect").Args["meta.workSeconds"], System.Globalization.CultureInfo.InvariantCulture);
            var v = p.Fleet["uuv"];
            p.Say("uuv", new FleetTaskReport(v.Task, v.Rev, "uuv", p.Now, "done", 1, "OK", "Completed", new Dictionary<string, string> { ["verdict"] = "confirmed", ["x"] = $"{x}", ["y"] = "100", ["std"] = "1", ["kind"] = "pipe", ["atPlaceS"] = x == 100 ? "30" : "50" }));
            p.Fleet["uuv"] = v with { Task = "", Rev = 0 };
            p.Run(3);
            return s;
        }
        Assert.Equal(240, Planned(100));
        Assert.Equal(240, Planned(140)); // One result is no experience yet.
        Assert.Equal(62.5, Planned(180), 1); // A quarter more than the longest so far.
    }
}
