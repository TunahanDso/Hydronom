using Hydronom.Core.Fleet.Operation;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Tests;

public static class P11Checks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Admission()
    {
        var inbox = new AssistanceInbox();
        Require(inbox.Check("A", 1, 0, 1, false) == "UNKNOWN_PEER", "unknown");
        Require(inbox.Check("A", 1, 0, 60, true) == "EXPIRED", "expiry");
        Require(inbox.Check("A", 2, 60, 61, true) == null, "fresh");
        Require(inbox.Check("A", 2, 60, 62, true) == "STALE_SEQUENCE", "duplicate");
        Require(inbox.Check("A", 1, 59, 62, true) == "STALE_SEQUENCE", "reordered");
        Require(inbox.Check("A", 3, 63, 62, true) == "EXPIRED", "future");
        Require(inbox.Check("A", 3, 120, 121, true) == null, "reconnect");
        var offer = new AssistanceOffer(true, 5, 2, null, null);
        double Score(AssistanceOffer? o, double age = 1) => AssistanceInbox.Bid(o, 18, 1, age);
        Require(Score(offer) == 11, "seconds");
        Require(double.IsInfinity(Score(null)), "no helper");
        Require(double.IsInfinity(Score(offer with { PositionFix = false })), "invalid capability");
        Require(double.IsInfinity(Score(offer with { Restriction = "FAULT" })), "failed helper");
        Require(double.IsInfinity(Score(offer with { SpareWh = 0 })), "energy");
        Require(double.IsInfinity(Score(offer, 45)), "stale");
    }

    public static void Handover()
    {
        var windows = new ExecutionWindows();
        windows.Issue("t", 1, 0, 60);
        Require(!windows.Available("t", 60), "partition");
        bool rejected = false;
        try { windows.Issue("t", 2, 40, 100); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "overlap");
        windows.Issue("t", 2, 61, 120);
        Require(!windows.Available("t", 62), "handover");
    }

    public static void Evidence()
    {
        var store = new ObservationStore("ground");
        var o = new SharedObservation("id", "a", "s", "camera", 10, "map", new(1, 2, 0), 1, 2, "test", 80);
        Require(store.Add(o, 11).Reason == "ADDED", "observation");
        Require(store.Add(o, 12).Reason == "DUPLICATE", "relay");
        var negative = o with { ObservationId = "other", SourceVehicleId = "b", LogLikelihoodRatio = -2 };
        Require(store.Add(negative, 13).Track?.EvidenceCount == 2, "conflict");
    }

    public static double? Delivery(int seed, bool extra)
    {
        var channel = new FleetChannel(new Dictionary<string, FleetLinkSpec>
        {
            ["rf"] = new("air", 1000, 100000, 300000000, .01, .02, .2, 0, 0, "test")
        }, seed) { PairedNoise = true };
        channel.Place("a", new(0, 0, 1), ["rf"]);
        channel.Place("b", new(10, 0, 1), ["rf"]);
        if (extra) channel.Send(new("a", "b", "rf", 0, 100, "", 0, "aid", "AidRequest"));
        channel.Advance(1);
        channel.Send(new("a", "b", "rf", 0, 100, "", 2, "probe", "VehicleTrack"));
        return channel.Advance(4).FirstOrDefault(d => d.Frame.MessageId == "probe")?.AtS;
    }

    public static void Traffic(FleetScenario map)
    {
        Require(map.Boats.Length >= 12 && map.Zones.Length == 6, "coverage");
        foreach (var b in map.Boats)
        {
            Require(b.Course.Length == 2 && b.Course[0][1] == b.Course[1][1] && b.SpeedMps > 0, "east-west lane");
            double y = b.Course[0][1];
            foreach (var c in map.Boats.Where(c => c.Id != b.Id))
                Require(Math.Abs(c.Course[0][1] - y) > (b.LengthM + c.LengthM) / 2, b.Id + "/" + c.Id);
            foreach (var o in map.Solids)
                Require(Math.Abs(o.Y - y) > b.LengthM / 2 + o.RadiusM, b.Id + "/" + o.Id);
            for (double x = b.Course.Min(p => p[0]); x <= b.Course.Max(p => p[0]); x++)
                Require(map.IsSea(x, y) && map.GroundZ(x, y) < -b.DraftM, $"ground {b.Id} {x}");
        }
    }
}
