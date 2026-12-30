using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public class ChannelAndWorldTests
{
    internal static readonly string Repo = FindRepo();

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "Hydronom.sln"))) return d.FullName;
        throw new DirectoryNotFoundException("Repository not found");
    }

    internal static FleetScenario Scenario() => FleetScenario.Load(Path.Combine(Repo, "src/Hydronom.FleetSim/Scenarios/operation_blue_horizon_v1.json"));

    private static FleetChannel Channel(double loss = 0, double duplicates = 0, int seed = 3) => new(new Dictionary<string, FleetLinkSpec>
    {
        ["rf"] = new("air", 2000, 57600, 3e8, 0.02, 0.01, loss, duplicates, 0, "test"),
        ["acoustic"] = new("water", 600, 4800, 1500, 0.1, 0.05, loss, duplicates, 0, "test")
    }, seed);

    private static FleetFrame Frame(string from, string to, string link, int bytes, double at, string id) => new(from, to, link, 1, bytes, id, at, id, "Test");

    [Fact]
    public void Message_takes_the_time_of_its_length_and_of_the_way()
    {
        double Latency(double distance, int bytes)
        {
            var c = Channel();
            c.Place("a", new(0, 0, -5), ["acoustic"]);
            c.Place("b", new(distance, 0, -5), ["acoustic"]);
            // Several frames, because one of them may be lost with the distance.
            for (int i = 0; i < 12; i++) c.Send(Frame("a", "b", "acoustic", bytes, i * 10, $"m{i}"));
            var got = c.Advance(200).Where(d => !d.Duplicate).ToArray();
            Assert.NotEmpty(got);
            return got.Average(d => d.AtS - d.Frame.SentS);
        }
        Assert.True(Latency(300, 60) > 60 * 8 / 4800.0 + 300 / 1500.0 + 0.1);
        Assert.True(Latency(300, 600) - Latency(300, 60) > 0.8);
    }

    [Fact]
    public void Radio_does_not_reach_a_vehicle_under_water_and_sound_does_not_reach_the_air()
    {
        var c = Channel();
        c.Place("ground", new(0, 0, 12), ["rf"]);
        c.Place("diver", new(50, 0, -6), ["rf", "acoustic"]);
        c.Place("boat", new(60, 0, 0), ["rf", "acoustic"]);
        c.Send(Frame("ground", "diver", "rf", 40, 0, "x"));
        Assert.DoesNotContain(c.Advance(20), d => d.Receiver == "diver");
        c.Send(Frame("diver", "ground", "rf", 40, 20, "y"));
        Assert.Empty(c.Advance(40));
        Assert.Equal(1, c.Stats.OutOfRange);
        c.Send(Frame("diver", "BROADCAST", "acoustic", 40, 40, "z"));
        Assert.Equal(["boat"], c.Advance(60).Where(d => !d.Duplicate).Select(d => d.Receiver));
    }

    [Fact]
    public void Outage_loses_everything_and_ends_without_a_word_to_the_sender()
    {
        var c = Channel();
        c.Place("a", new(0, 0, 2), ["rf"]);
        c.Place("b", new(20, 0, 2), ["rf"]);
        c.Disturbance["rf"] = 1;
        for (int i = 0; i < 20; i++) c.Send(Frame("a", "b", "rf", 50, i, $"lost{i}"));
        Assert.Empty(c.Advance(25));
        Assert.Equal(20, c.Stats.Lost);
        c.Disturbance.Clear();
        c.Send(Frame("a", "b", "rf", 50, 25, "after"));
        Assert.Contains(c.Advance(30), d => d.Frame.MessageId == "after");
    }

    [Fact]
    public void Loss_grows_with_the_distance_and_the_same_seed_gives_the_same_air()
    {
        (int Near, int Far, string Order) Run(int seed)
        {
            var c = Channel(0.02, 0.05, seed);
            c.Place("a", new(0, 0, 2), ["rf"]);
            c.Place("near", new(100, 0, 2), ["rf"]);
            c.Place("far", new(1700, 0, 2), ["rf"]);
            for (int i = 0; i < 400; i++) c.Send(Frame("a", "BROADCAST", "rf", 50, i * 0.1, $"m{i}"));
            // The queue holds 40 frames, so it is emptied while it fills.
            var all = new List<FleetDelivery>();
            for (int i = 1; i <= 60; i++) all.AddRange(c.Advance(i));
            return (all.Count(d => d.Receiver == "near" && !d.Duplicate), all.Count(d => d.Receiver == "far" && !d.Duplicate), string.Join(',', all.Select(d => d.Frame.MessageId + d.Receiver)));
        }
        var first = Run(5);
        Assert.True(first.Near > 1.3 * first.Far, $"near {first.Near}, far {first.Far}");
        Assert.Equal(first, Run(5));
        Assert.NotEqual(first.Order, Run(6).Order);
    }

    [Fact]
    public void Beacon_of_a_boat_sends_but_is_no_receiver()
    {
        var c = Channel();
        c.Place("contact:ais-x", new(0, 0, 3), ["rf"], listens: false);
        c.Place("b", new(20, 0, 2), ["rf"]);
        c.Send(Frame("contact:ais-x", "BROADCAST", "rf", 31, 0, "pos"));
        Assert.Equal(["b"], c.Advance(5).Select(d => d.Receiver).Distinct());
        c.Send(Frame("b", "BROADCAST", "rf", 31, 5, "hello"));
        Assert.Empty(c.Advance(10));
    }

    [Fact]
    public void Scenario_has_the_ordered_size_and_content()
    {
        var s = Scenario();
        Assert.Equal("operation_blue_horizon_v1", s.Id);
        Assert.Equal((2700, 3600), (s.NominalSeconds, s.MaxSeconds));
        Assert.InRange(2 * s.AreaHalfM, 1000, 1500);
        Assert.InRange(s.DeepestM, 30, 40);
        Assert.Equal(3, s.Zones.Length);
        Assert.Equal(3, s.Vehicles.Length);
        Assert.True(s.Solids.Length >= 30);
        Assert.True(s.Boats.Length >= 5);
        Assert.True(s.Sites.Count(q => q.ObjectKind != "none") >= 6);
        Assert.Contains(s.Sites, q => q.SurfaceSignature < 0);
        foreach (string kind in new[] { "Wind", "Current", "GnssDegraded", "RfOutage", "DelayedSensor", "EnergyDrop", "ActuatorLoss", "Site" }) Assert.Contains(s.Events, e => e.Kind == kind);
        // Nothing starts inside something else, and every place can be reached from above.
        foreach (var v in s.Vehicles) Assert.DoesNotContain(s.Solids, o => Math.Sqrt(Math.Pow(o.X - v.X, 2) + Math.Pow(o.Y - v.Y, 2)) < o.RadiusM + 1);
        foreach (var q in s.Sites) Assert.True(s.GroundZ(q.X, q.Y) < -4, $"{q.Id} at {s.GroundZ(q.X, q.Y)}");
    }

    [Fact]
    public void Sensor_returns_carry_no_position_of_the_world()
    {
        // What a vehicle gets must be relative and noisy. A field with a world coordinate would be a way around its own estimate.
        foreach (var type in new[] { typeof(GeometricReturn), typeof(Hydronom.Contracts.FleetReturnV1) })
            Assert.DoesNotContain(type.GetProperties(), p => p.PropertyType == typeof(Vec3) || p.PropertyType == typeof(Hydronom.Contracts.Vector3SiV1) || p.Name is "X" or "Y" or "Z" or "SiteId");
    }

    private static VehicleTruth At(double x, double y, double z, double yaw = 0, bool rotors = false) => new(new(x, y, z), Vec3.Zero, yaw, 0.6, 0.3, rotors);

    [Fact]
    public void Same_seed_gives_the_same_world_and_another_seed_other_noise()
    {
        string Run(int seed)
        {
            var w = new SharedMarineWorld(Scenario(), seed);
            var log = new System.Text.StringBuilder();
            var site = w.Scenario.Sites.First(q => q.SurfaceSignature > 0);
            for (int i = 1; i <= 200; i++)
            {
                w.Advance(i * 0.05, new Dictionary<string, VehicleTruth> { ["bh-mavera"] = At(site.X - 20, site.Y, 0), ["bh-derun"] = At(site.X, site.Y + 30, -3), ["bh-demirag"] = At(site.X, site.Y, 40, 0, true) });
                foreach (string id in new[] { "bh-mavera", "bh-derun", "bh-demirag" })
                {
                    var s = w.Surroundings(id, ["lidar", "surface-camera", "aerial-camera", "sonar"]);
                    log.Append(s.FlowEastMps.ToString("R")).Append(string.Join('|', s.Returns.Select(r => r.ToString())));
                }
            }
            return log.ToString();
        }
        Assert.Equal(Run(1), Run(1));
        Assert.NotEqual(Run(1), Run(2));
    }

    [Fact]
    public void Vehicles_are_obstacles_for_each_other_and_a_touch_is_a_collision()
    {
        var w = new SharedMarineWorld(Scenario(), 1);
        var start = w.Scenario.Vehicles[0];
        w.Advance(0.05, new Dictionary<string, VehicleTruth> { ["bh-mavera"] = At(start.X, start.Y, 0), ["bh-derun"] = At(start.X + 10, start.Y, 0), ["bh-demirag"] = At(-400, -400, 60, 0, true) });
        var echo = Assert.Single(w.Surroundings("bh-mavera", ["lidar"]).Returns, r => Math.Abs(r.BearingDeg) < 5 && r.RangeM < 11);
        Assert.InRange(echo.RangeM, 9, 10);
        Assert.DoesNotContain(w.Contacts, c => c.Kind == "Collision");
        w.Advance(0.10, new Dictionary<string, VehicleTruth> { ["bh-derun"] = At(start.X + 1, start.Y, 0) });
        Assert.Contains(w.Contacts, c => c.Kind == "Collision" && c.OtherId.StartsWith("bh-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 0, 9, "sea", "Collision")]
    [InlineData(25, -468, 9, "ground", "Collision")]
    [InlineData(25, -468, 2.3, "ground", "HardLanding")]
    [InlineData(25, -468, 1.5, null, null)]
    public void Touchdown_of_an_aircraft_is_noted_once_with_its_speed(double x, double y, double down, string? other, string? kind)
    {
        var w = new SharedMarineWorld(Scenario(), 1);
        double floor = Math.Max(0, w.Scenario.GroundZ(x, y));
        void Step(double z, double vz) => w.Advance(w.Time + 0.05, new Dictionary<string, VehicleTruth>
            { ["bh-mavera"] = At(300, 300, 0), ["bh-derun"] = At(200, 300, -5), ["bh-demirag"] = At(x, y, z, 0, true) with { Velocity = new(0, 0, vz) } });
        Step(floor, 0); // Standing there is no touchdown.
        Assert.Empty(w.Contacts);
        for (double z = floor + 5; z > floor; z -= down * 0.05) Step(z, -down);
        for (int i = 0; i < 400; i++) Step(floor, 0);
        if (kind is null) { Assert.Empty(w.Contacts); return; }
        var hit = Assert.Single(w.Contacts);
        Assert.Equal(("bh-demirag", other, kind, down), (hit.VehicleId, hit.OtherId, hit.Kind, hit.ImpactMps!.Value));
    }

    [Fact]
    public void Aircraft_that_slides_from_its_pad_into_the_water_is_a_collision_even_after_a_soft_touchdown()
    {
        var w = new SharedMarineWorld(Scenario(), 1);
        double x = w.Scenario.Pad[0], y = w.Scenario.Pad[1];
        // The way off the pad that leads to the sea, whatever the shore looks like there.
        var way = Enumerable.Range(0, 72).Select(k => new Vec3(Math.Cos(k * Math.PI / 36), Math.Sin(k * Math.PI / 36), 0)).First(u => w.Scenario.IsSea(x + u.X * 6, y + u.Y * 6));
        void Step(double along, double z, Vec3 v) => w.Advance(w.Time + 0.05, new Dictionary<string, VehicleTruth>
            { ["bh-mavera"] = At(300, 300, 0), ["bh-derun"] = At(200, 300, -5), ["bh-demirag"] = At(x + way.X * along, y + way.Y * along, z, 0, true) with { Velocity = v } });
        for (double z = 2; z > 0; z -= 0.025) Step(4.2, z, new(0, 0, -0.5));
        for (int i = 0; i < 40; i++) Step(4.2, 0, Vec3.Zero);
        Assert.Empty(w.Contacts);
        for (double a = 4.2; a < 6; a += 0.06) Step(a, 0, way * 1.2);
        for (int i = 0; i < 400; i++) Step(6, 0, Vec3.Zero);
        var hit = Assert.Single(w.Contacts);
        Assert.Equal(("bh-demirag", "sea", "Collision"), (hit.VehicleId, hit.OtherId, hit.Kind));
        // Where the water begins on this way: at the edge of the pad, or behind a strip of beach.
        double edge = Enumerable.Range(0, 600).Select(k => k * 0.01).First(a => w.Scenario.IsSea(x + way.X * a, y + way.Y * a));
        Assert.InRange(Math.Sqrt(Math.Pow(hit.Position.X - x, 2) + Math.Pow(hit.Position.Y - y, 2)), edge - 0.02, edge + 0.07);
    }

    private static Hydronom.Core.Vehicles.VehicleProfile Profile(string id) =>
        new Hydronom.Core.Vehicles.VehicleProfileJsonLoader().LoadProfilesFromRoot(Path.Combine(Repo, "src/Hydronom.FleetSim/Profiles"), failOnInvalid: true).Single(p => p.Identity.ProfileId == id);

    [Fact]
    public void Body_without_a_runtime_goes_on_by_the_laws_of_motion()
    {
        (Vec3 P, Vec3 V) Move(string id, bool air, double half, Vec3 p, Vec3 v, Vec3 flow, double ground, double seconds)
        {
            var body = Profile(id).Physical;
            for (int i = 0; i < seconds * 20; i++) (p, v) = PassiveBody.Step(body, air, half, p, v, 90, flow, Vec3.Zero, ground, 0.05);
            return (p, v);
        }
        // An aircraft at 40 m does not stand on the ground one step later. It falls, a little slower than without air, and keeps some of its way.
        var (p1, v1) = Move("blue_horizon_demirag_vtol", true, 0.25, new(0, 0, 40), new(6, 0, 0), Vec3.Zero, -20, 2);
        Assert.InRange(p1.Z, 40 - 0.5 * 9.81 * 4 - 0.6, 28);
        Assert.InRange(v1.Z, -19.7, -10);
        Assert.InRange(p1.X, 5, 12);
        var (p2, v2) = Move("blue_horizon_demirag_vtol", true, 0.25, new(0, 0, 40), new(6, 0, 0), Vec3.Zero, -20, 20);
        Assert.Equal((0d, 0d), (p2.Z, v2.Length));
        // A boat loses its way within its own drag and then drifts with the water.
        var (_, first) = Move("blue_horizon_mavera_usv", false, 0.35, Vec3.Zero, new(0, 1.6, 0), Vec3.Zero, -20, 0.05);
        Assert.InRange(first.Y, 1.4, 1.599);
        var (_, late) = Move("blue_horizon_mavera_usv", false, 0.35, Vec3.Zero, new(0, 1.6, 0), new(0.3, 0, 0), -20, 60);
        Assert.InRange(late.X, 0.28, 0.301);
        Assert.InRange(Math.Abs(late.Y), 0, 0.05);
        // The diver is a little lighter than the water that it displaces: it comes up slowly and stays at the surface.
        var (p3, v3) = Move("blue_horizon_derun_uuv", false, 0.15, new(0, 0, -10), Vec3.Zero, Vec3.Zero, -20, 30);
        Assert.InRange(v3.Z, 0.02, 0.3);
        Assert.InRange(p3.Z, -9.9, -2);
        Assert.Equal(-0.15, Move("blue_horizon_derun_uuv", false, 0.15, new(0, 0, -10), Vec3.Zero, Vec3.Zero, -20, 600).P.Z, 6);
    }

    [Fact]
    public void Low_aircraft_pushes_a_boat_away()
    {
        var w = new SharedMarineWorld(Scenario(), 1);
        Vec3 Force(double height)
        {
            w.Advance(w.Time + 0.05, new Dictionary<string, VehicleTruth> { ["bh-mavera"] = At(0, 0, 0), ["bh-derun"] = At(200, 0, -5), ["bh-demirag"] = At(-4, 0, height, 0, true) });
            return w.Surroundings("bh-mavera", []).ForceWorldN;
        }
        double high = Force(40).X, low = Force(2).X;
        Assert.True(low > high + 2, $"low {low}, high {high}");
    }

    public static TheoryData<string> Maps => [.. Directory.EnumerateFiles(Path.Combine(Repo, "src/Hydronom.FleetSim/Scenarios"), "operation_*.json").Select(f => Path.GetFileNameWithoutExtension(f))];

    [Theory]
    [MemberData(nameof(Maps))]
    public void Every_map_can_be_solved_and_keeps_the_thresholds_of_the_first_one(string name)
    {
        var s = FleetScenario.Load(Path.Combine(Repo, "src/Hydronom.FleetSim/Scenarios", name + ".json"));
        Assert.Equal(name, s.Id); // Studio finds the file of a record by this name.
        var (first, own) = (Scenario().Acceptance!, s.Acceptance!);
        Assert.Equal((first.MatchRadiusM, first.MaxLocalizationErrorM, first.MinCorrectShare, first.MaxMissed, first.MaxUnresolved, first.MaxWrongClassifications), (own.MatchRadiusM, own.MaxLocalizationErrorM, own.MinCorrectShare,
            own.MaxMissed, own.MaxUnresolved, own.MaxWrongClassifications));
        foreach (var a in s.Sites)
        {
            var zone = s.Zones.Single(z => z.Id == a.Zone);
            Assert.True(Math.Abs(a.X - zone.X) < zone.WidthM / 2 && Math.Abs(a.Y - zone.Y) < zone.HeightM / 2, $"{a.Id} lies outside its area");
            Assert.InRange(s.GroundZ(a.X, a.Y), -20, -5); // The diver reaches 20 m.
            Assert.All(s.Sites.Where(b => b != a), b => Assert.True(Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2)) > 3 * own.MatchRadiusM, $"{a.Id} and {b.Id} cannot be told apart"));
            Assert.All(s.Solids, o => Assert.True(Math.Sqrt(Math.Pow(a.X - o.X, 2) + Math.Pow(a.Y - o.Y, 2)) > o.RadiusM + 3, $"{o.Id} stands on {a.Id}"));
        }
    }

    [Fact]
    public void Events_wait_for_the_operation_and_not_for_the_clock()
    {
        var w = new SharedMarineWorld(Scenario() with { Events = [new("late-wind", "Wind", "phase:SurfaceVerification", 5, 60, null, 4)] }, 1);
        var all = new Dictionary<string, VehicleTruth> { ["bh-mavera"] = At(0, 0, 0), ["bh-derun"] = At(200, 0, -5), ["bh-demirag"] = At(-4, 0, 40, 0, true) };
        w.Advance(1000, all);
        Assert.Empty(w.Started);
        w.Signal("phase:SurfaceVerification");
        w.Advance(1004, all);
        Assert.Empty(w.Started);
        w.Advance(1006, all);
        Assert.True(w.IsActive("Wind"));
        w.Advance(1070, all);
        Assert.False(w.IsActive("Wind"));
    }

    // ---- Navigation under water ----

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static HorizontalDeadReckoning Sail(double forward, double up, double roll, double pitch, double seconds)
    {
        var nav = new HorizontalDeadReckoning();
        nav.CorrectWithGnss(T0, 100, 50, 1);
        for (int i = 1; i <= seconds * 10; i++)
        {
            var at = T0.AddSeconds(i * 0.1);
            nav.SetVelocity(Dvl(at, forward, 0, up), new DvlSampleData(forward, 0, up, 10, true));
            Assert.True(nav.Advance(at, 90, roll, pitch));
        }
        return nav;
    }

    private static SensorSample Dvl(DateTime at, double f, double l, double u) => default(SensorSample) with { TimestampUtc = at, Data = new DvlSampleData(f, l, u, 10, true) };

    [Fact]
    public void Dead_reckoning_follows_the_heading_and_grows_less_certain()
    {
        var nav = Sail(1, 0, 0, 0, 60);
        Assert.Equal((100, 110), (Math.Round(nav.X, 3), Math.Round(nav.Y, 3)));
        Assert.True(nav.StdM > 0.5 + 0.8);
    }

    [Fact]
    public void Tilted_hull_does_not_take_its_sinking_for_a_way_ahead()
    {
        // The hull is pitched and moves straight down in the world. In its own axes a part of that is a motion ahead.
        var body = new Orientation(0, 40, 90).WorldToBody(new(0, 0, -0.5));
        var nav = new HorizontalDeadReckoning();
        nav.CorrectWithGnss(T0, 0, 0, 1);
        for (int i = 1; i <= 200; i++)
        {
            var at = T0.AddSeconds(i * 0.1);
            nav.SetVelocity(Dvl(at, body.X, body.Y, body.Z), new DvlSampleData(body.X, body.Y, body.Z, 10, true));
            nav.Advance(at, 90, 0, 40);
        }
        Assert.True(Math.Abs(body.X) > 0.2);
        Assert.InRange(Math.Sqrt(nav.X * nav.X + nav.Y * nav.Y), 0, 0.01);
    }

    [Fact]
    public void Late_fix_corrects_the_place_of_its_own_time_once_and_a_wild_one_is_refused()
    {
        var nav = Sail(1, 0, 0, 0, 30);
        // Ten seconds ago the vehicle was believed at y = 70. The fix says 71.
        var fix = new ExternalPositionFix(T0.AddSeconds(20), 100, 71, 0.3, "boat");
        var r = nav.Correct(fix);
        Assert.True(r.Accepted);
        Assert.InRange(nav.Y, 80.5, 81);
        double after = nav.Y;
        Assert.True(nav.Correct(fix).Accepted);
        Assert.InRange(nav.Y - after, 0, 0.3); // The error is already taken out.
        Assert.Equal("FIX_OUTSIDE_GATE", nav.Correct(new(T0.AddSeconds(25), 160, 75, 0.3, "boat")).Reason);
    }

    [Fact]
    public void Many_fixes_by_one_compass_do_not_make_the_position_more_certain_than_that_compass()
    {
        var nav = Sail(1, 0, 0, 0, 30);
        for (int i = 0; i < 40; i++) nav.Correct(new(T0.AddSeconds(30), 100, 85, 4, "boat"));
        Assert.True(nav.StdM <= 4);
        nav = Sail(1, 0, 0, 0, 30);
        for (int i = 0; i < 40; i++) nav.Correct(new(T0.AddSeconds(30), 100, 80, 1, "boat"));
        Assert.InRange(nav.StdM, 0.5, 0.6); // 0.16 if each of them were a new look.
    }

    [Fact]
    public void Without_velocity_the_position_is_lost_and_not_frozen()
    {
        var nav = Sail(1, 0, 0, 0, 5);
        Assert.False(nav.Advance(T0.AddSeconds(9), 90));
        // The log works again, but nobody measured the way in between.
        nav.SetVelocity(Dvl(T0.AddSeconds(9.1), 1, 0, 0), new DvlSampleData(1, 0, 0, 10, true));
        Assert.False(nav.Advance(T0.AddSeconds(9.1), 90));
        Assert.Equal("NO_POSITION_TO_CORRECT", nav.Correct(new(T0.AddSeconds(5), 100, 55, 0.3, "boat")).Reason);
    }
}
