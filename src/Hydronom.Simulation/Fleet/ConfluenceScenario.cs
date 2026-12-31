using Hydronom.Core.Fleet.Operation;
using Hydronom.Simulation.Basin;

namespace Hydronom.Simulation.Fleet;

/// <summary>
/// Makes the rescue operation in the mountain basin from a seed and the name of a variant. Land, people, calls and events each have a random stream of their
/// own, so another number of events does not move a single person. Nobody but the world and the referee gets the result.
/// </summary>
public static class ConfluenceScenario
{
    public const string Demirag = "cf-demirag", Mavera = "cf-mavera", Derun = "cf-derun", Arazi = "cf-arazi";
    public static readonly string[] Variants = ["normal", "storm", "torrent"];
    private const double HalfM = 800, DraughtM = 1.6;

    private sealed class Dice(int seed, string stream)
    {
        private readonly Random _r = new(Hash(seed, stream));
        private static int Hash(int seed, string s) { unchecked { uint h = 2166136261u ^ (uint)seed * 2654435761u; foreach (char c in s) h = (h ^ c) * 16777619u; return (int)(h & 0x7fffffff); } }
        public double In(double a, double b) => a + (b - a) * _r.NextDouble();
        public int Of(int n) => _r.Next(n);
        public double Gauss() => Math.Sqrt(-2 * Math.Log(1 - _r.NextDouble())) * Math.Cos(2 * Math.PI * _r.NextDouble());
        public bool Chance(double p) => _r.NextDouble() < p;
    }

    /// <summary>Time for a meter on the real land before the flood, over the bridges that stand.</summary>
    private static double Land(RiverBasin b, double x, double y, string? without)
    {
        foreach (var bridge in b.Bridges) if (bridge.Id != without && bridge.Deck(x, y, -0.6) is not null) return LandTravel.SecondsPerMeter(LandTravel.Bridge, 0);
        return b.GroundZ(x, y) < 0.35 ? double.PositiveInfinity : LandTravel.SecondsPerMeter((byte)b.CoverAt(x, y), b.Slope(x, y));
    }

    public static FleetScenario Build(int seed, string variant)
    {
        int kind = Array.IndexOf(Variants, variant);
        if (kind < 0) throw new ArgumentException($"Unknown variant {variant}. Known: {string.Join(", ", Variants)}");
        var spec = kind switch
        {
            0 => new BasinSpec(seed, variant, 9, 2.5, 0.45, 1.15, 12000),
            1 => new BasinSpec(seed, variant, 7, 13, 0.62, 1.5, 2600),
            _ => new BasinSpec(seed, variant, 16.2, 8, 0.68, 2.0, 5000)
        };
        var s = new FleetScenario("operation_confluence_" + variant, "OPERATION CONFLUENCE / BİRLEŞEN NEHİRLER", 1, 2700, 4200, HalfM, 0, 9, 0, 0, 12, [0, 0], [0, 0], [0, 0], [0, 0], [0, 0],
            kind switch { 0 => new(2.0, 1.0, 0, 0, 0.05, 1.6, 200, 12000, 4), 1 => new(4.5, 2.5, 0, 0, 0.10, 1.8, 210, 6000, 3), _ => new(3.0, -4.0, 0, 0, 0.14, 2.0, 190, 8000, 2) },
            [], [], [], [], [], [], [], [])
        { Basin = spec };
        var b = s.Land!;
        BasinPlace Named(string id) => b.Places.First(p => p.Id == id);
        double Z(double x, double y) => Math.Round(b.GroundZ(x, y), 2);
        double R(double v) => Math.Round(v, 1);
        var station = Named("umut-istasyonu");
        var pier = Named("kayip-iskele");

        // ---- Where the vehicles begin ----
        var lawn = Free(b, station.X, station.Y, 26, 9);
        double[] pad = [R(lawn.X), R(lawn.Y), Z(lawn.X, lawn.Y)];
        double[] dock = [pier.X, pier.Y, 0];
        var river = Nearest(b, "Birleşen Irmak", pier.X, pier.Y);
        // The diver is too slow to come up the river in time. It lies ready below the broken bridge, in the quieter water near the bank.
        var below = b.OnRiver("Birleşen Irmak", -400);
        double lane = 0.45 * below.HalfWidthM * Side(river, pier);
        double[] water = [R(below.X - below.Ty * lane), R(below.Y + below.Tx * lane), 0];
        if (b.GroundZ(water[0], water[1]) > -2) water = [R(below.X), R(below.Y), 0];
        // Its own place at the station, well clear of the pad, so that nobody waits for the other to start.
        var yard = new WayMap(HalfM, 4, (x, y) => Land(b, x, y, "kirik-kopru"), 3);
        var wheels = Enumerable.Range(0, 24 * 8).Select(i => (X: lawn.X + (18 + 5 * (i / 24)) * Math.Cos(i % 24 * Math.PI / 12), Y: lawn.Y + (18 + 5 * (i / 24)) * Math.Sin(i % 24 * Math.PI / 12)))
            .Where(p => yard.Free(p.X, p.Y) && b.Slope(p.X, p.Y) < 0.12).Cast<(double X, double Y)?>().FirstOrDefault() ?? throw new InvalidDataException("No place for the ground vehicle at the station");

        // ---- What stands in the way ----
        var land = new Dice(seed, "objects");
        var solids = new List<FleetSolid>();
        foreach (var house in b.Buildings) solids.Add(new(house.Id, "building", R(house.X), R(house.Y), Math.Round(house.RadiusM, 1), Math.Round(house.BaseZ - 1, 1), Math.Round(house.BaseZ + house.HeightM, 1), true));
        foreach (var rock in b.Rocks)
            if (Math.Abs(rock.X) < HalfM + 60 && Math.Abs(rock.Y) < HalfM + 60) solids.Add(new(rock.Id, "rock", R(rock.X), R(rock.Y), Math.Round(rock.RadiusM, 1), Math.Round(rock.BottomZ, 1), Math.Round(rock.TopZ, 1), rock.Charted));
        var events = new List<FleetEvent> { new("kirik-kopru-down", "BridgeDown", "time", 0, 0, "kirik-kopru") };
        Wreck(b, land, solids);

        // ---- People ----
        var who = new Dice(seed, "people");
        var byLand = new WayMap(HalfM, 4, (x, y) => Land(b, x, y, "kirik-kopru")).To(wheels.X, wheels.Y);
        var openWater = new WayMap(HalfM, 4, (x, y) => b.GroundZ(x, y) < -DraughtM ? 1 : double.PositiveInfinity);
        var byWater = openWater.To(pier.X, pier.Y, 30);
        bool OnFoot(double x, double y) => b.GroundZ(x, y) > 1.0 && b.Slope(x, y) < 0.35 && b.CoverAt(x, y) is not (BasinCover.Water or BasinCover.Forest) && !solids.Exists(o => Math.Pow(o.X - x, 2) + Math.Pow(o.Y - y, 2) < Math.Pow(o.RadiusM + 4, 2));
        // The truth decides whether somebody can be reached at all: by a wheel within 6 m or from water within 9 m, before anything else goes wrong.
        bool Drive(double x, double y) => byLand.Seconds(x, y) is not null && Around(x, y, 6, (px, py) => byLand.Seconds(px, py) is not null && double.IsFinite(Land(b, px, py, "kirik-kopru")));
        bool Boat(double x, double y) => Around(x, y, 9, (px, py) => b.GroundZ(px, py) < -DraughtM && byWater.Seconds(px, py) is not null);
        (double X, double Y) Find(string near, double least, double most, Func<double, double, bool> fits)
        {
            var c = Named(near);
            for (int i = 0; i < 4000; i++)
            {
                double a = who.In(0, 2 * Math.PI), d = who.In(least, most + i * 0.05), x = c.X + d * Math.Cos(a), y = c.Y + d * Math.Sin(a);
                if (Math.Abs(x) < HalfM - 60 && Math.Abs(y) < HalfM - 60 && OnFoot(x, y) && fits(x, y)) return (R(x), R(y));
            }
            throw new InvalidDataException($"No place for a person near {near} with seed {seed}");
        }
        var sites = new List<FleetSite>();
        var calls = new List<FleetCall>();
        void Person(string id, string zone, (double X, double Y) at, double from, bool drifts = false) =>
            sites.Add(new(id, zone, at.X, at.Y, "person", "none", 1.0, 1.5, 0, 1.0, from) { Person = true, Drifts = drifts });
        void Call(string id, double at, (double X, double Y) about, double std, string text, int people, double urgency, string? site, bool adrift = false) =>
            calls.Add(new(id, Math.Round(at), R(about.X + std * who.Gauss() * 0.8), R(about.Y + std * who.Gauss() * 0.8), std, text, people, urgency, site, Adrift: adrift));

        var yamac = Find("yamac-koyu", 40, 150, (x, y) => Drive(x, y));
        Person("kisi-yamac", "yamac-koyu", yamac, 0);
        Call("ihbar-1", who.In(15, 40), yamac, 30, "Yamaç Köyü'nde evi hasar gören biri yardım istiyor.", 1, 0.7, "kisi-yamac");
        var island = Find("cinar-adasi", 0, 90, (x, y) => b.IslandShore(x, y) < -3 && Boat(x, y));
        Person("kisi-ada", "cinar-adasi", island, 0);
        Call("ihbar-2", who.In(60, 140), island, 35, "Çınar Adası'nda mahsur kalan bir kişiden duman işareti görüldü.", 1, 0.9, "kisi-ada");
        var farm = Find("taskin-ovasi", 30, 170, (x, y) => Drive(x, y));
        Person("kisi-ova", "taskin-ovasi", farm, 0);
        Call("ihbar-3", who.In(260, 480), farm, 45, "Taşkın Ovası'ndaki çiftlikten bir telefon geldi, hat kesildi.", 2, 0.8, "kisi-ova");
        // A boat without an engine, in the river above the broken bridge. It drifts, and may strand on the way.
        var upstream = b.OnRiver("Birleşen Irmak", -who.In(640, 760));
        double off = who.In(-0.35, 0.35) * upstream.HalfWidthM;
        (double X, double Y) boat = (R(upstream.X - upstream.Ty * off), R(upstream.Y + upstream.Tx * off));
        double adrift = who.In(420, 700);
        Person("kisi-tekne", "irmak", boat, adrift, drifts: true);
        Call("ihbar-4", adrift + who.In(20, 60), boat, 40, "Kırık Köprü'nün üst tarafında motorsuz bir kayık sürükleniyor.", 1, 1.0, "kisi-tekne", adrift: true);
        var late = Find("karacam-koyu", 30, 190, (x, y) => Drive(x, y));
        double lateAt = who.In(1100, 1500);
        Person("kisi-karacam", "karacam-koyu", late, 0);
        Call("ihbar-6", lateAt, late, 35, "Karaçam Köyü yakınında bir yaralı olduğu bildirildi.", 1, 1.0, "kisi-karacam");
        // Nobody calls for this one. Only a look at the place finds them.
        var silent = Find("sessiz-kiyi", 8, 130, (x, y) => Boat(x, y) || Drive(x, y));
        Person("kisi-kiyi", "sessiz-kiyi", silent, 0);
        // Two calls that are wrong: one with nothing there, one with a tarpaulin that looks like somebody from the air.
        var nothing = Find(who.Chance(0.5) ? "taskin-ovasi" : "karacam-koyu", 60, 240, (x, y) => Drive(x, y) && Apart(sites, x, y, 90));
        Call("ihbar-5", who.In(500, 800), nothing, 35, "Tarlada hareketsiz biri görüldüğü söylendi.", 1, 0.6, null);
        var sheet = Find("yamac-koyu", 120, 290, (x, y) => Drive(x, y) && Apart(sites, x, y, 90));
        sites.Add(new("branda", "yamac-koyu", sheet.X, sheet.Y, "tarpaulin", "none", 0.8, -1.5, 0, 1.2));
        Call("ihbar-7", who.In(800, 1300), sheet, 25, "Yamaçta renkli bir örtünün yanında biri olabilir.", 1, 0.5, null);

        // ---- What changes on the way ----
        var fate = new Dice(seed, "events");
        Events(b, fate, kind, events, solids, sites);

        var zones = new[] { "yamac-koyu", "taskin-ovasi", "sessiz-kiyi", "karacam-koyu", "cinar-adasi" }.Select(Named).Select(p => new FleetZone(p.Id, R(p.X), R(p.Y), p.Id == "cinar-adasi" ? 130 : 240, p.Id == "cinar-adasi" ? 240 : 200)).ToArray();
        var shadows = kind == 0 ? Array.Empty<FleetShadow>() : [.. Enumerable.Range(0, kind + 1).Select(i => new FleetShadow(R(fate.In(-600, 600)), R(fate.In(-600, 600)), Math.Round(fate.In(90, 170)), 0.95))];
        const string source = "Scenario assumption: the vehicle profile names no battery capacity.";
        double heading = Math.Round(Math.Atan2(-river.Ty, -river.Tx) * 180 / Math.PI);
        return s with
        {
            BaseX = station.X, BaseY = station.Y, BaseMastZ = Math.Round(Z(station.X, station.Y) + 14, 1), Pad = pad, Dock = dock, SurfaceStage = dock, UnderwaterStage = water, RecoveryPoint = water,
            Zones = zones, Solids = [.. solids], Boats = [.. Logs(b, fate, kind)], Sites = [.. sites], Events = [.. events.OrderBy(e => e.DelayS).ThenBy(e => e.Id, StringComparer.Ordinal)], Calls = [.. calls.OrderBy(c => c.AtS)], Shadows = shadows,
            Supplies = [new(Arazi, 4), new(Mavera, 6)],
            Chargers = [new("istasyon-sarj", pad[0], pad[1], 3.5, 400, 0.88)],
            Vehicles =
            [
                new(Demirag, "Demirağ", "confluence_demirag_rescue_scout", pad[0], pad[1], pad[2], 90, 266, source, 10.0, 0.85, 0.25, 0.3, ["rf"]),
                new(Mavera, "Mavera", "confluence_mavera_rescue_support", dock[0], dock[1], 0, heading, 2400, source, 1.9, 0.85, 0.45, 1.6, ["rf", "acoustic"]) { Deck = new(2.6, 2.4, 0.55, 0.7, 150, 1.5, 400, 0.88) },
                new(Derun, "Derun", "confluence_derun_survey", water[0], water[1], -0.12, heading, 180, source, 0.7, 0.9, 0.15, 0.02, ["rf", "acoustic"]),
                new(Arazi, "Arazi", "confluence_arazi_logistics", R(wheels.X), R(wheels.Y), Z(wheels.X, wheels.Y), 0, 480, source, 2.0, 0.85, 0.3, 0.4, ["rf"])
            ],
            Links = new()
            {
                ["rf"] = new("air", 2200, 57600, 3e8, 0.03, 0.02, 0.02, 0.01, 0.0004, "Assumption: 57.6 kbit/s telemetry radio at 868 MHz; the land adds its loss (ITU-R P.526)"),
                ["acoustic"] = new("water", 600, 4800, 1500, 0.12, 0.08, 0.07, 0.02, 0.09, "Assumption: medium range acoustic modem")
            },
            Notes = ["All people, places and events are invented. Every number is an assumption of the simulation, not a measurement."]
        };
    }

    private static bool Apart(List<FleetSite> sites, double x, double y, double m) => !sites.Exists(q => Math.Pow(q.X - x, 2) + Math.Pow(q.Y - y, 2) < m * m);

    private static bool Around(double x, double y, double r, Func<double, double, bool> fits)
    {
        for (double d = 0; d <= r; d += 1.5) for (int k = 0; k < 16; k++) if (fits(x + d * Math.Cos(k * Math.PI / 8), y + d * Math.Sin(k * Math.PI / 8))) return true;
        return false;
    }

    private static (double X, double Y) Free(RiverBasin b, double x, double y, double within, double clear)
    {
        for (double r = 0; r <= within; r += 3)
            for (int k = 0; k < 24; k++)
            {
                double px = x + r * Math.Cos(k * Math.PI / 12), py = y + r * Math.Sin(k * Math.PI / 12);
                if (b.GroundZ(px, py) > 1.4 && b.Slope(px, py) < 0.08 && b.CoverAt(px, py) != BasinCover.Forest && b.Buildings.All(h => Math.Pow(h.X - px, 2) + Math.Pow(h.Y - py, 2) > Math.Pow(h.RadiusM + clear, 2))) return (px, py);
            }
        throw new InvalidDataException("No level place at the station");
    }

    private static double Side(RiverPoint r, BasinPlace p) => Math.Sign((p.X - r.X) * -r.Ty + (p.Y - r.Y) * r.Tx);

    private static RiverPoint Nearest(RiverBasin b, string river, double x, double y) =>
        b.Rivers.First(r => r.Name == river).Points.MinBy(p => (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));

    /// <summary>
    /// The broken bridge lies in the river: beams that stand on the bed, and pieces that hang from them into the water. One gap is wide enough for a hull of
    /// 2.6 m. Nobody knows where it is, and most of what closes the rest lies below the surface.
    /// </summary>
    private static void Wreck(RiverBasin b, Dice dice, List<FleetSolid> solids)
    {
        var bridge = b.Bridges.First(q => q.Id == "kirik-kopru");
        double gap = dice.In(-0.35, 0.35) * bridge.HalfLengthM;
        int n = 0;
        for (double u = -bridge.HalfLengthM + 6; u < bridge.HalfLengthM - 6; u += dice.In(4.5, 6))
        {
            double side = dice.In(-3, 3), x = bridge.X + bridge.AlongX * u - bridge.AlongY * side, y = bridge.Y + bridge.AlongY * u + bridge.AlongX * side, bed = b.GroundZ(x, y);
            if (Math.Abs(u - gap) < 9 || bed > -0.5) continue;
            bool hangs = dice.Chance(0.35) && bed < -4;
            solids.Add(new($"enkaz-{++n}", "wreck", Math.Round(x, 1), Math.Round(y, 1), Math.Round(dice.In(1.9, 2.8), 1), Math.Round(hangs ? -1.7 : bed - 0.5, 1), Math.Round(dice.Chance(0.4) ? dice.In(0.3, 1.8) : dice.In(-1.1, -0.4), 1), false));
        }
    }

    /// <summary>Tree trunks that the flood brings. They go with the water and have no transponder.</summary>
    private static IEnumerable<FleetBoat> Logs(RiverBasin b, Dice dice, int kind)
    {
        for (int i = 0; i < 2 + 2 * kind; i++)
        {
            string river = i % 3 == 2 ? "Kuzey Kolu" : "Birleşen Irmak";
            double lane = dice.In(-0.4, 0.4), from = dice.In(-780, -600), speed = Math.Round(dice.In(0.35, 0.55) * Math.Pow(1.15 + 0.4 * kind, 0.4), 2);
            var course = new List<double[]>();
            for (double at = from; at <= (river == "Kuzey Kolu" ? -40 : 760); at += 40)
            {
                // Under the broken bridge everything goes through the middle of the stream or stays there; these begin below it.
                if (river == "Birleşen Irmak" && at < -470) continue;
                var p = b.OnRiver(river, at);
                double side = lane * p.HalfWidthM * (at is > 350 and < 660 ? 0.2 : 1);
                if (at is > 350 and < 660 && river == "Birleşen Irmak") { var n = b.Places.First(q => q.Id == "darbogaz"); if (Math.Abs(at - 500) < 60) { course.Add([n.X, n.Y]); continue; } }
                double x = p.X - p.Ty * side, y = p.Y + p.Tx * side;
                if (b.GroundZ(x, y) < -1) course.Add([Math.Round(x, 1), Math.Round(y, 1)]);
            }
            if (course.Count > 2) yield return new($"govde-{i + 1}", "log", Math.Round(dice.In(1.8, 3.2), 1), 0.5, 0.25, 0.3, speed, [.. course], false, Math.Round(dice.In(0, 1800)), false);
        }
    }

    private static void Events(RiverBasin b, Dice dice, int kind, List<FleetEvent> events, List<FleetSolid> solids, List<FleetSite> sites)
    {
        void Add(string id, string what, double at, double lasts, string? target = null, double a = 0, double c = 0, double d = 0) => events.Add(new(id, what, "time", Math.Round(at), Math.Round(lasts), target, Math.Round(a, 2), Math.Round(c, 2), Math.Round(d, 2)));
        // A slope gives way where it stands steep over a road of the ring.
        var steep = b.Roads.Where(r => r.Line.All(p => Math.Abs(p[0]) < HalfM && Math.Abs(p[1]) < HalfM)).SelectMany(r => r.Line.Skip(4).SkipLast(4)
            .Select(p => (Road: r, X: p[0], Y: p[1], Steep: Enumerable.Range(0, 12).Max(k => b.GroundZ(p[0] + 35 * Math.Cos(k * Math.PI / 6), p[1] + 35 * Math.Sin(k * Math.PI / 6)) - b.GroundZ(p[0], p[1])))))
            .Where(p => Apart(sites, p.X, p.Y, 45) && b.Bridges.All(q => Math.Pow(q.X - p.X, 2) + Math.Pow(q.Y - p.Y, 2) > Math.Pow(q.HalfLengthM + 30, 2)) && b.Places[0] is var home && Math.Pow(home.X - p.X, 2) + Math.Pow(home.Y - p.Y, 2) > 100 * 100)
            .OrderByDescending(p => p.Steep).ToArray();
        void Slide(string id, double at)
        {
            if (steep.Length == 0) return;
            var s = steep[dice.Of(Math.Max(1, steep.Length / 3))];
            var (gx, gy) = b.Gradient(s.X, s.Y);
            double g = Math.Max(1e-6, Math.Sqrt(gx * gx + gy * gy)), ux = gx / g, uy = gy / g;
            Add(id, "Landslide", at, 0);
            for (int i = -4; i <= 4; i++)
            {
                double x = s.X + ux * i * 5.5, y = s.Y + uy * i * 5.5, z = b.GroundZ(x, y);
                if (z < -0.5) continue;
                solids.Add(new($"{id}-{i + 5}", "landslide", Math.Round(x, 1), Math.Round(y, 1), 3.6, Math.Round(z - 1, 1), Math.Round(z + 1.6, 1), false) { AppearsWith = id });
            }
        }
        double When(double a, double z) => dice.In(a, z);
        Slide("heyelan-1", When(150, 700));
        Add("saganak", "Rain", When(200, 1200), dice.In(600, 1200), a: dice.In(4, 9) + 6 * kind);
        Add("ruzgar", "Wind", When(300, 1800), dice.In(300, 700), a: dice.In(-1, 1) * (2.5 + kind), c: dice.In(-1, 1) * (2.5 + kind));
        if (dice.Chance(0.6)) Add("uydu-arazi", "GnssDegraded", When(500, 2000), dice.In(60, 160), Arazi, dice.In(2, 5));
        if (dice.Chance(0.5)) Add("uydu-demirag", "GnssDegraded", When(500, 2000), dice.In(40, 90), Demirag, dice.In(1.5, 3));
        if (kind >= 1)
        {
            Slide("heyelan-2", When(900, 1900));
            Add("telsiz-kesinti", "RfOutage", When(500, 1700), dice.In(60, 140), a: 0.97);
            Add("sis", "Fog", When(300, 1500), dice.In(500, 900), a: dice.In(500, 1200));
            if (dice.Chance(0.6)) Add("lidar-arazi", "SensorLost", When(600, 1900), dice.In(60, 200), Arazi + "/lidar");
            if (dice.Chance(0.5)) Add("akustik-gurultu", "AcousticNoise", When(300, 1500), dice.In(100, 240), a: 0.6);
        }
        if (kind >= 2)
        {
            Add("taskin-dalgasi", "Flood", When(400, 1100), dice.In(1500, 2200), a: dice.In(0.7, 1.2));
            Add("tas-kopru-down", "BridgeDown", When(700, 1900), 0, "tas-kopru");
            Add("dalga", "Waves", When(500, 1500), dice.In(600, 1200), a: dice.In(0.18, 0.28), c: 2.2, d: 200);
            if (dice.Chance(0.6)) Add("itici-mavera", "ActuatorWeak", When(600, 2000), 0, Mavera, dice.Chance(0.5) ? 0 : 1, dice.In(0.55, 0.8));
            if (dice.Chance(0.5)) Add("kamera-demirag", "SensorLost", When(900, 2100), dice.In(120, 360), Demirag + "/aerial-camera");
            if (dice.Chance(0.4)) Add("batarya-demirag", "EnergyDrop", When(500, 1800), 60, Demirag, dice.In(25, 55));
        }
    }
}
