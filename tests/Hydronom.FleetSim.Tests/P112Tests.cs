using Hydronom.Contracts;
using Hydronom.Core.Fleet.Operation;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public class P112Tests
{
    [Fact]
    public void SeparateConcurrentTasksFromConcurrentOwnersAndCountEpisodes()
    {
        var audit = new ExecutionAudit();
        var state = new Dictionary<string, (string?, long)> { ["t"] = ("a", 1), ["u"] = ("a", 1) };
        for (int i = 0; i < 3; i++)
            audit.Sample(i, 1, [new("a","t",1,i,null), new("b","t",1,i,null), new("a","u",1,i,null)], state, new HashSet<string>());
        Assert.Single(audit.Incidents, x => x.Kind == "MultipleTasks");
        Assert.Single(audit.Incidents, x => x.Kind == "MultipleVehicles");
        Assert.Single(audit.Incidents, x => x.Kind == "GroundMismatch");
    }

    [Fact]
    public void EndIsExclusiveAndOldRevisionOnReconnectionIsVisible()
    {
        var audit = new ExecutionAudit();
        var state = new Dictionary<string, (string?, long)> { ["t"] = ("a", 2) };
        audit.Sample(60, .05, [new("a","t",2,59.95,60)], state, new HashSet<string>());
        Assert.Empty(audit.Incidents);
        audit.Sample(60.05, .05, [new("a","t",2,60,60)], state, new HashSet<string>());
        Assert.Single(audit.Incidents, x => x.Kind == "PastDeadline");
        audit.Sample(61.05, .05, [new("b","t",1,61,null)], state, new HashSet<string> { "b" });
        Assert.Single(audit.Incidents, x => x.Kind == "RevisionRegression");
        Assert.Single(audit.Incidents, x => x.Kind == "StaleOnReconnect");
        Assert.Equal(.95, Assert.Single(audit.Incidents, x => x.Kind == "Handover").GapS!.Value, 6);
    }

    [Fact]
    public void ContinuousExecutionAcrossReconnectIsNotARestart()
    {
        var audit = new ExecutionAudit();
        var state = new Dictionary<string, (string?, long)> { ["t"] = ("a", 1) };
        var up = new HashSet<string> { "a" };
        audit.Sample(1, 1, [new("a","t",1,0,10)], state, new HashSet<string>());
        state["t"] = (null, 2);
        audit.Sample(2, 1, [new("a","t",1,1,10)], state, up);
        Assert.DoesNotContain(audit.Incidents, x => x.Kind == "StaleRestart");
        audit.Sample(3, 1, [], state, new HashSet<string>());
        audit.Sample(4, 1, [new("a","t",1,3,10)], state, up);
        Assert.Single(audit.Incidents, x => x.Kind == "StaleRestart");
    }

    [Fact]
    public void RejectedFixWithMissingUncertaintySurvivesStrictJson()
    {
        var fix = new FleetAidV1("PositionAssistance", "u", "s", 7, 12, "FixRejected",
            "NO_ESTIMATE", null, BeforeM: double.NaN, AfterM: double.PositiveInfinity, DrawnWh: 0);
        var json = System.Text.Json.JsonSerializer.Serialize(fix.WithFiniteEstimates());
        var row = System.Text.Json.JsonSerializer.Deserialize<FleetAidV1>(json)!;
        Assert.Null(row.BeforeM);
        Assert.Null(row.AfterM);
        Assert.Equal(0d, row.DrawnWh);
        Assert.Equal("FixRejected", row.State);
        Assert.Throws<ArgumentException>(() => System.Text.Json.JsonSerializer.Serialize(
            (fix with { AtS = double.NaN }).WithFiniteEstimates()));
    }

    [Fact]
    public void ReturnMarginUsesWattHoursAndRejectsInvalidPower()
    {
        Assert.Equal(12.5, ReliefPolicy.BufferWh(40, 100));
        Assert.True(double.IsPositiveInfinity(ReliefPolicy.BufferWh(0, double.NaN)));
    }

    [Fact]
    public void MissingTelemetryCannotCloseSensorLoss()
    {
        var a = new SensorRecoveryAudit();
        a.Observe("boat", 1, ["Gnss:Healthy"]);
        a.Observe("boat", 2, ["Gnss:Stale"]);
        a.Observe("boat", 3, ["Gnss:Offline"]);
        a.Observe("boat", 4, []);
        a.Observe("other", 5, ["Gnss:Healthy"]);
        Assert.Null(Assert.Single(a.Episodes).RecoveryS);
        a.Observe("boat", 7, ["Gnss:Healthy"]);
        Assert.Equal(5d, Assert.Single(a.Episodes).RecoveryS);
    }

    [Fact]
    public void SensorAvailabilityIsNotFreshMeasurement()
    {
        Assert.Equal(FleetSensorState.Available, SensorEvidence.Sweep(null, 0));
        Assert.Equal(FleetSensorState.Unknown, SensorEvidence.Parse("unexpected"));
        Assert.Equal(FleetSensorState.Stale, SensorEvidence.Sweep(10, 26));
        var report = new SensorBulletin(12, [new("transponder", FleetSensorState.Healthy, 10)]);
        Assert.False(report.Permits("transponder", 11));
        Assert.True(report.Permits("transponder", 15));
        Assert.False(report.Permits("transponder", 30));
        Assert.False(report.Permits("camera", 15));
    }

    [Fact]
    public void OldCloseCannotReleaseNewWindow()
    {
        var w = new ExecutionWindows();
        w.Issue("t", 1, 0, 80);
        w.Closed("t", 1, 5);
        Assert.False(w.Available("t", 5));
        w.Issue("t", 2, 6, 90);
        w.Closed("t", 1, 7);
        Assert.False(w.Available("t", 89));
        Assert.True(w.Available("t", 90.05));
    }

    private static FleetChannel Channel(double duplicate = 0)
    {
        var c = new FleetChannel(new Dictionary<string,FleetLinkSpec>
        {
            ["rf"] = new("air", 1000, 800, 300000000, .01, 0, 0, duplicate, 0, "controlled")
        }, 42) { PairedNoise = true };
        foreach (string id in new[] { "a", "b", "c" }) c.Place(id, new(0,0,1), ["rf"]);
        return c;
    }

    private static FleetFrame Packet(string id, int priority = 1, string sender = "a", double at = 0) =>
        new(sender, "b", "rf", priority, 100, "", at, id, "probe");

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(39)]
    public void ExtraTrafficCostsRealSerializationTime(int extra)
    {
        var c = Channel();
        for (int i = 0; i < extra; i++) c.Send(Packet("aid" + i, 2));
        c.Send(Packet("probe"));
        var x = Assert.Single(c.Advance(50), d => d.Receiver == "b" && d.Frame.MessageId == "probe");
        Assert.Equal(1.01 + extra, x.AtS, 6);
        Assert.Equal(100L * (extra + 1), c.Stats.BytesSent);
    }

    [Fact]
    public void SaturatedSenderDropsOldLowPriorityAndOtherTransmitterRemainsIndependent()
    {
        var c = Channel();
        for (int i = 0; i < 40; i++) c.Send(Packet("low" + i));
        c.Send(Packet("urgent", 3));
        c.Send(Packet("parallel", sender: "c"));
        var received = c.Advance(50).Where(d => d.Receiver == "b").ToArray();
        Assert.Equal(1L, c.Stats.QueueDrops);
        Assert.DoesNotContain(received, d => d.Frame.MessageId == "low0");
        Assert.Equal(1.01, Assert.Single(received, d => d.Frame.MessageId == "urgent").AtS, 6);
        Assert.Equal(1.01, Assert.Single(received, d => d.Frame.MessageId == "parallel").AtS, 6);
    }

    [Fact]
    public void OutageAndReconnectPreserveDuplicateFlag()
    {
        var c = Channel(1);
        c.Disturbance["rf/b"] = 1;
        c.Send(Packet("miss"));
        Assert.DoesNotContain(c.Advance(4), d => d.Receiver == "b");
        c.Disturbance.Clear();
        c.Send(Packet("back", at: 4));
        var deliveries = c.Advance(9).Where(d => d.Receiver == "b").ToArray();
        Assert.Single(deliveries, d => !d.Duplicate);
        Assert.Single(deliveries, d => d.Duplicate);
    }
}
