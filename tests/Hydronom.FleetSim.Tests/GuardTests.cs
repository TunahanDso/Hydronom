using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Control.Degraded;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Runtime.Fleet;
using Hydronom.Simulation.Basin;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>What a vehicle does by itself when the river, the bank or its battery are not as planned. No rule here knows a place or a name.</summary>
public sealed class GuardTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed class Body : IFleetVehicleBody
    {
        public double NowS { get; set; } = 1;
        public DateTime NowUtc => Epoch.AddSeconds(NowS);
        public bool HasEstimate => true;
        public Vec3 Position { get; set; }
        public Vec3 Velocity { get; set; }
        public Vec3 DriftMps { get; set; }
        public double YawDeg { get; set; }
        public double PositionStdM { get; set; } = 0.4;
        public double? HeightOverGroundM => 15;
        public double RemainingWh { get; set; } = 250;
        public double DrawnWh { get; set; }
        public double InitialWh => 266;
        public int CompletedLegs => 0;
        public bool HasLeg { get; set; }
        public string? LegName { get; set; }
        public double? SpeedLimitMps { get; set; }
        public IReadOnlyList<Vec3> RemainingRoute => [];
        public readonly List<Vec3> Escapes = [];
        public readonly List<(string Name, double? Speed, Vec3 To)> Legs = [];
        public bool GearLoaded { get; set; }
        /// <summary>Where the last order sends the vehicle.</summary>
        public (Vec3 To, double Mps)? Goal { get; private set; }
        public void Go(string name, IReadOnlyList<Vec3> route, double toleranceM, double? maxSpeedMps, bool loop) { (Goal, LegName) = ((route[^1], maxSpeedMps ?? 1.4), name); Legs.Add((name, maxSpeedMps, route[^1])); HasLeg = (route[^1] - Position) is var d && d.X * d.X + d.Y * d.Y > 9; }
        public void Escape(Vec3 to, double speedMps) { Escapes.Add(to); (HasLeg, LegName, Goal) = (true, "FleetEvade", (to, 0.8)); }
        public readonly List<Vec3> Backs = [];
        public void Back(string name, IReadOnlyList<Vec3> route, double speedMps) { Backs.Add(route[0]); (HasLeg, LegName) = (true, name); }
        public void Vertical(string name, double z) => HasLeg = true;
        public void Hold(string name, Vec3 at) => (HasLeg, LegName, Goal) = (true, name, (at, 0.8));
        public void Clear() => (HasLeg, Goal) = (false, null);
        /// <summary>One step of 50 ms: it turns at 30 degrees a second and goes where the bow points.</summary>
        public void Move()
        {
            if (Goal is not { } g || new Vec3(g.To.X - Position.X, g.To.Y - Position.Y, 0) is var left && left.Length < 0.5) { Velocity = Vec3.Zero; if (LegName != "FleetSettle") HasLeg = false; return; }
            double turn = Math.IEEERemainder(Math.Atan2(left.Y, left.X) * 180 / Math.PI - YawDeg, 360);
            YawDeg += Math.Clamp(turn, -1.5, 1.5);
            Velocity = Math.Abs(turn) > 40 ? Vec3.Zero : left * (g.Mps / left.Length);
            Position += Velocity * 0.05;
        }
        public void SetObstacle(string id, string kind, double x, double y, double radiusM, bool active) { }
        public readonly List<(double AtS, string Id, Vec3 At, Vec3 V)> Seen = [];
        public readonly List<string> Freed = [];
        public void SeeObstacle(string id, Vec3 position, double radiusM, double uncertaintyM, Vec3 velocity, double lifeS, bool own) => Seen.Add((NowS, id, position, velocity));
        public void FreeObstacle(string id) => Freed.Add(id);
        public PositionFixResult Fix(ExternalPositionFix fix) => new(true, 0, 1, 1, "OK");
    }

    /// <summary>Ground that rises evenly to the east, 2 cm on each meter, and passes the level of the water at x = 0.</summary>
    private static FleetDepthChartV1 Ramp(double perM = 0.02)
    {
        const int n = 101;
        return new(-200, -200, 4, n, [.. from j in Enumerable.Range(0, n) from i in Enumerable.Range(0, n) select (-200 + 4 * i) * perM]);
    }

    private static FleetVehicleAgent Agent(Body body, string domain, double perM, Vec3 home, double radiusM = 1.2, FleetDepthChartV1? depths = null, FleetBridgeV1[]? bridges = null)
    {
        bool air = domain == "air", boat = domain == "surface_water";
        var ability = new FleetVehicleAbility("x", "X", "p", domain, [domain], air ? ["aerial-survey"] : boat ? ["cargo", "surface-verification"] : ["cargo"], radiusM, domain == "surface_water" ? 0.45 : 0.3, 6, 1.5, 0, 4000, 0.22, air, air, ["rf"]);
        return new(body, ability, new("x", "X", "", "p", "run", "s", 1, new(body.Position.X, body.Position.Y, body.Position.Z), 0, 266, 6, 0.5, 0.3, ["rf"], new(home.X, home.Y, home.Z), [], 200, "Shadow", "Fixed", "", 1, "GROUND")
        {
            Depths = depths ?? Ramp(perM), Land = new(-200, -200, 4, 101, [.. Enumerable.Repeat(LandTravel.Meadow, 101 * 101)]) { Bridges = bridges ?? [] }, Settings = new() { ["Fleet:Relief"] = "Energy" }, Kits = 2, HomeChargerW = air ? 400 : 0
        });
    }

    private static string[] Run(FleetVehicleAgent agent, Body body, double seconds, Func<double, (double RiseM, FleetReturnV1[]? Returns)> world, Action<double>? each = null, string sensor = "sounder")
    {
        var said = new List<string>();
        double until = body.NowS + seconds, told = double.NegativeInfinity;
        long tick = (long)Math.Round(body.NowS * 20);
        while (body.NowS < until)
        {
            body.NowS = Math.Round(++tick / 20.0, 2);
            each?.Invoke(body.NowS);
            var (rise, returns) = world(body.NowS);
            FleetInboxV1[]? inbox = null;
            if (body.NowS - told >= 10)
            {
                told = body.NowS;
                inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "BROADCAST", new BasinBulletin(body.NowS, rise, 0, 0, 0), Epoch, id: "g" + tick)), false)];
            }
            agent.Update(new(tick, 0, 0, new(0, 0, 0), 0) { Inbox = inbox, Returns = returns, Swept = returns is null ? null : [sensor], SensedAt = body.NowS });
            said.AddRange(agent.Drain().Log);
        }
        return [.. said];
    }

    [Fact]
    public void Wheels_that_wait_go_up_before_the_river_reaches_them()
    {
        var body = new Body { Position = new(60, 0, 1.2) };
        var agent = Agent(body, "ground", 0.02, body.Position);
        var log = Run(agent, body, 240, t => (0.003 * t, null));
        Assert.True(body.Escapes.Count > 0, string.Join('\n', log));
        var to = body.Escapes[0];
        // It leaves while its own place is still dry.
        Assert.True(to.X > 60, $"went to {to.X:F0}");
        Assert.Equal(1, Math.Min(1, agent.ClimbsUp));
    }

    [Fact]
    public void Wheels_stay_where_the_river_does_not_come_up()
    {
        var body = new Body { Position = new(60, 0, 1.2) };
        var agent = Agent(body, "ground", 0.02, body.Position);
        Run(agent, body, 240, _ => (0.5, null));
        Assert.Equal(0, agent.ClimbsUp);
    }

    [Theory]
    [InlineData(1000, true)]
    [InlineData(80, false)]
    public void A_recall_waits_for_a_hand_over_that_is_nearly_done_only_while_the_way_home_has_time(double leftS, bool finishes)
    {
        var body = new Body { Position = new(100, 0, 2) };
        var agent = Agent(body, "ground", 0.02, new(60, 0, 1.2));
        long n = 0;
        FleetInboxV1 From(object payload) => new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", payload, Epoch, id: "s" + ++n)), false);
        string[] Hear(object payload)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0) { Inbox = [From(payload)], SensedAt = body.NowS });
            return agent.Drain().Log;
        }
        Run(agent, body, 20, _ => (0, null));
        Hear(new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", 140, 0, 0, 3, 1, 0, 5000), "x", body.NowS + 600));
        var log = Run(agent, body, 5, _ => (0, null)).ToList();
        Assert.True(body.HasLeg, string.Join('\n', log)); // It is on its way, 40 m from somebody whose place is known.
        log = [.. Hear(new SupportAward(new("don-x", 1, "GROUND", "return", 60, 0, 1.2, 1, 1, 0, body.NowS + leftS), "x", body.NowS + 600))];
        log.AddRange(Run(agent, body, 5, _ => (0, null)));
        Assert.Equal(finishes, log.Exists(l => l.Contains("finishes ulastir-1", StringComparison.Ordinal)));
        Assert.Equal(!finishes, log.Exists(l => l.Contains("ulastir-1 ended", StringComparison.Ordinal) && l.Contains("RECALLED", StringComparison.Ordinal)));
        if (!finishes) return;
        // The person is not found, and the patience has an end.
        log = [.. Run(agent, body, 125, _ => (0, null))];
        Assert.True(log.Exists(l => l.Contains("ulastir-1 ended", StringComparison.Ordinal)), string.Join('\n', log));
        Assert.Contains(body.Legs, l => l.To.X < 100);
    }

    /// <summary>
    /// On its way to somebody 260 m ahead the vehicle hears of another one. Whoever is near is served first when all of the waiting together becomes less by it, also when that is
    /// some minutes round. Once a vehicle passed 117 m beside somebody, answered that afterwards would be too late, and they got nothing.
    /// </summary>
    [Theory]
    [InlineData(190, 140, -165, 1, true)]
    [InlineData(50, 100, -190, 1, false)]
    [InlineData(190, 140, -165, 0.3, false)]
    public void Of_two_who_wait_the_near_one_comes_first_when_both_together_wait_less(double far, double x, double y, double urgency, bool first)
    {
        var body = new Body { Position = new(100, -70, 2) };
        var agent = Agent(body, "ground", 0.02, new(60, 0, 1.2));
        long n = 0;
        string[] Hear(object payload)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0) { Inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", payload, Epoch, id: "s" + ++n)), false)], SensedAt = body.NowS });
            return agent.Drain().Log;
        }
        Run(agent, body, 20, _ => (0, null));
        Hear(new SupportAward(new("ulastir-uzak", 1, "GROUND", "deliver", 100, far, 0, 3, 1, 0, 5000), "x", body.NowS + 900));
        Run(agent, body, 5, _ => (0, null));
        Assert.True(body.HasLeg);
        var log = Hear(new SupportAward(new("ulastir-yakin", 1, "GROUND", "deliver", x, y, 0, 3, urgency, 0, 5000), "x", body.NowS + 900));
        Assert.Equal(first, log.Any(l => l.Contains("takes ulastir-yakin on the way to ulastir-uzak", StringComparison.Ordinal)));
    }

    /// <summary>
    /// People wait on the land, up to 28 m from where the boat can float. Its camera looks ahead, and beside its way they never come into the picture. So the
    /// boat has to point its bow at the shore, and it says it has seen all it can only when it has been everywhere.
    /// </summary>
    [Fact]
    public void A_boat_on_patrol_turns_its_bow_to_the_shore()
    {
        var body = new Body { Position = new(-60, -80, 0) };
        var agent = Agent(body, "surface_water", 0.1, new(-60, -80, 0));
        void Move(double _)
        {
            if (!body.HasLeg || body.Legs.Count == 0) return;
            var (_, speed, to) = body.Legs[^1];
            var left = new Vec3(to.X - body.Position.X, to.Y - body.Position.Y, 0);
            if (left.Length < 1) { body.HasLeg = false; return; }
            body.YawDeg = Math.Atan2(left.Y, left.X) * 180 / Math.PI;
            body.Position += left * (Math.Min(left.Length, (speed ?? 1.4) * 0.05) / left.Length);
        }
        long n = 0;
        Run(agent, body, 20, _ => (0, null));
        body.NowS = Math.Round(body.NowS + 0.05, 2);
        agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
        {
            Inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", new SupportAward(new("tara-kiyi", 1, "GROUND", "sweep", 0, 0, 0, 20, 0.25, 0, 5000) { With = new() { ["width"] = "50", ["height"] = "120" } }, "x", body.NowS + 900), Epoch, id: "s" + ++n)), false)],
            SensedAt = body.NowS
        });
        var log = Run(agent, body, 720, _ => (0, []), Move, "surface-camera");
        Assert.Contains(log, l => l.Contains("tara-kiyi ended", StringComparison.Ordinal));
        Assert.Contains(body.Legs, l => l.Name.EndsWith("LookAshore", StringComparison.Ordinal));
        var (seen, all) = agent.SeenOf("tara-kiyi", (x, _) => x < 15);
        Assert.True(seen > 0.9 * all, $"{seen} of {all}: {string.Join('\n', log)}");
    }

    /// <summary>
    /// A trunk drifts at a waiting diver whose sonar looks 55 degrees to each side. It turns to get out of the way, and with that the trunk is out of the picture. That it is
    /// not seen any more does not mean that it is gone: the diver went back to its place, and the trunk hit it.
    /// </summary>
    [Theory]
    [InlineData(64)]
    [InlineData(100)]
    [InlineData(20)]
    public void What_drifts_out_of_the_picture_still_comes(double yaw)
    {
        var body = new Body { Position = new(-100, 0, 0), YawDeg = yaw };
        var agent = Agent(body, "surface_water", 0.02, body.Position, 0.3);
        double least = double.PositiveInfinity;
        Vec3 Trunk(double t) => new(-86 - 0.29 * (t - 20), 29.4 - 0.49 * (t - 20), 0);
        var log = Run(agent, body, 130, t =>
        {
            var to = Trunk(t) - body.Position;
            double d = Math.Sqrt(to.X * to.X + to.Y * to.Y), bearing = Math.IEEERemainder(Math.Atan2(to.Y, to.X) * 180 / Math.PI - body.YawDeg, 360);
            least = Math.Min(least, d - 1.3 - 0.3);
            return (0, Math.Abs(bearing) < 55 && d < 30 ? [new FleetReturnV1("sonar", "obstacle", d - 1.3, bearing, 0, 2.6, 1, null)] : []);
        }, _ => body.Move(), "sonar");
        Assert.True(agent.Evasions > 0, string.Join('\n', log));
        Assert.True(least > 1.5, $"{least:F1} m: {string.Join('\n', log)}");
        // It did not flee for ever either.
        Assert.True((body.Position - new Vec3(-100, 0, 0)).Length < 30, $"{body.Position}");
    }

    /// <summary>
    /// On its way to the deck of a boat the aircraft hears of somebody in the water. What it still has is enough for them, so it does not land first: it once came down on the
    /// deck, went up again without any energy, and called that a charge. And the call for energy ends with the meeting, or the boat waits for a guest who never comes.
    /// </summary>
    [Fact]
    public void Somebody_in_the_water_comes_before_a_charge_that_is_not_needed_for_them()
    {
        var body = new Body { Position = new(-60, 0, 40), RemainingWh = 180 };
        var agent = Agent(body, "air", 0.02, new(190, 900, 2));
        long n = 0;
        var sent = new List<HydronomEnvelope>();
        string[] Hear(string from, object payload)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0) { Inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope(from, "x", payload, Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)], SensedAt = body.NowS });
            var said = agent.Drain();
            sent.AddRange(said.Outbox.Select(o => FleetWire.Decode(o.Text)).OfType<HydronomEnvelope>());
            return said.Log;
        }
        var log = new List<string>();
        void Wait(double s) { for (int i = 0; i < s * 20; i++) log.AddRange(Hear("GROUND", new BasinBulletin(body.NowS, 0, 0, 0, 0))); }
        while (body.NowS < 60 && !sent.Exists(e => e.Payload is SupportCall { Kind: "charge" })) Wait(0.5);
        var call = sent.Select(e => e.Payload).OfType<SupportCall>().First(c => c.Kind == "charge");
        log.AddRange(Hear("b", new SupportOffer(call.CallId, call.Revision, "b", "", 60, 300, 60, 900, 0.2, 1) { With = new() { ["x"] = "-150", ["y"] = "20", ["giveWh"] = "60", ["powerW"] = "352" } }));
        Wait(8);
        Assert.True(sent.Exists(e => e.Payload is SupportAward), string.Join('\n', log));
        var award = sent.Select(e => e.Payload).OfType<SupportAward>().First(a => a.Helper == "b");
        log.AddRange(Hear("b", new SupportAnswer(call.CallId, award.Call.Revision, "b", true, "")));
        Wait(6);
        Assert.Contains(log, l => l.StartsWith("dock Approaching", StringComparison.Ordinal));
        log.Clear();
        sent.Clear();
        log.AddRange(Hear("GROUND", new SupportAward(new("bul-1", 1, "GROUND", "search", -120, -60, 0, 20, 0.9, 0, 5000), "x", body.NowS + 600)));
        Wait(12);
        Assert.True(log.Exists(l => l.Contains("local:charge ended: Cancelled URGENT_CALL", StringComparison.Ordinal)), string.Join('\n', log));
        Assert.Contains(sent, e => e.TargetNodeId == "b" && e.Payload is SupportCancel c && c.CallId == call.CallId);
        // The boat says that its guest is gone. Nobody asks for another one.
        sent.Clear();
        Hear("b", new SupportUpdate(call.CallId, award.Call.Revision, "b", SupportState.Failed, body.NowS, 0, 0, "GUEST_WENT_Aborted"));
        Wait(30);
        Assert.DoesNotContain(sent, e => e.Payload is SupportCall { Kind: "charge" } or SupportAward);
    }

    /// <summary>
    /// Somebody waits on the bank, and an aircraft says again and again where. The boat lies along the bank with its camera on the water. It has to look at them itself
    /// before the rack opens, also when the station took them for drifting: a kit was once handed over on the word of the aircraft alone, and nobody could confirm it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // It had seen them from the middle of the river before, which is too far to say who it is.
    public void A_kit_goes_only_to_somebody_whom_the_own_camera_has_shown(bool fromAfar)
    {
        var body = new Body { Position = new(-8, fromAfar ? -24 : -60, 0), YawDeg = 90 };
        var agent = Agent(body, "surface_water", 0.4, new(-60, -80, 0));
        var person = new Vec3(3, 0, 0);
        long n = 0;
        bool shown = false, early = false, open = false;
        var log = new List<string>();
        void Tick(object? payload, FleetReturnV1[]? returns)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            body.Move();
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
            {
                Inbox = payload is null ? null : [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", payload is SupportAward ? "x" : "BROADCAST", payload, Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)],
                Returns = returns, Swept = returns is null ? null : ["surface-camera"], SensedAt = body.NowS
            });
            log.AddRange(agent.Drain().Log);
        }
        for (int i = 0; i < 400; i++) Tick(i % 200 == 0 ? new BasinBulletin(body.NowS, 0, 0, 0, 0) : null, null);
        PersonReport Told() => new("p" + n, "air-1", "aerial-camera", body.NowS, person.X, person.Y, 1.5, 2.5);
        for (int i = 0; i < 6; i++) Tick(Told(), null);
        for (int i = 0; fromAfar && i < 400; i++) Tick(null, [new FleetReturnV1("surface-camera", "mark", Math.Sqrt(Math.Pow(body.Position.X - 3, 2) + Math.Pow(body.Position.Y, 2)), Math.IEEERemainder(Math.Atan2(-body.Position.Y, 3 - body.Position.X) * 180 / Math.PI - body.YawDeg, 360), 0, 0.6, 3, null)]);
        Tick(new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", person.X, person.Y, 0, 3, 1, 0, 5000) { With = new() { ["way"] = "3,-40;3,0;3,40" } }, "x", body.NowS + 900), null);
        for (int i = 0; i < 6000 && !open; i++)
        {
            var to = person - body.Position;
            double d = Math.Sqrt(to.X * to.X + to.Y * to.Y), bearing = Math.IEEERemainder(Math.Atan2(to.Y, to.X) * 180 / Math.PI - body.YawDeg, 360);
            // Bushes: they are only seen from close by, and only by whoever looks at them.
            bool sees = Math.Abs(bearing) < 45 && d < 10.4;
            shown |= sees;
            Tick(i % 200 == 0 ? new BasinBulletin(body.NowS, 0, 0, 0, 0) : i % 100 == 50 ? Told() : null, sees ? [new FleetReturnV1("surface-camera", "mark", d, bearing, 0, 0.6, 1.5, null)] : []);
            if (agent.EquipmentOrders?.Any(o => o.StartsWith("supply:", StringComparison.Ordinal)) == true) (open, early) = (true, !shown);
        }
        string legs = string.Join(' ', body.Legs.Select(l => $"{l.Name}({l.To.X:F0},{l.To.Y:F0})").Distinct());
        Assert.False(early, $"{body.Position} {body.YawDeg:F0} {string.Join('\n', log)} | {legs}");
        Assert.True(open, $"{body.Position} {body.YawDeg:F0} {string.Join('\n', log)} | {legs}");
    }

    /// <summary>
    /// Below a steep bank the only water that is deep enough lies between the cells of the map. A boat finds it when it is there, but it answered for 35 minutes that
    /// it had no way, until a second look moved the person by half a metre.
    /// The limit follows from the ground: the hull needs 0.95 m of water 3.3 m nearer to the bank than its middle, so on a slope of 0.35 it lies 6.0 m off the water line and on
    /// 0.41 it lies 5.6 m off. With a reach of 11.3 m it gets to somebody up to 5.3 m and 5.7 m from the water. Until F-47 the offer counted with 9.5 m, and the limits here
    /// were 3.5 m and 3.9 m; the world has always handed over at up to 12 m.
    /// </summary>
    [Theory]
    [InlineData(0.35, 0.5, 4.5, true)]
    [InlineData(0.41, 0.5, 5.0, true)]
    [InlineData(0.35, 5.5, 6.5, false)]
    [InlineData(0.41, 6.0, 7.0, false)]
    public void A_boat_offers_to_go_wherever_it_can_lie_beside_somebody(double slope, double from, double to, bool can)
    {
        for (double x = from; x <= to; x += 0.5)
        {
            var body = new Body { Position = new(-60, 0, 0), YawDeg = 0 };
            var agent = Agent(body, "surface_water", slope, new(-60, 0, 0), 2.3);
            SupportOffer? said = null;
            for (int i = 0; i < 300 && said is null; i++)
            {
                body.NowS = Math.Round(body.NowS + 0.05, 2);
                agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
                {
                    Inbox = i == 100 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "BROADCAST", new SupportCall("ulastir-1", 1, "GROUND", "deliver", x, 0.7, 0, 1, 1, 0, 5000), Epoch.AddSeconds(body.NowS), id: "c1")), false)] : null
                });
                said = agent.Drain().Outbox.Select(m => FleetWire.Decode(m.Text)?.Payload).OfType<SupportOffer>().FirstOrDefault();
            }
            Assert.Equal((x, can ? "" : "NO_WAY"), (x, said?.Reason));
        }
    }

    /// <summary>
    /// The bank is flatter than on the chart. Twice a boat had somebody within reach and went on toward the place that it had chosen, until its own guard took it away from there.
    /// Then that place was closed on its map, and nobody got anything.
    /// </summary>
    [Theory]
    [InlineData(2.0, 1.8)]
    [InlineData(2.5, 2.2)]
    [InlineData(2.5, 2.6)]
    [InlineData(3.0, 2.2)]
    [InlineData(3.0, 2.6)]
    [InlineData(3.5, 1.4)]
    [InlineData(3.5, 1.8)]
    [InlineData(3.5, 2.2)]
    [InlineData(3.5, 2.6)]
    [InlineData(3.5, 3.0)]
    [InlineData(4.0, 1.4)]
    [InlineData(4.0, 1.8)]
    [InlineData(4.0, 2.2)]
    [InlineData(4.0, 2.6)]
    [InlineData(4.0, 3.0)]
    public void Within_reach_a_boat_stops_before_the_bank_sends_it_away(double personX, double flatterM)
    {
        const double slope = 0.5;
        var body = new Body { Position = new(-30, 0, 0), YawDeg = 0 };
        var agent = Agent(body, "surface_water", slope, new(-30, 0, 0), 2.3);
        var person = new Vec3(personX, 0, 0);
        long n = 0;
        int open = 0, longest = 0;
        var log = new List<string>();
        for (int i = 0; i < 4000 && longest < 230; i++)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            body.Move();
            var to = person - body.Position;
            double d = Math.Sqrt(to.X * to.X + to.Y * to.Y), bearing = Math.IEEERemainder(Math.Atan2(to.Y, to.X) * 180 / Math.PI - body.YawDeg, 360);
            FleetReturnV1[] sees = [.. from b in new[] { 0.0, 90, 180, -90 } let x = body.Position.X + 2.1 * Math.Cos((body.YawDeg + b) * Math.PI / 180) select new FleetReturnV1("sounder", "bottom", Math.Max(0.1, -slope * x - flatterM - 0.35), b, -90, 1, 1, null),
                .. Math.Abs(bearing) < 45 && d < 40 ? new[] { new FleetReturnV1("surface-camera", "mark", d, bearing, 0, 0.6, 1.5, null) } : []];
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
            {
                Inbox = i % 200 == 0 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "BROADCAST", new BasinBulletin(body.NowS, 0, 0, 0, 0), Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)]
                    : i == 401 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", person.X, person.Y, 0, 3, 1, 0, 5000), "x", body.NowS + 900), Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)] : null,
                Returns = i % 2 == 0 ? sees : null, Swept = i % 2 == 0 ? ["surface-camera", "sounder"] : null, SensedAt = body.NowS
            });
            log.AddRange(agent.Drain().Log);
            open = agent.EquipmentOrders?.Any(o => o.StartsWith("supply:", StringComparison.Ordinal)) == true && Math.Sqrt(body.Velocity.X * body.Velocity.X + body.Velocity.Y * body.Velocity.Y) <= 0.5 && d <= 12 ? open + 1 : 0;
            longest = Math.Max(longest, open);
        }
        string legs = string.Join(' ', body.Legs.Select(l => $"{l.Name}({l.To.X:F0},{l.To.Y:F0})").Distinct());
        Assert.True(longest >= 200, $"open {longest} at {body.Position} {body.YawDeg:F0}: {string.Join('\n', log)} | {legs}");
    }

    /// <summary>
    /// 120 m before somebody in need, with the kit on board and half an hour to go, wheels were called home and turned round. Who is on the way knows best whether both fit.
    /// </summary>
    [Theory]
    [InlineData(1000, true)]
    [InlineData(300, true)]
    [InlineData(200, false)]
    public void A_recall_waits_for_a_delivery_when_it_and_the_way_home_both_fit(double leftS, bool finishes)
    {
        var body = new Body { Position = new(100, 0, 2) };
        var agent = Agent(body, "ground", 0.02, new(60, 0, 1.2));
        long n = 0;
        string[] Hear(object payload)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0) { Inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", payload, Epoch, id: "s" + ++n)), false)], SensedAt = body.NowS });
            return agent.Drain().Log;
        }
        Run(agent, body, 20, _ => (0, null));
        Hear(new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", 190, 0, 0, 3, 1, 0, 5000), "x", body.NowS + 600));
        Run(agent, body, 5, _ => (0, null));
        double end = body.NowS + leftS;
        List<string> log = [.. Hear(new SupportAward(new("don-x", 1, "GROUND", "return", 60, 0, 1.2, 1, 1, 0, end), "x", body.NowS + 600)), .. Run(agent, body, 5, _ => (0, null))];
        Assert.Equal((finishes, !finishes), (log.Exists(l => l.Contains("finishes ulastir-1", StringComparison.Ordinal)), log.Exists(l => l.Contains("ulastir-1 ended", StringComparison.Ordinal))));
        if (!finishes) return;
        // Nobody is found there. The way home begins while there is time for it: 87 s from the place.
        for (; body.NowS < end && !log.Exists(l => l.Contains("ulastir-1 ended", StringComparison.Ordinal));) log.AddRange(Run(agent, body, 1, _ => (0, null)));
        Assert.True(end - body.NowS > 87, $"{end - body.NowS:F0} s are left: {string.Join('\n', log)}");
    }

    /// <summary>
    /// Somebody stands on an islet, and the river sets toward it at 0.45 m/s. On that side the current carried a boat up to the bank in the seconds of the hand-over, twice, and then
    /// there was no place left. Beside or behind the islet it does not.
    /// </summary>
    [Theory]
    [InlineData(0.45, 0)]
    [InlineData(-0.45, 0)]
    [InlineData(0, 0.45)]
    [InlineData(0, -0.45)]
    public void A_boat_does_not_lie_where_the_current_sets_it_ashore(double east, double north)
    {
        var (to, log) = ComesToTheIslet(new(-100 * east, -100 * north, 0), new(east, north, 0), 2);
        Assert.True(to is { } place && (place.X * east + place.Y * north) / 0.45 > -3, log);
    }

    /// <summary>
    /// The bank is so steep that there is little water before 11 m from the person, and a hand-over reaches 12 m. Whatever the current, the boat takes on the work and comes to a
    /// berth within its reach. What went wrong in the flights (F-47) needed the real islet and is checked with flights, not here.
    /// </summary>
    [Theory]
    [InlineData(2.9, 0.5)]
    [InlineData(3.3, 0.8)]
    [InlineData(3.7, 0.5)]
    public void A_boat_looks_for_a_berth_to_the_very_end_of_its_reach(double bankM, double currentMps)
    {
        var (to, log) = ComesToTheIslet(new(-45, 10, 0), new(0, currentMps, 0), bankM, 2);
        Assert.True(to is { } place && Math.Sqrt(place.X * place.X + place.Y * place.Y) is > 9 and < 11.6, log);
    }

    /// <summary>A person stands at the origin on ground that falls by 0.55 m per meter from a height of bankM. Where the boat creeps to, and what it did until then.</summary>
    private static (Vec3? To, string Log) ComesToTheIslet(Vec3 from, Vec3 current, double bankM, double besideM = 0)
    {
        const int across = 101;
        FleetDepthChartV1 islet = new(-200, -200, 4, across, [.. from j in Enumerable.Range(0, across) from i in Enumerable.Range(0, across) select Math.Max(-8, bankM - 0.55 * Math.Sqrt(Math.Pow(-200 + 4 * i + besideM, 2) + Math.Pow(-200 + 4 * j + besideM, 2)))]);
        var body = new Body { Position = from, YawDeg = 0, DriftMps = current };
        var agent = Agent(body, "surface_water", 0.02, body.Position, 2.3, islet);
        long n = 0;
        List<string> log = [];
        for (int i = 0; i < 5000 && !body.Legs.Exists(l => l.Name.Contains("Creep", StringComparison.Ordinal)); i++)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            body.Move();
            double d = Math.Sqrt(body.Position.X * body.Position.X + body.Position.Y * body.Position.Y), bearing = Math.IEEERemainder(Math.Atan2(-body.Position.Y, -body.Position.X) * 180 / Math.PI - body.YawDeg, 360);
            FleetReturnV1[] sees = [.. from b in new[] { 0.0, 90, 180, -90 } select new FleetReturnV1("sounder", "bottom", 6, b, -90, 1, 1, null), .. Math.Abs(bearing) < 45 && d < 40 ? new[] { new FleetReturnV1("surface-camera", "mark", d, bearing, 0, 0.6, 1.5, null) } : []];
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
            {
                Inbox = i % 200 == 0 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "BROADCAST", new BasinBulletin(body.NowS, 0, 0, 0, 0), Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)]
                    : i == 401 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", 0, 0, 0, 3, 1, 0, 5000), "x", body.NowS + 900), Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)] : null,
                Returns = i % 2 == 0 ? sees : null, Swept = i % 2 == 0 ? ["surface-camera", "sounder"] : null, SensedAt = body.NowS
            });
            log.AddRange(agent.Drain().Log);
        }
        string legs = string.Join(' ', body.Legs.Select(l => $"{l.Name}({l.To.X:F0},{l.To.Y:F0})").Distinct());
        return (body.Legs.Where(l => l.Name.Contains("Creep", StringComparison.Ordinal)).Select(l => (Vec3?)l.To).LastOrDefault(), $"{legs} | {string.Join('\n', log)}");
    }

    /// <summary>
    /// Somebody holds on to a wreck in the river. The station took them for drifting, and with people who drift a boat drifts along. Here that brought it onto the wreck:
    /// it lay beside them for 14 s without any thrust while the river took it there.
    /// </summary>
    [Theory]
    [InlineData(0.33)]
    [InlineData(0.6)]
    public void Beside_a_wreck_a_boat_does_not_drift_along(double current)
    {
        var body = new Body { Position = new(-60, 40, 0), YawDeg = -90 };
        var agent = Agent(body, "surface_water", 0.02, new(-60, 80, 0), 2.3);
        Vec3 person = new(-56.5, -4, 0), wreck = new(-62.5, -9.5, 0);
        const double wreckR = 2.8;
        long n = 0;
        int open = 0;
        double least = double.PositiveInfinity;
        var log = new List<string>();
        for (int i = 0; i < 6000 && open < 400; i++)
        {
            body.NowS = Math.Round(body.NowS + 0.05, 2);
            body.DriftMps = new(0, -current, 0);
            if (body.HasLeg) body.Move(); else { body.Velocity = body.DriftMps; body.Position += body.Velocity * 0.05; }
            FleetReturnV1? See(string sensor, string kind, Vec3 at, double r, double view, double score)
            {
                var to = at - body.Position;
                double d = Math.Sqrt(to.X * to.X + to.Y * to.Y), bearing = Math.IEEERemainder(Math.Atan2(to.Y, to.X) * 180 / Math.PI - body.YawDeg, 360);
                return Math.Abs(bearing) < view && d < 40 ? new(sensor, kind, d - r, bearing, 0, 2 * r + 0.1, score, null) : null;
            }
            agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
            {
                Inbox = i % 200 == 0 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "BROADCAST", new BasinBulletin(body.NowS, 0, 0, 0, 0), Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)]
                    : i == 401 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", person.X, person.Y, 0, 3, 1, 0, 5000) { With = new() { ["way"] = "-56,30;-56.5,-4;-57,-30" } }, "x", body.NowS + 900), Epoch.AddSeconds(body.NowS), id: "s" + ++n)), false)] : null,
                Returns = i % 2 == 0 ? [.. new[] { See("lidar", "obstacle", wreck, wreckR, 135, 1), See("surface-camera", "mark", person, 0, 45, 1.5) }.OfType<FleetReturnV1>()] : null,
                Swept = i % 2 == 0 ? ["surface-camera", "lidar"] : null, SensedAt = body.NowS
            });
            log.AddRange(agent.Drain().Log);
            bool gives = agent.EquipmentOrders?.Any(o => o.StartsWith("supply:", StringComparison.Ordinal)) == true;
            if (open > 0 && !gives) break; // This hand-over is over.
            if (gives && open++ == 0) log.Add($"opens at {body.NowS:F0} {body.Position} yaw {body.YawDeg:F0}");
            if (open > 0) least = Math.Min(least, Math.Sqrt(Math.Pow(wreck.X - body.Position.X, 2) + Math.Pow(wreck.Y - body.Position.Y, 2)) - wreckR - 2.3);
        }
        string legs = string.Join(' ', body.Legs.Select(l => $"{l.Name}({l.To.X:F0},{l.To.Y:F0})").Distinct());
        Assert.True(open >= 200, $"open {open} at {body.Position} {body.YawDeg:F0}: {string.Join('\n', log)} | {legs}");
        Assert.True(least > 0.5, $"{least:F1} m at {body.Position}: {string.Join('\n', log)} | {legs}");
    }

    /// <summary>
    /// Wheels drive along a slide. One pile after the other comes into the picture, and that looks like one that comes along. It is gone from the picture, and nothing carries
    /// it on: on water the same echo is followed for a while, and then nobody claims to know where it is.
    /// </summary>
    [Theory]
    [InlineData("ground", false)]
    [InlineData("surface_water", true)]
    public void Only_water_carries_on_what_left_the_picture(string domain, bool follows)
    {
        var body = new Body { Position = new(domain == "ground" ? 100 : -100, 0, 0) };
        var agent = Agent(body, domain, 0.02, body.Position, 0.7);
        Vec3 at = body.Position + new Vec3(20, -6, 0);
        Run(agent, body, 70, t =>
        {
            var to = at + new Vec3(0, 1.2 * t, 0) - body.Position;
            return (0, t < 9 ? [new FleetReturnV1("lidar", "obstacle", Math.Sqrt(to.X * to.X + to.Y * to.Y) - 1.5, Math.Atan2(to.Y, to.X) * 180 / Math.PI, 0, 3, 1, null)] : []);
        }, null, "lidar");
        Assert.Contains(body.Seen, s => s.AtS < 9);
        Assert.Equal(follows, body.Seen.Exists(s => s.AtS > 12 && s.At.Y > 15));
        Assert.DoesNotContain(body.Seen, s => s.AtS > 60);
        Assert.Equal(follows, body.Freed.Count > 0);
    }

    /// <summary>
    /// A trunk ahead in a fast river, seen late. To turn round takes seconds in which the river carries the boat on toward it, so the way out lies where the bow points already.
    /// </summary>
    [Fact]
    public void Way_out_counts_the_current_during_the_turn()
    {
        var body = new Body { Position = new(-100, 0, 0), YawDeg = 157, DriftMps = new(-0.3, -1.3, 0), Velocity = new(-0.4, -1.7, 0) };
        var agent = Agent(body, "surface_water", 0.02, new(-100, 60, 0), 2.3);
        Run(agent, body, 8, t =>
        {
            var to = new Vec3(-105.3 + 0.08 * (t - 8), -8 - 0.46 * (t - 8), 0) - body.Position;
            double d = Math.Sqrt(to.X * to.X + to.Y * to.Y), bearing = Math.IEEERemainder(Math.Atan2(to.Y, to.X) * 180 / Math.PI - body.YawDeg, 360);
            return (0, [new FleetReturnV1("lidar", "obstacle", d - 1.4, bearing, 0, 2.8, 1, null)]);
        }, null, "lidar");
        Assert.NotEmpty(body.Escapes);
        var way = body.Escapes[0] - body.Position;
        double turns = Math.Abs(Math.IEEERemainder(Math.Atan2(way.Y, way.X) * 180 / Math.PI - 157, 360));
        Assert.True(turns < 75, $"turns {turns:F0} degrees to {body.Escapes[0]}");
    }

    /// <summary>The station gives little time to begin. The work alone took as long as that, so no aircraft could ever say yes.</summary>
    [Fact]
    public void Aircraft_with_enough_energy_offers_to_pass_words_on()
    {
        var body = new Body { Position = new(0, 0, 0), GearLoaded = true };
        var agent = Agent(body, "air", 0.02, Vec3.Zero);
        Run(agent, body, 20, _ => (0, null));
        body.NowS = Math.Round(body.NowS + 0.05, 2);
        FleetInboxV1 From(string from, string to, object payload, string id) => new("rf", FleetWire.Encode(FleetWire.Envelope(from, to, payload, Epoch.AddSeconds(body.NowS), id: id)), false);
        agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
        {
            Inbox = [From("y", "BROADCAST", new VehicleTrack("y", body.NowS, new(150, 0, 3), Vec3.Zero, 1, 0.5, 1, 1, "ground", "Deliver", []), "t1"),
                From("GROUND", "BROADCAST", new SupportCall("role-y", 1, "GROUND", "relay", 150, 0, 0, 60, 0.65, body.NowS + 4, body.NowS + 240) { With = new() { ["vehicle"] = "y" } }, "c1")],
            SensedAt = body.NowS
        });
        var said = agent.Drain();
        var offers = said.Outbox.Select(m => FleetWire.Decode(m.Text)?.Payload).OfType<SupportOffer>().ToList();
        Run(agent, body, 1, _ => (0, null));
        Assert.True(offers.Count == 1 && offers[0].Possible, offers.Count == 0 ? string.Join('\n', said.Log) : offers[0].Reason);
    }

    private static FleetReturnV1[] Depths(double bow, double stern) => [.. new[] { (0.0, bow), (90.0, 2.0), (180.0, stern), (-90.0, 2.0) }.Select(q => new FleetReturnV1("sounder", "bottom", q.Item2, q.Item1, -90, 0, 1, null))];

    /// <summary>
    /// The current sets the boat sideways on a steep bank while it lies almost along it. To leave straight away from the bank it would have to turn its bow into it: that is
    /// how a boat touched the ground after it had seen the shoal. The hull here is that of a boat of 320 kg with its own drags, and it knows nothing of the guess of the vehicle.
    /// </summary>
    [Theory]
    [InlineData(84, 0.4, 0.0)]
    [InlineData(64, 0.4, 0.0)]
    [InlineData(-96, 0.4, 0.0)]
    [InlineData(84, 0.4, 0.3)]
    [InlineData(64, 0.4, 0.3)]
    [InlineData(-96, 0.4, 0.3)]
    [InlineData(20, 0.4, 0.0)]
    [InlineData(160, 0.4, 0.2)]
    public void A_boat_that_is_set_on_a_bank_gets_away_without_touching_it(double yaw, double way, double current)
    {
        const double slope = 0.65, draft = 0.45;
        var hull = new PlanarHull(320, 480, 22, 32, 130, 320, 150, 200);
        var body = new Body { Position = new(-8, 0, 0), YawDeg = yaw, Velocity = new(way, 0, 0), DriftMps = new(current, 0, 0) };
        var agent = Agent(body, "surface_water", slope, new(-60, 0, 0), 2.47);
        var s = new PlanarState(-8, 0, yaw * Math.PI / 180, way, 0, 0);
        double Under(double bearing, double off) => -slope * (s.X + off * Math.Cos(s.Yaw + bearing * Math.PI / 180)) - draft;
        double least = 9, thrust = 0, moment = 0;
        bool clear = false;
        var log = Run(agent, body, 40, _ => (0, [.. new[] { (0.0, 2.1), (180.0, 2.1), (90.0, 1.3), (-90.0, 1.3) }.Select(q => new FleetReturnV1("sounder", "bottom", Math.Max(0.01, Under(q.Item1, q.Item2)), q.Item1, -90, 0, 1, null))]), _ =>
        {
            double push = 0, turn = 0;
            if (body.Backs.Count + body.Escapes.Count > 0 && body.HasLeg)
            {
                bool astern = body.Backs.Count > 0;
                var to = astern ? body.Backs[^1] : body.Escapes[^1];
                double off = Math.IEEERemainder(Math.Atan2(to.Y - s.Y, to.X - s.X) + (astern ? Math.PI : 0) - s.Yaw, 2 * Math.PI);
                push = Math.Max(0, Math.Cos(off)) * (astern ? -220 : 220);
                turn = Math.Clamp(400 * off - 500 * s.Rate, -190, 190);
                if (Math.Sqrt(Math.Pow(to.X - s.X, 2) + Math.Pow(to.Y - s.Y, 2)) < 3) body.HasLeg = false;
            }
            (thrust, moment) = (thrust + (push - thrust) * 0.15, moment + (turn - moment) * 0.15);
            var through = hull.Step(s with { Vx = s.Vx - body.DriftMps.X }, thrust, 0, moment, new(0, 0), 0.05);
            s = through with { X = through.X + 0.05 * body.DriftMps.X, Vx = through.Vx + body.DriftMps.X };
            // The way it had comes from a drive that it lets go only when it has seen the shoal.
            if (agent.PushesOff == 0) s = s with { Vx = way, Vy = 0, Rate = 0, Yaw = yaw * Math.PI / 180, Y = 0 };
            (body.Position, body.Velocity, body.YawDeg) = (new(s.X, s.Y, 0), new(s.Vx, s.Vy, 0), s.Yaw * 180 / Math.PI);
            foreach (var (b, off) in new[] { (0.0, 2.1), (180.0, 2.1), (32.0, 2.47), (-32.0, 2.47), (148.0, 2.47), (-148.0, 2.47) }) if (!clear) least = Math.Min(least, Under(b, off));
            // Away from the bank the test ends: nobody here holds the boat against the current afterwards.
            clear |= agent.PushesOff > 0 && Math.Min(Math.Min(Under(0, 2.1), Under(180, 2.1)), Math.Min(Under(90, 1.3), Under(-90, 1.3))) > 1.5;
        });
        Assert.True(clear && least > 0, $"least {least:F2} m, pushed off {agent.PushesOff} times, {body.Backs.Count} astern, {body.Escapes.Count} ahead: {string.Join('\n', log)}");
    }

    /// <summary>
    /// The way off a shoal once led straight at a trunk that the boat had seen itself. The planner refused that goal, the boat went round in front of it and touched the bank.
    /// The trunk drifts where the boat would go without it.
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.4)]
    public void A_boat_does_not_leave_a_shoal_for_a_place_that_something_else_has(double driftMps)
    {
        Vec3 Leaves(bool trunk)
        {
            var body = new Body { Position = new(-100, 0, 0) };
            var agent = Agent(body, "surface_water", 0.02, body.Position, 2.47);
            double shallow = 1.8;
            var free = Run(agent, body, 14, t =>
            {
                if (t > 12) shallow = 0.2;
                var at = new Vec3(-110, driftMps * (t - 13), 0) - body.Position;
                double range = Math.Sqrt(at.X * at.X + at.Y * at.Y) - 1.3;
                return (0, [.. Depths(shallow, 1.8), .. trunk ? new[] { new FleetReturnV1("sounder", "obstacle", range, Math.Atan2(at.Y, at.X) * 180 / Math.PI, 0, 2.6, 1, null) } : []]);
            });
            Assert.True(agent.PushesOff == 1, string.Join('\n', free));
            return body.Backs.Count > 0 ? body.Backs[^1] : body.Escapes[^1];
        }
        double Room(Vec3 to)
        {
            double least = 99;
            for (double s = 0; s <= 1; s += 0.05)
            {
                double x = -100 + (to.X + 100) * s, y = to.Y * s;
                least = Math.Min(least, Math.Sqrt(Math.Pow(x + 110, 2) + Math.Pow(y - driftMps * 10 * s, 2)) - 1.3 - 2.47);
            }
            return least;
        }
        Assert.True(Room(Leaves(false)) < 1, "without the trunk it would go there");
        Assert.True(Room(Leaves(true)) > 0.9, $"goes to {Leaves(true)}");
    }

    [Fact]
    public void Hull_with_too_little_water_goes_to_the_deeper_side_and_keeps_going()
    {
        var body = new Body { Position = new(-100, 0, 0) };
        var agent = Agent(body, "surface_water", 0.02, body.Position);
        Run(agent, body, 5, _ => (0, Depths(0.2, 1.8)));
        // The deeper side lies behind it: astern, not in a turn that would bring the hull still nearer to the bank.
        Assert.True(body.Backs[0].X < -105, $"went to {body.Backs[0].X:F0}");
        // One decision, not a new one with every measurement.
        Assert.Equal(1, agent.PushesOff);
        Assert.Single(body.Backs);
        Assert.Empty(body.Escapes);
    }

    [Fact]
    public void Hull_with_enough_water_does_not_leave()
    {
        var body = new Body { Position = new(-100, 0, 0) };
        var agent = Agent(body, "surface_water", 0.02, body.Position);
        Run(agent, body, 20, _ => (0, Depths(0.6, 1.8)));
        Assert.Equal(0, agent.PushesOff);
    }

    [Fact]
    public void Failing_battery_ends_the_work_while_there_is_still_enough_for_the_way_home_and_the_loss()
    {
        (double? LeftWh, string[] Log) Fly(double lossWhPerS)
        {
            var body = new Body { Position = new(150, 0, 60), RemainingWh = 200 };
            var agent = Agent(body, "air", 0, new(-150, 0, 0));
            double? at = null;
            string[] log = [];
            // It loses energy that no load has drawn.
            for (int s = 0; s < 120; s++)
            {
                log = [.. log, .. Run(agent, body, 1, _ => (0, null), _ => { body.RemainingWh -= (0.1 + lossWhPerS) * 0.05; body.DrawnWh += 0.1 * 0.05; })];
                if (at is null && log.Any(l => l.Contains("returns on its own", StringComparison.Ordinal))) at = body.RemainingWh;
            }
            return (at, log);
        }
        Assert.Null(Fly(0).LeftWh);
        var failing = Fly(0.9);
        // 300 m home take 50 s at cruise: 45 Wh are lost on the way, about 5 Wh are drawn, and 0.22 of 266 Wh stay untouched.
        Assert.True(failing.LeftWh is > 0.22 * 266 + 45 + 5, $"left at {failing.LeftWh:F0} Wh");
        Assert.Contains(failing.Log, l => l.Contains("the battery loses", StringComparison.Ordinal));
    }

    [Fact]
    public void Aircraft_with_an_empty_battery_flies_home_faster_than_it_cruises()
    {
        var body = new Body { Position = new(150, 0, 60), RemainingWh = 72 };
        var agent = Agent(body, "air", 0, new(-150, 0, 0));
        Run(agent, body, 120, _ => (0, null), _ => { body.RemainingWh -= 0.005; body.DrawnWh += 0.005; });
        var home = body.Legs.First(l => l.Name.Contains("Return", StringComparison.Ordinal));
        Assert.Equal(6 * FleetVehicleSettings.HurryShare, home.Speed!.Value, 6);
    }

    [Fact]
    public void Way_home_leads_over_the_mountain_and_not_at_the_height_of_the_pad()
    {
        // The ground is 30 m high below the aircraft and falls all the way to its pad.
        var body = new Body { Position = new(150, 0, 90), RemainingWh = 72 };
        var agent = Agent(body, "air", 0.2, new(-150, 0, -30));
        Run(agent, body, 60, _ => (0, null), _ => { body.RemainingWh -= 0.005; body.DrawnWh += 0.005; });
        Assert.True(body.Legs.First(l => l.Name.Contains("Return", StringComparison.Ordinal)).To.Z >= 60 - 1e-6);
    }

    [Fact]
    public void Wheels_that_spin_in_the_mud_back_out_and_then_rest_instead_of_emptying_the_battery()
    {
        var body = new Body { Position = new(-60, 0, 0), RemainingWh = 300 };
        var agent = Agent(body, "ground", 0.02, new(100, 0, 0));
        double before = 300;
        // It drives ten meters, then its wheels only turn: 1300 W, and it does not move in any direction any more.
        var log = Run(agent, body, 900, _ => (0, null), t =>
        {
            if (!body.HasLeg) return;
            if (body.Position.X < -50) { body.Position += new Vec3(0.05, 0, 0); body.DrawnWh += 0.0014; body.RemainingWh -= 0.0014; return; }
            body.DrawnWh += 1300 * 0.05 / 3600;
            body.RemainingWh -= 1300 * 0.05 / 3600;
        });
        Assert.True(agent.BoggedDown == 1 && body.Backs.Count > 0, string.Join('\n', log));
        Assert.True(body.Backs[0].X < -51, $"{body.Backs[0]}");
        // Spinning all the time would have taken 300 Wh.
        Assert.True(before - body.RemainingWh < 40, $"{before - body.RemainingWh:F0} Wh");
    }

    /// <summary>
    /// In normal weather, seed 21, the satellites became poor on a bridge. The vehicle knew its place to 2.6 m, its deck was 3.8 m wide to each side, and it went on at 2 m/s until it fell into the river.
    /// On a meadow the same uncertainty is no reason to stop.
    /// </summary>
    [Theory]
    [InlineData(true, 60, 2.6, true)]
    [InlineData(true, 60, 0.6, false)]
    [InlineData(false, 60, 2.6, false)]
    [InlineData(true, 200, 2.6, true)]
    public void Wheels_that_do_not_know_their_place_do_not_go_on_over_a_bridge(bool bridge, double poorS, double std, bool stands)
    {
        var body = new Body { Position = new(-60, 0, 5), RemainingWh = 400, PositionStdM = 0.6 };
        // The ground is flat and dry everywhere, the bridge lies along the way to its own place.
        var flat = new FleetDepthChartV1(-200, -200, 4, 101, [.. Enumerable.Repeat(5.0, 101 * 101)]);
        var agent = Agent(body, "ground", 0, new(150, 0, 5), 0.75, flat, bridge ? [new("b", "B", -20, 0, 100, 0, 5, 5) { HalfWidthM = 3.8 }] : []);
        double from = double.PositiveInfinity, moved = 0;
        bool Poor(double t) => t > from && t < from + poorS;
        var log = Run(agent, body, 200 + poorS, t => (0, []), t =>
        {
            if (body.Position.X > 0 && from > t) from = t; // In the middle of the bridge.
            body.PositionStdM = Poor(t) ? std : 0.6;
            if (!body.HasLeg) return;
            body.Position += new Vec3(0.08, 0, 0);
            if (Poor(t) && t > from + 2) moved += 0.08;
        }, "lidar").ToList();
        string all = string.Join('\n', log);
        Assert.True(stands == (moved == 0), $"{moved:F1} m, at {body.Position}\n{all}");
        Assert.True(stands == log.Exists(l => l.Contains("the edge is nearer", StringComparison.Ordinal)), $"{from} {body.NowS}\n{all}");
        Assert.True(stands == log.Exists(l => l.Contains("knows its place again", StringComparison.Ordinal)), $"{from} {body.NowS}\n{all}");
        Assert.True(body.HasLeg || body.Position.X > 100, all);
    }

    /// <summary>In torrents, seed 22, it spun its wheels forty times on one hillside: each time it closed three meters of it and tried again beside them.</summary>
    [Theory]
    [InlineData(0.02, false)]
    [InlineData(0.15, true)]
    public void Wheels_that_spin_on_a_slope_remember_how_steep_it_was(double perM, bool learns)
    {
        var body = new Body { Position = new(60, 0, 60 * perM), RemainingWh = 300 };
        var agent = Agent(body, "ground", perM, new(150, 0, 150 * perM));
        var log = Run(agent, body, 300, _ => (0, null), t =>
        {
            if (!body.HasLeg) return;
            if (body.LegName == "FleetBackOut") { body.Position -= new Vec3(0.02, 0, 0); return; }
            if (body.Position.X < 70) { body.Position += new Vec3(0.05, 0, 0); return; }
            body.DrawnWh += 1300 * 0.05 / 3600;
            body.RemainingWh -= 1300 * 0.05 / 3600;
        });
        Assert.True(agent.BoggedDown >= 1);
        Assert.Equal(learns ? 1 : 0, log.Count(l => l.Contains("do not hold on a slope of 15 %", StringComparison.Ordinal)));
    }

    /// <summary>
    /// In normal weather, seed 23, the vehicle backed four meters out of the mud with 0.8 m/s, was stopped because its time for a try was over, and began the next try, back to where it had been.
    /// It went to and fro like that for half an hour and never came home.
    /// </summary>
    [Theory]
    [InlineData(0.4)]
    [InlineData(0.25)]
    public void Wheels_that_have_come_out_of_the_mud_do_not_go_back_into_it(double backMps)
    {
        var body = new Body { Position = new(-60, 0, 0), RemainingWh = 300 };
        var agent = Agent(body, "ground", 0.02, new(100, 0, 0));
        double outAt = double.PositiveInfinity;
        var log = Run(agent, body, 120, _ => (0, null), t =>
        {
            if (!body.HasLeg || t > outAt) return;
            if (body.LegName == "FleetBackOut") { body.Position -= new Vec3(backMps * 0.05, 0, 0); return; }
            if (body.Backs.Count > 0) { outAt = t; return; }
            if (body.Position.X < -50) { body.Position += new Vec3(0.05, 0, 0); body.DrawnWh += 0.0014; body.RemainingWh -= 0.0014; return; }
            body.DrawnWh += 1300 * 0.05 / 3600;
            body.RemainingWh -= 1300 * 0.05 / 3600;
        }).ToList();
        string all = string.Join('\n', log);
        Assert.True(log.Exists(l => l.Contains("is out of the mud", StringComparison.Ordinal)), all);
        Assert.False(log.Exists(l => l.Contains("try 2", StringComparison.Ordinal)), all);
    }

    /// <summary>In storm, seed 16, the lidar failed and the vehicle went on at 2 m/s, through nine heaps of a landslide that it had not seen.</summary>
    [Theory]
    [InlineData(60, false)]
    [InlineData(200, true)]
    public void Wheels_without_their_range_sensor_stand_still_until_it_looks_again(double lostS, bool givesBack)
    {
        var body = new Body { Position = new(60, 0, 1.2), RemainingWh = 400 };
        var agent = Agent(body, "ground", 0.02, new(60, 0, 1.2));
        double lostAt = 30, moved = 0;
        bool Lost(double t) => t > lostAt && t < lostAt + lostS;
        void Drive(double t)
        {
            if (!body.HasLeg) return;
            body.Position += new Vec3(0.05, 0, 0);
            if (Lost(t) && t > lostAt + 3) moved += 0.05;
        }
        var log = Run(agent, body, 20, t => (0, Lost(t) ? null : []), Drive, "lidar").ToList();
        body.NowS = Math.Round(body.NowS + 0.05, 2);
        agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
        {
            Inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", 180, 0, 0, 3, 1, 0, 5000), "x", body.NowS + 900), Epoch, id: "s1")), false)], SensedAt = body.NowS, Swept = ["lidar"]
        });
        log.AddRange(Run(agent, body, lostS + 30, t => (0, Lost(t) ? null : []), Drive, "lidar"));
        string all = string.Join('\n', log);
        Assert.True(log.Exists(l => l.Contains("no range sensor", StringComparison.Ordinal)), all);
        Assert.Equal(0, moved);
        Assert.True(log.Exists(l => l.Contains("sees the road again", StringComparison.Ordinal)), all);
        Assert.True(body.HasLeg, all);
        Assert.Equal(givesBack, log.Exists(l => l.Contains("ulastir-1 ended", StringComparison.Ordinal) && l.Contains("SENSOR_LOST", StringComparison.Ordinal)));
    }

    /// <summary>With mixed faults, seed 24, the lidar of the boat failed and it sailed on at 1.9 m/s, onto a trunk that came down the river.</summary>
    [Theory]
    [InlineData(60, false)]
    [InlineData(200, true)]
    public void A_boat_without_its_range_sensor_keeps_its_place_until_it_looks_again(double lostS, bool givesBack)
    {
        var body = new Body { Position = new(-60, 0, 0), RemainingWh = 260 };
        var agent = Agent(body, "surface_water", 0.02, new(-60, 0, 0));
        double lostAt = 30;
        bool Lost(double t) => t > lostAt && t < lostAt + lostS;
        var log = Run(agent, body, 20, t => (0, Lost(t) ? null : []), null, "lidar").ToList();
        body.NowS = Math.Round(body.NowS + 0.05, 2);
        agent.Update(new((long)Math.Round(body.NowS * 20), 0, 0, new(0, 0, 0), 0)
        {
            Inbox = [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "x", new SupportAward(new("ulastir-1", 1, "GROUND", "deliver", -60, 120, 0, 3, 1, 0, 5000), "x", body.NowS + 900), Epoch, id: "s1")), false)], SensedAt = body.NowS
        });
        bool sailed = false;
        double astray = 0;
        log.AddRange(Run(agent, body, lostS + 30, t => (0, Lost(t) ? null : []), t =>
        {
            if (t < lostAt) sailed |= body.Legs.Count > 0;
            else if (t > lostAt + 3 && Lost(t)) astray += !body.HasLeg || body.LegName != "FleetBlind" ? 0.05 : 0;
        }, "lidar"));
        string all = string.Join('\n', log);
        Assert.True(sailed, all);
        Assert.True(astray < 0.3, $"{astray:F2} s\n{all}"); // The moment in which it gives the work back.
        Assert.True(log.Exists(l => l.Contains("sees the water again", StringComparison.Ordinal)), all);
        Assert.Equal(givesBack, log.Exists(l => l.Contains("ulastir-1 ended", StringComparison.Ordinal) && l.Contains("SENSOR_LOST", StringComparison.Ordinal)));
    }

    /// <summary>The world counted the contact and let the vehicle through.</summary>
    [Fact]
    public void What_stands_fast_lets_no_vehicle_through()
    {
        var s = ConfluenceScenario.Build(1, "normal");
        string rover = s.Vehicles.First(v => v.Id.Contains("arazi", StringComparison.Ordinal)).Id;
        var wall = s.Solids.First(o => o.AppearsWith is null && o.RadiusM > 2 && s.GroundZ(o.X - o.RadiusM - 8, o.Y) > 0.5);
        var w = new SharedMarineWorld(s, 1);
        double x = wall.X - wall.RadiusM - 6, v = 2, z = (wall.BottomZ + wall.TopZ) / 2, deepest = double.NegativeInfinity;
        const double mass = 60, radius = 0.8, step = 0.05;
        for (int i = 1; i < 400; i++)
        {
            var all = s.Vehicles.ToDictionary(q => q.Id, q => new VehicleTruth(new(q.X, q.Y, q.Z), Vec3.Zero, q.YawDeg, 1, q.HalfHeightM, q.Id.Contains("demirag", StringComparison.Ordinal)));
            all[rover] = new VehicleTruth(new(x, wall.Y, z), new(v, 0, 0), 0, radius, 0.4, false) { Wheels = true, MassKg = mass };
            w.Advance(i * step, all);
            double push = w.Surroundings(rover, []).ForceWorldN.X;
            // Its drives go on pushing with 100 N all the time, and nothing else takes its speed.
            v += (100 + push) / mass * step;
            x += v * step;
            deepest = Math.Max(deepest, x + radius - (wall.X - wall.RadiusM));
        }
        Assert.InRange(deepest, 0.01, 0.6);
        Assert.InRange(v, -0.3, 0.1);
        Assert.Contains(w.Contacts, c => c.VehicleId == rover && c.Kind == "Collision");
    }

    /// <summary>In normal, seed 2 of the mixed faults, the fourth try went straight ahead, down a bank of 0.4, and the vehicle ended in five metres of water.</summary>
    [Theory]
    [InlineData(180)]
    [InlineData(135)]
    [InlineData(90)]
    [InlineData(0)]
    public void Wheels_that_dig_themselves_out_do_not_go_toward_the_river(double yaw)
    {
        // The river lies to the west, and the ground rises by 0.2 to the east.
        var body = new Body { Position = new(5, 0, 1), RemainingWh = 300, YawDeg = yaw };
        var agent = Agent(body, "ground", 0.2, new(60, 0, 12));
        var log = Run(agent, body, 900, _ => (0, null), _ =>
        {
            if (!body.HasLeg) return;
            body.DrawnWh += 1300 * 0.05 / 3600;
            body.RemainingWh -= 1300 * 0.05 / 3600;
        });
        Assert.True(agent.BoggedDown == 1, string.Join('\n', log));
        var pulls = body.Legs.Where(l => l.Name == "FleetPullOut").ToArray();
        Assert.True(pulls.Length + body.Backs.Count > 1, string.Join('\n', log));
        Assert.All(pulls, l => Assert.True(l.To.X >= 4.4, $"to {l.To}"));
        Assert.All(body.Backs, q => Assert.True(q.X >= 2.5, $"back to {q}"));
    }

    [Theory]
    [InlineData(LandTravel.Field, 0.45, 0.25, true)]
    [InlineData(LandTravel.Field, 0.75, 0.25, false)]
    [InlineData(LandTravel.Meadow, 0.95, 0.05, true)]
    [InlineData(LandTravel.Asphalt, 0.95, 0.25, true)]
    public void Soaked_soil_closes_slopes_that_dry_soil_carries(byte cover, double soil, double slope, bool goes) => Assert.Equal(goes, double.IsFinite(LandTravel.SecondsPerMeter(cover, slope, soil)));

    [Fact]
    public void Aircraft_that_landed_beside_its_charger_hops_over_to_it()
    {
        var body = new Body { Position = new(-143, 0, 0), RemainingWh = 90, GearLoaded = true };
        var agent = Agent(body, "air", 0, new(-150, 0, 0));
        var log = Run(agent, body, 60, _ => (0, null));
        Assert.Contains(log, l => l.Contains("hops over", StringComparison.Ordinal));
    }

    /// <summary>A long hull touches with its bow while deep water lies below its middle.</summary>
    [Fact]
    public void Bow_on_a_bank_is_a_grounding_also_when_the_middle_floats()
    {
        var s = ConfluenceScenario.Build(1, "normal");
        string boat = s.Vehicles.First(v => v.Id.Contains("mavera", StringComparison.Ordinal)).Id;
        (double X, double Y, double Yaw)? found = null;
        const double half = 2.1, beam = 1.3, draft = 0.45;
        for (double y = -500; y < 500 && found is null; y += 3)
            for (double x = -500; x < 500 && found is null; x += 3)
                for (int k = 0; k < 8 && found is null; k++)
                {
                    double yaw = k * 45, c = Math.Cos(yaw * Math.PI / 180), q = Math.Sin(yaw * Math.PI / 180);
                    if (s.GroundZ(x, y) < -draft - 0.4 && s.GroundZ(x + half * c, y + half * q) > -draft + 0.1) found = (x, y, yaw);
                }
        Assert.NotNull(found);
        bool Grounds(double halfLength, double halfBeam)
        {
            var w = new SharedMarineWorld(s, 1);
            var all = s.Vehicles.ToDictionary(v => v.Id, v => new VehicleTruth(new(v.X, v.Y, v.Z), Vec3.Zero, v.YawDeg, 1, v.HalfHeightM, v.Id.Contains("demirag", StringComparison.Ordinal)));
            all[boat] = new VehicleTruth(new(found.Value.X, found.Value.Y, 0), Vec3.Zero, found.Value.Yaw, 1, draft, false) { HalfLengthM = halfLength, HalfBeamM = halfBeam };
            w.Advance(0.05, all);
            return w.Contacts.Any(c => c.VehicleId == boat && c.Kind == "Grounding");
        }
        Assert.True(Grounds(half, beam));
        Assert.False(Grounds(0, 0)); // The old rule looked below the middle only.
    }
}
