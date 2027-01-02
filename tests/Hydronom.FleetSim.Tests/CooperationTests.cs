using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.GroundStation.Operations;
using Hydronom.Runtime.Fleet;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public partial class CooperationTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // ---- Shared knowledge ----

    private static SharedObservation Seen(string id, string by, double at, double llr, double x = 0, string sensor = "aerial-camera", double std = 2) =>
        new(id, by, sensor, sensor, at, "map", new(x, 0, 0), std, llr, "test", at + 600, at * 40 % 360);

    [Fact]
    public void Passing_on_an_observation_does_not_make_it_more_certain()
    {
        var store = new ObservationStore("me");
        var track = store.Add(Seen("o1", "air", 1, 1.2), 2).Track!;
        double before = track.LogOdds;
        for (int i = 0; i < 5; i++) Assert.Equal("DUPLICATE", store.Add(Seen("o1", "air", 1, 1.2), 3 + i).Reason);
        Assert.Equal((before, 5), (track.LogOdds, store.DuplicateCount));
    }

    [Fact]
    public void One_kind_of_sensor_alone_cannot_become_certain()
    {
        var store = new ObservationStore("me");
        for (int i = 0; i < 40; i++) store.Add(Seen($"o{i}", "air", i * 5, 1.2), i * 5 + 1);
        Assert.Equal(ObservationStore.MaxBeliefPerSensor, store.Tracks.Single().LogOdds);
        store.Add(Seen("s1", "boat", 210, 1.0, sensor: "surface-camera"), 211);
        Assert.True(store.Tracks.Single().LogOdds > ObservationStore.MaxBeliefPerSensor);
    }

    [Fact]
    public void Old_foreign_and_broken_observations_are_refused_and_local_ones_are_counted_apart()
    {
        var store = new ObservationStore("me");
        Assert.Equal("EXPIRED", store.Add(Seen("a", "air", 0, 1), 700).Reason);
        Assert.Equal("FOREIGN_FRAME", store.Add(Seen("b", "air", 0, 1) with { CoordinateFrame = "other" }, 1).Reason);
        Assert.Equal("INVALID", store.Add(Seen("c", "air", 0, double.NaN), 1).Reason);
        Assert.Equal("INVALID", store.Add(Seen("d", "air", 50, 1), 1).Reason); // From the future.
        store.Add(Seen("e", "me", 0, 1), 1);
        store.Add(Seen("f", "air", 0, 1), 1);
        Assert.Equal((1, 1), (store.LocalCount, store.SharedCount));
    }

    [Fact]
    public void Empty_place_that_others_named_can_be_refuted()
    {
        var store = new ObservationStore("me");
        Assert.Equal("NOTHING_THERE", store.Add(Seen("a", "me", 1, -1, sensor: "sonar"), 1).Reason);
        store.Expect(new(0, 0, 0));
        for (int i = 0; i < 4; i++) store.Add(Seen($"n{i}", "me", 5 + i * 5, -0.8, sensor: "sonar"), 6 + i * 5);
        Assert.InRange(store.Tracks.Single().LogOdds, -3.3, -3.1);
        Assert.Equal(new Vec3(0, 0, 0), store.Tracks.Single().Position);
    }

    // ---- Keeping clear ----

    private static VehicleTrack Track(string id, Vec3 p, Vec3 v, int rank, double at = 0) => new(id, at, p, v, 0.7, 0.4, 0.3, rank, "surface", "x", []);

    [Fact]
    public void Exactly_one_of_two_vehicles_gives_way_and_both_agree()
    {
        var pairs = new[] { (0, 1), (1, 2), (0, 2), (2, 2) };
        foreach (var (r1, r2) in pairs)
        {
            var (a, b) = (Track("a", new(0, 0, 0), new(1, 0, 0), r1), Track("b", new(30, 1, 0), new(-1, 0, 0), r2));
            var (fromA, fromB) = (FleetSeparation.Check(a, b, 0, 5, 2), FleetSeparation.Check(b, a, 0, 5, 2));
            Assert.NotNull(fromA);
            Assert.NotNull(fromB);
            Assert.True(fromA.Value.GiveWay ^ fromB.Value.GiveWay);
            Assert.InRange(fromA.Value.InSeconds, 10, 16);
        }
    }

    [Fact]
    public void Ways_that_cross_at_other_times_are_no_conflict()
    {
        var a = Track("a", new(0, 0, 0), new(1, 0, 0), 2);
        Assert.Null(FleetSeparation.Check(a, Track("b", new(20, -60, 0), new(0, 1, 0), 2), 0, 5, 2));
        Assert.NotNull(FleetSeparation.Check(a, Track("b", new(20, -20, 0), new(0, 1, 0), 2), 0, 5, 2));
        Assert.Null(FleetSeparation.Check(a, Track("b", new(20, 0, -8), Vec3.Zero, 1), 0, 5, 2)); // Deep below.
        Assert.Null(FleetSeparation.Check(a, Track("b", new(20, 0, 0), Vec3.Zero, 2, at: -40), 0, 5, 2)); // Too old to say where it is.
    }

    // ---- The station, with vehicles that only exist as messages ----

    private sealed class Paper
    {
        public readonly CooperativeOperation Op;
        public readonly List<FleetCommand> Orders = [];
        public readonly Dictionary<string, (string Name, string Domain, string[] Can, Vec3 At, string Task, long Rev)> Fleet = new()
        {
            ["usv"] = ("Boat", "surface_water", ["surface-verification"], new(0, 0, 0), "", 0), ["uuv"] = ("Diver", "underwater", ["underwater-inspection"], new(5, 20, -3), "", 0),
            ["vtol"] = ("Bird", "air", ["aerial-survey"], new(0, -20, 0), "", 0)
        };
        public readonly HashSet<string> Silent = [], Homeward = [];
        public double Now;
        /// <summary>Energy that each vehicle reports. Without a value the station cannot plan a way and offers the nearest work.</summary>
        public double Wh = double.NaN;
        private int _n;

        public Paper(bool revisit = false, Func<double, double, double>? chart = null, bool ahead = false) => Op = new(new("op", ["usv", "uuv", "vtol"], 2700, 3100, [new("A", 100, 100, 80, 80)], 40, new(20, 20, 0), new(20, 40, -5), new(5, 20, 0), chart ?? ((_, _) => -20), revisit)
        { AuthorizeNext = ahead, Homes = new Dictionary<string, Vec3> { ["usv"] = new(0, 0, 0), ["uuv"] = new(5, 20, 0), ["vtol"] = new(0, -20, 0) } }, Epoch);

        public void Say(string from, object payload, string? id = null) =>
            Op.Receive(FleetWire.Decode(FleetWire.Encode(FleetWire.Envelope(from, "GROUND", payload, Epoch.AddSeconds(Now), id: id ?? $"{from}-{++_n}")))!, Now);

        public void Beat(string id)
        {
            var v = Fleet[id];
            string N(double x) => x.ToString(CultureInfo.InvariantCulture);
            Say(id, new VehicleFleetAgent(new NodeIdentity { NodeId = id, DisplayName = v.Name, NodeType = "Vehicle" }, "GROUND").CreateHeartbeat("Autonomous", "OK", 90, v.Task, Homeward.Contains(id) ? "ENERGY_RETURN" : "", capabilities: [.. v.Can.Select(c => new VehicleCapability { Name = c })],
                metadata: new Dictionary<string, string> { ["t"] = N(Now), ["x"] = N(v.At.X), ["y"] = N(v.At.Y), ["z"] = N(v.At.Z), ["domains"] = v.Domain, ["rev"] = N(v.Rev), ["cruise"] = "0.7", ["planWatts"] = "100", ["wh"] = N(Wh), ["reserveWh"] = "20" }));
        }

        /// <summary>Seconds go by. Whoever is not silent reports, and takes every order that <paramref name="accept"/> lets through.</summary>
        public void Run(double seconds, Func<string, string, bool>? accept = null)
        {
            for (double end = Now + seconds; Now < end;)
            {
                Now += 1;
                foreach (string id in Fleet.Keys.ToArray()) if (!Silent.Contains(id) && Now % 3 == 0) Beat(id);
                Op.Tick(Now);
                foreach (var e in Op.Drain().Messages)
                    if (e.Payload is FleetCommand c)
                    {
                        Orders.Add(c);
                        if (Silent.Contains(c.TargetNodeId) || c.CommandType != "AssignMission") continue;
                        bool ok = accept?.Invoke(c.TargetNodeId, c.Args["missionId"]) ?? true;
                        if (ok) Fleet[c.TargetNodeId] = Fleet[c.TargetNodeId] with { Task = c.Args["missionId"], Rev = long.Parse(c.Args["meta.revision"], CultureInfo.InvariantCulture) };
                        Say(c.TargetNodeId, new FleetCommandResult { ResultId = $"r{++_n}", CommandId = c.CommandId, SourceNodeId = c.TargetNodeId, TargetNodeId = "GROUND", Success = ok, FailureReason = ok ? "" : "ENERGY_10_NEEDS_20" });
                    }
            }
        }

        public void Finish(string vehicle, string verdict = "confirmed", double x = 100, double y = 100, long? revision = null, string? task = null)
        {
            string id = task ?? Fleet[vehicle].Task;
            Say(vehicle, new FleetTaskReport(id, revision ?? Fleet[vehicle].Rev, vehicle, Now, "done", 1, "OK", "Completed", new Dictionary<string, string> { ["verdict"] = verdict, ["x"] = $"{x}", ["y"] = $"{y}", ["std"] = "1", ["kind"] = "wreck" }));
            Fleet[vehicle] = Fleet[vehicle] with { Task = "", Rev = 0 };
        }

        public OperationTask Task(string prefix) => Op.Tasks.Last(t => t.Id.StartsWith(prefix, StringComparison.Ordinal));

        public void Mark(double x = 100, double y = 100)
        {
            for (int i = 0; i < 3; i++) Say("vtol", new SharedObservation($"look{Now}-{i}", "vtol", "aerial-camera", "aerial-camera", Now - 6 + i * 3, "map", new(x, y, 0), 2, 1.1, "test", Now + 900));
        }
    }

    [Fact]
    public void What_one_vehicle_finds_becomes_the_task_of_another()
    {
        var p = new Paper();
        p.Run(10);
        Assert.Equal("vtol", p.Task("survey:").Owner);
        Assert.DoesNotContain(p.Op.Tasks, t => t.Kind is "verify" or "inspect");
        p.Mark();
        p.Run(5);
        Assert.Equal("usv", p.Task("verify:").Owner);
        Assert.DoesNotContain(p.Op.Tasks, t => t.Kind == "inspect"); // Not before the surface has confirmed it.
        p.Finish("usv", x: 103);
        p.Run(5);
        var inspect = p.Task("inspect:");
        Assert.Equal(("uuv", 103.0), (inspect.Owner, inspect.Target.X)); // The better position of the boat, not that of the aircraft.
        Assert.Equal(0, p.Op.DuplicateOwnershipCount);
    }

    /// <summary>The survey as an aircraft reports it: how much was in view, what was not, and the marks that it holds.</summary>
    private static void Survey(Paper p, string coverage, string? gap = null, string marks = "")
    {
        var v = p.Fleet["vtol"];
        var result = new Dictionary<string, string> { ["coverage"] = coverage, ["marks"] = marks };
        if (gap is not null) result["gap"] = gap;
        p.Say("vtol", new FleetTaskReport(v.Task, v.Rev, "vtol", p.Now, "done", 1, "ALL_LEGS_DONE", "Completed", result));
        p.Fleet["vtol"] = v with { Task = "", Rev = 0 };
    }

    private static void GoHome(Paper p)
    {
        for (int i = 0; i < 60 && !p.Op.Finished; i++)
        {
            p.Run(5);
            foreach (var id in p.Fleet.Keys.ToArray()) if (p.Fleet[id].Task is { Length: > 0 } t && (t.StartsWith("re", StringComparison.Ordinal) || t.StartsWith("station", StringComparison.Ordinal))) p.Finish(id);
        }
        Assert.True(p.Op.Finished);
    }

    [Fact]
    public void Flash_beside_a_mark_does_not_move_it()
    {
        var p = new Paper();
        p.Run(10);
        p.Fleet["usv"] = p.Fleet["usv"] with { At = new(-900, 0, 0) };
        p.Mark();
        p.Op.Tick(p.Now += 1);
        Assert.Equal(new Vec3(100, 100, 0), p.Op.Candidates.Single().Position);
        // One look at a place 15 m beside it. It is a track of its own, and less than 16 m away.
        p.Say("vtol", new SharedObservation("flash", "vtol", "aerial-camera", "aerial-camera", p.Now - 1, "map", new(100, 85, 0), 2, 1.1, "test", p.Now + 900));
        p.Run(3, (_, task) => !task.StartsWith("verify", StringComparison.Ordinal));
        Assert.Equal(2, p.Op.Knowledge.Tracks.Count);
        Assert.Equal(new Vec3(100, 100, 0), p.Op.Candidates.Single().Position);
        Assert.Equal(100, p.Task("verify:").Target.Y);
    }

    [Fact]
    public void Mark_whose_messages_were_lost_comes_with_the_report_of_the_survey()
    {
        var p = new Paper();
        p.Run(10);
        Survey(p, "1", marks: "60,40,1.2,1.4,2;-50,0,1,0.4,1"); // The second one was seen once: a flash.
        p.Run(3);
        var c = Assert.Single(p.Op.Candidates);
        Assert.Equal((new Vec3(60, 40, 0), "vtol"), (c.Position, c.FirstSeenBy));
        Assert.Equal("usv", p.Task("verify:").Owner);
    }

    [Theory]
    [InlineData("60,40,1.2,-0.9,4", "17", true)] // In view look after look: a thing, whatever the light makes of it.
    [InlineData("60,40,1.2,-0.9,4", "3", false)]
    [InlineData("60,40,1.2,-0.9,4", null, false)] // From a vehicle that does not count.
    public void Mark_that_lasts_is_checked_although_its_picture_is_poor(string mark, string? hits, bool followed)
    {
        var p = new Paper();
        p.Run(10);
        var v = p.Fleet["vtol"];
        var result = new Dictionary<string, string> { ["coverage"] = "1", ["marks"] = mark };
        if (hits is not null) result["hits"] = hits;
        p.Say("vtol", new FleetTaskReport(v.Task, v.Rev, "vtol", p.Now, "done", 1, "ALL_LEGS_DONE", "Completed", result));
        p.Fleet["vtol"] = v with { Task = "", Rev = 0 };
        p.Run(3);
        Assert.Equal(followed ? 1 : 0, p.Op.Candidates.Count);
        if (followed) Assert.Equal("usv", p.Task("verify:").Owner);
    }

    [Fact]
    public void Area_seen_through_haze_is_flown_again_later_and_not_for_ever()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(2);
        void Hazy()
        {
            var v = p.Fleet["vtol"];
            p.Say("vtol", new FleetTaskReport(v.Task, v.Rev, "vtol", p.Now, "done", 1, "ALL_LEGS_DONE", "Completed", new Dictionary<string, string> { ["coverage"] = "0.4", ["gap"] = "90,110,40,60", ["limitedBy"] = "sight", ["marks"] = "" }));
            p.Fleet["vtol"] = v with { Task = "", Rev = 0 };
        }
        Hazy();
        p.Run(3);
        Assert.Equal("vtol", p.Task("survey:A/gap").Owner);
        Hazy();
        p.Run(3);
        var second = p.Task("survey:A/gap2");
        Assert.Equal(OperationTaskState.Waiting, second.State);
        Assert.InRange(second.NotBeforeS - p.Now, 170, 180);
    }

    [Theory]
    [InlineData("1", null, true)]
    [InlineData("0.7", "90,110,40,60", true)]
    [InlineData("0.7", "90,110,40,60", false)]
    public void Area_that_was_only_partly_in_view_is_flown_again_and_otherwise_the_operation_is_not_complete(string coverage, string? gap, bool second)
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(2);
        Survey(p, coverage, gap);
        p.Run(3);
        if (gap is not null)
        {
            var more = p.Task("survey:A/gap");
            Assert.Equal(("vtol", new Vec3(90, 110, 40), 40, 60), (more.Owner, more.Target, more.WidthM, more.HeightM));
            Survey(p, second ? "1" : "0.5", "90,110,20,20");
            p.Run(3);
            Assert.Single(p.Op.Tasks, t => t.Id.EndsWith("/gap", StringComparison.Ordinal)); // Once, not for ever.
        }
        p.Finish("usv", "refuted");
        GoHome(p);
        Assert.Equal(second ? "MissionCompleted" : "MissionPartiallyCompleted", p.Op.Outcome);
        Assert.Equal(!second, p.Op.Events.Last(e => e.Kind == "finished").Text.Contains("30 % of area A was never in view", StringComparison.Ordinal));
    }

    [Fact]
    public void Object_that_nobody_could_name_is_not_inspected()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(2);
        Survey(p, "1");
        p.Run(3);
        p.Finish("usv");
        for (int i = 0; i < 3; i++) // Two more looks, then the answer stays open.
        {
            p.Run(5);
            var v = p.Fleet["uuv"];
            Assert.StartsWith("inspect:", v.Task, StringComparison.Ordinal);
            p.Say("uuv", new FleetTaskReport(v.Task, v.Rev, "uuv", p.Now, "done", 1, "CONFIRMED", "Completed", new Dictionary<string, string> { ["verdict"] = "confirmed", ["x"] = "100", ["y"] = "100", ["std"] = "1" }));
            p.Fleet["uuv"] = v with { Task = "", Rev = 0 };
        }
        GoHome(p);
        Assert.Equal(("Unresolved", "MissionPartiallyCompleted"), (p.Op.Candidates.Single().Status, p.Op.Outcome));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Survey_reports_what_the_camera_saw_and_not_what_was_flown(bool blind)
    {
        var hull = new Hull { Position = new(-60, 0, 40) };
        var agent = new FleetVehicleAgent(hull, new("air", "Bird", "p", "Vtol", ["air"], ["aerial-survey"], 1.3, 0.25, 6, 1.5, 0, 4000, 0.2, true, true, ["rf"]),
            new("air", "Bird", "", "p", "run", "s", 1, new(-60, 0, 0), 0, 100, 6, 0.5, 0.25, ["rf"], new(-60, 0, 0), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));
        var order = new FleetCommand
        {
            CommandId = "s", SourceNodeId = "GROUND", TargetNodeId = "air", CommandType = "AssignMission", TimestampUtc = new DateTimeOffset(hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(60),
            Args = new Dictionary<string, string> { ["missionId"] = "survey:A", ["missionType"] = "survey", ["targetX"] = "0", ["targetY"] = "0", ["meta.z"] = "40", ["meta.width"] = "120", ["meta.height"] = "40",
                ["meta.domain"] = "air", ["meta.needs"] = "aerial-survey", ["meta.revision"] = "1" }
        };
        FleetTaskReport? end = null;
        for (int i = 0; i < 25 * 20 && end is null; i++)
        {
            hull.NowS += 0.05;
            hull.Position = new(Math.Min(60, -60 + i * 0.3), 0, 40);
            hull.KnowsPlace = !(blind && hull.Position.X is > -20 and < 40);
            if (i == 22 * 20) hull.Legs++;
            agent.Update(new(i, 0, 0, new(0, 0, 0), 0) { Swept = i % 10 == 0 ? ["aerial-camera"] : null, SensedAt = hull.NowS, Inbox = i == 1 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "air", order, hull.NowUtc)), false)] : null });
            end = agent.Drain().Outbox.Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<FleetTaskReport>().FirstOrDefault(r => r.State == "Ended");
        }
        Assert.Equal("Completed", end!.Outcome);
        double coverage = double.Parse(end.Result!["coverage"], CultureInfo.InvariantCulture);
        if (!blind) { Assert.InRange(coverage, 0.95, 1); return; }
        Assert.InRange(coverage, 0.3, 0.9);
        double[] gap = [.. end.Result["gap"].Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture))];
        Assert.InRange(gap[0], 0, 20); // Around the place where the satellites were gone.
    }

    [Fact]
    public void Refuted_mark_sends_nobody_down()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(5);
        p.Finish("usv", "refuted");
        p.Run(5);
        Assert.Equal("FalsePositive", p.Op.Candidates.Single().Status);
        Assert.DoesNotContain(p.Op.Tasks, t => t.Kind == "inspect");
    }

    [Fact]
    public void Mark_on_dry_land_is_no_sea_object_and_sends_nobody()
    {
        var p = new Paper(chart: (_, _) => 0.4);
        p.Run(10);
        p.Mark();
        p.Run(5);
        Assert.Equal("FalsePositive", p.Op.Candidates.Single().Status);
        Assert.DoesNotContain(p.Op.Tasks, t => t.Kind == "verify");
    }

    [Fact]
    public void Lost_diver_does_not_hand_its_work_to_a_boat()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(5);
        p.Finish("usv");
        p.Run(5);
        Assert.Equal("uuv", p.Task("inspect:").Owner);
        long first = p.Task("inspect:").Revision;
        p.Silent.Add("uuv");
        p.Run(120);
        Assert.Contains(p.Op.Events, e => e.Kind == "lost" && e.Subject == "uuv");
        var t = p.Task("inspect:");
        Assert.True(t.State == OperationTaskState.Ready && t.Owner is null && t.Revision > first);
        Assert.DoesNotContain(p.Orders, o => o.TargetNodeId == "usv" && o.Args.GetValueOrDefault("missionId") == t.Id);
    }

    [Fact]
    public void Diver_that_comes_back_at_its_work_keeps_it()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(5);
        p.Finish("usv");
        p.Run(5);
        p.Silent.Add("uuv");
        p.Run(120);
        p.Silent.Remove("uuv");
        p.Run(6);
        Assert.Contains(p.Op.Events, e => e.Kind == "resumed");
        Assert.Equal((OperationTaskState.Active, "uuv"), (p.Task("inspect:").State, p.Task("inspect:").Owner));
        Assert.DoesNotContain(p.Orders, o => o.CommandType == "CancelMission" && o.TargetNodeId == "uuv");
    }

    [Fact]
    public void Report_for_a_task_that_belongs_to_another_owner_counts_for_nothing()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(5);
        string verify = p.Task("verify:").Id;
        p.Say("vtol", new FleetTaskReport(verify, 1, "vtol", p.Now, "done", 1, "OK", "Completed", new Dictionary<string, string> { ["verdict"] = "refuted" }));
        Assert.Equal(OperationTaskState.Active, p.Task("verify:").State);
        p.Finish("usv", revision: 99, task: verify);
        Assert.Equal(OperationTaskState.Active, p.Task("verify:").State);
    }

    [Fact]
    public void Refusal_for_energy_is_final_and_the_operation_does_not_call_it_complete()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(5);
        p.Finish("usv");
        p.Run(30, (v, task) => !task.StartsWith("inspect:", StringComparison.Ordinal));
        Assert.Equal(1, p.Op.Refusals);
        p.Finish("vtol");
        for (int i = 0; i < 40 && !p.Op.Finished; i++)
        {
            p.Run(5, (v, task) => !task.StartsWith("inspect:", StringComparison.Ordinal));
            foreach (var id in p.Fleet.Keys.ToArray()) if (p.Fleet[id].Task.Contains(':') && !p.Fleet[id].Task.StartsWith("inspect", StringComparison.Ordinal)) p.Finish(id);
        }
        Assert.True(p.Op.Finished);
        Assert.Equal("MissionPartiallyCompleted", p.Op.Outcome);
        Assert.Equal(1, p.Op.Refusals);
    }

    [Fact]
    public void Vehicle_that_turned_back_for_energy_gets_only_its_way_home()
    {
        var p = new Paper();
        p.Homeward.Add("vtol");
        p.Run(3000);
        Assert.Null(p.Task("survey:").Owner);
        p.Run(200); // The recall.
        Assert.Equal("vtol", p.Task("return:vtol").Owner);
    }

    [Fact]
    public void Time_that_passes_completes_nothing()
    {
        var p = new Paper();
        p.Run(3300);
        Assert.DoesNotContain(p.Op.Tasks, t => t.Kind == "survey" && t.State == OperationTaskState.Completed);
        Assert.NotEqual("MissionCompleted", p.Op.Outcome);
        Assert.Contains(p.Op.Events, e => e.Kind == "recall");
    }

    // ---- The next task ahead ----

    /// <summary>Two marks, both confirmed. The diver works at the first one under water.</summary>
    private static Paper TwoInspections(bool ahead)
    {
        var p = new Paper(ahead: ahead);
        p.Run(10);
        p.Mark();
        p.Run(2);
        p.Finish("usv");
        p.Run(3);
        p.Fleet["uuv"] = p.Fleet["uuv"] with { At = new(100, 90, -9) };
        p.Mark(160, 100);
        p.Run(2);
        p.Finish("usv", x: 160);
        p.Run(4);
        return p;
    }

    [Fact]
    public void Next_inspection_is_reserved_only_when_asked_for_and_stays_reserved_while_the_link_is_dead()
    {
        Assert.DoesNotContain(TwoInspections(false).Orders, o => o.CommandType == "AuthorizeNext"); // Off by default.
        var p = TwoInspections(true);
        var order = Assert.Single(p.Orders, o => o.CommandType == "AuthorizeNext");
        Assert.Equal(("uuv", "inspect:M2", "inspect:M1"), (order.TargetNodeId, order.Args["missionId"], order.Args["after"]));
        var next = p.Task("inspect:M2");
        p.Say("uuv", new FleetCommandResult { ResultId = "a", CommandId = order.CommandId, SourceNodeId = "uuv", TargetNodeId = "GROUND", Success = true });
        p.Run(2);
        Assert.Equal((OperationTaskState.Authorized, "uuv"), (next.State, next.Owner));
        long revision = next.Revision;
        p.Silent.Add("uuv");
        p.Run(300);
        // The present task is free again after the silence, the reserved one is not: the diver may be at it.
        Assert.Null(p.Task("inspect:M1").Owner);
        Assert.Equal((OperationTaskState.Authorized, "uuv", revision), (next.State, next.Owner, next.Revision));
        // It comes back at the second task and has done the first.
        p.Fleet["uuv"] = p.Fleet["uuv"] with { Task = "inspect:M2", Rev = revision };
        p.Silent.Remove("uuv");
        p.Finish("uuv", task: "inspect:M1", revision: p.Task("inspect:M1").Revision - 1);
        p.Fleet["uuv"] = p.Fleet["uuv"] with { Task = "inspect:M2", Rev = revision };
        p.Run(6);
        Assert.Equal((OperationTaskState.Active, OperationTaskState.Completed), (next.State, p.Task("inspect:M1").State));
        Assert.Contains(p.Op.Events, e => e.Kind == "began-by-itself");
        Assert.Equal(0, p.Op.DuplicateOwnershipCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Station_that_hears_of_the_next_task_first_waits_for_the_result_of_the_one_before(bool arrives)
    {
        var p = TwoInspections(true);
        var (first, next) = (p.Task("inspect:M1"), p.Task("inspect:M2"));
        p.Fleet["uuv"] = p.Fleet["uuv"] with { Task = "inspect:M2", Rev = next.Revision };
        p.Run(20);
        Assert.Equal((OperationTaskState.Reporting, OperationTaskState.Active), (first.State, next.State));
        long revision = first.Revision;
        Assert.Equal(0, p.Op.DuplicateOwnershipCount);
        Assert.DoesNotContain(p.Orders, o => o.CommandType == "CancelMission");
        if (arrives) p.Finish("uuv", task: "inspect:M1", revision: first.Revision);
        p.Fleet["uuv"] = p.Fleet["uuv"] with { Task = "inspect:M2", Rev = next.Revision };
        p.Run(arrives ? 3 : 300);
        // Without a result the inspection is due again, under a new revision, and here it is reserved at once.
        Assert.Equal(arrives ? (OperationTaskState.Completed, revision) : (OperationTaskState.Authorized, revision + 1), (first.State, first.Revision));
        Assert.Equal(0, p.Op.DuplicateOwnershipCount);
    }

    [Theory]
    [InlineData(0, 4, true)]   // The chart and the sonar are 4 m apart: that is the error of the own position.
    [InlineData(0, 0.3, true)]
    [InlineData(5, 4, false)]  // A body of another size is not that rock.
    public void Diver_finds_its_place_by_a_charted_rock_and_keeps_the_rock_where_it_sees_it(double wider, double error, bool fix)
    {
        var chart = new FleetChartObjectV1("rock", "rock", 20, 0, 4, -30, 2);
        var hull = new Hull { Position = new(0, 0, -5), Std = 2 };
        var agent = new FleetVehicleAgent(hull, new Diver().Agent.Ability,
            new("uuv", "Diver", "", "p", "run", "s", 1, new(0, 0, -5), 0, 100, 0.7, 0.5, 0.15, ["rf", "acoustic"], new(0, 0, 0), [chart], 500, "Shadow", "Fixed", "", 1, "GROUND"));
        for (int i = 0; i < 30; i++)
        {
            hull.NowS += 0.5;
            agent.Update(new(i, 0, 0, new(0, 0, 0), -30) { Returns = [new("sonar", "obstacle", 20 - 4 - wider / 2 - error, 0, 0, 8 + wider, 0, null)], Swept = ["sonar"], SensedAt = hull.NowS });
            agent.Drain();
        }
        Assert.Equal(fix, hull.Fixes.Count > 0);
        Assert.All(hull.Fixes, f => Assert.Equal((error, 0d, "chart:rock"), (Math.Round(f.X, 3), Math.Round(f.Y, 3), f.SourceId)));
        Assert.True(hull.Fixes.Count <= 2); // Not every ping: they have most of their error in common.
        Assert.Equal(error > 1 || wider > 0, hull.OnMap.Any(o => o.Contains("-echo-")));
    }

    [Fact]
    public void Diver_that_got_an_order_on_its_way_up_is_free_for_authorities_again_and_comes_up_at_the_next_silence()
    {
        var d = new Diver();
        d.Run(1, d.Order("AssignMission", "inspect:M1", 1, 60));
        d.Run(160);
        Assert.Equal("local:surface-reconnect", d.Agent.TaskId);
        d.Run(1, d.Order("AssignMission", "inspect:M1", 2, 60)); // Still under water.
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 1, 90, "inspect:M1"));
        d.Work("inspect:M1");
        d.Run(1);
        Assert.Equal("inspect:M2", d.Agent.TaskId);
        d.Work("inspect:M2");
        d.Run(200);
        Assert.Equal(2, d.Log.Count(l => l.Contains("comes up to reconnect", StringComparison.Ordinal)));
    }

    [Fact]
    public void Authority_that_comes_just_after_the_end_of_the_task_before_begins_at_once()
    {
        var d = new Diver();
        d.Run(1, d.Order("AssignMission", "inspect:M1", 1, 60));
        d.Run(1, d.Order("AuthorizeNext", "inspect:M3", 1, 90, "inspect:M9"));
        Assert.Equal("NOT_AT_THAT_TASK", d.Answers[^1].FailureReason);
        d.Work("inspect:M1");
        d.Run(1);
        Assert.Null(d.Agent.TaskId);
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 1, 90, "inspect:M1"));
        Assert.True(d.Answers[^1].Success, d.Answers[^1].FailureReason);
        Assert.Equal("inspect:M2", d.Agent.TaskId);
    }

    [Fact]
    public void Station_knows_that_the_task_before_is_over_when_the_vehicle_does_not_begin_the_next()
    {
        var p = TwoInspections(true);
        var (first, next) = (p.Task("inspect:M1"), p.Task("inspect:M2"));
        p.Say("uuv", new FleetTaskReport("inspect:M2", next.Revision, "uuv", p.Now, "Ended", 0, "POSITION_UNCERTAIN", "Failed", null));
        Assert.Equal(OperationTaskState.Reporting, first.State);
        Assert.NotEqual(OperationTaskState.Authorized, next.State);
    }

    [Fact]
    public void Repeated_result_counts_once_and_a_reservation_without_an_answer_stays()
    {
        var p = TwoInspections(true);
        var (first, next) = (p.Task("inspect:M1"), p.Task("inspect:M2"));
        long revision = first.Revision;
        var half = new FleetTaskReport("inspect:M1", revision, "uuv", p.Now, "Ended", 1, "CONFIRMED", "Completed", new Dictionary<string, string> { ["verdict"] = "confirmed", ["x"] = "100", ["y"] = "100", ["std"] = "1" }); // Without a kind.
        p.Say("uuv", half);
        p.Say("uuv", half);
        p.Say("uuv", half);
        Assert.Equal((revision + 1, 1), (first.Revision, first.Attempts)); // One answer without a kind, not three.
        // Nobody answered the reservation for a while. It is still the diver's, because it may have it.
        var p2 = TwoInspections(true);
        next = p2.Task("inspect:M2");
        revision = next.Revision;
        p2.Run(400);
        Assert.Equal((OperationTaskState.Authorized, "uuv", revision), (next.State, next.Owner, next.Revision));
    }

    [Fact]
    public void Station_notices_that_a_result_is_missing_when_the_owner_no_longer_names_the_task()
    {
        var p = new Paper();
        p.Run(10);
        var survey = p.Op.Tasks.Single(t => t.Kind == "survey" && t.State == OperationTaskState.Active);
        string owner = survey.Owner!;
        p.Fleet[owner] = p.Fleet[owner] with { Task = "", Rev = 0 };
        p.Run(40);
        Assert.Equal(OperationTaskState.Active, survey.State);
        p.Run(20);
        Assert.Equal(OperationTaskState.Reporting, survey.State);
        p.Run(310);
        Assert.Contains(p.Op.Events, e => e.Kind == "result-missing" && e.Subject == survey.Id);
        Assert.Equal(2, survey.Revision);
    }

    [Fact]
    public void Vehicle_goes_on_when_its_own_task_comes_again_under_a_new_number_and_remembers_what_it_recognised()
    {
        var d = new Diver();
        d.Run(1, d.Order("AssignMission", "inspect:M1", 1, 60));
        d.Hull.Legs = 3;
        int legs = d.Hull.Goals.Count;
        d.Run(1, d.Order("AssignMission", "inspect:M1", 2, 60));
        Assert.Equal(("inspect:M1", 2L), (d.Agent.TaskId!, d.Agent.TaskRevision));
        Assert.DoesNotContain(d.Reports, r => r.State == "Ended");
        Assert.True(d.Answers[^1].Success);
        // Recognised once near the place, then asked again.
        d.Hull.Position = new(57, 0, -10);
        for (int i = 0; i < 40; i++)
        {
            d.Hull.NowS += 0.5;
            d.Agent.Update(new(i, 0, 0, new(0, 0, 0), -12) { Returns = [new("underwater-camera", "object", 3, 0, -20, 1, 1.5, "drum")], Swept = ["underwater-camera"], SensedAt = d.Hull.NowS });
            d.Agent.Drain();
        }
        d.Work("inspect:M1");
        d.Run(1);
        d.Reports.Clear();
        d.Run(1, d.Order("AssignMission", "inspect:M1", 3, 60));
        d.Work("inspect:M1");
        d.Run(1);
        Assert.Contains(d.Reports, r => r.Revision == 3 && r.Outcome == "Completed" && r.Result!.GetValueOrDefault("kind") == "drum");
    }

    [Fact]
    public void Authority_that_ran_out_is_free_again_under_a_new_revision()
    {
        var p = TwoInspections(true);
        var next = p.Task("inspect:M2");
        long revision = next.Revision;
        p.Silent.Add("uuv");
        p.Say("uuv", new FleetCommandResult { ResultId = "a", CommandId = p.Orders.Single(o => o.CommandType == "AuthorizeNext").CommandId, SourceNodeId = "uuv", TargetNodeId = "GROUND", Success = true });
        p.Run(880);
        Assert.Equal(OperationTaskState.Authorized, next.State);
        p.Run(120);
        Assert.Equal((OperationTaskState.Ready, null, revision + 1), (next.State, next.Owner, next.Revision));
        Assert.Contains(p.Op.Events, e => e.Kind == "authority-ended");
    }

    private sealed class Diver
    {
        public readonly Hull Hull = new() { Position = new(50, 0, -8), RemainingWh = 100 };
        public readonly FleetVehicleAgent Agent;
        public readonly List<FleetTaskReport> Reports = [];
        public readonly List<string> Log = [];
        public readonly List<FleetCommandResult> Answers = [];
        private int _n;
        public Diver() => Agent = new(Hull, new("uuv", "Diver", "p", "Rov", ["underwater"], ["underwater-inspection"], 0.3, 0.15, 0.7, 0.2, 30, 9000, 0.2, false, true, ["rf", "acoustic"]),
            new("uuv", "Diver", "", "p", "run", "s", 1, new(0, 0, -8), 0, 100, 0.7, 0.5, 0.15, ["rf", "acoustic"], new(0, 0, 0), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));

        public void Run(double seconds, object? message = null, string from = "GROUND", string? id = null)
        {
            for (int i = 0; i < seconds * 20; i++)
            {
                Hull.NowS += 0.05;
                Agent.Update(new(i, 0, 0, new(0, 0, 0), -20) { Inbox = i == 0 && message is not null ? [new("acoustic", FleetWire.Encode(FleetWire.Envelope(from, "uuv", message, Hull.NowUtc, id: id ?? $"m{++_n}")), false)] : null });
                var (outbox, log) = Agent.Drain();
                Log.AddRange(log);
                foreach (var body in outbox.Select(o => FleetWire.Decode(o.Text)?.Payload)) { if (body is FleetTaskReport r) Reports.Add(r); else if (body is FleetCommandResult a) Answers.Add(a); }
            }
        }

        public FleetCommand Order(string type, string task, long revision, double x, string? after = null, double until = 900, string? id = null)
        {
            var args = new Dictionary<string, string> { ["missionId"] = task, ["missionType"] = "inspect", ["targetX"] = $"{x}", ["targetY"] = "0", ["meta.z"] = "-10", ["meta.domain"] = "underwater", ["meta.needs"] = "underwater-inspection",
                ["meta.workSeconds"] = "240", ["meta.revision"] = $"{revision}" };
            if (after is not null) (args["after"], args["untilS"], args["maxStdM"]) = (after, $"{until}", "6");
            return new() { CommandId = id ?? $"{type}-{task}-{revision}", SourceNodeId = "GROUND", TargetNodeId = "uuv", CommandType = type, TimestampUtc = new DateTimeOffset(Hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(240), Args = args };
        }

        /// <summary>The legs of the present task are flown through at once; nothing is there to be seen.</summary>
        public void Work(string task) { for (int i = 0; i < 40 && Agent.TaskId == task; i++) { Hull.Legs++; Run(0.4); } }
    }

    private static Diver AtFirst(double until = 900)
    {
        var d = new Diver();
        d.Run(1, d.Order("AssignMission", "inspect:M1", 1, 60));
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 4, 90, "inspect:M1", until));
        Assert.True(d.Answers[^1].Success, d.Answers[^1].FailureReason);
        Assert.Equal("inspect:M1", d.Agent.TaskId);
        return d;
    }

    [Fact]
    public void Diver_goes_on_with_the_authorized_task_through_a_long_silence_and_repeats_both_results_until_they_arrive()
    {
        var d = AtFirst();
        d.Run(200); // Nobody is heard. Without an authority it would have come up after 150 s.
        Assert.Equal("inspect:M1", d.Agent.TaskId);
        d.Work("inspect:M1");
        d.Run(1);
        Assert.Equal(("inspect:M2", 4L), (d.Agent.TaskId!, d.Agent.TaskRevision));
        d.Work("inspect:M2");
        d.Run(1);
        Assert.Equal("local:surface-reconnect", d.Agent.TaskId); // Nothing is left to do under the authority, so it looks for contact.
        d.Reports.Clear();
        d.Run(70);
        Assert.Equal(["inspect:M1", "inspect:M2"], d.Reports.Where(r => r.State == "Ended").Select(r => r.TaskId).Distinct().Order());
        d.Run(1, new TaskReceipt("inspect:M1", 1));
        d.Run(1, new TaskReceipt("inspect:M2", 4));
        d.Run(100);
        d.Reports.Clear();
        d.Run(70);
        Assert.DoesNotContain(d.Reports, r => r.State == "Ended" && r.TaskId == "inspect:M1");
    }

    [Fact]
    public void Old_and_doubled_authorities_open_no_second_task()
    {
        var d = AtFirst();
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 4, 90, "inspect:M1")); // Resent under the same command.
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 3, 90, "inspect:M1", id: "older"));
        Assert.Equal("STALE_REVISION", d.Answers[^1].FailureReason);
        d.Work("inspect:M1");
        d.Run(1);
        d.Work("inspect:M2");
        d.Run(1);
        int begun = d.Log.Count(l => l.StartsWith("begins inspect:M2", StringComparison.Ordinal));
        d.Run(1, d.Order("AssignMission", "inspect:M5", 1, 60));
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 4, 90, "inspect:M5", id: "late"));
        Assert.Equal("STALE_REVISION", d.Answers[^1].FailureReason); // It is done already.
        d.Work("inspect:M5");
        d.Run(2);
        Assert.Equal((1, 1, null), (begun, d.Log.Count(l => l.StartsWith("begins inspect:M2", StringComparison.Ordinal)), d.Agent.TaskId));
    }

    [Theory]
    [InlineData("expired", "AUTHORITY_EXPIRED")]
    [InlineData("uncertain", "POSITION_UNCERTAIN")]
    [InlineData("energy", "ENERGY_")]
    [InlineData("withdrawn", null)]
    public void Diver_does_not_begin_when_a_condition_of_the_authority_no_longer_holds(string what, string? reason)
    {
        var d = AtFirst(until: what == "expired" ? 60 : 900);
        if (what == "expired") d.Run(80);
        if (what == "uncertain") d.Hull.Std = 9;
        if (what == "energy") d.Hull.RemainingWh = 27;
        if (what == "withdrawn") d.Run(1, d.Order("CancelMission", "inspect:M2", 4, 0));
        d.Work("inspect:M1");
        d.Run(1);
        Assert.NotEqual("inspect:M2", d.Agent.TaskId);
        Assert.DoesNotContain(d.Log, l => l.StartsWith("begins", StringComparison.Ordinal));
        // The station hears why, so that the task does not stay reserved for nobody.
        if (reason is not null) Assert.Contains(d.Reports, r => r.TaskId == "inspect:M2" && r.Outcome == "Failed" && r.Reason.StartsWith(reason, StringComparison.Ordinal));
        else Assert.DoesNotContain(d.Reports, r => r.TaskId == "inspect:M2");
    }

    [Fact]
    public void Only_the_coordinator_can_authorize_and_the_silence_rule_returns_with_the_end_of_the_authority()
    {
        var d = new Diver();
        d.Run(1, d.Order("AssignMission", "inspect:M1", 1, 60));
        d.Run(1, d.Order("AuthorizeNext", "inspect:M2", 1, 90, "inspect:M1") with { SourceNodeId = "usv" }, from: "usv");
        Assert.Equal("NOT_THE_COORDINATOR", d.Answers[^1].FailureReason);
        d.Run(160);
        Assert.Contains(d.Log, l => l.Contains("comes up to reconnect", StringComparison.Ordinal));
        var e = AtFirst(until: 200);
        e.Run(190);
        Assert.DoesNotContain(e.Log, l => l.Contains("comes up", StringComparison.Ordinal));
        e.Run(20);
        Assert.Contains(e.Log, l => l.Contains("comes up to reconnect", StringComparison.Ordinal));
    }

    // ---- The vehicle's own judgement ----

    private sealed class Hull : IFleetVehicleBody
    {
        public double NowS { get; set; } = 1;
        public DateTime NowUtc => Epoch.AddSeconds(NowS);
        public bool HasEstimate => true;
        public bool KnowsPlace { get; set; } = true;
        public Vec3 Position { get; set; } = new(0, 0, 0);
        public Vec3 Velocity { get; set; }
        public double Heading;
        public double YawDeg => Heading;
        public double Std = 0.4;
        public double PositionStdM => Std;
        public double? HeightOverGroundM => 15;
        public double RemainingWh { get; set; } = 100;
        public double DrawnWh { get; set; }
        public double InitialWh => 100;
        public int Legs;
        public int CompletedLegs => Legs;
        public bool HasLeg => Goals.Count > 0;
        public string? LegName => Goals.Count > 0 ? Goals[^1].Name : null;
        public double? SpeedLimitMps { get; set; }
        public bool Repositions { get; set; }
        public IReadOnlyList<Vec3> RemainingRoute { get; set; } = [];
        public List<(string Name, Vec3 To)> Goals = [];
        public IReadOnlyList<Vec3> Route = [];
        public void Go(string name, IReadOnlyList<Vec3> route, double toleranceM, double? maxSpeedMps, bool loop) { Goals.Add((name, route[0])); Route = route; }
        public void Escape(Vec3 to, double speedMps) => Goals.Add(("FleetEvade", to));
        public void Vertical(string name, double z) => Goals.Add((name, new(0, 0, z)));
        public void Descend(string name, Vec3 to) { Goals.Add((name, to)); Cleared = false; }
        public void Hold(string name, Vec3 at) => Goals.Add((name, at));
        public bool Cleared;
        public void Clear() => Cleared = true;
        public void SetObstacle(string id, string kind, double x, double y, double radiusM, bool active) { }
        public HashSet<string> OnMap = [];
        public void SeeObstacle(string id, Vec3 position, double radiusM, double uncertaintyM, Vec3 velocity, double lifeS, bool own) { OnMap.Add(id); (Until[id], Doubt[id], Where[id]) = (NowS + lifeS, uncertaintyM, position); }
        public readonly Dictionary<string, double> Until = [], Doubt = [];
        public readonly Dictionary<string, Vec3> Where = [];
        public void FreeObstacle(string id) => OnMap.Remove(id);
        public List<ExternalPositionFix> Fixes = [];
        public PositionFixResult Fix(ExternalPositionFix fix) { Fixes.Add(fix); return new(true, 0, 1, 1, "OK"); }
    }

    private static FleetInboxV1 Acoustic(string from, string to, object payload, string id) =>
        new("acoustic", FleetWire.Encode(FleetWire.Envelope(from, to, payload, Epoch, id: id)), false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diver_requests_missing_surface_track_and_accepts_only_a_timely_answer(bool delay)
    {
        var boat = new Boat();
        var hull = new Hull { Position = new(100, 0, -5) };
        var diver = new FleetVehicleAgent(hull, boat.Agent.Ability with
        {
            VehicleId = "sub", ControlsHeight = true, MaxDepthM = 20
        }, new("sub", "Sub", "", "p", "run", "s", 1, new(100, 0, -5), 0, 100, 1.5, 0.5, 0.3,
            ["acoustic"], new(100, 0, -5), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));
        var surface = Track("usv", Vec3.Zero, Vec3.Zero, 2, 1);
        diver.Update(new(1, 0, 0, new(0, 0, 0), -20) { Inbox = [Acoustic("usv", "sub", surface, "first")] });
        Assert.DoesNotContain(diver.Drain().Outbox, o => FleetWire.Decode(o.Text)?.Payload is TrackQuery);
        hull.NowS = 18;
        diver.Update(new(2, 0, 0, new(0, 0, 0), -20));
        var ask = Assert.Single(diver.Drain().Outbox, o => FleetWire.Decode(o.Text)?.Payload is TrackQuery);
        var request = new FleetInboxV1("acoustic", ask.Text, false);
        boat.Hull.NowS = 19;
        var underwater = Track("sub", hull.Position, Vec3.Zero, 1, 18) with { Medium = "water" };
        boat.Agent.Update(new(3, 0, 0, new(0, 0, 0), -20)
        {
            Inbox = [Acoustic("sub", "usv", underwater, "sub-track"), request, request]
        });
        var sent = Assert.Single(boat.Agent.Drain().Outbox, o => FleetWire.Decode(o.Text)?.Payload is TrackAnswer);
        var answer = Assert.IsType<TrackAnswer>(FleetWire.Decode(sent.Text)!.Payload);
        hull.NowS = 20;
        diver.Update(new(4, 0, 0, new(0, 0, 0), -20) { Inbox = [
            Acoustic("other", "sub", answer, "wrong-source"),
            Acoustic("usv", "sub", answer with { Sequence = 99 }, "wrong-id")] });
        Assert.Equal(1d, diver.Peers.Single(p => p.Id == "usv").HeardS);
        hull.NowS = delay ? 27 : 21;
        diver.Update(new(5, 0, 0, new(0, 0, 0), -20) { Inbox = [new("acoustic", sent.Text, false)] });
        Assert.Equal(delay ? 1d : 21d, diver.Peers.Single(p => p.Id == "usv").HeardS);
        Assert.Contains(diver.Drain().Log, l => l == (delay ? "acoustic expired usv 1" : "acoustic received usv 1"));
        Assert.Null(diver.TaskId);
    }

    private static T[] Heard<T>(FleetVehicleAgent agent, out string[] log)
    {
        var (outbox, said) = agent.Drain();
        log = said;
        return [.. outbox.Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<T>()];
    }

    [Theory]
    [InlineData("free", "", "local:assist")]
    [InlineData("station", "", "local:assist")]
    [InlineData("working", "AT_WORK verify:M1", "verify:M1")]
    [InlineData("unsure", "NO_POSITION", null)]
    [InlineData("empty", "ENERGY", null)]
    [InlineData("stale", null, null)]
    public void Boat_comes_to_a_diver_that_lost_its_place_unless_something_speaks_against_it(string state, string? reason, string? task)
    {
        var boat = new Boat();
        boat.Tick();
        if (state == "station") boat.Order("station", 40, 0, task: "station:1");
        if (state == "working") boat.Order();
        if (state == "unsure") boat.Hull.Std = 4;
        if (state == "empty") boat.Hull.RemainingWh = 24;
        boat.Agent.Drain();
        boat.Hull.NowS = 30;
        var ask = Acoustic("sub", "usv", new AidRequest(1, state == "stale" ? -40 : 28, 100, 0, 3.4), "ask");
        boat.Agent.Update(new(1, 0, 0, new(0, 0, 0), -20) { Inbox = [ask, ask] }); // Doubled by the water.
        var answers = Heard<AidAnswer>(boat.Agent, out _);
        if (reason is null) Assert.Empty(answers); else Assert.Equal(reason, Assert.Single(answers).Reason);
        Assert.Equal(task, boat.Agent.TaskId);
        for (int i = 0; i < 8; i++) boat.Tick();
        if (task != "local:assist") return;
        Assert.Equal((70.0, 0.0), (Math.Round(boat.Hull.Goals[^1].To.X, 3), Math.Round(boat.Hull.Goals[^1].To.Y, 3)));
        // An order of the station comes before the help.
        Assert.True(boat.Order(task: "verify:M9")!.Success);
        Assert.Equal("verify:M9", boat.Agent.TaskId);
    }

    [Fact]
    public void Diver_asks_for_help_only_when_it_has_doubted_its_position_for_a_while_and_not_again_and_again()
    {
        var d = new Diver();
        var requests = new List<AidRequest>();
        void Run(double seconds, double std)
        {
            d.Hull.Std = std;
            for (int i = 0; i < seconds * 20; i++)
            {
                d.Hull.NowS += 0.05;
                d.Agent.Update(new(i, 0, 0, new(0, 0, 0), -20) { Inbox = i % 400 == 0 ? [Acoustic("usv", "uuv", Track("usv", Vec3.Zero, Vec3.Zero, 2, d.Hull.NowS - 1), $"t{d.Hull.NowS}")] : null });
                requests.AddRange(Heard<AidRequest>(d.Agent, out string[] log));
                d.Log.AddRange(log);
            }
        }
        Run(30, 1.2);
        Run(8, 3);
        Assert.Empty(requests);
        Run(60, 3);
        Assert.Equal(3, Assert.Single(requests).StdM);
        Run(60, 3);
        Assert.Equal([1L, 2L], requests.Select(r => r.Sequence));
        Run(3, 1);
        Assert.Contains(d.Log, l => l.StartsWith("position is good again", StringComparison.Ordinal));
    }

    [Fact]
    public void Warning_of_a_peer_goes_on_the_map_once_and_leaves_it_when_the_place_is_seen_empty()
    {
        var boat = new Boat();
        boat.Tick();
        var h = new HazardNotice("sub-hazard-1", "sub", 1, 10, 0, 1.5, 0.6);
        boat.Tick(("sub", h, "a"), ("sub", h, "b"), ("sub", h with { HazardId = "sub-hazard-2", RadiusM = 900 }, null));
        Assert.Equal(["warned:sub-hazard-1"], boat.Hull.OnMap);
        boat.Hull.NowS += 3;
        for (int i = 0; i < 6; i++) boat.See("lidar");
        Assert.Empty(boat.Hull.OnMap);
        boat.Tick(("sub", h, "c"));
        Assert.Empty(boat.Hull.OnMap); // Seen empty since. The old word does not bring it back.
    }

    [Fact]
    public void Record_links_a_request_with_its_answer_and_with_what_the_asking_vehicle_did_with_it()
    {
        var talk = new FleetConversation("run-7");
        FleetFrame Frame(string from, string to, object payload, string id) =>
            new(from, to, "acoustic", 1, 40, FleetWire.Encode(FleetWire.Envelope(from, to, payload, Epoch, id: id)), 5, id, payload.GetType().Name);
        var ask = Frame("uuv", "usv", new TrackQuery(4, 5), "uuv-9");
        var queued = talk.Of(ask, "queued")!;
        var lost = talk.Of(ask, "lost", "usv")!;
        var answer = talk.Of(Frame("usv", "uuv", new TrackAnswer(4, Track("usv", Vec3.Zero, Vec3.Zero, 2, 1)), "usv-3"), "delivered", "uuv", 1.25)!;
        var used = talk.Of("uuv", "acoustic superseded usv 4")!;
        Assert.Equal(("uuv-9", "queued", "lost", "usv"), (lost.MessageId, queued.State, lost.State, lost.At));
        Assert.Equal(["run-7/track:uuv>usv#4"], new[] { queued, lost, answer, used }.Select(t => t.Exchange).Distinct());
        Assert.Equal((1250.0, "superseded", "usv", "uuv"), (answer.LatencyMs, used.State, used.From, used.To));
        // Regular broadcasts are no conversation, and a vehicle note about something else is none either.
        Assert.Null(talk.Of(Frame("usv", "BROADCAST", Track("usv", Vec3.Zero, Vec3.Zero, 2, 1), "usv-4"), "sent"));
        Assert.Null(talk.Of("uuv", "contact is back"));
        // Records without the field are read as before, and events without a message do not carry it.
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<FleetEventV1>("""{"T":1,"Source":"a","Kind":"vehicle","Subject":"b","Text":"c"}""")!.Talk);
        Assert.DoesNotContain("Talk", System.Text.Json.JsonSerializer.Serialize(new FleetEventV1(1, "a", "vehicle", "b", "c")));
    }

    /// <summary>In a rescue a call is repeated until somebody answers. The record follows it until it has arrived, and the copies after that are no news.</summary>
    [Fact]
    public void Record_follows_a_rescue_call_from_the_first_word_to_the_refusal()
    {
        var talk = new FleetConversation("run-7");
        FleetFrame Frame(string from, string to, object payload, string id) =>
            new(from, to, "rf", 1, 40, FleetWire.Encode(FleetWire.Envelope(from, to, payload, Epoch, id: id)), 5, id, payload.GetType().Name);
        var call = new SupportCall("ulastir-1", 2, "GROUND", "deliver", 10, 20, 0, 3, 0.9, 100, 900);
        var first = Frame("GROUND", "BROADCAST", call, "g-1");
        var asked = talk.Of(first, "queued")!;
        Assert.Equal(("run-7/ulastir-1", 2L, "ulastir-1"), (asked.Exchange, asked.Sequence, asked.About));
        Assert.Contains("\"Urgency\":0.9", asked.AidPayload);
        Assert.Null(talk.Of(first, "lost", "usv")!.AidPayload); // The words stand in the record once.
        var again = Frame("GROUND", "BROADCAST", call, "g-2");
        Assert.NotNull(talk.Of(again, "delivered", "usv", 0.1)); // The first one reached nobody.
        Assert.Null(talk.Of(Frame("GROUND", "BROADCAST", call, "g-3"), "queued"));
        Assert.NotNull(talk.Of(Frame("GROUND", "BROADCAST", call with { Revision = 3 }, "g-4"), "queued"));
        SupportOffer No(string why) => new("ulastir-1", 2, "usv", why, 0, 0, 0, 0, 0, 0);
        var refused = talk.Of(Frame("usv", "GROUND", No("ENERGY_80_NEEDS_101"), "u-1"), "delivered", "GROUND", 0.1)!;
        Assert.Equal(("ENERGY_80_NEEDS_101", "run-7/ulastir-1"), (refused.Verdict, refused.Exchange));
        Assert.Null(talk.Of(Frame("usv", "GROUND", No("ENERGY_79_NEEDS_101"), "u-2"), "queued"));
        Assert.NotNull(talk.Of(Frame("usv", "GROUND", No("BUSY"), "u-3"), "queued"));
    }

    [Fact]
    public void Advanced_aid_requires_a_live_peer_and_dispatches_once_for_two_message_ids()
    {
        var boat = new Boat(advanced: true);
        boat.Tick();
        boat.Hull.NowS = 30;
        var request = new AidRequest(42, 28, 100, 0, 3.4);
        var track = Track("sub", new(100, 0, -5), Vec3.Zero, 1, 29) with { Medium = "water" };
        boat.Agent.Update(new(1, 0, 0, new(0, 0, 0), -20)
        {
            Inbox = [Acoustic("unknown", "usv", request, "unknown"),
                Acoustic("sub", "usv", track, "status"),
                Acoustic("sub", "usv", request, "first"), Acoustic("sub", "usv", request, "retry")]
        });
        Assert.Equal("", Assert.Single(Heard<AidAnswer>(boat.Agent, out _)).Reason);
        Assert.Equal("local:assist", boat.Agent.TaskId);
        for (int i = 0; i < 8; i++) boat.Tick();
        Assert.Equal(70.0, boat.Hull.Goals[^1].To.X, 3);
    }

    private sealed class Boat
    {
        public readonly Hull Hull = new();
        public readonly FleetVehicleAgent Agent;
        private int _n;
        public Boat(double maxOperatingS = 4000, bool twinActs = false, FleetDepthChartV1? depths = null, FleetChartObjectV1[]? chart = null, bool advanced = false) => Agent = new(Hull, new("usv", "Boat", "p", "Boat", ["surface_water"], ["surface-verification"], 0.7, 0.3, 1.5, 0.3, 0, maxOperatingS, 0.2, false, false, ["rf", "acoustic"]),
            new("usv", "Boat", "", "p", "run", "s", 1, new(0, 0, 0), 0, 100, 1.5, 0.5, 0.3, ["rf"], new(0, 0, 0), chart ?? [], 500, "Shadow", "Fixed", "", 1, "GROUND") { Depths = depths, Settings = advanced ? new() { ["Fleet:Advanced"] = "true" } : null }) { TwinComputes = true, TwinActs = twinActs };

        /// <summary>One step with the returns of one sensor.</summary>
        public SharedObservation[] See(string sensor, params FleetReturnV1[] returns)
        {
            Hull.NowS += 0.05;
            Agent.Update(new(1, 0, 0, new(0, 0, 0), -20) { Returns = returns, Swept = [sensor], SensedAt = Hull.NowS });
            return [.. Agent.Drain().Outbox.Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<SharedObservation>()];
        }

        public FleetOutboxV1[] Tick(params (string From, object Payload, string? Id)[] inbox)
        {
            Hull.NowS += 0.05;
            Agent.Update(new(1, 0, 0, new(0, 0, 0), -20) { Inbox = [.. inbox.Select(m => new FleetInboxV1("rf", FleetWire.Encode(FleetWire.Envelope(m.From, "usv", m.Payload, Hull.NowUtc, id: m.Id ?? $"x{++_n}")), false))] });
            return Agent.Drain().Outbox;
        }

        public FleetCommandResult? Order(string kind = "verify", double x = 60, double y = 0, string domain = "surface_water", string needs = "surface-verification", long revision = 1, string task = "verify:M1", string? commandId = null, double age = 0, double homeByS = 1e6) =>
            Tick(("GROUND", new FleetCommand
            {
                CommandId = commandId ?? $"c{++_n}", SourceNodeId = "GROUND", TargetNodeId = "usv", CommandType = "AssignMission", TimestampUtc = new DateTimeOffset(Hull.NowUtc.AddSeconds(-age), TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(60),
                Args = new Dictionary<string, string> { ["missionId"] = task, ["missionType"] = kind, ["targetX"] = $"{x}", ["targetY"] = $"{y}", ["meta.domain"] = domain, ["meta.needs"] = needs, ["meta.revision"] = $"{revision}", ["meta.workSeconds"] = "90", ["meta.homeByS"] = $"{homeByS}" }
            }, null)).Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<FleetCommandResult>().FirstOrDefault();
    }

    // A wall of rocks across the direct way, open at its northern end only.
    private static FleetChartObjectV1[] Wall() => [.. Enumerable.Range(0, 60).Select(i => new FleetChartObjectV1($"wall-{i}", "rock", 30, 90 - 10 * i, 6, -30, 2))];

    [Fact]
    public void Way_by_the_chart_leads_around_the_rocks()
    {
        var wall = Wall();
        bool Free(double x, double y) => !wall.Any(c => Math.Pow(c.X - x, 2) + Math.Pow(c.Y - y, 2) < 64);
        double around = new ChartedWay(0, 0, 500, Free).From(60, 0)!.Value;
        Assert.InRange(around, 2 * Math.Sqrt(30 * 30 + 98 * 98) * 0.97, 2 * Math.Sqrt(30 * 30 + 98 * 98) * 1.12);
        Assert.InRange(new ChartedWay(0, 0, 500, (_, _) => true).From(300, 0)!.Value, 290, 310);
        Assert.Null(new ChartedWay(0, 0, 500, (x, _) => x < 100).From(300, 0));
    }

    [Fact]
    public void Vehicle_behind_a_ridge_counts_the_way_around_it()
    {
        // 60 m straight, more than 200 m by water: the energy for the straight way is not enough.
        foreach (var (chart, enough) in new[] { ((FleetChartObjectV1[])[], true), (Wall(), false) })
        {
            var boat = new Boat(chart: chart);
            boat.Tick();
            double back = boat.Agent.ReturnForecast(false).EnergyWh;
            boat.Hull.Position = new(60, 0, 0);
            Assert.Equal(!enough, boat.Agent.ReturnForecast(false).EnergyWh > back + boat.Agent.Energy.Way(180, 0, false).EnergyWh);
        }
    }

    [Fact]
    public void Vehicle_refuses_a_task_that_would_bring_it_home_too_late()
    {
        Assert.True(new Boat().Order(homeByS: 400)!.Success);
        Assert.Equal("NOT_HOME_IN_TIME", new Boat().Order(homeByS: 200)!.FailureReason);
        Assert.Equal("NOT_HOME_IN_TIME", new Boat(chart: Wall()).Order(homeByS: 400)!.FailureReason);
    }

    [Fact]
    public void Vehicle_refuses_what_it_cannot_do()
    {
        Assert.True(new Boat().Order()!.Success);
        Assert.Equal("WRONG_DOMAIN_underwater", new Boat().Order("inspect", domain: "underwater")!.FailureReason);
        Assert.Equal("MISSING_underwater-inspection", new Boat().Order("inspect", needs: "underwater-inspection")!.FailureReason);
        Assert.Equal("OUTSIDE_AREA", new Boat().Order(x: 900)!.FailureReason);
        Assert.Equal("OPERATING_TIME", new Boat(maxOperatingS: 100).Order()!.FailureReason);
        Assert.Equal("EXPIRED", new Boat().Order(age: 100)!.FailureReason);
        var tired = new Boat();
        tired.Hull.RemainingWh = 22;
        Assert.StartsWith("ENERGY_", tired.Order(x: 400)!.FailureReason);
    }

    /// <summary>Beach to the south: dry at y = -100, 1 m less with each 5 m to the north, 20 m of water at most.</summary>
    private static double Beach(double x, double y) => Math.Max(-20, -(y + 100) / 5);

    [Fact]
    public void Vessel_looks_at_a_mark_near_the_beach_from_the_sea_side_and_refuses_one_on_the_beach()
    {
        var chart = new FleetDepthChartV1(-500, -500, 10, 101, [.. Enumerable.Range(0, 101 * 101).Select(i => Beach(-500 + i % 101 * 10, -500 + i / 101 * 10))]);
        Assert.Equal("TOO_SHALLOW", new Boat(depths: chart).Order(x: 40, y: -130)!.FailureReason);
        var b = new Boat(depths: chart);
        Assert.True(b.Order(x: 40, y: -92)!.Success);
        for (int i = 0; i < 25; i++) b.Tick();
        Assert.All(b.Hull.Route, q => Assert.True(Beach(q.X, q.Y) < -1.5, $"{q.X:F0},{q.Y:F0}"));
        b.Hull.Position = b.Hull.Route[^1];
        b.Hull.Goals.Clear();
        b.Hull.Legs++;
        for (int i = 0; i < 60; i++) b.Tick();
        Assert.Contains(b.Hull.Goals, g => g.Name == "FleetLook");
        Assert.All(b.Hull.Route, q => Assert.True(Beach(q.X, q.Y) < -1.5, $"{q.X:F0},{q.Y:F0}"));
    }

    [Fact]
    public void Vessel_that_still_creeps_to_its_dock_has_not_arrived()
    {
        var b = new Boat();
        b.Hull.Position = new(-6, 0, 0);
        b.Order("return", x: 0, y: 0, commandId: "r");
        for (int i = 0; i < 25; i++) b.Tick();
        b.Hull.Goals.Clear();
        b.Hull.Position = new(-3, 0, 0);
        b.Hull.Legs++;
        string[] Ended() => [.. b.Tick().Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<FleetTaskReport>().Where(r => r.State == "Ended").Select(r => r.Reason)];
        b.Hull.Velocity = new(0.35, 0, 0);
        for (int i = 0; i < 7 * 20; i++) { b.Hull.Position += b.Hull.Velocity * 0.05; Assert.Empty(Ended()); }
        b.Hull.Velocity = Vec3.Zero;
        var said = new List<string>();
        for (int i = 0; i < 6 * 20; i++) said.AddRange(Ended());
        Assert.Contains("AT_DOCK", said);
        Assert.Equal("FleetSettle", b.Hull.Goals[^1].Name); // No new order that would move it again.
    }

    [Fact]
    public void Vessel_whose_order_to_stay_has_run_out_gets_a_new_one_for_the_same_place()
    {
        var b = new Boat();
        b.Hull.Position = new(-1, 0, 0);
        b.Order("return", x: 0, y: 0, commandId: "r");
        for (int i = 0; i < 25; i++) b.Tick();
        b.Hull.Legs++;
        for (int i = 0; i < 12 * 20; i++) b.Tick();
        Assert.Null(b.Agent.TaskId);
        b.Hull.Goals.Clear(); // Ten minutes later the task authority ends it.
        b.Hull.Position = new(-3, 1, 0);
        for (int i = 0; i < 6 * 20; i++) b.Tick();
        Assert.Equal(("FleetHold", new Vec3(0, 0, 0)), Assert.Single(b.Hull.Goals));
        b.Hull.Goals.Clear();
        b.Hull.KnowsPlace = false; // To where? It waits until it knows.
        for (int i = 0; i < 6 * 20; i++) b.Tick();
        Assert.Empty(b.Hull.Goals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diver_that_does_not_know_its_place_comes_up_to_find_it(bool recalled)
    {
        var hull = new Hull { Position = new(40, 0, -8) };
        var diver = new FleetVehicleAgent(hull, new Boat().Agent.Ability with { VehicleId = "sub", ControlsHeight = true, MaxDepthM = 20 },
            new("sub", "Sub", "", "p", "run", "s", 1, new(0, 0, 0), 0, 100, 1.5, 0.5, 0.3, ["acoustic"], new(0, 0, 0), [], 500, "Disabled", "Fixed", "", 1, "GROUND"));
        void Go(double seconds) { for (int i = 0; i < seconds * 20; i++) { hull.NowS = Math.Round(hull.NowS + 0.05, 2); diver.Update(new(i, 0, 0, new(0, 0, 0), -20)); } }
        Go(1);
        var home = new FleetCommand
        {
            CommandId = "home", SourceNodeId = "GROUND", TargetNodeId = "sub", CommandType = "AssignMission", TimestampUtc = new DateTimeOffset(hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(60),
            Args = new Dictionary<string, string> { ["missionId"] = "recover:sub", ["missionType"] = "recover", ["targetX"] = "0", ["targetY"] = "0", ["meta.domain"] = "surface_water", ["meta.needs"] = "surface-verification", ["meta.revision"] = "1", ["meta.workSeconds"] = "60", ["meta.homeByS"] = "1000000" }
        };
        if (recalled)
        {
            diver.Update(new(0, 0, 0, new(0, 0, 0), -20) { Inbox = [Acoustic("GROUND", "sub", home, "go")] });
            Assert.Equal("recover:sub", diver.TaskId);
        }
        Go(1);
        hull.KnowsPlace = false;
        Go(10);
        Assert.NotEqual("local:find-place", diver.TaskId);
        Go(15);
        Assert.Equal("local:find-place", diver.TaskId);
        Assert.Equal(("FleetSurfaceForPlace", -0.12), (hull.Goals[^1].Name, hull.Goals[^1].To.Z));
        hull.Position = new(40, 0, -0.12);
        hull.Legs++;
        Go(5);
        Assert.Equal("local:find-place", diver.TaskId); // Up, but the satellites have not told it anything yet.
        hull.KnowsPlace = true;
        Go(2);
        Assert.Equal(recalled ? "local:return" : null, diver.TaskId);
    }

    [Fact]
    public void Diver_that_is_up_at_the_meeting_point_is_not_sent_to_a_waiting_place_again()
    {
        var p = new Paper();
        p.Run(10);
        p.Mark();
        p.Run(5);
        p.Finish("vtol");
        p.Finish("usv");
        p.Run(5);
        Assert.StartsWith("inspect", p.Fleet["uuv"].Task);
        p.Mark(-150, 150); // Seen late: a check that the boat refuses for good. The place to wait for it is far from the diver.
        p.Run(3, (_, task) => !task.StartsWith("verify", StringComparison.Ordinal));
        p.Finish("uuv");
        p.Run(3, (_, task) => !task.StartsWith("verify", StringComparison.Ordinal));
        Assert.Equal("recover:uuv", p.Fleet["uuv"].Task);
        p.Finish("uuv");
        int before = p.Orders.Count;
        p.Run(120, (_, task) => !task.StartsWith("verify", StringComparison.Ordinal));
        Assert.DoesNotContain(p.Orders.Skip(before), o => o.TargetNodeId == "uuv" && o.CommandType == "AssignMission");
    }

    [Fact]
    public void Nobody_waits_for_a_second_look_when_no_boat_is_left_to_follow_it_up()
    {
        var p = new Paper(revisit: true);
        p.Homeward.Add("usv");
        p.Run(10);
        p.Mark();
        p.Run(5);
        Assert.Null(p.Task("verify:").Owner);
        p.Finish("vtol");
        p.Run(20);
        Assert.Equal("uuv", p.Task("recover:").Owner);
        Assert.DoesNotContain(p.Op.Tasks, t => t.Id.EndsWith("#2", StringComparison.Ordinal) && t.Kind == "survey");
    }

    [Fact]
    public void Vessel_that_begins_to_turn_back_to_its_dock_does_not_rest_there()
    {
        var b = new Boat();
        b.Hull.Position = new(-6, 0, 0);
        b.Order("return", x: 0, y: 0, commandId: "r");
        for (int i = 0; i < 25; i++) b.Tick();
        b.Hull.Goals.Clear();
        b.Hull.Position = new(-1, 0, 0);
        b.Hull.Legs++;
        string[] Ended() => [.. b.Tick().Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<FleetTaskReport>().Where(r => r.State == "Ended").Select(r => r.Reason)];
        for (int i = 0; i < 3 * 20; i++) Assert.Empty(Ended());
        (b.Hull.Repositions, b.Hull.Velocity) = (true, new(0.1, 0, 0)); // Slow and near, but the drives have just been told to move it.
        for (int i = 0; i < 7 * 20; i++) Assert.Empty(Ended());
        (b.Hull.Repositions, b.Hull.Velocity) = (false, Vec3.Zero);
        for (int i = 0; i < 3 * 20; i++) Assert.Empty(Ended()); // The four seconds begin again.
        var said = new List<string>();
        for (int i = 0; i < 3 * 20; i++) said.AddRange(Ended());
        Assert.Contains("AT_DOCK", said);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Aircraft_at_rest_has_landed_although_its_climb_rate_is_noisy_but_not_at_a_place_it_only_remembers(bool knows)
    {
        var hull = new Hull { Position = new(0.8, 0, 0), KnowsPlace = knows };
        var agent = new FleetVehicleAgent(hull, new("air", "Bird", "p", "Vtol", ["air"], ["aerial-survey"], 1.3, 0.25, 6, 1.5, 0, 4000, 0.2, true, true, ["rf"]),
            new("air", "Bird", "", "p", "run", "s", 1, new(0, 0, 0), 0, 100, 6, 0.5, 0.25, ["rf"], new(0, 0, 0), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));
        var ended = new List<FleetTaskReport>();
        var order = new FleetCommand
        {
            CommandId = "home", SourceNodeId = "GROUND", TargetNodeId = "air", CommandType = "AssignMission", TimestampUtc = new DateTimeOffset(hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(60),
            Args = new Dictionary<string, string> { ["missionId"] = "return:air", ["missionType"] = "return", ["targetX"] = "0", ["targetY"] = "0", ["meta.domain"] = "air", ["meta.needs"] = "", ["meta.revision"] = "1" }
        };
        for (int i = 0; i < 12 * 20; i++)
        {
            hull.NowS += 0.05;
            double z = i % 2 == 0 ? 0.01 : -0.01; // 1 cm of noise is 0.4 m/s from one step to the next.
            (hull.Velocity, hull.Position) = (new(0, 0, (z - hull.Position.Z) / 0.05), new(0.8, 0, z));
            agent.Update(new(i, 0, 0, new(0, 0, 0), 0) { Inbox = i == 30 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "air", order, hull.NowUtc)), false)] : null });
            ended.AddRange(agent.Drain().Outbox.Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<FleetTaskReport>().Where(r => r.State == "Ended"));
        }
        if (knows) Assert.Equal(("Completed", "ALREADY_LANDED"), (ended[0].Outcome, ended[0].Reason));
        else Assert.DoesNotContain(ended, r => r.Outcome == "Completed");
        Assert.DoesNotContain(hull.Goals, g => g.Name == "FleetTakeoff" && knows);
    }

    [Fact]
    public void Energy_that_a_battery_loses_makes_the_way_home_no_dearer()
    {
        var b = new Boat(twinActs: true);
        Assert.True(b.Order(x: 400)!.Success);
        b.Hull.Velocity = new(1.5, 0, 0);
        for (int i = 0; i < 20 * 120; i++)
        {
            // The loads draw 150 W. The battery itself loses 25 Wh in the same two minutes.
            b.Hull.DrawnWh += 150 * 0.05 / 3600;
            b.Hull.RemainingWh -= 150 * 0.05 / 3600 + 25.0 / (20 * 120);
            b.Tick();
        }
        Assert.InRange(b.Agent.Energy.MeasuredMovingW, 145, 162);
        Assert.Equal(70, b.Hull.RemainingWh, 1);
    }

    [Fact]
    public void Repeated_order_is_answered_again_but_done_once_and_an_old_revision_is_stale()
    {
        var b = new Boat();
        Assert.True(b.Order(commandId: "same", revision: 3)!.Success);
        int goals = b.Hull.Goals.Count;
        Assert.True(b.Order(commandId: "same", revision: 3)!.Success);
        Assert.InRange(b.Hull.Goals.Count - goals, 0, 1);
        Assert.Equal("STALE_REVISION", b.Order(commandId: "older", revision: 2)!.FailureReason);
        Assert.Equal((3, "verify:M1"), (b.Agent.TaskRevision, b.Agent.TaskId));
    }

    [Fact]
    public void Waiting_boat_moves_out_of_the_way_of_another()
    {
        var b = new Boat();
        b.Tick();
        // It comes straight at the waiting boat and will be there in 15 s.
        VehicleTrack Coming(double at) => new("contact:ais-rib", at, new(60 - 4 * (at - 1), 0.5, 0), new(-4, 0, 0), 2, 1, 2, 3, "surface", "rib", []);
        for (int i = 0; i < 40; i++) b.Tick(("contact:ais-rib", Coming(b.Hull.NowS), null));
        Assert.True(b.Agent.Evasions > 0);
        var way = b.Hull.Goals.Last(g => g.Name == "FleetEvade").To;
        Assert.True(Math.Abs(way.Y - 0.5) > 10, $"{way}");
    }

    [Fact]
    public void New_order_does_not_end_the_way_aside()
    {
        var b = new Boat();
        b.Tick();
        VehicleTrack Coming(double at) => new("contact:ais-rib", at, new(60 - 4 * (at - 1), 0.5, 0), new(-4, 0, 0), 2, 1, 2, 3, "surface", "rib", []);
        for (int i = 0; i < 40; i++) b.Tick(("contact:ais-rib", Coming(b.Hull.NowS), null));
        Assert.True(b.Order()!.Success);
        for (int i = 0; i < 60; i++) b.Tick(("contact:ais-rib", Coming(b.Hull.NowS), null));
        Assert.Equal("FleetEvade", b.Hull.LegName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Twin_sees_a_meeting_far_ahead_and_only_the_predictive_mode_slows_down(bool acts)
    {
        var b = new Boat(twinActs: acts);
        b.Order(x: 100);
        // The boats meet after 40 s at (60, 0). A slower vehicle lets the other one pass before it.
        (b.Hull.RemainingRoute, b.Hull.Velocity) = ([new(100, 0, 0)], new(1.5, 0, 0));
        for (int i = 0; i < 30; i++) b.Tick(("contact:ais-t", new VehicleTrack("contact:ais-t", b.Hull.NowS, new(60, -60 + 1.5 * (b.Hull.NowS - 1), 0), new(0, 1.5, 0), 5, 1, 2, 3, "surface", "trawler", []), null));
        Assert.Equal("contact:ais-t", b.Agent.Foreseen?.Id);
        Assert.InRange(b.Agent.Foreseen!.Value.InS, 30, 45);
        Assert.True(b.Agent.Foreseen.Value.Pace < 1);
        Assert.Equal((acts, acts ? 1 : 0), (b.Hull.SpeedLimitMps is not null, b.Agent.PaceChanges));
    }

    [Fact]
    public void Way_aside_does_not_lead_into_the_way_of_a_second_boat()
    {
        var b = new Boat();
        b.Tick();
        VehicleTrack First(double at) => new("contact:ais-rib", at, new(60 - 4 * (at - 1), 0.5, 0), new(-4, 0, 0), 2, 1, 2, 3, "surface", "rib", []);
        VehicleTrack Second(double at) => new("contact:ais-trawler", at, new(-30 + 1.5 * (at - 1), 14, 0), new(1.5, 0, 0), 5, 1, 2, 3, "surface", "trawler", []);
        for (int i = 0; i < 40; i++) b.Tick(("contact:ais-rib", First(b.Hull.NowS), null), ("contact:ais-trawler", Second(b.Hull.NowS), null));
        var way = b.Hull.Goals.Last(g => g.Name == "FleetEvade").To;
        Assert.True(way.Y < -9, $"{way}");
    }

    [Fact]
    public void Many_returns_of_one_look_are_one_observation_that_weighs_more_than_one_return_and_less_than_all_of_them()
    {
        SharedObservation Seen(int everySteps)
        {
            var b = new Boat();
            b.Tick();
            var sent = new List<SharedObservation>();
            for (int i = 0; i < 80; i++) sent.AddRange(i < 40 && i % everySteps == 0 ? b.See("surface-camera", new FleetReturnV1("surface-camera", "mark", 15, 10, 0, 1, 0.6, null)) : b.See("surface-camera"));
            return Assert.Single(sent);
        }
        double one = Seen(40).LogLikelihoodRatio, ten = Seen(4).LogLikelihoodRatio;
        Assert.InRange(ten / one, 1.5, 1 / 0.3); // The error that all of them have in common does not average out.
    }

    [Fact]
    public void Obstacle_leaves_the_map_only_when_a_look_finds_its_place_empty()
    {
        var b = new Boat();
        b.Tick();
        FleetReturnV1 post = new("lidar", "obstacle", 12, 20, 0, 1, 0, null), wall = new("lidar", "obstacle", 6, 20, 0, 6, 0, null);
        for (int i = 0; i < 30; i++) b.See("lidar", post);
        Assert.Single(b.Hull.OnMap);
        for (int i = 0; i < 2000; i++) b.Tick(); // Nobody looks: long after its time it is still unknown ground.
        Assert.Single(b.Hull.OnMap);
        for (int i = 0; i < 2; i++) b.See("lidar", wall); // Something stands in front of it.
        Assert.Contains(b.Hull.OnMap, id => id.EndsWith("-echo-1", StringComparison.Ordinal));
        b.See("lidar");
        b.See("lidar", post); // One empty scan is not enough.
        Assert.Contains(b.Hull.OnMap, id => id.EndsWith("-echo-1", StringComparison.Ordinal));
        for (int i = 0; i < 60; i++) b.See("lidar");
        Assert.DoesNotContain(b.Hull.OnMap, id => id.EndsWith("-echo-1", StringComparison.Ordinal));
    }

    [Fact]
    public void Fixed_obstacle_is_remembered_when_the_sensor_that_saw_it_fails()
    {
        // The mast of sensor-faults seed 4: seen for ten seconds, then the lidar was gone and the boat came back after more than forty.
        var b = new Boat();
        b.Tick();
        for (int i = 0; i < 200; i++) b.See("lidar", new FleetReturnV1("lidar", "obstacle", 12, 20, 0, 1, 0, null));
        string id = Assert.Single(b.Hull.OnMap);
        double fresh = b.Hull.Doubt[id];
        for (int i = 0; i < 20 * 600; i++) b.Tick();
        Assert.True(b.Hull.Until[id] > b.Hull.NowS, "forgotten");
        Assert.True(b.Hull.Doubt[id] > fresh); // Its place is known less well than while it was in sight.
        // Something else of the same size appears far from it. It is another thing, and the mast stays where it was.
        var mast = b.Hull.Where[id];
        b.Hull.Position += new Vec3(0, 100, 0);
        for (int i = 0; i < 200; i++) b.See("lidar", new FleetReturnV1("lidar", "obstacle", 14, -80, 0, 1, 0, null));
        Assert.Equal(2, b.Hull.OnMap.Count);
        Assert.Equal(mast, b.Hull.Where[id]);
    }

    [Fact]
    public void Neighbour_that_says_it_is_far_away_leaves_no_obstacle_where_it_was()
    {
        var b = new Boat();
        b.Tick();
        void Hear(double x) { for (int i = 0; i < 40; i++) b.Tick(("contact:ais-rib", new VehicleTrack("contact:ais-rib", b.Hull.NowS, new(x, 40, 0), new(0, 0, 0), 2, 1, 2, 3, "surface", "rib", []), null)); }
        Hear(60);
        Assert.Contains("peer:contact:ais-rib", b.Hull.OnMap);
        Hear(200);
        Assert.DoesNotContain("peer:contact:ais-rib", b.Hull.OnMap);
    }

    [Fact]
    public void One_empty_frame_is_no_evidence_but_an_empty_look_is()
    {
        FleetReturnV1 mark = new("surface-camera", "mark", 15, 0, 0, 1, 0.6, null);
        SharedObservation[] Looked(Func<int, bool> shows)
        {
            var b = new Boat();
            b.Order(x: 15);
            var sent = new List<SharedObservation>();
            for (int i = 0; i < 100; i++) sent.AddRange(i % 4 != 0 ? b.Tick().Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<SharedObservation>() : shows(i / 4) ? b.See("surface-camera", mark) : b.See("surface-camera"));
            return [.. sent];
        }
        Assert.All(Looked(k => k % 3 == 0), o => Assert.True(o.LogLikelihoodRatio > 0)); // A real object that is seen in each third frame only.
        Assert.Contains(Looked(_ => false), o => o.LogLikelihoodRatio < 0 && o.Provenance == "geometric-model/no-return");
    }

    [Fact]
    public void Waiting_vehicle_goes_back_to_its_place_after_it_gave_way()
    {
        var b = new Boat();
        b.Tick();
        for (int i = 0; i < 40; i++) b.Tick(("contact:ais-rib", new VehicleTrack("contact:ais-rib", b.Hull.NowS, new(60 - 4 * (b.Hull.NowS - 1), 0.5, 0), new(-4, 0, 0), 2, 1, 2, 3, "surface", "rib", []), null));
        Assert.Equal("FleetEvade", b.Hull.LegName);
        b.Hull.Position = b.Hull.Goals[^1].To; // It got there, and the other one is gone.
        for (int i = 0; i < 1200; i++) b.Tick();
        Assert.NotEqual("FleetEvade", b.Hull.LegName);
        Assert.InRange(Math.Sqrt(Math.Pow(b.Hull.Goals[^1].To.X, 2) + Math.Pow(b.Hull.Goals[^1].To.Y, 2)), 0, 1);
    }

    [Fact]
    public void Echo_that_another_vehicle_has_of_this_one_is_no_boat_to_avoid()
    {
        var b = new Boat();
        b.Tick();
        for (int i = 0; i < 60; i++) b.Tick(("uuv", new VehicleTrack("uuv-echo-3", b.Hull.NowS, new(1, 0.5, 0), new(0, 0, 0), 1, 0.5, 2, 3, "surface", "echo", []), null));
        Assert.Equal(0, b.Agent.Evasions);
    }

    [Fact]
    public void Boat_that_passes_far_off_moves_nobody()
    {
        var b = new Boat();
        b.Tick();
        for (int i = 0; i < 40; i++) b.Tick(("contact:ais-rib", new VehicleTrack("contact:ais-rib", b.Hull.NowS, new(60 - 4 * (b.Hull.NowS - 1), 40, 0), new(-4, 0, 0), 2, 1, 2, 3, "surface", "rib", []), null));
        Assert.Equal(0, b.Agent.Evasions);
    }

    [Fact]
    public void Observation_that_is_passed_on_keeps_its_first_observer()
    {
        var b = new Boat();
        b.Tick();
        var o = Seen("vtol-obs-7", "vtol", 0.9, 1.2, 50);
        var sent = b.Tick(("vtol", o, null)).Concat(b.Tick()).Select(x => FleetWire.Decode(x.Text)?.Payload).OfType<SharedObservation>().ToArray();
        Assert.All(sent, s => Assert.Equal(("vtol-obs-7", "vtol", 0.9, 1.2), (s.ObservationId, s.SourceVehicleId, s.CaptureSeconds, s.LogLikelihoodRatio)));
        Assert.Equal((0, 1), (b.Agent.Knowledge.LocalCount, b.Agent.Knowledge.SharedCount));
    }
}
