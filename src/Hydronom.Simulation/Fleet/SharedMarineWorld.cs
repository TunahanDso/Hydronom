using Hydronom.Core.Domain;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Scenarios;

namespace Hydronom.Simulation.Fleet;

/// <summary>True state of a vehicle, as its own Runtime integrated it. Only the simulated world sees it.</summary>
public readonly record struct VehicleTruth(Vec3 Position, Vec3 Velocity, double YawDeg, double RadiusM, double HalfHeightM, bool Rotors)
{
    /// <summary>Stands on wheels. Water is then no place for it.</summary>
    public bool Wheels { get; init; }
    public double TiltDeg { get; init; }
    /// <summary>Stands on the deck of this boat. The two touch then on purpose.</summary>
    public string? OnDeckOf { get; init; }
    /// <summary>The boat has opened its deck and waits for an aircraft.</summary>
    public bool DeckOpen { get; init; }
    /// <summary>Half the length and half the beam of a floating hull. Zero: only its middle is looked at when it comes near the bottom.</summary>
    public double HalfLengthM { get; init; }
    public double HalfBeamM { get; init; }
    /// <summary>Needed for the push of something solid. Zero: not known, and then nothing is pushed.</summary>
    public double MassKg { get; init; }
}

/// <summary>
/// One echo or sight of a geometric sensor model, relative to the vehicle. It is computed from the geometry of the world with noise, field of view, range
/// and masking. It is not image processing and no trained model takes part.
/// </summary>
/// <param name="Kind">"obstacle", "mark" (surface mark), "object" (thing on the bottom), "transponder".</param>
/// <param name="WidthM">Seen width of an obstacle.</param>
/// <param name="Score">How much it looks like a real anomaly. Mean and spread depend on the site and the range.</param>
public readonly record struct GeometricReturn(string Sensor, string Kind, double RangeM, double BearingDeg, double ElevationDeg, double WidthM, double Score, string? Label)
{
    public double? TurnDeg { get; init; }
}

/// <param name="Height">True when the return is of the kind "transponder": the peer that answered.</param>
public sealed record VehicleSurroundings(double FlowEastMps, double FlowNorthMps, Vec3 ForceWorldN, double GroundZ, GeometricReturn[] Returns, string[] Swept)
{
    /// <summary>How far one can see, as a camera measures it from the contrast in its picture, with an error. Null when no camera looked.</summary>
    public double? VisibilityM { get; init; }
    /// <summary>Slope of the ground, grip and rolling resistance. Null at sea.</summary>
    public (double SlopeEast, double SlopeNorth, double Grip, double Rolling)? Tyre { get; init; }
    /// <summary>The waves under a hull: height, slope and rise of the surface. Null at sea, where the hulls lie on the mean surface.</summary>
    public (double Z, double SlopeEast, double SlopeNorth, double Rate)? Surface { get; init; }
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
        (_s, _seed, _land) = (scenario, seed, scenario.Land);
        if (scenario.Basin is { } basin) _state = (_weather = new(basin)).At(0);
        _engine = BuildEngine();
        _sky = _engine.Evaluate(new(0, Vec3.Zero));
    }

    private readonly Basin.RiverBasin? _land;
    private readonly Basin.BasinWeather? _weather;
    private Basin.BasinState _state;
    private readonly Dictionary<string, Vec3> _siteAt = [];
    private double _sitesAt;

    /// <summary>Weather and water of the basin now. Null at sea.</summary>
    public Basin.BasinState? Basin => _weather is null ? null : _state;

    /// <summary>
    /// Height of the ground over the present water surface. The surface of the river is the zero of all heights; when it rises, the land goes down by as much.
    /// It rises by less than a millimeter per second, so this moving zero is as good as one that stands still.
    /// </summary>
    public double Ground(double x, double y) => _s.GroundZ(x, y) - _state.RiseM;

    public bool Stands(string bridge) => !_started.Exists(e => e.Event.Kind == "BridgeDown" && e.Event.Target == bridge);

    /// <summary>What carries a vehicle at this place: the ground, or the road on a bridge when it is up there.</summary>
    public double Support(Vec3 at, out Basin.BasinCover cover)
    {
        double ground = Ground(at.X, at.Y);
        cover = _land?.CoverAt(at.X, at.Y) ?? Simulation.Basin.BasinCover.Shore;
        if (_land is null) return ground;
        foreach (var b in _land.Bridges)
            if (Math.Abs(at.X - b.X) + Math.Abs(at.Y - b.Y) < 200 && b.Deck(at.X, at.Y) is { } deck && at.Z > deck - _state.RiseM - 1.2 && Stands(b.Id))
            {
                cover = Simulation.Basin.BasinCover.Asphalt;
                return Math.Max(ground, deck - _state.RiseM);
            }
        return ground;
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
            if (e.Kind is "Rain" or "Flood" or "Fog") _weather?.Add(e.Kind, Time, e.DurationS > 0 ? Time + e.DurationS : _s.MaxSeconds + 1000, e.A);
        }
        if (sky) (_engine, _skyAt) = (BuildEngine(), double.NegativeInfinity);
    }

    public bool IsActive(string kind, string? target = null) => Active.Any(e => e.Event.Kind == kind && (e.Event.Target is null || e.Event.Target == target));

    public void Advance(double time, IReadOnlyDictionary<string, VehicleTruth> truth)
    {
        Time = time;
        foreach (var (id, t) in truth) _truth[id] = t;
        StartEvents();
        if (_weather is not null) (_state, _) = (_weather.At(time), MoveSites(time));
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

    /// <summary>Somebody in a boat without an engine goes where the river goes; somebody on foot walks for a while.</summary>
    private bool MoveSites(double time)
    {
        double dt = time - _sitesAt;
        if (dt < 0.5) return false;
        _sitesAt = time;
        foreach (var site in _s.Sites)
        {
            if (!site.Drifts && site.WalksForS <= 0 || !Present(site)) continue;
            var at = SiteAt(site);
            var way = site.Drifts ? WaterFlow(at) + new Vec3(Air.BaseWindWorldMps.X, Air.BaseWindWorldMps.Y, 0) * 0.02 : new Vec3(site.WalksEastMps, site.WalksNorthMps, 0);
            var next = at + way * dt;
            double ground = Ground(next.X, next.Y);
            // A boat strands on the bank or on a wreck and stays there. Nobody walks into the water.
            if (site.Drifts ? ground > -0.35 || _s.Solids.Any(o => Present(o) && o.TopZ - _state.RiseM > -0.3 && Math.Pow(o.X - next.X, 2) + Math.Pow(o.Y - next.Y, 2) < Math.Pow(o.RadiusM + 0.8, 2)) : ground < 0.2 || time > site.AppearsAtS + site.WalksForS) continue;
            _siteAt[site.Id] = next;
        }
        return true;
    }

    /// <summary>Where a site is now. Height counts from the water surface.</summary>
    public Vec3 SiteAt(FleetSite site)
    {
        var p = _siteAt.TryGetValue(site.Id, out var moved) ? moved : new Vec3(site.X, site.Y, 0);
        return _land is null ? p : p with { Z = Math.Max(0, Ground(p.X, p.Y)) };
    }

    /// <summary>Flow of the river at a place: more water makes it faster by the power 0.4, and it is slower near the bed (one-seventh power law).</summary>
    public Vec3 WaterFlow(Vec3 at)
    {
        if (_land is null) return Ocean.GetWaterVelocityWorldMps(new(at.X, at.Y, Math.Min(at.Z, -0.2)), Time);
        double depth = -Ground(at.X, at.Y);
        if (depth < 0.1) return Vec3.Zero;
        var (east, north) = _land.MeanFlow(at.X, at.Y);
        double k = Math.Pow(_state.FlowFactor, 0.4) * 8 / 7 * Math.Pow(Math.Clamp((depth + Math.Min(0, at.Z)) / depth, 0.02, 1), 1.0 / 7);
        return new Vec3(east * k, north * k, 0) + Ocean.GetWaterVelocityWorldMps(new(at.X, at.Y, Math.Min(at.Z, -0.2)), Time);
    }

    public bool Present(FleetSolid solid) => solid.AppearsWith is not { } e || _started.Exists(a => a.Event.Id == e);

    public bool Present(FleetSite site) => site.AppearsWith is { } e ? _started.Exists(a => a.Event.Id == e) : Time >= site.AppearsAtS;

    // ---- What acts on a hull ----

    public VehicleSurroundings Surroundings(string id, string[] sensors)
    {
        var me = _truth[id];
        double ground = Support(me.Position, out var cover);
        Vec3 flow, force = Vec3.Zero;
        var spec = _s.Vehicles.First(v => v.Id == id);
        if (me.Rotors && me.Position.Z > 0.5)
        {
            flow = Air.Sample(me.Position, Time).TotalWindWorldMps;
        }
        else if (me.Wheels) flow = Air.Sample(new(me.Position.X, me.Position.Y, Math.Max(2, me.Position.Z)), Time).TotalWindWorldMps * 0.6; // Close to the ground the wind has lost much of its speed.
        else
        {
            bool wetDeep = me.Position.Z < -0.6;
            flow = me.Rotors ? Vec3.Zero : WaterFlow(me.Position);
            if (!wetDeep && !me.Rotors)
            {
                var wind = Air.Sample(new(me.Position.X, me.Position.Y, 2), Time).TotalWindWorldMps - me.Velocity;
                double push = 0.5 * AirDensity * 1.1 * spec.WindAreaM2 * Math.Sqrt(wind.X * wind.X + wind.Y * wind.Y);
                force += new Vec3(wind.X * push, wind.Y * push, 0) + Wakes(me);
            }
        }
        var returns = Look(id, me, spec, sensors, out var swept);
        double? sight = swept.Any(s => s is "aerial-camera" or "surface-camera" or "ground-camera") ? Sight * Math.Exp(0.1 * Gauss(Dice($"{id}/contrast"))) : null;
        var around = new VehicleSurroundings(flow.X, flow.Y, force, ground, returns, swept) { VisibilityM = sight };
        if (_land is null) return around;
        around = around with { ForceWorldN = force + Pressed(me) };
        if (me.Wheels || me.Rotors)
        {
            var (grip, rolling) = Simulation.Basin.BasinWeather.Tyre(cover, _state.SoilWater, _state.RainMmPerHour);
            // Over the length of a vehicle, along the road on a bridge or on the ground.
            double D(double dx, double dy) => (Support(me.Position + new Vec3(dx, dy, 0.6), out _) - Support(me.Position + new Vec3(-dx, -dy, 0.6), out _)) / (2 * Math.Max(Math.Abs(dx), Math.Abs(dy)));
            return around with { Tyre = (Math.Clamp(D(0.8, 0), -1.2, 1.2), Math.Clamp(D(0, 0.8), -1.2, 1.2), grip, rolling) };
        }
        return me.Position.Z < -0.6 ? around : around with { Surface = Waves(me) };
    }

    /// <summary>Sight for a camera: the air, and what the light leaves of the contrast.</summary>
    private double Sight => _weather is null ? Air.MeteorologicalVisibilityM : Math.Min(_state.VisibilityM, Air.MeteorologicalVisibilityM) * Simulation.Basin.BasinWeather.CameraShare(_state.LightLux);

    /// <summary>A hull follows only waves that are longer than itself; a shorter one lifts one end while the other goes down.</summary>
    private (double, double, double, double) Waves(VehicleTruth me)
    {
        double z = 0, sx = 0, sy = 0, rate = 0;
        foreach (var w in Ocean.WaveComponents)
        {
            double k = 2 * Math.PI / Math.Max(0.1, w.WavelengthM), omega = Math.Sqrt(9.80665 * k), x = k * me.RadiusM, whole = x < 1e-3 ? 1 : Math.Abs(Math.Sin(x) / x);
            double phase = k * (Math.Cos(w.DirectionRad) * me.Position.X + Math.Sin(w.DirectionRad) * me.Position.Y) - omega * Time + w.PhaseRad, a = w.AmplitudeM * whole;
            z += a * Math.Cos(phase);
            sx -= a * k * Math.Cos(w.DirectionRad) * Math.Sin(phase);
            sy -= a * k * Math.Sin(w.DirectionRad) * Math.Sin(phase);
            rate += a * omega * Math.Sin(phase);
        }
        return (z, sx, sy, rate);
    }

    /// <summary>
    /// What stands fast does not let a vehicle through. The contact takes the speed toward it with a time constant of 0.1 s and pushes the overlap out again, damped
    /// so well that a wall is no spring board. Two vehicles that touch are counted as a collision but do not push each other.
    /// </summary>
    private Vec3 Pressed(VehicleTruth me)
    {
        var sum = Vec3.Zero;
        if (me.MassKg <= 0 || me.OnDeckOf is not null) return sum;
        foreach (var o in _s.Solids)
        {
            double dx = me.Position.X - o.X, dy = me.Position.Y - o.Y, reach = o.RadiusM + me.RadiusM;
            if (Math.Abs(dx) > reach || Math.Abs(dy) > reach || !Present(o)) continue;
            double d = Math.Sqrt(dx * dx + dy * dy), deep = reach - d;
            // Whatever passes above or below, or stands on top, is not beside it.
            if (deep <= 0 || d < 1e-3 || Math.Min(me.Position.Z + me.HalfHeightM, o.TopZ - _state.RiseM) - Math.Max(me.Position.Z - me.HalfHeightM, o.BottomZ - _state.RiseM) < 0.1) continue;
            double inward = -(me.Velocity.X * dx + me.Velocity.Y * dy) / d;
            sum += new Vec3(dx / d, dy / d, 0) * (me.MassKg * Math.Max(0, 10 * inward + 25 * Math.Min(deep, 1)));
        }
        return sum;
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
        foreach (var o in _s.Solids) if (Present(o)) yield return new(o.Id, new(o.X, o.Y, 0), o.RadiusM, o.BottomZ - _state.RiseM, o.TopZ - _state.RiseM);
        if (_land is not null) foreach (var p in _s.Sites) if (p.Person && !p.Drifts && Present(p) && SiteAt(p) is var at) yield return new(p.Id, at, 0.35, at.Z, at.Z + 1.7);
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
                case "lidar" when Due(id, s, 5): used.Add(s); Echoes(id, me, s, 35 * Clear(35), 120, 0.4, found); if (me.Wheels) MissingRoad(me, s, 30 * Clear(30), found); break;
                case "sonar" when me.Position.Z < 0.1 && !me.Wheels && Due(id, s, 4):
                    used.Add(s);
                    Echoes(id, me, s, 30, 65, 0, found);
                    BottomObjects(id, me, s, 30, 65, 4.5, found);
                    break;
                case "underwater-camera" when me.Position.Z < -0.5 && Due(id, s, 2): used.Add(s); BottomObjects(id, me, s, Math.Min(6, _weather is null ? _s.Sea.WaterVisibilityM : _state.WaterVisibilityM), 45, 1.4, found); break;
                case "surface-camera" or "ground-camera" when Due(id, s, 2): used.Add(s); Marks(id, me, s, found); break;
                case "aerial-camera":
                    if (me.Position.Z > 8 && Due(id, s, 2)) { used.Add(s); Aerial(id, me, s, found); }
                    if (me.OnDeckOf is null && _s.Vehicles.Any(v => v.Deck is not null) && !IsActive("SensorLost", $"{id}/{s}") && Due(id, "deck-marker", 10)) DeckMarker(id, me, found, used);
                    break;
                case "sounder" when !me.Rotors && !me.Wheels && Due(id, s, 4): used.Add(s); Soundings(id, me, s, found); break;
                case "transponder" when me.Position.Z < 0.3 && Due(id, s, 0.2): used.Add(s); Transponder(id, me, s, found); break;
            }
        swept = [.. used];
        return [.. found];
    }

    private double Clear(double range) => Math.Clamp(Sight / (8 * range), _weather is null ? 0.15 : 0.02, 1);

    /// <summary>False when the land or a house stands between an eye and a place.</summary>
    private bool Sees(Vec3 eye, Vec3 at)
    {
        if (_land is null) return true;
        var way = at - eye;
        double flat = Math.Sqrt(way.X * way.X + way.Y * way.Y);
        for (double d = 3; d < flat - 2; d += 4)
            if (Ground(eye.X + way.X * d / flat, eye.Y + way.Y * d / flat) > eye.Z + way.Z * d / flat) return false;
        foreach (var o in _s.Solids)
        {
            if (o.RadiusM < 2 || !Present(o)) continue;
            double t = ((o.X - eye.X) * way.X + (o.Y - eye.Y) * way.Y) / Math.Max(1e-6, flat * flat);
            if (t is <= 0 or >= 1) continue;
            double ex = eye.X + t * way.X - o.X, ey = eye.Y + t * way.Y - o.Y, z = eye.Z + t * way.Z;
            if (ex * ex + ey * ey < o.RadiusM * o.RadiusM && z < o.TopZ - _state.RiseM && z > o.BottomZ - _state.RiseM) return false;
        }
        return true;
    }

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
            // The scanner of a boat stands before its deck and has a blind sector there. What comes down on the deck is no obstacle, and neither is the boat below for the aircraft.
            if (_truth.TryGetValue(b.Id, out var other) && (other.OnDeckOf == id || me.OnDeckOf == b.Id || OverDeck(other, me, id) || OverDeck(me, other, b.Id))) continue;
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

    /// <summary>Where a bridge should be a beam comes back from nothing but water. The return is the near end of the gap.</summary>
    private void MissingRoad(VehicleTruth me, string sensor, double range, List<GeometricReturn> found)
    {
        foreach (var b in _land?.Bridges ?? [])
            if (!Stands(b.Id))
                foreach (int end in (int[])[-1, 1])
                {
                    double dx = b.X + end * b.AlongX * b.HalfLengthM - me.Position.X, dy = b.Y + end * b.AlongY * b.HalfLengthM - me.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), bearing = Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg);
                    if (d < range && Math.Abs(bearing) < 60) found.Add(new(sensor, "bridge-down", Math.Max(0.5, d), bearing, 0, 2 * b.HalfWidthM, 0, null));
                }
    }

    private void Marks(string id, VehicleTruth me, string sensor, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}");
        double range = 45 * Clear(45);
        foreach (var site in _s.Sites)
        {
            var place = SiteAt(site);
            double dx = place.X - me.Position.X, dy = place.Y - me.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), b = Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg);
            double roll = dice.NextDouble(), n1 = Gauss(dice), n2 = Gauss(dice), n3 = Gauss(dice);
            if (!Present(site) || d > range || Math.Abs(b) > 45 || roll > 0.92 - 0.5 * d / range || !Sees(me.Position + new Vec3(0, 0, 0.7), place + new Vec3(0, 0, 0.9))) continue;
            // Waves and distance make the view of the surface worse.
            double spread = 0.9 + d / 25;
            found.Add(new(sensor, "mark", Math.Max(0.5, d + n1 * (0.3 + 0.03 * d)), Turn(b + n2 * 0.8), 0, 2 * site.MarkRadiusM, site.SurfaceSignature + n3 * spread, null));
        }
    }

    /// <summary>
    /// The marker in the middle of a deck in the view of the camera that looks down. It gives distance, direction and heading of the deck relative to the
    /// aircraft. It is a geometric model of such a detection with an assumed error, not image processing. Close above the deck the marker fills the picture
    /// and nothing is left to measure.
    /// </summary>
    private void DeckMarker(string id, VehicleTruth me, List<GeometricReturn> found, List<string> used)
    {
        const string sensor = "deck-marker";
        const double markerM = 1.2, half = 35;
        foreach (var boat in _s.Vehicles)
        {
            if (boat.Deck is not { } deck || !_truth.TryGetValue(boat.Id, out var b)) continue;
            double dx = b.Position.X - me.Position.X, dy = b.Position.Y - me.Position.Y, up = me.Position.Z - (b.Position.Z + deck.HeightM), d = Math.Sqrt(dx * dx + dy * dy), range = Math.Sqrt(d * d + up * up);
            if (up < 0.35 || range > 28) continue;
            if (!used.Contains(sensor)) used.Add(sensor);
            var dice = Dice($"{id}/{sensor}");
            double n1 = Gauss(dice), n2 = Gauss(dice), n3 = Gauss(dice), n4 = Gauss(dice);
            if (dice.NextDouble() > 0.97 * Clear(range) || Math.Atan2(Math.Max(0, d - 0.35 * markerM), up) * Degrees > half) continue;
            double off = Math.Atan2(d, up) * Degrees + n3 * 0.5;
            found.Add(new(sensor, "deck", range * (1 + 0.012 * n1) + 0.015 * n2, Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg + n2 * 0.8), off - 90, markerM, 1, boat.Id) { TurnDeg = Turn(b.YawDeg - me.YawDeg + 1.5 * n4) });
        }
    }

    /// <summary>Over the open deck of a boat the two come close on purpose. Beside it they do not.</summary>
    private bool OverDeck(VehicleTruth air, VehicleTruth boat, string boatId)
    {
        if (_s.Vehicles.FirstOrDefault(v => v.Id == boatId)?.Deck is not { } deck) return false;
        double a = boat.YawDeg / Degrees, dx = air.Position.X - boat.Position.X, dy = air.Position.Y - boat.Position.Y, up = air.Position.Z - boat.Position.Z - deck.HeightM;
        double x = dx * Math.Cos(a) + dy * Math.Sin(a), y = -dx * Math.Sin(a) + dy * Math.Cos(a);
        return up > -0.2 && Math.Abs(x) < deck.LengthM / 2 + 0.25 && Math.Abs(y) < deck.WidthM / 2 + 0.25;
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
            var place = SiteAt(site);
            if (_land is not null)
            {
                h = me.Position.Z - place.Z;
                // Leaves hide two of three looks.
                if (h < 3 || !Present(site) || roll > 0.75 * Clear(h) * (_land.CoverAt(place.X, place.Y) == Simulation.Basin.BasinCover.Forest ? 0.33 : 1) || !Sees(me.Position, place + new Vec3(0, 0, 0.5))) continue;
                Add(place.X, place.Y, 2 * site.MarkRadiusM, site.AerialSignature + n * (1.0 + h / 60));
                continue;
            }
            if (Present(site) && roll < 0.75 * clear) Add(site.X, site.Y, 2 * site.MarkRadiusM, site.AerialSignature + n * (1.0 + h / 60));
        }
        if (_land is not null)
        {
            // Bare earth over a road and a road that ends in the water stand out from above. That they are so is recognised by a model of geometry, not by a picture.
            void Change(string kind, double x, double y, double z, double width)
            {
                double dx = x - me.Position.X, dy = y - me.Position.Y, d = Math.Sqrt(dx * dx + dy * dy), up = me.Position.Z - z;
                if (up < 5 || Math.Atan2(d, up) * Degrees > half || dice.NextDouble() > 0.7 * Clear(up)) return;
                found.Add(new(sensor, kind, Math.Sqrt(d * d + up * up) * (1 + 0.004 * Gauss(dice)), Turn(Math.Atan2(dy, dx) * Degrees - me.YawDeg + Gauss(dice)), Math.Atan2(d, up) * Degrees - 90 + Gauss(dice) * 0.7, width, 0, null));
            }
            foreach (var o in _s.Solids) if (o.Kind == "landslide" && Present(o)) Change("landslide", o.X, o.Y, o.TopZ - _state.RiseM, 2 * o.RadiusM);
            foreach (var b in _land.Bridges) if (!Stands(b.Id)) Change("bridge-down", b.X, b.Y, 0, 2 * b.HalfWidthM);
        }
        // Sun glint: a short false mark at a random place.
        if (dice.NextDouble() < 0.004) Add(me.Position.X + (dice.NextDouble() - 0.5) * h, me.Position.Y + (dice.NextDouble() - 0.5) * h, 3, 0.8 + Gauss(dice));
    }

    private void BottomObjects(string id, VehicleTruth me, string sensor, double range, double halfFov, double spreadAtRange, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}/objects");
        foreach (var site in _s.Sites)
        {
            double z = Ground(site.X, site.Y) + 0.5;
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

    // ---- Supplies ----

    /// <param name="Order">The work for which the carrier opened its rack.</param>
    public sealed record Delivery(double AtS, string VehicleId, string PersonId, double DistanceM, string Order, bool Again);

    public const double HandOverM = 12, HandOverMps = 0.5, HandOverS = 10;
    private readonly Dictionary<string, int> _kits = [];
    private readonly Dictionary<string, (string Person, double Since)> _handing = [];
    public List<Delivery> Deliveries { get; } = [];
    public int KitsOf(string id) => _kits.TryGetValue(id, out int n) ? n : _kits[id] = _s.Supplies.FirstOrDefault(q => q.VehicleId == id)?.Kits ?? 0;

    /// <summary>
    /// A kit changes hands when its carrier stands within 12 m of somebody for ten seconds without a break, with its rack open. The world does not ask for what
    /// reason the rack is open: also a second kit for the same person is gone.
    /// </summary>
    public void HandOver(string id, string[]? orders)
    {
        var me = _truth[id];
        string? order = orders?.FirstOrDefault(o => o.StartsWith("supply:", StringComparison.Ordinal))?[7..];
        double Far(FleetSite q) { var at = SiteAt(q); return Math.Sqrt((at.X - me.Position.X) * (at.X - me.Position.X) + (at.Y - me.Position.Y) * (at.Y - me.Position.Y)); }
        var person = order is null || KitsOf(id) <= 0 || me.Velocity.Length > HandOverMps ? null : _s.Sites.Where(q => q.Person && Present(q) && Far(q) <= HandOverM).OrderBy(Far).ThenBy(q => q.Id, StringComparer.Ordinal).FirstOrDefault();
        if (person is null) { _handing.Remove(id); return; }
        if (!_handing.TryGetValue(id, out var h) || h.Person != person.Id) { _handing[id] = (person.Id, Time); return; }
        if (Time - h.Since < HandOverS) return;
        _handing.Remove(id);
        _kits[id]--;
        Deliveries.Add(new(Math.Round(Time, 2), id, person.Id, Math.Round(Far(person), 2), order!, Deliveries.Exists(d => d.PersonId == person.Id)));
    }

    // ---- Contacts between true bodies ----

    private void CheckContacts()
    {
        foreach (var (id, me) in _truth)
        {
            double rest = Support(me.Position, out _);
            bool parked = me.Rotors && (me.Position.Z < rest + 0.6 || me.OnDeckOf is not null), air = me.Rotors && !parked && me.Position.Z > (_land is null ? 1 : rest + 1);
            double low = me.Position.Z - me.HalfHeightM, high = me.Position.Z + me.HalfHeightM;
            foreach (var b in Bodies(id))
            {
                bool vehicle = _truth.ContainsKey(b.Id);
                if (vehicle && string.CompareOrdinal(id, b.Id) > 0) continue; // Each pair once.
                if (vehicle && (me.OnDeckOf == b.Id || _truth[b.Id].OnDeckOf == id)) continue;
                if (vehicle && (me.Rotors ? OverDeck(me, _truth[b.Id], b.Id) : _truth[b.Id].Rotors && OverDeck(_truth[b.Id], me, id))) continue;
                double dx = b.Position.X - me.Position.X, dy = b.Position.Y - me.Position.Y;
                double flat = Math.Max(0, Math.Sqrt(dx * dx + dy * dy) - b.Radius - me.RadiusM), tall = Math.Max(0, Math.Max(low - b.Top, b.Bottom - high));
                double gap = Math.Sqrt(flat * flat + tall * tall);
                if (vehicle) MinVehicleSeparationM = Math.Min(MinVehicleSeparationM, gap); else if (!parked) MinObstacleSeparationM = Math.Min(MinObstacleSeparationM, gap);
                bool awaited = vehicle && (me.DeckOpen && _truth[b.Id].Rotors || me.Rotors && _truth[b.Id].DeckOpen); // The way down to a deck is no near miss.
                Note(id, me, b.Id, gap <= 0 ? "Collision" : awaited ? null : gap < (air ? NearMissAirM : me.Wheels && !vehicle ? 0.3 : b.Radius > 1.9 || vehicle ? NearMissSurfaceM : 0.8) ? "NearMiss" : null, gap);
            }
            if (me.Rotors) { if (me.OnDeckOf is null) TouchDown(id, me); else _flying.Remove(id); continue; }
            if (me.Wheels)
            {
                Note(id, me, "water", rest < -0.35 ? "Grounding" : null, rest);
                Note(id, me, "slope", me.TiltDeg > 50 ? "Collision" : null, 0);
                continue;
            }
            double under = low - HullGround(me);
            Note(id, me, "ground", under <= 0 ? "Grounding" : null, under);
        }
    }

    /// <summary>Highest ground under a hull: its middle, bow, stern, sides and quarters. A long boat touches with its bow long before its middle does.</summary>
    private double HullGround(VehicleTruth me)
    {
        double top = Ground(me.Position.X, me.Position.Y), c = Math.Cos(me.YawDeg / Degrees), s = Math.Sin(me.YawDeg / Degrees);
        if (me.HalfLengthM <= 0) return top;
        foreach (var (u, v) in HullPoints)
        {
            double a = u * me.HalfLengthM, b = v * me.HalfBeamM;
            top = Math.Max(top, Ground(me.Position.X + a * c - b * s, me.Position.Y + a * s + b * c));
        }
        return top;
    }

    private static readonly (double, double)[] HullPoints = [(1, 0), (-1, 0), (0, 1), (0, -1), (0.8, 0.8), (0.8, -0.8), (-0.8, 0.8), (-0.8, -0.8)];

    /// <summary>
    /// Four single-beam echo sounders in the hull: bow, port, stern, starboard. The bearing says which one, the width how far it sits from the middle, and the range
    /// is the water below the keel there. From 0.1 to 60 m, with 5 cm and one percent of noise.
    /// </summary>
    private void Soundings(string id, VehicleTruth me, string sensor, List<GeometricReturn> found)
    {
        var dice = Dice($"{id}/{sensor}");
        double low = me.Position.Z - me.HalfHeightM;
        foreach (double bearing in (double[])[0, 90, 180, -90])
        {
            double off = bearing is 0 or 180 ? me.HalfLengthM : me.HalfBeamM, a = (me.YawDeg + bearing) / Degrees;
            double under = low - Ground(me.Position.X + off * Math.Cos(a), me.Position.Y + off * Math.Sin(a)), noise = Gauss(dice);
            if (under is > 0.1 and < 60) found.Add(new(sensor, "bottom", Math.Max(0, under + noise * (0.05 + 0.01 * under)), bearing, -90, off, 1, null));
        }
    }

    private readonly Dictionary<string, Vec3> _flying = [];
    /// <summary>Where an aircraft that touches the ground was one step before, and whether its contact with the sea is noted already.</summary>
    private readonly Dictionary<string, (Vec3 At, bool Sea)> _down = [];

    /// <summary>The hull of an aircraft meets the ground or the water with the speed that it had one step before.</summary>
    private void TouchDown(string id, VehicleTruth me)
    {
        double ground = Support(me.Position, out _), height = me.Position.Z - Math.Max(0, ground);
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
        bool sea = IsSea(me.Position);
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
            if (!IsSea(at)) continue;
            sea = true;
            Contacts.Add(new(Time, id, "sea", "Collision", 0, at) { ImpactMps = Math.Round(Math.Sqrt(me.Velocity.X * me.Velocity.X + me.Velocity.Y * me.Velocity.Y), 2) });
        }
        _down[id] = (me.Position, sea);
    }

    private bool IsSea(Vec3 at) => _land is null ? _s.IsSea(at.X, at.Y) : Support(at, out _) < -0.05;

    // ---- What the land does to a radio ----

    /// <summary>
    /// Loss that the land adds to a radio link, in dB: diffraction over the one ridge that stands highest in the way (ITU-R P.526, single knife edge, 868 MHz),
    /// and the leaves on the last stretch at both ends. Zero with a free first Fresnel zone, and under water.
    /// </summary>
    public double LinkLossDb(Vec3 from, Vec3 to)
    {
        if (_land is null) return 0;
        const double wavelength = 0.345;
        var way = to - from;
        double flat = Math.Sqrt(way.X * way.X + way.Y * way.Y), worst = double.NegativeInfinity;
        if (flat < 20) return 0;
        double step = Math.Max(8, flat / 80);
        for (double d = step; d < flat; d += step)
        {
            double above = Ground(from.X + way.X * d / flat, from.Y + way.Y * d / flat) - (from.Z + way.Z * d / flat);
            worst = Math.Max(worst, above * Math.Sqrt(2 * flat / (wavelength * d * (flat - d))));
        }
        double loss = worst > -0.78 ? 6.9 + 20 * Math.Log10(Math.Sqrt(Math.Pow(worst - 0.1, 2) + 1) + worst - 0.1) : 0;
        double Leaves(Vec3 at) => at.Z < Ground(at.X, at.Y) + 9 && _land.CoverAt(at.X, at.Y) == Simulation.Basin.BasinCover.Forest ? 5 : 0;
        return loss + Leaves(from) + Leaves(to);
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
