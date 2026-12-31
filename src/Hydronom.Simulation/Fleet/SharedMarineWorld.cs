using Hydronom.Core.Domain;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Scenarios;

namespace Hydronom.Simulation.Fleet;

/// <summary>True state of a vehicle, as its own Runtime integrated it. Only the simulated world sees it.</summary>
public readonly record struct VehicleTruth(Vec3 Position, Vec3 Velocity, double YawDeg, double RadiusM, double HalfHeightM, bool Rotors);

/// <summary>
/// One echo or sight of a geometric sensor model, relative to the vehicle. It is computed from the geometry of the world with noise, field of view, range
/// and masking. It is not image processing and no trained model takes part.
/// </summary>
/// <param name="Kind">"obstacle", "mark" (surface mark), "object" (thing on the bottom), "transponder".</param>
/// <param name="WidthM">Seen width of an obstacle.</param>
/// <param name="Score">How much it looks like a real anomaly. Mean and spread depend on the site and the range.</param>
public readonly record struct GeometricReturn(string Sensor, string Kind, double RangeM, double BearingDeg, double ElevationDeg, double WidthM, double Score, string? Label);

/// <param name="Height">True when the return is of the kind "transponder": the peer that answered.</param>
public sealed record VehicleSurroundings(double FlowEastMps, double FlowNorthMps, Vec3 ForceWorldN, double GroundZ, GeometricReturn[] Returns, string[] Swept)
{
    /// <summary>How far one can see, as a camera measures it from the contrast in its picture, with an error. Null when no camera looked.</summary>
    public double? VisibilityM { get; init; }
}

public sealed record WorldContactEvent(double AtS, string VehicleId, string OtherId, string Kind, double SeparationM, Vec3 Position)
{
    /// <summary>Downward speed just before an aircraft touched the ground or the sea. Null for every other contact.</summary>
    public double? ImpactMps { get; init; }
}

/// <summary>
/// How hard an aircraft may touch down. The limits are the smallest descent speed that light aircraft must be built for (CS-23.473: 7 ft/s) and 1.2 times that,
/// where the reserve of the gear ends (CS-23.723). They are an assumption for a vehicle without a figure of its own.
/// </summary>
public static class TouchdownRule
{
    public const double DesignMps = 2.13, ReserveMps = 2.56;

    /// <summary>"Collision" for a crash and for every contact with the sea, "HardLanding" beyond the design speed, null for a normal landing.</summary>
    public static string? Judge(double downMps, bool overSea) => overSea || downMps > ReserveMps ? "Collision" : downMps > DesignMps ? "HardLanding" : null;
}
public sealed record ActiveFleetEvent(FleetEvent Event, double StartS, double EndS);

/// <summary>
/// The one world of all vehicles: ground, solids, boats, sea and air, with one clock and one seed. It tells each vehicle what acts on its hull and what its
/// sensors return, and it alone judges contacts between the true bodies.
/// </summary>
public sealed class SharedMarineWorld
{
    private const double Degrees = 180 / Math.PI, AirDensity = 1.225;
    public const double NearMissSurfaceM = 3.0, NearMissAirM = 6.0;
    private readonly FleetScenario _s;
    private readonly int _seed;
    private readonly Dictionary<string, Random> _randoms = [];
    private readonly Dictionary<(string, string), double> _nextLook = [];
    private readonly Dictionary<string, VehicleTruth> _truth = [];
    private readonly Dictionary<(string, string), double> _contact = [];
    private readonly List<(double At, string Trigger)> _signals = [];
    private readonly List<ActiveFleetEvent> _started = [];
    private ScenarioEventEngine _engine;
    private ScenarioEnvironmentEvaluation _sky;
    private double _skyAt = double.NegativeInfinity;

    public SharedMarineWorld(FleetScenario scenario, int seed)
    {
        (_s, _seed) = (scenario, seed);
        _engine = BuildEngine();
        _sky = _engine.Evaluate(new(0, Vec3.Zero));
    }

    public FleetScenario Scenario => _s;
    public double Time { get; private set; }
    public List<WorldContactEvent> Contacts { get; } = [];
    public IReadOnlyList<ActiveFleetEvent> Started => _started;
    public IEnumerable<ActiveFleetEvent> Active => _started.Where(e => Time < e.EndS);
    public OceanEnvironmentField Ocean => _sky.Ocean;
    public DynamicAtmosphereField Air => _sky.Atmosphere;
    public double MinVehicleSeparationM { get; private set; } = double.PositiveInfinity;
    public double MinObstacleSeparationM { get; private set; } = double.PositiveInfinity;

    private Random Dice(string name)
    {
        if (_randoms.TryGetValue(name, out var r)) return r;
        unchecked
        {
            uint h = 2166136261u ^ (uint)_seed;
            foreach (char c in name) h = (h ^ c) * 16777619u;
            return _randoms[name] = new Random((int)(h & 0x7fffffff));
        }
    }

    private static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    private ScenarioEventEngine BuildEngine()
    {
        var sea = _s.Sea;
        var list = new List<ScenarioEventSpec>
        {
            new("base-waves", ScenarioEventKind.WaveStateChange, 0, ScalarValueA: sea.SignificantWaveM, ScalarValueB: sea.WavePeriodS, ScalarValueC: sea.WaveDirectionDeg / Degrees)
        };
        foreach (var e in _started)
        {
            // Wind and current come and go with a ramp, so nothing jumps.
            double ramp = Math.Min(60, Math.Max(5, (e.EndS - e.StartS) / 4));
            void Ramp(ScenarioEventKind kind)
            {
                list.Add(new(e.Event.Id, kind, e.StartS, e.StartS + ramp, TargetVectorWorld: new(e.Event.A, e.Event.B, 0)));
                list.Add(new(e.Event.Id + "-end", kind, e.EndS, e.EndS + ramp, TargetVectorWorld: new(-e.Event.A, -e.Event.B, 0)));
            }
            switch (e.Event.Kind)
            {
                case "Wind": Ramp(ScenarioEventKind.WindRamp); break;
                case "Current": Ramp(ScenarioEventKind.CurrentRamp); break;
                case "Waves": list.Add(new(e.Event.Id, ScenarioEventKind.WaveStateChange, e.StartS, e.EndS, ScalarValueA: e.Event.A, ScalarValueB: e.Event.B, ScalarValueC: e.Event.C / Degrees)); break;
                case "Visibility": list.Add(new(e.Event.Id, ScenarioEventKind.VisibilityChange, e.StartS, e.EndS, ScalarValueA: e.Event.A)); break;
            }
        }
        return new((ulong)(uint)_seed + 1, list, new(sea.WindEastMps, sea.WindNorthMps, 0), new(sea.CurrentEastMps, sea.CurrentNorthMps, 0), sea.VisibilityM, waterDepthM: _s.DeepestM);
    }

    /// <summary>Tells the world that the operation reached a state, for example "phase:SurfaceVerification". Events wait for such signals.</summary>
    public void Signal(string trigger)
    {
        if (!_signals.Exists(s => s.Trigger == trigger)) _signals.Add((Time, trigger));
    }

    private void StartEvents()
    {
        bool sky = false;
        foreach (var e in _s.Events)
        {
            if (_started.Exists(a => a.Event.Id == e.Id)) continue;
            double from = double.PositiveInfinity;
            if (e.Trigger == "time") from = 0;
            else foreach (var (at, trigger) in _signals) if (trigger.StartsWith(e.Trigger, StringComparison.Ordinal)) { from = at; break; }
            if (Time < from + e.DelayS) continue;
            _started.Add(new(e, Time, e.DurationS > 0 ? Time + e.DurationS : double.PositiveInfinity));
            sky |= e.Kind is "Wind" or "Current" or "Waves" or "Visibility";
        }
        if (sky) (_engine, _skyAt) = (BuildEngine(), double.NegativeInfinity);
    }

    public bool IsActive(string kind, string? target = null) => Active.Any(e => e.Event.Kind == kind && (e.Event.Target is null || e.Event.Target == target));

    public void Advance(double time, IReadOnlyDictionary<string, VehicleTruth> truth)
    {
        Time = time;
        foreach (var (id, t) in truth) _truth[id] = t;
        StartEvents();
        if (time - _skyAt >= 0.5) (_sky, _skyAt) = (_engine.Evaluate(new(time, Vec3.Zero)), time);
        CheckContacts();
    }

    // ---- Boats and sites ----

    public (Vec3 Position, Vec3 Velocity, bool Present) BoatAt(FleetBoat b, double time)
    {
        double left = Math.Max(0, time - b.StartS) * b.SpeedMps;
        int n = b.Course.Length;
        double total = 0;
        double Leg(int i) => Math.Sqrt(Math.Pow(b.Course[(i + 1) % n][0] - b.Course[i][0], 2) + Math.Pow(b.Course[(i + 1) % n][1] - b.Course[i][1], 2));
        int legs = b.Loop ? n : n - 1;
        for (int i = 0; i < legs; i++) total += Leg(i);
        if (!b.Loop && left >= total) return (new(b.Course[^1][0], b.Course[^1][1], 0), Vec3.Zero, false);
        left %= total;
        for (int i = 0; i < legs; i++)
        {
            double length = Leg(i);
            if (left <= length)
            {
                double k = left / length, dx = b.Course[(i + 1) % n][0] - b.Course[i][0], dy = b.Course[(i + 1) % n][1] - b.Course[i][1];
                return (new(b.Course[i][0] + dx * k, b.Course[i][1] + dy * k, 0), time < b.StartS ? Vec3.Zero : new Vec3(dx / length, dy / length, 0) * b.SpeedMps, true);
            }
            left -= length;
        }
        return (new(b.Course[0][0], b.Course[0][1], 0), Vec3.Zero, true);
    }

    public bool Present(FleetSite site) => site.AppearsWith is { } e ? _started.Exists(a => a.Event.Id == e) : Time >= site.AppearsAtS;

    // ---- What acts on a hull ----

    public VehicleSurroundings Surroundings(string id, string[] sensors)
    {
        var me = _truth[id];
        double ground = _s.GroundZ(me.Position.X, me.Position.Y);
        Vec3 flow, force = Vec3.Zero;
        var spec = _s.Vehicles.First(v => v.Id == id);
        if (me.Rotors && me.Position.Z > 0.5)
        {
            flow = Air.Sample(me.Position, Time).TotalWindWorldMps;
        }
        else
        {
            bool wetDeep = me.Position.Z < -0.6;
            flow = me.Rotors ? Vec3.Zero : Ocean.GetWaterVelocityWorldMps(new(me.Position.X, me.Position.Y, Math.Min(me.Position.Z, -0.2)), Time);
            if (!wetDeep && !me.Rotors)
            {
                var wind = Air.Sample(new(me.Position.X, me.Position.Y, 2), Time).TotalWindWorldMps - me.Velocity;
                double push = 0.5 * AirDensity * 1.1 * spec.WindAreaM2 * Math.Sqrt(wind.X * wind.X + wind.Y * wind.Y);
                force += new Vec3(wind.X * push, wind.Y * push, 0) + Wakes(me);
            }
        }
        var returns = Look(id, me, spec, sensors, out var swept);
        double? sight = swept.Any(s => s is "aerial-camera" or "surface-camera") ? Air.MeteorologicalVisibilityM * Math.Exp(0.1 * Gauss(Dice($"{id}/contrast"))) : null;
        return new(flow.X, flow.Y, force, ground, returns, swept) { VisibilityM = sight };
    }

    /// <summary>Push of the wake of a boat, and of the rotors of an aircraft low above the water.</summary>
    private Vec3 Wakes(VehicleTruth me)
    {
        var sum = Vec3.Zero;
        foreach (var b in _s.Boats)
        {
            var (p, v, here) = BoatAt(b, Time);
            if (!here || v.Length < 0.5) continue;
            var d = me.Position - p;
            double along = (d.X * v.X + d.Y * v.Y) / v.Length, side = (-d.X * v.Y + d.Y * v.X) / v.Length;
            if (along > 0 || along < -60 || Math.Abs(side) > 6 - along * 0.35) continue;
            double strength = 0.9 * b.BeamM * v.Length * Math.Exp(along / 30);
            sum += new Vec3(-v.Y, v.X, 0) * (Math.Sign(side) * strength / v.Length * (0.6 + 0.4 * Math.Sin(2 * Math.PI * (Time / 2.2 + along / 6))));
        }
        foreach (var o in _truth.Values)
        {
            if (!o.Rotors || o.Position.Z is < 0.5 or > 12) continue;
            double dx = me.Position.X - o.Position.X, dy = me.Position.Y - o.Position.Y, d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 10 && d > 0.1) sum += new Vec3(dx / d, dy / d, 0) * (9 * (1 - d / 10) * (1 - o.Position.Z / 12));
        }
        return sum;
    }

    // ---- Geometric sensors ----

    private readonly record struct Body(string Id, Vec3 Position, double Radius, double Bottom, double Top);

    private IEnumerable<Body> Bodies(string self)
    {
        foreach (var o in _s.Solids) yield return new(o.Id, new(o.X, o.Y, 0), o.RadiusM, o.BottomZ, o.TopZ);
        foreach (var b in _s.Boats) if (BoatAt(b, Time) is { Present: true } at) yield return new(b.Id, at.Position, b.LengthM / 2, -b.DraftM, b.HeightM);
        foreach (var (id, t) in _truth) if (id != self) yield return new(id, t.Position, t.RadiusM, t.Position.Z - t.HalfHeightM, t.Position.Z + t.HalfHeightM);
    }

    private bool Due(string id, string sensor, double hz)
    {
        if (IsActive("SensorLost", $"{id}/{sensor}")) return false;
        var key = (id, sensor);
        if (Time < _nextLook.GetValueOrDefault(key) - 1e-9) return false;
        _nextLook[key] = Time + 1 / hz;
        return true;
    }

    private GeometricReturn[] Look(string id, VehicleTruth me, FleetVehicleSpec spec, string[] sensors, out string[] swept)
    {
        var found = new List<GeometricReturn>();
        var used = new List<string>();
        foreach (string s in sensors)
            switch (s)
            {
                case "lidar" when Due(id, s, 5): used.Add(s); Echoes(id, me, s, 35 * Clear(35), 120, 0.4, found); break;
                case "sonar" when me.Position.Z < 0.1 && Due(id, s, 4):
                    used.Add(s);
                    Echoes(id, me, s, 30, 65, 0, found);
                    BottomObjects(id, me, s, 30, 65, 4.5, found);
                    break;
                case "underwater-camera" when me.Position.Z < -0.5 && Due(id, s, 2): used.Add(s); BottomObjects(id, me, s, Math.Min(6, _s.Sea.WaterVisibilityM), 45, 1.4, found); break;
                case "surface-camera" when Due(id, s, 2): used.Add(s); Marks(id, me, s, found); break;
                case "aerial-camera" when me.Position.Z > 8 && Due(id, s, 2): used.Add(s); Aerial(id, me, s, found); break;
                case "transponder" when me.Position.Z < 0.3 && Due(id, s, 0.2): used.Add(s); Transponder(id, me, s, found); break;
            }
        swept = [.. used];
        return [.. found];
    }

    private double Clear(double range) => Math.Clamp(Air.MeteorologicalVisibilityM / (8 * range), 0.15, 1);

    private static double Turn(double deg) { deg %= 360; return deg > 180 ? deg - 360 : deg <= -180 ? deg + 360 : deg; }

    private void Echoes(string id, VehicleTruth me, string sensor, double range, double halfFov, double eyeAbove, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}");
        double eye = me.Position.Z + eyeAbove;
        var seen = new List<(double Range, double Bearing, double Half, Body Body)>();
        foreach (var b in Bodies(id))
        {
            // The beam is flat with some height, so it meets a body that reaches near its level.
            if (b.Top < eye - 1.2 || b.Bottom > eye + 1.2) continue;
            double dx = b.Position.X - me.Position.X, dy = b.Position.Y - me.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), near = d - b.Radius;
            if (near > range || d < 0.05) continue;
            double bearing = Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg), half = d > b.Radius ? Math.Asin(b.Radius / d) * Degrees : 90;
            if (Math.Abs(bearing) - half > halfFov) continue;
            seen.Add((Math.Max(0.1, near), bearing, half, b));
        }
        foreach (var e in seen.OrderBy(e => e.Range))
        {
            // Hidden behind something nearer.
            if (seen.Any(o => o.Range < e.Range - 0.5 && o.Bearing - o.Half <= e.Bearing - e.Half + 0.2 && o.Bearing + o.Half >= e.Bearing + e.Half - 0.2)) continue;
            double miss = 0.01 + 0.05 * Math.Pow(e.Range / range, 4);
            bool gone = dice.NextDouble() < miss;
            double r = e.Range + Gauss(dice) * (sensor == "sonar" ? 0.12 + 0.01 * e.Range : 0.04), b = e.Bearing + Gauss(dice) * (sensor == "sonar" ? 1.0 : 0.3), w = 2 * e.Body.Radius * (1 + 0.05 * Gauss(dice));
            if (!gone) found.Add(new(sensor, "obstacle", Math.Max(0.05, r), Turn(b), 0, Math.Max(0.1, w), 0, null));
        }
    }

    private void Marks(string id, VehicleTruth me, string sensor, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}");
        double range = 45 * Clear(45);
        foreach (var site in _s.Sites)
        {
            double dx = site.X - me.Position.X, dy = site.Y - me.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), b = Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg);
            double roll = dice.NextDouble(), n1 = Gauss(dice), n2 = Gauss(dice), n3 = Gauss(dice);
            if (!Present(site) || d > range || Math.Abs(b) > 45 || roll > 0.92 - 0.5 * d / range) continue;
            // Waves and distance make the view of the surface worse.
            double spread = 0.9 + d / 25;
            found.Add(new(sensor, "mark", Math.Max(0.5, d + n1 * (0.3 + 0.03 * d)), Turn(b + n2 * 0.8), 0, 2 * site.MarkRadiusM, site.SurfaceSignature + n3 * spread, null));
        }
    }

    private void Aerial(string id, VehicleTruth me, string sensor, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}");
        double h = me.Position.Z, half = 35, clear = Clear(h);
        void Add(double x, double y, double width, double score)
        {
            double dx = x - me.Position.X, dy = y - me.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), off = Math.Atan2(d, h) * Degrees;
            if (off > half) return;
            found.Add(new(sensor, "mark", Math.Sqrt(d * d + h * h) * (1 + 0.004 * Gauss(dice)), Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg + Gauss(dice) * 1.0), off - 90 + Gauss(dice) * 0.7, width, score, null));
        }
        foreach (var site in _s.Sites)
        {
            double roll = dice.NextDouble(), n = Gauss(dice);
            if (Present(site) && roll < 0.75 * clear) Add(site.X, site.Y, 2 * site.MarkRadiusM, site.AerialSignature + n * (1.0 + h / 60));
        }
        // Sun glint: a short false mark at a random place.
        if (dice.NextDouble() < 0.004) Add(me.Position.X + (dice.NextDouble() - 0.5) * h, me.Position.Y + (dice.NextDouble() - 0.5) * h, 3, 0.8 + Gauss(dice));
    }

    private void BottomObjects(string id, VehicleTruth me, string sensor, double range, double halfFov, double spreadAtRange, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}/objects");
        foreach (var site in _s.Sites)
        {
            double z = _s.GroundZ(site.X, site.Y) + 0.5;
            double dx = site.X - me.Position.X, dy = site.Y - me.Position.Y, dz = z - me.Position.Z, flat = Math.Sqrt(dx * dx + dy * dy), d = Math.Sqrt(flat * flat + dz * dz);
            double b = Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg), e = Math.Atan2(dz, Math.Max(0.1, flat)) * Degrees;
            double roll = dice.NextDouble(), n1 = Gauss(dice), n2 = Gauss(dice), n3 = Gauss(dice), mix = dice.NextDouble();
            if (site.ObjectKind == "none" || !Present(site) || d > range || Math.Abs(b) > halfFov || e is < -60 or > 25 || roll > 0.95 - 0.6 * d / range) continue;
            // At close range the kind can mostly be told, but not always.
            string label = mix < 0.85 - 0.5 * d / range ? site.ObjectKind : "unclear";
            found.Add(new(sensor, "object", Math.Max(0.3, d + n1 * (0.1 + 0.015 * d)), Turn(b + n2 * 1.2), e, 1.5, site.UnderwaterSignature + n3 * (0.7 + spreadAtRange * d / range), label));
        }
    }

    private void Transponder(string id, VehicleTruth me, string sensor, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}");
        foreach (var v in _s.Vehicles)
        {
            if (v.Id == id || !v.Links.Contains("acoustic") || !_truth.TryGetValue(v.Id, out var o) || o.Position.Z > -0.6) continue;
            var d = o.Position - me.Position;
            double range = d.Length, roll = dice.NextDouble(), n1 = Gauss(dice), n2 = Gauss(dice);
            if (range > 450 || range < 1 || roll < 0.08 + 0.4 * Math.Pow(range / 450, 3) + (IsActive("AcousticNoise") ? 0.5 : 0)) continue;
            found.Add(new(sensor, "transponder", range + n1 * (0.4 + 0.004 * range), Turn(Math.Atan2(d.Y, d.X) * Degrees - me.YawDeg + n2 * 1.2), Math.Asin(d.Z / range) * Degrees, 0, 0, v.Id));
        }
    }

    // ---- Contacts between true bodies ----

    private void CheckContacts()
    {
        foreach (var (id, me) in _truth)
        {
            bool air = me.Position.Z > 1 && me.Rotors, parked = me.Rotors && me.Position.Z < _s.GroundZ(me.Position.X, me.Position.Y) + 0.6;
            double low = me.Position.Z - me.HalfHeightM, high = me.Position.Z + me.HalfHeightM;
            foreach (var b in Bodies(id))
            {
                bool vehicle = _truth.ContainsKey(b.Id);
                if (vehicle && string.CompareOrdinal(id, b.Id) > 0) continue; // Each pair once.
                double dx = b.Position.X - me.Position.X, dy = b.Position.Y - me.Position.Y;
                double flat = Math.Max(0, Math.Sqrt(dx * dx + dy * dy) - b.Radius - me.RadiusM), tall = Math.Max(0, Math.Max(low - b.Top, b.Bottom - high));
                double gap = Math.Sqrt(flat * flat + tall * tall);
                if (vehicle) MinVehicleSeparationM = Math.Min(MinVehicleSeparationM, gap); else if (!parked) MinObstacleSeparationM = Math.Min(MinObstacleSeparationM, gap);
                Note(id, me, b.Id, gap <= 0 ? "Collision" : gap < (air ? NearMissAirM : b.Radius > 1.9 || vehicle ? NearMissSurfaceM : 0.8) ? "NearMiss" : null, gap);
            }
            if (me.Rotors) { TouchDown(id, me); continue; }
            double under = low - _s.GroundZ(me.Position.X, me.Position.Y);
            Note(id, me, "ground", under <= 0 ? "Grounding" : null, under);
        }
    }

    private readonly Dictionary<string, Vec3> _flying = [];
    /// <summary>Where an aircraft that touches the ground was one step before, and whether its contact with the sea is noted already.</summary>
    private readonly Dictionary<string, (Vec3 At, bool Sea)> _down = [];

    /// <summary>The hull of an aircraft meets the ground or the water with the speed that it had one step before.</summary>
    private void TouchDown(string id, VehicleTruth me)
    {
        double ground = _s.GroundZ(me.Position.X, me.Position.Y), height = me.Position.Z - Math.Max(0, ground);
        if (height > 0.02)
        {
            if (height > 0.3 || _flying.ContainsKey(id)) _flying[id] = me.Velocity;
            if (height > 0.3) _down.Remove(id);
            return;
        }
        if (!_flying.Remove(id, out var before))
        {
            Slide(id, me);
            return;
        }
        double down = Math.Max(0, Math.Max(-before.Z, -me.Velocity.Z));
        bool sea = _s.IsSea(me.Position.X, me.Position.Y);
        if (TouchdownRule.Judge(down, sea) is { } kind) Contacts.Add(new(Time, id, sea ? "sea" : "ground", kind, 0, me.Position) { ImpactMps = Math.Round(down, 2) });
        _down[id] = (me.Position, sea);
    }

    /// <summary>
    /// The first contact says nothing about where the aircraft comes to rest. One that touches its pad and slides over the edge is in the sea all the same, so the
    /// whole way on the ground is looked at, in pieces shorter than any step between pad, beach and water.
    /// </summary>
    private void Slide(string id, VehicleTruth me)
    {
        if (!_down.TryGetValue(id, out var last)) return;
        var way = me.Position - last.At;
        double length = Math.Sqrt(way.X * way.X + way.Y * way.Y);
        bool sea = last.Sea;
        for (int i = 1, n = Math.Max(1, (int)Math.Ceiling(length / 0.05)); i <= n && !sea && length > 1e-6; i++)
        {
            var at = last.At + way * ((double)i / n);
            if (!_s.IsSea(at.X, at.Y)) continue;
            sea = true;
            Contacts.Add(new(Time, id, "sea", "Collision", 0, at) { ImpactMps = Math.Round(Math.Sqrt(me.Velocity.X * me.Velocity.X + me.Velocity.Y * me.Velocity.Y), 2) });
        }
        _down[id] = (me.Position, sea);
    }

    private void Note(string id, VehicleTruth me, string other, string? kind, double gap)
    {
        var key = (id, other + "/" + kind);
        if (kind is null) return;
        // One event per meeting: a new one only after ten quiet seconds.
        if (!_contact.TryGetValue(key, out double last) || Time - last > 10) Contacts.Add(new(Time, id, other, kind, gap, me.Position));
        _contact[key] = Time;
    }
}
