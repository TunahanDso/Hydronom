using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.GroundStation.Operations;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>The station of the rescue with vehicles that only answer what a test lets them answer.</summary>
public sealed class ReliefStationTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed class Radio(ReliefMode mode, Func<double, double, (double, double)>? current = null)
    {
        private long _n;
        private double _now;
        public readonly ReliefOperation Station = new(new("test", mode, ["ucak", "kara"], new Dictionary<string, Vec3> { ["ucak"] = Vec3.Zero, ["kara"] = Vec3.Zero }, 2000, 4000, [], [])
            { WatchS = 3000, Current = current }, Epoch);
        public readonly List<(double T, SupportCall Call)> Calls = [];
        public readonly List<(double T, SupportAward Award)> Awards = [];
        public readonly HashSet<string> Silent = [];

        public void Say(string from, object payload)
        {
            if (!Silent.Contains(from)) Station.Receive(FleetWire.Envelope(from, "GROUND", payload, Epoch.AddSeconds(_now), MessagePriority.Normal, $"{from}-{++_n}"), _now);
        }

        /// <param name="answers">What a vehicle does with a call for offers.</param>
        public void Run(double until, Func<SupportCall, SupportOffer?>? answers = null, Action<double>? also = null)
        {
            for (; _now < until; _now = Math.Round(_now + 1, 1))
            {
                foreach (string id in (string[])["ucak", "kara"])
                {
                    Say(id, new FleetHeartbeat { Identity = new() { NodeId = id } });
                    Say(id, new VehicleTrack(id, _now, id == "kara" ? new(900, 400, 0) : Vec3.Zero, Vec3.Zero, 1, 0.5, 1, 1, "ground", "Deliver", []));
                }
                also?.Invoke(_now);
                Station.Tick(_now);
                foreach (var m in Station.Drain().Messages)
                {
                    if (m.Payload is SupportCall c)
                    {
                        Calls.Add((_now, c));
                        if (answers?.Invoke(c) is { } offer) Say(offer.Helper, offer);
                    }
                    if (m.Payload is SupportAward a)
                    {
                        Awards.Add((_now, a));
                        Say(a.Helper, new SupportAnswer(a.Call.CallId, a.Call.Revision, a.Helper, true, ""));
                    }
                }
            }
        }

        public void Update(string helper, string call, SupportState state, Dictionary<string, string>? result = null, string reason = "") =>
            Say(helper, new SupportUpdate(call, Station.Supports.Single(s => s.Call.CallId == call).Call.Revision, helper, state, _now, 0.5, 60, reason) { Result = result });
    }

    private static SupportOffer? Carrier(SupportCall c) => c.Kind == "deliver" ? new(c.CallId, c.Revision, "kara", "", 300, 60, 20, 300, 0, 1) : null;

    [Fact]
    public void Who_was_served_on_the_river_stays_recorded_where_the_kit_changed_hands()
    {
        var r = new Radio(ReliefMode.Sharing, (_, _) => (1.5, 0));
        r.Station.Take(new("ihbar-1", 200, 100, 5, "", 1, 1, Adrift: true), 1);
        r.Run(40, Carrier);
        Assert.Contains(r.Awards, a => a.Award.Call.CallId == "ulastir-ihbar-1");
        r.Update("kara", "ulastir-ihbar-1", SupportState.Completed, new() { ["x"] = "260", ["y"] = "104", ["std"] = "1", ["verdict"] = "supplied" });
        r.Run(400, Carrier);
        var shown = r.Station.Candidates.Single(c => c.Id == "ihbar-1");
        Assert.Equal("Served", shown.Status);
        Assert.Equal((260, 104), (shown.Position.X, shown.Position.Y));
    }

    /// <summary>
    /// In fifteen of the 24 pilot flights nobody found the boat: the caller's place was forty meters wrong and lay on the bank, where the chart has no current. The station let the
    /// boat stand there, looked three times at the same meadow and closed the call, while the river carried it four hundred meters on.
    /// </summary>
    [Theory]
    [InlineData(100)] // In the river.
    [InlineData(160)] // On its bank.
    public void A_boat_that_drifts_is_looked_for_along_the_river_also_when_the_caller_points_at_the_bank(double callY)
    {
        // The river is 50 m wide around y = 100 and runs east.
        var r = new Radio(ReliefMode.Sharing, (_, y) => Math.Abs(y - 100) < 25 ? (0.8 * (1 - Math.Pow((y - 100) / 25, 2)), 0) : (0, 0));
        r.Station.Take(new("ihbar-1", 200, callY, 40, "", 1, 1, Adrift: true), 1);
        r.Run(200);
        var c = r.Station.Candidates.Single(q => q.Id == "ihbar-1");
        Assert.InRange(c.Position.Y, 85, 115);
        Assert.InRange(c.Position.X, 300, 380);
        var with = r.Calls.Last(q => q.Call.CallId == "bul-ihbar-1").Call.With!;
        Assert.True(with.ContainsKey("way"));
        Assert.InRange(double.Parse(with["mps"], System.Globalization.CultureInfo.InvariantCulture), 0.5, 0.81);
    }

    /// <summary>A bank holds somebody whom the river carried. As long as they lie there nobody is told to look along the river, and a vehicle on wheels may help too.</summary>
    [Fact]
    public void Somebody_whom_the_bank_holds_is_no_longer_looked_for_along_the_river()
    {
        var r = new Radio(ReliefMode.Sharing, (_, _) => (0.8, 0));
        r.Station.Take(new("ihbar-1", 200, 100, 30, "", 1, 1, Adrift: true), 1);
        double Place(double t) => t < 100 ? 200 + 0.8 * t : t < 300 ? 280 : 280 + 0.8 * (t - 300);
        int n = 0;
        void Watch(double t) { if (t > 20 && t % 2 < 1) r.Say("ucak", new PersonReport($"g-{++n}", "ucak", "aerial-camera", t, Place(t), 100, 1, 1.5)); }
        string? Way(double from, double to) => r.Calls.Where(c => c.T >= from && c.T < to && c.Call.CallId == "ulastir-ihbar-1").Select(c => c.Call.With?.GetValueOrDefault("way") ?? "none").LastOrDefault();
        static double FirstX(string? way) => double.Parse((way ?? "0").Split(',', ';')[0], System.Globalization.CultureInfo.InvariantCulture);
        r.Run(95, null, Watch);
        Assert.StartsWith("2", Way(30, 95));
        Assert.True(FirstX(Way(60, 95)) > 230, Way(60, 95)); // Also whoever brings the kits hears where the river has it by now.
        r.Run(290, null, Watch);
        Assert.Equal("none", Way(200, 290));
        var c = r.Station.Candidates.Single(q => q.Id == "ihbar-1");
        Assert.InRange(c.Position.X, 278, 282);
        r.Run(420, null, Watch);
        Assert.True(FirstX(Way(340, 420)) > 300, Way(340, 420));
    }

    [Theory]
    [InlineData(ReliefMode.Support, true)]
    [InlineData(ReliefMode.Energy, true)]
    [InlineData(ReliefMode.Sharing, false)]
    [InlineData(ReliefMode.Independent, false)]
    public void Somebody_at_work_behind_a_mountain_gets_a_relay_in_the_groups_that_cooperate(ReliefMode mode, bool asks)
    {
        var r = new Radio(mode);
        r.Station.Take(new("ihbar-1", 900, 400, 5, "", 1, 1), 1);
        r.Run(30, Carrier);
        r.Update("kara", "ulastir-ihbar-1", SupportState.EnRoute);
        r.Run(60, Carrier);
        Assert.DoesNotContain(r.Calls, c => c.Call.Kind == "relay"); // It is heard.
        r.Silent.Add("kara");
        r.Run(130, Carrier);
        Assert.Equal(asks, r.Calls.Any(c => c.Call.Kind == "relay"));
        if (!asks) return;
        var call = r.Calls.First(c => c.Call.Kind == "relay");
        Assert.InRange(call.T, 100, 115);
        Assert.Equal((900, 400), (call.Call.X, call.Call.Y)); // The last place that it told itself.
    }

    [Theory]
    [InlineData("HandOver", true)]
    [InlineData("Deliver", false)]
    public void The_end_of_the_operation_lets_a_hand_over_finish_but_no_way_there(string activity, bool finishes)
    {
        var r = new Radio(ReliefMode.Sharing);
        void Work(double t)
        {
            if (t > 2910 && t % 5 == 0 && r.Station.Supports.Any(s => s.Call.CallId == "ulastir-ihbar-1" && s.IsHeld)) r.Update("kara", "ulastir-ihbar-1", finishes ? SupportState.Assisting : SupportState.EnRoute, reason: activity);
        }
        r.Run(2900, Carrier);
        r.Station.Take(new("ihbar-1", 900, 400, 5, "", 1, 1), 2900);
        r.Run(3310, Carrier, Work); // 700 s before the end everybody is called home.
        Assert.Contains(r.Awards, a => a.Award.Call.CallId == "don-kara");
        var delivery = r.Station.Supports.Single(s => s.Call.CallId == "ulastir-ihbar-1");
        Assert.Equal(finishes, delivery.IsOpen);
        if (!finishes) return;
        r.Update("kara", "ulastir-ihbar-1", SupportState.Completed, new() { ["x"] = "900", ["y"] = "404", ["std"] = "1", ["verdict"] = "supplied" });
        r.Run(3320, Carrier);
        Assert.Equal("Served", r.Station.Candidates.Single(c => c.Id == "ihbar-1").Status);
    }

    [Fact]
    public void Nobody_who_waits_without_work_is_looked_for()
    {
        var r = new Radio(ReliefMode.Support);
        r.Run(20);
        r.Silent.Add("kara");
        r.Run(200);
        Assert.DoesNotContain(r.Calls, c => c.Call.Kind == "relay");
    }
}
