using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.FleetSim.Evaluation;
using Hydronom.GroundStation.Operations;
using Hydronom.Simulation.Basin;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim;

internal sealed record RunOptions(string ScenarioPath, int Seed, string TwinMode, string LearningMode, string OutFolder, double RecordHz, double? StopAtS, string RuntimePath, string HydRustPath,
    string ProfilesRoot, string RunId, string ExperimentId, Dictionary<string, Dictionary<string, string>> VehicleSettings, FleetEvent[] ExtraEvents, string[] SkipEvents, bool RecordMessages, bool AuthorizeNext = false, bool NearestFirst = false)
{
    /// <summary>How much the vehicles do together in a rescue in the basin.</summary>
    public ReliefMode Relief { get; init; } = ReliefMode.Energy;
}

/// <summary>
/// One operation: three Runtime processes in lock step with one shared world, one channel and one station. The step is always 50 ms; only the speed at which
/// steps follow each other changes. The station and the vehicles get messages and sensor returns, never the state of the world.
/// </summary>
internal sealed class FleetRun : IAsyncDisposable
{
    public const double StepS = 0.05;
    private const string Ground = "GROUND";
    private readonly RunOptions _o;
    private readonly FleetScenario _scenario;
    private readonly SharedMarineWorld _world;
    private readonly FleetChannel _channel;
    private readonly IFleetOperation _operation;
    /// <summary>The same operation when it is a rescue in the basin.</summary>
    private readonly ReliefOperation? _relief;
    private int _callsTaken, _deliveriesSeen;
    private readonly List<Member> _members = [];
    private readonly List<(double Due, Member To, FleetReturnV1[] Returns, string[] Swept, double At)> _late = [];
    private readonly StreamWriter _frames, _events, _messages;
    private readonly List<FleetEventV1> _pendingEvents = [];
    private readonly List<double> _stepMs = [];
    private readonly List<double> _loopTail = [];
    private readonly Stopwatch _wall = Stopwatch.StartNew();
    private readonly string _commit;
    private readonly Random _ais;
    private readonly Dictionary<string, int> _wireCounts = new(StringComparer.Ordinal);
    private readonly List<FleetAidV1> _aidEvidence = [];
    private readonly SensorRecoveryAudit _recovery = new();
    private readonly ExecutionAudit _execution = new();
    private readonly HashSet<string> _reconnected = [];
    private long _windowedSteps;
    private long _tick;
    private int _contactsSeen;
    private double _cpuAt, _cpuBefore, _cpuPercent, _runtimeMb;
    private string _phase = "";
    private readonly Dictionary<string, OperationTaskState> _taskStates = [];
    private readonly HashSet<string> _startedEvents = [];

    private sealed class Member
    {
        public required FleetVehicleSpec Spec;
        public required VehicleProfile Profile;
        public required VehicleProcess Process;
        public required string[] Sensors;
        public bool TraceWritten, ReliefWritten;
        public required string Medium;
        /// <summary>What a charger gives or takes in the step to come.</summary>
        public double ChargeWh;
        public string[] Orders => Gone is null ? Report.Orders ?? [] : [];
        public BodyPose Pose => new(V3(Report.TruePosition), V3(Report.TrueVelocity), new(Report.RollDeg, Report.PitchDeg, Report.YawDeg));
        public double StoredWh => Detail?.Energy.RemainingWh ?? Spec.StartWh ?? Spec.BatteryWh;
        public FleetNodeReportV1 Report = null!;
        public FleetNodeDetailV1? Detail;
        public List<FleetInboxV1> Inbox = [];
        public double Distance, ActiveS, IdleS, SaturatedS, ErrorSum, ErrorMax, CrossSum, CrossMax, TwinErrorSum, TaskS;
        public int TwinRisks, TwinInterventions;
        public string? LastRisk;
        public long ErrorCount, CrossCount, TwinErrorCount, TwinForecasts, DetailCount, PhysicalOutputs, CSharpAllocations, TruthReads, HydRustCommands;
        public long? HydRustFailed;
        public Vec3 LegFrom, LegTo;
        public double? Cross, Error;
        public GeometricReturn[] Returns = [];
        /// <summary>The last sweep of each sensor since the last frame. A camera that looks between two frames would never be in the record otherwise.</summary>
        public readonly SortedDictionary<string, GeometricReturn[]> Looks = new(StringComparer.Ordinal);
        public string[] Swept = [];
        public double ComputeMax, ComputeSum;
        public Dictionary<string, double> ActivityS = [];
        /// <summary>Set when the Runtime of the vehicle is gone. The others go on without it; its body moves on as <see cref="PassiveBody"/> says.</summary>
        public string? Gone;
        public bool GoneOnPurpose, GoneNoted;
    }

    public FleetRun(RunOptions options)
    {
        _o = options;
        var s = FleetScenario.Load(options.ScenarioPath);
        _scenario = s with { Events = [.. s.Events.Where(e => !options.SkipEvents.Contains(e.Id) && !options.SkipEvents.Contains("*")), .. options.ExtraEvents] };
        _scenario.Validate();
        Directory.CreateDirectory(options.OutFolder);
        _commit = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+') is { Length: > 1 } v ? v[1] : "unknown";
        _world = new(_scenario, options.Seed);
        _ais = new(options.Seed * 7 + 5);
        bool Enabled(FleetVehicleSpec vehicle, string key) => options.VehicleSettings.GetValueOrDefault(vehicle.Id)?.GetValueOrDefault(key) == "true";
        bool independent = _scenario.Vehicles.All(v => Enabled(v, "Fleet:Independent"));
        if (independent != _scenario.Vehicles.Any(v => Enabled(v, "Fleet:Independent")) ||
            independent && (options.AuthorizeNext || _scenario.Vehicles.Any(v => Enabled(v, "Fleet:Advanced"))))
            throw new InvalidDataException("Independent requires a homogeneous fleet without advance authorization.");
        bool advanced = _scenario.Vehicles.All(v => Enabled(v, "Fleet:Advanced"));
        if (advanced != _scenario.Vehicles.Any(v => Enabled(v, "Fleet:Advanced")) || advanced && options.AuthorizeNext)
            throw new InvalidDataException("Advanced requires all nodes and excludes advance authorization.");
        _channel = new(_scenario.Links, options.Seed * 31 + 7)
        {
            PairedNoise = _scenario.Vehicles.All(v => Enabled(v, "Fleet:PairedNoise"))
        };
        StreamWriter Open(string name) => new(Path.Combine(options.OutFolder, name), false, new UTF8Encoding(false), 1 << 16);
        (_frames, _events, _messages) = (Open("frames.jsonl"), Open("events.jsonl"), Open("messages.jsonl"));
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(options.ProfilesRoot, failOnInvalid: true);
        // The chart that everybody plans with is not the world: it is rounded and has its own error.
        var land = _scenario.Land;
        double Chart(double x, double y) => Math.Round(_scenario.GroundZ(x, y) + (land is null ? 0.5 : 0.25) * Math.Sin(x / 17 + options.Seed) * Math.Cos(y / 19), 1);
        double cell = land is null ? 10 : 5;
        int columns = (int)Math.Ceiling(2 * _scenario.AreaHalfM / cell) + 1;
        var depths = new FleetDepthChartV1(-_scenario.AreaHalfM, -_scenario.AreaHalfM, cell, columns,
            [.. Enumerable.Range(0, columns * columns).Select(i => Chart(-_scenario.AreaHalfM + i % columns * cell, -_scenario.AreaHalfM + i / columns * cell))]);
        FleetLandChartV1? landChart = null;
        if (land is not null)
        {
            const double grid = 4;
            int across = (int)Math.Ceiling(2 * _scenario.AreaHalfM / grid);
            static FleetBridgeV1 B(Hydronom.Simulation.Basin.BasinBridge b) => new(b.Id, b.Name, Math.Round(b.X - b.AlongX * b.HalfLengthM, 1), Math.Round(b.Y - b.AlongY * b.HalfLengthM, 1), Math.Round(b.X + b.AlongX * b.HalfLengthM, 1), Math.Round(b.Y + b.AlongY * b.HalfLengthM, 1), b.HeadZ, b.DeckZ) { HalfWidthM = b.HalfWidthM };
            // What is known to be broken when the operation begins. A bridge that falls later is on the chart like every other.
            bool Broken(string id) => _scenario.Events.Any(e => e is { Kind: "BridgeDown", Trigger: "time", DelayS: 0 } && e.Target == id);
            byte Cover(double x, double y)
            {
                foreach (var b in land.Bridges) if (b.Deck(x, y, -0.6) is not null) return Broken(b.Id) ? LandTravel.Water : LandTravel.Bridge;
                return (byte)land.CoverAt(x, y);
            }
            landChart = new(-_scenario.AreaHalfM, -_scenario.AreaHalfM, grid, across, [.. Enumerable.Range(0, across * across).Select(i => Cover(-_scenario.AreaHalfM + (i % across + 0.5) * grid, -_scenario.AreaHalfM + (i / across + 0.5) * grid))])
            { Bridges = [.. land.Bridges.Where(b => !Broken(b.Id)).Select(B)], Doubtful = [.. land.Bridges.Where(b => Broken(b.Id)).Select(B)] };
        }
        ulong session = 9000 + (ulong)(uint)options.Seed % 1000 * 10;
        foreach (var spec in _scenario.Vehicles)
        {
            var profile = profiles.Single(p => p.Identity.ProfileId == spec.ProfileId);
            var medium = profile.Simulation.Medium;
            string where = medium == SimMediumKind.Air ? "air" : medium == SimMediumKind.Underwater ? "underwater" : medium == SimMediumKind.Ground ? "ground" : "surface";
            bool Has(string k) => profile.Sensors.Sensors.Any(q => q.IsEnabled && q.Kind.ToString() == k);
            var sensors = new List<string>();
            if (Has("Lidar")) sensors.Add("lidar");
            if (Has("ImagingSonar")) sensors.Add("sonar");
            if (Has("Camera")) sensors.Add(where == "air" ? "aerial-camera" : where == "surface" ? "surface-camera" : where == "ground" ? "ground-camera" : "underwater-camera");
            if (where == "surface" && spec.Links.Contains("acoustic")) sensors.Add("transponder");
            if (where == "surface" && Has("Altimeter")) sensors.Add("sounder");
            var home = spec.HomeIsStart ? new(spec.X, spec.Y, spec.Z) : where == "air" ? P(_scenario.Pad) : where == "surface" ? P(_scenario.Dock) : where == "ground" ? new(spec.X, spec.Y, spec.Z) : P(_scenario.RecoveryPoint);
            var chart = _scenario.Solids.Where(o => o.Charted).Select(o => new FleetChartObjectV1(o.Id, o.Kind, o.X, o.Y, o.RadiusM, o.BottomZ, o.TopZ)).ToArray();
            var config = new FleetNodeConfigV1(spec.Id, spec.Name, options.ProfilesRoot, spec.ProfileId, options.RunId, _scenario.Id, options.Seed * 101 + _members.Count, new(spec.X, spec.Y, spec.Z), spec.YawDeg,
                spec.BatteryWh, spec.CruiseMps, spec.SurgeForceShare, spec.HalfHeightM, spec.Links, home, chart, _scenario.AreaHalfM, options.TwinMode, options.LearningMode, options.HydRustPath, session + (ulong)_members.Count, Ground)
            { Settings = Settings(spec, where), StartWh = spec.StartWh, Depths = depths, Land = landChart, Kits = _world.KitsOf(spec.Id),
                Deck = spec.Deck is { } sheet ? new(sheet.LengthM, sheet.WidthM, sheet.HeightM, sheet.PowerW, sheet.Efficiency) { MaxLoadKg = sheet.MaxLoadKg } : null,
                HomeChargerW = where == "air" && _scenario.Chargers.FirstOrDefault(q => Math.Sqrt(Math.Pow(q.X - home.X, 2) + Math.Pow(q.Y - home.Y, 2)) < q.RadiusM) is { } pad ? pad.PowerW * pad.Efficiency : 0 };
            _members.Add(new() { Spec = spec, Profile = profile, Medium = where, Sensors = [.. sensors], Process = new(config, options.RuntimePath, options.OutFolder) });
        }
        foreach (var carrier in _members.Where(m => m.Spec.Deck is not null))
            foreach (var guest in _members.Where(m => m.Medium == "air"))
            {
                var gear = Body(guest.Profile).Gear!;
                _docks.Add((new(carrier.Spec.Id, guest.Spec.Id, carrier.Spec.Deck!, gear.HalfBaseM, gear.HalfTrackM, Body(carrier.Profile).CenterOfMassM), carrier, guest));
            }
        var homes = _members.ToDictionary(m => m.Spec.Id, m => new Vec3(m.Process.Config.Home.X, m.Process.Config.Home.Y, m.Process.Config.Home.Z));
        if (land is not null)
        {
            _channel.LandLossDb = _world.LinkLossDb;
            _operation = _relief = new(new(_scenario.Id, options.Relief, [.. _scenario.Vehicles.Select(v => v.Id)], homes, _scenario.NominalSeconds, _scenario.MaxSeconds, [.. _scenario.Zones.Select(z => new SurveyArea(z.Id, z.X, z.Y, z.WidthM, z.HeightM))],
                [.. landChart!.Doubtful.Select(b => (B: b, L: Math.Sqrt(Math.Pow(b.BX - b.AX, 2) + Math.Pow(b.BY - b.AY, 2)))).Select(b => new DoubtfulPassage(b.B.Id, b.B.Name, (b.B.AX + b.B.BX) / 2, (b.B.AY + b.B.BY) / 2, (b.B.BX - b.B.AX) / b.L, (b.B.BY - b.B.AY) / b.L, b.L / 2))]) { Current = land.MeanFlow },
                DeterministicSimulationClock.DefaultEpochUtc, Ground);
        }
        else _operation = new CooperativeOperation(new(_scenario.Id, [.. _scenario.Vehicles.Select(v => v.Id)], _scenario.NominalSeconds, _scenario.MaxSeconds - 480, [.. _scenario.Zones.Select(z => new SurveyArea(z.Id, z.X, z.Y, z.WidthM, z.HeightM))], 40,
            V(_scenario.SurfaceStage), V(_scenario.UnderwaterStage), V(_scenario.RecoveryPoint), Chart)
        { Independent = independent, Advanced = advanced, AuthorizeNext = options.AuthorizeNext, PlanWholeTour = !options.NearestFirst, EndSeconds = _scenario.MaxSeconds, Homes = homes }, DeterministicSimulationClock.DefaultEpochUtc, Ground);
        _conversation = new(options.RunId);
        _channel.Trace = (what, f, to) =>
        {
            Said(_conversation.Of(f, what, to), Time);
            // The words themselves once, when they go out; whatever becomes of them follows by the same message id.
            if (options.RecordMessages && what == "sent" && _relief is not null) _messages.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(Time, 2), what, f.From, f.To, f.Link, f.Type, f.Bytes, f.MessageId, raw = f.Text }));
            if (options.RecordMessages && what is not ("queued" or "sent")) _messages.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(Time, 2), what, f.From, f.To, at = to, f.Link, f.Type, f.Bytes, f.MessageId }));
        };
    }

    /// <summary>In the basin everybody knows by its settings how much the group does together, and how near its body may come to things.</summary>
    private Dictionary<string, string>? Settings(FleetVehicleSpec spec, string medium)
    {
        var given = _o.VehicleSettings.GetValueOrDefault(spec.Id);
        if (_scenario.Land is null) return given;
        var s = new Dictionary<string, string> { ["Fleet:Relief"] = _o.Relief.ToString(), ["Fleet:PeerAssistance"] = "false" };
        if (medium == "ground") s["Planning:SafetyMarginMeters"] = "0.8";
        if (medium == "surface") s["Planning:SafetyMarginMeters"] = "2.0";
        if (medium == "underwater") s["Planning:SafetyMarginMeters"] = "2.0";
        foreach (var (key, value) in given ?? []) s[key] = value;
        return s;
    }

    private static Vector3SiV1 P(double[] v) => new(v[0], v[1], v.Length > 2 ? v[2] : 0);
    private static Vec3 V(double[] v) => new(v[0], v[1], v.Length > 2 ? v[2] : 0);

    public double Time => _tick * StepS;
    public bool Finished { get; private set; }
    public string ResultClass { get; private set; } = "Running";
    public string? Failure { get; private set; }
    /// <summary>The judgement of the finished run. The word of the operation is OperationOutcome and stays apart from it.</summary>
    public MissionEvaluation? Evaluation { get; private set; }
    /// <summary>The same for a rescue in the basin, which has criteria of its own.</summary>
    public ReliefEvaluation? Relieved { get; private set; }
    public string Folder => _o.OutFolder;
    public IEnumerable<int> ProcessIds => _members.SelectMany(m => m.Process.HydRustPid is { } h ? new[] { m.Process.Pid, h } : [m.Process.Pid]);

    public async Task StartAsync()
    {
        foreach (var m in _members)
        {
            m.Report = await m.Process.ReadAsync(TimeSpan.FromSeconds(60));
            m.LegFrom = m.LegTo = new(m.Spec.X, m.Spec.Y, m.Spec.Z);
        }
        // Written before the first step: what this run has to achieve cannot be chosen after it.
        File.WriteAllText(Path.Combine(_o.OutFolder, "manifest.json"), JsonSerializer.Serialize(new
        {
            _o.ExperimentId, _o.RunId, ScenarioId = _scenario.Id, _scenario.Version, ScenarioSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_o.ScenarioPath))), GitCommit = _commit, _o.Seed,
            DigitalTwinMode = _o.TwinMode, _o.LearningMode, _o.AuthorizeNext, Settings = _o.VehicleSettings, StepSeconds = StepS, _scenario.MaxSeconds, StartedUtc = DateTime.UtcNow, MissionEvaluator = MissionEvaluator.Version, ReliefMode = _relief is null ? null : _o.Relief.ToString(), Variant = _scenario.Basin?.Variant, _scenario.Acceptance, _scenario.Events
        }, Indented));
        File.WriteAllText(Path.Combine(_o.OutFolder, "scene.json"), JsonSerializer.Serialize(Scene()));
    }

    public FleetSceneV1 Scene()
    {
        const double step = 6;
        double half = _scenario.AreaHalfM + 60;
        int n = (int)(2 * half / step) + 1;
        var z = new float[n * n];
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) z[j * n + i] = (float)Math.Round(_scenario.GroundZ(-half + i * step, -half + j * step), 2);
        return new(_scenario.Id, _scenario.Name, _o.RunId, _o.Seed, _scenario.NominalSeconds, _scenario.MaxSeconds, _scenario.AreaHalfM, -half, -half, step, n, n, z,
            [.. _scenario.Solids.Select(o => new FleetSceneSolidV1(o.Id, o.Kind, o.X, o.Y, o.RadiusM, o.BottomZ, o.TopZ, o.Charted))],
            [.. _scenario.Boats.Select(b => new FleetSceneBoatV1(b.Id, b.Kind, b.LengthM, b.BeamM, b.HeightM))],
            [.. _scenario.Sites.Select(q => new FleetSceneSiteV1(q.Id, q.Zone, q.X, q.Y, Math.Round(_scenario.GroundZ(q.X, q.Y), 2), q.MarkKind, q.ObjectKind, q.MarkRadiusM, q.SurfaceSignature < 0) { AppearsWith = q.AppearsWith })],
            [.. _scenario.Zones.Select(q => new FleetSceneZoneV1(q.Id, q.X, q.Y, q.WidthM, q.HeightM))],
            [.. _members.Select(m => new FleetSceneVehicleV1(m.Spec.Id, m.Spec.Name, m.Medium, m.Spec.ProfileId, m.Profile.Physical.CollisionRadiusM, m.Sensors))],
            new(_scenario.BaseX, _scenario.BaseY, _scenario.BaseMastZ), P(_scenario.Pad), P(_scenario.Dock), P(_scenario.RecoveryPoint), _o.TwinMode, _o.LearningMode, _commit) { WaterVisibilityM = _scenario.Sea.WaterVisibilityM, Basin = SceneBasin() };
    }

    private FleetSceneBasinV1? SceneBasin()
    {
        if (_scenario.Land is not { } land || _scenario.Basin is not { } spec) return null;
        const double step = 6;
        double half = _scenario.AreaHalfM + 60;
        int n = (int)(2 * half / step) + 1;
        static double R(double v) => Math.Round(v, 2);
        return new(spec.Seed, spec.Variant, spec.StartHour, step, n, [.. Enumerable.Range(0, n * n).Select(i => (byte)land.CoverAt(-half + i % n * step, -half + i / n * step))],
            [.. land.Bridges.Where(b => Math.Abs(b.X) < half && Math.Abs(b.Y) < half).Select(b => new FleetSceneBridgeV1(b.Id, b.Name, R(b.X), R(b.Y), Math.Round(b.AlongX, 5), Math.Round(b.AlongY, 5), R(b.HalfLengthM), R(b.HalfWidthM), R(b.DeckZ), R(b.HeadZ)))],
            [.. land.Roads.Select((r, i) => new FleetSceneRoadV1(r.Id, r.Asphalt ? "asphalt" : "dirt", r.Asphalt ? 6 : 4, [.. r.Line.Where(p => Math.Abs(p[0]) < 1.6 * half && Math.Abs(p[1]) < 1.6 * half).Select(p => new[] { R(p[0]), R(p[1]) })])).Where(r => r.Line.Length > 1)],
            [.. land.Places.Select(p => new FleetScenePlaceV1(p.Id, p.Name, R(p.X), R(p.Y)))], [.. land.Buildings.Select(b => new FleetSceneBuildingV1(b.Id, R(b.X), R(b.Y), R(b.RadiusM), R(b.HeightM), R(b.BaseZ)))], _o.Relief.ToString());
    }

    private FleetBasinFrameV1? BasinFrame()
    {
        if (_world.Basin is not { } b) return null;
        return new(Math.Round(b.RiseM, 3), Math.Round(b.RainMmPerHour, 1), Math.Round(b.SoilWater, 3), Math.Round(b.VisibilityM), Math.Round(b.WaterVisibilityM, 2), Math.Round(b.SunElevationDeg, 2), Math.Round(b.SunAzimuthDeg, 1), Math.Round(b.LightLux), Math.Round(b.CloudShare, 2),
            [.. _scenario.Sites.Where(q => q.Person && _world.Present(q)).Select(q => (Q: q, P: _world.SiteAt(q))).Select(q => new FleetPersonFrameV1(q.Q.Id, Math.Round(q.P.X, 2), Math.Round(q.P.Y, 2), Math.Round(q.P.Z, 2), q.Q.Drifts, _world.Deliveries.Find(d => d.PersonId == q.Q.Id)?.AtS))],
            [.. _scenario.Land!.Bridges.Where(q => !_world.Stands(q.Id)).Select(q => q.Id)], [.. _world.Started.Where(e => e.Event.Kind == "Landslide").Select(e => e.Event.Id)]) { FlowFactor = Math.Round(b.FlowFactor, 3) };
    }

    // ---- Decks and chargers ----

    private readonly List<(DeckDock Dock, Member Carrier, Member Guest)> _docks = [];
    private readonly Dictionary<string, (double From, double To, double Heat)> _pads = new(StringComparer.Ordinal);
    /// <summary>When each vehicle stood on the contacts last. A gear that settles a little does not open them.</summary>
    private readonly Dictionary<string, double> _padBusy = new(StringComparer.Ordinal);

    /// <summary>Only its gear and the middle of its mass matter here.</summary>
    private static VehiclePlantModel Body(VehicleProfile p) => Hydronom.Core.Vehicles.Physics.VehiclePlantProfile.Model(p, p.Physical.Mass.MassKg, p.Physical.Mass.InertiaKgM2, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero);

    /// <summary>What the clamps and the chargers do in this step. What one battery gets another one, or the station, has given.</summary>
    private void Energise(double t)
    {
        foreach (var m in _members) m.ChargeWh = 0;
        foreach (var (dock, carrier, guest) in _docks)
        {
            dock.Move(carrier.Pose, StepS);
            var moved = dock.Work(t, StepS, guest.Pose, guest.Report.FeetOnDeck, carrier.Orders, guest.Orders, carrier.StoredWh, guest.StoredWh, guest.Spec.BatteryWh);
            carrier.ChargeWh -= moved.FromWh;
            guest.ChargeWh += moved.ToWh;
            foreach (var e in dock.New()) Log(new(e.AtS, "world", "deck", e.Aircraft, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{e.Kind} on {e.Boat}: {e.OffM:F2} m off the middle, {e.EdgeM:F2} m to the edge, {e.DownMps:F2} m/s down, {e.SideMps:F2} m/s sideways, deck {e.TiltDeg:F1}°{(e.Note.Length > 0 ? ", " + e.Note : "")}")));
        }
        foreach (var pad in _scenario.Chargers)
            foreach (var m in _members)
            {
                var p = m.Pose;
                bool stands = m.Medium == "air" && m.Orders.Contains("charge") && m.Report.FeetOnDeck == 0 && p.Velocity.Length < 0.1 && Math.Sqrt(Math.Pow(p.Position.X - pad.X, 2) + Math.Pow(p.Position.Y - pad.Y, 2)) <= pad.RadiusM &&
                    p.Position.Z - _world.Support(p.Position, out _) < 0.1;
                bool was = _padBusy.TryGetValue(m.Spec.Id, out double lately);
                if (stands) _padBusy[m.Spec.Id] = t;
                else if (was && t - lately < 1 && m.Orders.Contains("charge")) stands = true;
                else _padBusy.Remove(m.Spec.Id);
                var moved = stands ? EnergyTransfer.Step(pad.PowerW, pad.Efficiency, double.PositiveInfinity, m.StoredWh, m.Spec.BatteryWh, StepS) : default;
                if (stands != was)
                {
                    Log(new(Math.Round(t, 2), "world", stands ? "charge-begin" : "charge-end", m.Spec.Id, $"{pad.Id}, {m.StoredWh:F1} Wh stored"));
                }
                if (moved.ToWh <= 0) continue;
                m.ChargeWh += moved.ToWh;
                var sum = _pads.GetValueOrDefault(pad.Id);
                _pads[pad.Id] = (sum.From + moved.FromWh, sum.To + moved.ToWh, sum.Heat + moved.HeatWh);
            }
    }

    private FleetDockFrameV1 View(DeckDock d, Member guest) => new(d.Boat, d.Aircraft, d.Open, d.Clamped, d.Charges, guest.Report.FeetOnDeck,
        Math.Round(Flat(guest.Pose.Position - d.Deck.CenterM), 2), Math.Round(d.EdgeM(guest.Pose), 2), Math.Round(guest.Pose.Position.Z - d.Deck.CenterM.Z, 2), Math.Round(d.FromWh, 3), Math.Round(d.ToWh, 3), Math.Round(d.HeatWh, 3));

    // ---- One step of 50 ms ----

    public async Task StepAsync()
    {
        long began = Stopwatch.GetTimestamp();
        _tick++;
        double t = Time;
        Energise(t);
        _world.Advance(t, _members.ToDictionary(m => m.Spec.Id, m => new VehicleTruth(V3(m.Report.TruePosition), V3(m.Report.TrueVelocity), m.Report.YawDeg, m.Profile.Physical.CollisionRadiusM, m.Spec.HalfHeightM, m.Medium == "air")
        { Wheels = m.Medium == "ground", MassKg = m.Profile.Physical.Mass.MassKg, TiltDeg = Math.Acos(Math.Clamp(Math.Cos(m.Report.RollDeg * Math.PI / 180) * Math.Cos(m.Report.PitchDeg * Math.PI / 180), -1, 1)) * 180 / Math.PI,
            OnDeckOf = _docks.Find(q => q.Guest == m && q.Dock.Stands).Dock?.Boat, DeckOpen = m.Orders.Contains("deck-open"),
            // The older sea missions are judged by the middle of the hull, and their records have to stay comparable.
            HalfLengthM = _scenario.Land is not null && m.Medium == "surface" ? m.Profile.Physical.LengthM / 2 : 0, HalfBeamM = _scenario.Land is not null && m.Medium == "surface" ? m.Profile.Physical.WidthM / 2 : 0 }));
        ApplyDisturbances();
        if (_relief is not null) Relief(t);
        Exchange(t);
        foreach (var e in _world.Active)
            if (e.Event.Kind == "RuntimeCrash" && _members.Find(m => m.Spec.Id == e.Event.Target) is { Gone: null } victim)
            {
                victim.GoneOnPurpose = true;
                victim.Process.Process.Kill();
            }
        // The orders read the last reports of the others (the load on a deck). They are all made before the first one is sent: on a busy computer an early
        // answer would otherwise reach the order of the next vehicle, and the same seed would fly another way.
        var steps = _members.Where(m => m.Gone is null).Select(m => (Member: m, Step: StepFor(m, t))).ToArray();
        await Task.WhenAll(steps.Select(async q =>
        {
            var m = q.Member;
            try
            {
                m.Process.Send(q.Step);
                var r = await m.Process.ReadAsync(TimeSpan.FromSeconds(60));
                if (r.Tick != _tick) throw new InvalidDataException($"{m.Spec.Id} answered step {r.Tick} instead of {_tick}");
                m.Report = r;
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or JsonException) { m.Gone = e.Message; }
        }));
        foreach (var m in _members)
        {
            if (m.Gone is null) { Account(m, t); continue; }
            // Without a Runtime there are no commands. The body itself is still there: an aircraft falls, a hull drifts.
            var around = _world.Surroundings(m.Spec.Id, []);
            var (position, velocity) = PassiveBody.Step(m.Profile.Physical, m.Medium == "air", m.Spec.HalfHeightM, V3(m.Report.TruePosition), V3(m.Report.TrueVelocity), m.Report.YawDeg,
                new(around.FlowEastMps, around.FlowNorthMps, 0), around.ForceWorldN, around.GroundZ, StepS);
            m.Report = m.Report with { Outbox = null, Log = null, Detail = null, TruePosition = new(position.X, position.Y, position.Z), TrueVelocity = new(velocity.X, velocity.Y, velocity.Z) };
            if (m.GoneNoted) continue;
            m.GoneNoted = true;
            Log(new(Math.Round(t, 2), "world", "runtime-lost", m.Spec.Id, m.GoneOnPurpose ? "the process was ended by the scenario" : m.Gone));
            if (!m.GoneOnPurpose) Failure ??= m.Gone;
        }
        if (_members.All(m => m.Gone is not null)) Finish("RuntimeFailure");
        _windowedSteps += _members.Count(m => m.Gone is null && m.Report.Execution?.UntilS is not null);
        _execution.Sample(t, StepS, _members.Where(m => m.Gone is null).Select(m => m.Report.Execution).OfType<FleetExecutionV1>(),
            _operation.Tasks.ToDictionary(q => q.Id, q => (q.Owner, q.Revision)), _reconnected);
        WatchWorld(t);
        double ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        _stepMs.Add(ms);
        _loopTail.Add(ms);
        if (_loopTail.Count > 400) _loopTail.RemoveRange(0, 200);
        if (_operation.Finished || t >= _scenario.MaxSeconds || (_o.StopAtS is { } stop && t >= stop)) Finish(null);
        else if (_members.Any(m => m.Detail is { } d && d.Energy.RemainingWh <= 0)) Finish("EnergyExhausted");
    }

    private static Vec3 V3(Vector3SiV1 v) => new(v.X, v.Y, v.Z);

    private void ApplyDisturbances()
    {
        _channel.Disturbance.Clear();
        _channel.RangeShare.Clear();
        // In the mountains a shadow belongs to the way between two antennas, and the world adds it there.
        foreach (var shadow in _scenario.Basin is null ? _scenario.Shadows : [])
            foreach (var member in _members)
            {
                var p = member.Report.TruePosition;
                if (Math.Pow(p.X - shadow.X, 2) + Math.Pow(p.Y - shadow.Y, 2) > shadow.RadiusM * shadow.RadiusM) continue;
                string route = $"rf/{member.Spec.Id}";
                _channel.Disturbance[route] = Math.Max(_channel.Disturbance.GetValueOrDefault(route), shadow.Loss);
            }
        foreach (var e in _world.Active)
            if (e.Event is { Kind: "WeakAntenna", Target: { } node }) _channel.RangeShare[node] = e.Event.A;
            else if (e.Event.Kind is "RfOutage" or "AcousticNoise")
            {
                string link = e.Event.Kind == "RfOutage" ? "rf" : "acoustic", key = e.Event.Target is { } who ? $"{link}/{who}" : link;
                _channel.Disturbance[key] = Math.Max(_channel.Disturbance.GetValueOrDefault(key), e.Event.A > 0 ? e.Event.A : 1);
            }
    }

    /// <summary>What reaches the station from outside, and what happens to the supplies.</summary>
    private void Relief(double t)
    {
        for (; _callsTaken < _scenario.Calls.Length && _scenario.Calls[_callsTaken] is var c && t >= c.AtS; _callsTaken++) _relief!.Take(new(c.Id, c.X, c.Y, c.StdM, c.Text, c.People, c.Urgency, c.Adrift), t);
        if (_tick % 100 == 1 && _world.Basin is { } b)
        {
            var wind = _world.Air.Sample(new(_scenario.BaseX, _scenario.BaseY, 10), t).TotalWindWorldMps;
            _relief!.Read(new(Math.Round(t, 1), Math.Round(b.RiseM, 2), Math.Round(b.RainMmPerHour, 1), Math.Round(wind.X, 1), Math.Round(wind.Y, 1)) { SoilWater = Math.Round(b.SoilWater, 2) }, t);
        }
        foreach (var m in _members) if (m.Spec.Id is var id && _world.KitsOf(id) > 0) _world.HandOver(id, m.Report.Orders);
        for (; _deliveriesSeen < _world.Deliveries.Count; _deliveriesSeen++)
        {
            var d = _world.Deliveries[_deliveriesSeen];
            Log(new(d.AtS, "world", "supplied", d.PersonId, $"{d.VehicleId} handed a kit over at {d.DistanceM:F1} m for {d.Order}{(d.Again ? ", the second one for the same person" : "")}"));
        }
    }

    private void Exchange(double t)
    {
        _channel.Place(Ground, new(_scenario.BaseX, _scenario.BaseY, _scenario.BaseMastZ), ["rf"]);
        foreach (var m in _members)
        {
            _channel.Place(m.Spec.Id, V3(m.Report.TruePosition), m.Spec.Links);
            foreach (var f in m.Report.Outbox ?? [])
            {
                _wireCounts[f.Type] = _wireCounts.GetValueOrDefault(f.Type) + 1;
                _channel.Send(new(m.Spec.Id, f.To, f.Link, f.Priority, f.Bytes, f.Text, t, f.Id, f.Type));
            }
        }
        // Boats with a transponder broadcast their own position. The small ones have none: only a sensor finds them.
        foreach (var b in _scenario.Boats)
        {
            if (!b.Ais || _tick % 120 != Math.Abs(b.Id.Length * 17) % 120 || _world.BoatAt(b, t) is not { Present: true } at) continue;
            double E() => (_ais.NextDouble() + _ais.NextDouble() - 1) * 4;
            string id = "contact:ais-" + b.Id;
            _channel.Place(id, at.Position + new Vec3(0, 0, 3), ["rf"], listens: false);
            var track = new VehicleTrack(id, Math.Round(t, 1), new(Math.Round(at.Position.X + E(), 1), Math.Round(at.Position.Y + E(), 1), 0), new(Math.Round(at.Velocity.X, 1), Math.Round(at.Velocity.Y, 1), 0), b.LengthM / 2, b.HeightM / 2, 2, 3, "surface", b.Kind, []);
            string report = FleetWire.Encode(FleetWire.Envelope(id, "BROADCAST", track, DeterministicSimulationClock.DefaultEpochUtc.AddSeconds(t), MessagePriority.Normal, $"{id}-{_tick}"));
            _channel.Send(new(id, "BROADCAST", "rf", (int)MessagePriority.Normal, 168 / 8 + 10, report, t, $"{id}-{_tick}", "AisPosition"));
        }
        _operation.Tick(t);
        var (messages, events) = _operation.Drain();
        _reconnected.Clear();
        foreach (var e in events.Where(e => e.Kind == "reconnected")) _reconnected.Add(e.Subject);
        foreach (var e in events) Log(new(e.AtS, "operation", e.Kind, e.Subject, e.Text));
        foreach (var envelope in messages)
        {
            string text = FleetWire.Encode(envelope);
            _channel.Send(new(Ground, envelope.TargetNodeId, "rf", (int)envelope.Priority, FleetWire.WireBytes(text), text, t, envelope.MessageId, envelope.MessageType));
        }
        foreach (var d in _channel.Advance(t))
        {
            if (!d.Duplicate && (d.Receiver == d.Frame.To || d.Frame.To == "BROADCAST")) Said(_conversation.Of(d.Frame, "delivered", d.Receiver, d.AtS - d.Frame.SentS), t);
            else if (!d.Duplicate && !_channel.CanUse(d.Frame.To, d.Frame.Link) && _members.Exists(m => m.Spec.Id == d.Receiver && m.Medium == "surface")) Said(_conversation.Of(d.Frame, "relayed", d.Receiver), t); // A boat hears it and passes it on.
            if (_o.RecordMessages && !d.Duplicate && (d.Receiver == d.Frame.To || d.Frame.To == "BROADCAST"))
                _messages.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(d.AtS, 2), what = "delivered", d.Frame.From, d.Frame.To, at = d.Receiver, d.Frame.Link, d.Frame.Type, d.Frame.Bytes, d.Frame.MessageId, latencyMs = Math.Round((d.AtS - d.Frame.SentS) * 1000, 1) }));
            if (d.Receiver == Ground)
            {
                if (FleetWire.Decode(d.Frame.Text) is { } envelope) _operation.Receive(envelope, t);
            }
            else if (_members.Find(m => m.Spec.Id == d.Receiver) is { } to) to.Inbox.Add(new(d.Frame.Link, d.Frame.Text, d.Duplicate) { Via = _relief is null ? null : d.Frame.From });
        }
    }

    private FleetNodeStepV1 StepFor(Member m, double t)
    {
        string id = m.Spec.Id;
        var around = _world.Surroundings(id, m.Sensors);
        double at = t - StepS; // The world saw the vehicle after its last step.
        if (around.Swept.Length > 0) (m.Returns, m.Swept) = (around.Returns, around.Swept);
        if (_relief is not null) foreach (string s in around.Swept) m.Looks[s] = [.. around.Returns.Where(r => r.Sensor == s)];
        var returns = around.Returns.Select(r => new FleetReturnV1(r.Sensor, r.Kind, Math.Round(r.RangeM, 3), Math.Round(r.BearingDeg, 2), Math.Round(r.ElevationDeg, 2), Math.Round(r.WidthM, 2), Math.Round(r.Score, 3), r.Label) { TurnDeg = r.TurnDeg is { } turn ? Math.Round(turn, 1) : null }).ToArray();
        string[] swept = around.Swept;
        var delay = _world.Active.FirstOrDefault(e => e.Event.Kind == "DelayedSensor" && e.Event.Target == id);
        if (delay is not null || _late.Exists(l => l.To == m))
        {
            if (swept.Length > 0) _late.Add((t + (delay?.Event.A ?? 0), m, returns, swept, at));
            (returns, swept) = ([], []);
            int next = _late.FindIndex(l => l.To == m && l.Due <= t);
            if (next >= 0) { (_, _, returns, swept, at) = _late[next]; _late.RemoveAt(next); }
        }
        var gnss = _world.Active.Where(e => e.Event.Target == id).ToArray();
        var step = new FleetNodeStepV1(_tick, Math.Round(around.FlowEastMps, 4), Math.Round(around.FlowNorthMps, 4), new(Math.Round(around.ForceWorldN.X, 3), Math.Round(around.ForceWorldN.Y, 3), 0), Math.Round(around.GroundZ, 3))
        {
            Returns = returns.Length > 0 ? returns : null, Swept = swept.Length > 0 ? swept : null, SensedAt = Math.Round(at, 3), VisibilityM = around.VisibilityM is { } far ? Math.Round(far) : null, Inbox = m.Inbox.Count > 0 ? [.. m.Inbox] : null,
            GnssBlocked = gnss.Any(e => e.Event.Kind == "GnssLost"), GnssNoiseM = gnss.Where(e => e.Event.Kind == "GnssDegraded").Select(e => e.Event.A).DefaultIfEmpty(0).Max(),
            DeadThrusters = gnss.Where(e => e.Event.Kind == "ActuatorLoss").Select(e => (int)e.Event.A).ToArray() is { Length: > 0 } dead ? dead : null,
            DriveFaults = gnss.Where(e => e.Event.Kind is "ActuatorWeak" or "ActuatorStuck" or "ActuatorSlow")
                .Select(e => new FleetDriveFaultV1((int)e.Event.A, e.Event.Kind[8..], e.Event.Kind == "ActuatorStuck" && e.Event.C != 0 ? null : e.Event.B)).ToArray() is { Length: > 0 } faulty ? faulty : null,
            Ground = around.Tyre is { } g ? new(Math.Round(g.SlopeEast, 4), Math.Round(g.SlopeNorth, 4), Math.Round(g.Grip, 3), Math.Round(g.Rolling, 4)) : null,
            Surface = around.Surface is { } w ? new(Math.Round(w.Z, 4), Math.Round(w.SlopeEast, 4), Math.Round(w.SlopeNorth, 4), Math.Round(w.Rate, 4)) : null,
            KitsLeft = m.Process.Config.Kits > 0 ? _world.KitsOf(id) : null, ChargeWh = Math.Round(m.ChargeWh, 9),
            DeckFeet = _docks.Where(q => q.Carrier == m).Sum(q => q.Guest.Report.FeetOnDeck), DeckClamped = _docks.Exists(q => q.Carrier == m && q.Dock.Clamped),
            Deck = _docks.Find(q => q.Guest == m && q.Dock.Near(m.Pose)).Dock?.Deck is { } k ? new(Raw(k.CenterM), k.Orientation.RollDeg, k.Orientation.PitchDeg, k.Orientation.YawDeg, Raw(k.VelocityWorldMps), Raw(k.AngularVelocityWorldRad), k.HalfLengthM, k.HalfWidthM, k.Friction, k.ClampHoldN) : null,
            DeckLoad = _docks.Find(q => q.Carrier == m && q.Guest.Report.OnDeck is not null) is { Dock: { } under } on && on.Guest.Report.OnDeck is { } press &&
                under.OnBoat(m.Pose, V3(press.ForceWorldN), V3(press.TorqueBodyNm)) is var load ? new(Raw(load.ForceWorldN), Raw(load.TorqueBodyNm)) : null,
            EnergyLossWh = gnss.Where(e => e.Event.Kind == "EnergyDrop").Sum(e => e.Event.A * StepS / Math.Max(1, e.EndS - e.StartS))
        };
        m.Inbox.Clear();
        return step;
    }

    // ---- What the record keeps ----

    private void Log(FleetEventV1 e)
    {
        _pendingEvents.Add(e);
        _events.WriteLine(JsonSerializer.Serialize(e));
    }

    private readonly FleetConversation _conversation;

    private void Said(FleetTalkV1? talk, double t)
    {
        if (talk is not null) Log(new(Math.Round(t, 2), talk.From, "message", talk.To, $"{talk.Type} {talk.State}") { Talk = talk });
    }

    private void Account(Member m, double t)
    {
        var r = m.Report;
        foreach (var aid in r.Assistance ?? [])
        {
            _aidEvidence.Add(aid);
            Log(new(t, m.Spec.Id, "assistance", $"{aid.Requester}>{aid.Helper}#{aid.Sequence}", $"{aid.State} {aid.Reason}"));
        }
        double v = Math.Sqrt(r.TrueVelocity.X * r.TrueVelocity.X + r.TrueVelocity.Y * r.TrueVelocity.Y + r.TrueVelocity.Z * r.TrueVelocity.Z);
        if (!double.IsFinite(v) || !double.IsFinite(r.TruePosition.X + r.TruePosition.Y + r.TruePosition.Z)) { Failure = $"{m.Spec.Id} has a state that is not a number"; Finish("InvalidExperiment"); return; }
        m.Distance += v * StepS;
        if (v > 0.1) m.ActiveS += StepS; else m.IdleS += StepS;
        foreach (string line in r.Log ?? []) Log(new(Math.Round(t, 2), m.Spec.Id, "vehicle", m.Spec.Name, line) { Talk = _conversation.Of(m.Spec.Id, line) });
        if (r.Detail is not { } d) return;
        double span = StepS * m.Process.Config.DetailEvery;
        if (d.SensorHealth is { } sensors) _recovery.Observe(m.Spec.Id, t, sensors);
        // A chain comes once a second. The record takes fewer reports than there are, so the chain waits for the next frame that is written.
        // What a vehicle knows and asked for in a rescue comes every few seconds and waits in the same way.
        m.Detail = d with { Trace = d.Trace ?? (m.TraceWritten ? null : m.Detail?.Trace), Relief = d.Relief ?? (m.ReliefWritten ? null : m.Detail?.Relief) };
        if (d.Trace is not null) m.TraceWritten = false;
        if (d.Relief is not null) m.ReliefWritten = false;
        m.DetailCount++;
        m.ActivityS[d.Activity] = m.ActivityS.GetValueOrDefault(d.Activity) + span;
        if (d.TaskId is not null) m.TaskS += span;
        if (d.Saturation > 0.01) m.SaturatedS += span;
        (m.PhysicalOutputs, m.CSharpAllocations, m.HydRustCommands, m.HydRustFailed) = (d.PhysicalOutputs, d.CSharpAllocations, d.HydRustCommands, d.HydRustFailed);
        m.TruthReads += d.DecisionTruthReads;
        m.ComputeMax = Math.Max(m.ComputeMax, d.ComputeMs);
        m.ComputeSum += d.ComputeMs;
        m.Error = null;
        if (d.Estimate is { } e)
        {
            double error = Math.Sqrt(Math.Pow(e.X - r.TruePosition.X, 2) + Math.Pow(e.Y - r.TruePosition.Y, 2) + Math.Pow(e.Z - r.TruePosition.Z, 2));
            (m.Error, m.ErrorSum, m.ErrorCount, m.ErrorMax) = (error, m.ErrorSum + error, m.ErrorCount + 1, Math.Max(m.ErrorMax, error));
        }
        if (d.Twin.RiskWith is { } risk && risk != m.LastRisk) m.TwinRisks++;
        (m.LastRisk, m.TwinInterventions) = (d.Twin.RiskWith, d.Twin.Interventions);
        if (d.Twin.Forecasts > m.TwinForecasts && d.Twin.LastErrorM is { } te) (m.TwinForecasts, m.TwinErrorSum, m.TwinErrorCount) = (d.Twin.Forecasts, m.TwinErrorSum + te, m.TwinErrorCount + 1);
        // Cross track: distance from the straight line between the last and the next point of the route.
        m.Cross = null;
        if (d.Route is { Length: > 0 } route)
        {
            var to = V3(route[0]);
            if (Flat(to - m.LegTo) > 0.5) (m.LegFrom, m.LegTo) = (Flat(m.LegTo - V3(r.TruePosition)) < 12 && m.DetailCount > 1 ? m.LegTo : V3(r.TruePosition), to);
            var leg = m.LegTo - m.LegFrom;
            double length = Flat(leg);
            if (length > 5 && v > 0.1)
            {
                double cross = Math.Abs((r.TruePosition.X - m.LegFrom.X) * leg.Y - (r.TruePosition.Y - m.LegFrom.Y) * leg.X) / length;
                (m.Cross, m.CrossSum, m.CrossCount, m.CrossMax) = (cross, m.CrossSum + cross, m.CrossCount + 1, Math.Max(m.CrossMax, cross));
            }
        }
    }

    private static Vector3SiV1 Raw(Vec3 v) => new(Math.Round(v.X, 5), Math.Round(v.Y, 5), Math.Round(v.Z, 5));
    private static double Flat(Vec3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);

    private double Progress()
    {
        var work = _operation.Tasks.Where(q => !q.Yields).ToArray();
        return work.Length == 0 ? 0 : work.Count(q => !q.IsOpen) / (double)work.Length;
    }

    private void WatchWorld(double t)
    {
        for (; _contactsSeen < _world.Contacts.Count; _contactsSeen++)
        {
            var c = _world.Contacts[_contactsSeen];
            Log(new(Math.Round(c.AtS, 2), "world", c.Kind, c.VehicleId, $"{c.VehicleId} and {c.OtherId}, {(c.ImpactMps is { } hit ? $"{hit:F1} m/s down" : $"{c.SeparationM:F2} m")} at ({c.Position.X:F0}, {c.Position.Y:F0}, {c.Position.Z:F1})"));
        }
        foreach (var e in _world.Started)
        {
            if (_startedEvents.Add(e.Event.Id)) Log(new(Math.Round(e.StartS, 2), "world", "event", e.Event.Id, $"{e.Event.Kind} begins{(e.Event.Target is { } to ? " for " + to : "")}"));
            if (t >= e.EndS && _startedEvents.Add(e.Event.Id + "/end")) Log(new(Math.Round(t, 2), "world", "event-end", e.Event.Id, $"{e.Event.Kind} ends"));
        }
        foreach (var m in _members) if (m.Report?.Docking is { } dock) _world.Signal("dock:" + dock);
        if (_operation.Phase != _phase) _world.Signal("phase:" + (_phase = _operation.Phase));
        foreach (var task in _operation.Tasks)
        {
            if (_taskStates.TryGetValue(task.Id, out var before) && before == task.State) continue;
            _taskStates[task.Id] = task.State;
            if (task.State == OperationTaskState.Active) _world.Signal("task-active:" + task.Id);
            if (task.State == OperationTaskState.Completed) _world.Signal("task-completed:" + task.Id);
        }
        int tenths = (int)(Progress() * 10);
        if (_operation.Tasks.Any(q => q.Kind == "verify")) for (int i = 1; i <= tenths; i++) _world.Signal($"progress:0.{i}");
        int every = Math.Max(1, (int)Math.Round(1 / (_o.RecordHz * StepS)));
        if (_tick % every == 0)
        {
            _frames.WriteLine(JsonSerializer.Serialize(Frame(full: _tick % 20 == 0, takeEvents: false)));
            foreach (var m in _members) { m.TraceWritten = m.ReliefWritten = true; m.Looks.Clear(); }
        }
    }

    /// <summary>What the vehicles and the coordinator report themselves, without anything that only the simulation knows.</summary>
    public FleetStatusV1 Status()
    {
        var frame = Frame(full: true, takeEvents: false, keepEvents: true);
        return new(_o.RunId, _scenario.Id, frame.T, frame.Phase, _operation.Outcome, [.. _members.Select(m => new FleetVehicleStatusV1(m.Spec.Id, m.Spec.Name, m.Medium, !m.Process.Process.HasExited, m.Detail))], frame.Tasks!, frame.Candidates!, frame.Links);
    }

    private double Latency(string link) => _channel.Stats.LatencyS.GetValueOrDefault(link) is { Count: > 0 } l ? Math.Round(1000 * l.Skip(Math.Max(0, l.Count - 40)).Average(), 1) : 0;

    private FleetVehicleFrameV1 AtItsStart(FleetVehicleSpec s) => new(s.Id, new(s.X, s.Y, s.Z), new(0, 0, 0), 0, 0, s.YawDeg, false, null, null, null, 0, Math.Round(_scenario.GroundZ(s.X, s.Y), 2));

    public FleetFrameV1 Frame(bool full, bool takeEvents = true, bool keepEvents = false)
    {
        double t = Time;
        var wind = _world.Air.Sample(new(0, 0, 10), t).TotalWindWorldMps;
        var current = _world.Ocean.GetWaterVelocityWorldMps(new(0, 0, -3), t);
        var s = _channel.Stats;
        double Side(double v) => double.IsFinite(v) ? Math.Round(v, 2) : -1;
        var frame = new FleetFrameV1(Math.Round(t, 3), _operation.Phase, Finished ? ResultClass : "Running",
            [.. _members.Select(m => m.Report is null ? AtItsStart(m.Spec) : new FleetVehicleFrameV1(m.Spec.Id, m.Report.TruePosition, m.Report.TrueVelocity, Math.Round(m.Report.RollDeg, 2), Math.Round(m.Report.PitchDeg, 2), Math.Round(m.Report.YawDeg, 2), !m.Process.Process.HasExited, m.Detail,
                m.Error is { } e ? Math.Round(e, 3) : null, m.Cross is { } c ? Math.Round(c, 3) : null, Math.Round(m.Distance, 1), Math.Round(_scenario.GroundZ(m.Report.TruePosition.X, m.Report.TruePosition.Y), 2)))],
            [.. _scenario.Boats.Select(b => (b, _world.BoatAt(b, t))).Where(x => x.Item2.Present).Select(x => new FleetBoatFrameV1(x.b.Id, Math.Round(x.Item2.Position.X, 2), Math.Round(x.Item2.Position.Y, 2), Math.Round(Math.Atan2(x.Item2.Velocity.Y, x.Item2.Velocity.X) * 180 / Math.PI, 1), Math.Round(x.Item2.Velocity.Length, 2)))],
            new(Math.Round(wind.X, 2), Math.Round(wind.Y, 2), Math.Round(current.X, 3), Math.Round(current.Y, 3), Math.Round(Hydronom.Simulation.Environment.WaveSpectrumFactory.ComputeSignificantWaveHeightM(_world.Ocean.WaveComponents), 2), Math.Round(_world.Air.MeteorologicalVisibilityM),
                full ? [.. _world.Ocean.WaveComponents.Take(16).Select(w => new FleetWaveV1(Math.Round(w.AmplitudeM, 4), Math.Round(w.WavelengthM, 3), Math.Round(w.DirectionRad, 4), Math.Round(w.PhaseRad, 4)))] : null),
            new(s.Transmitted, s.Delivered, s.Lost, s.Duplicates, s.QueueDrops, s.OutOfOrder, Latency("rf"), Latency("acoustic"), _world.IsActive("RfOutage"), _world.IsActive("AcousticNoise")),
            new(_world.Contacts.Count(c => c.Kind is "Collision" or "Grounding"), _world.Contacts.Count(c => c.Kind == "NearMiss"), Side(_world.MinVehicleSeparationM), Side(_world.MinObstacleSeparationM), _operation.Reassignments, _operation.Refusals,
                _operation.Candidates.Count(c => c.Status == "FalsePositive"), _operation.Candidates.Count(c => c.Status is "Inspected" or "NothingBelow"), _operation.Candidates.Count, Math.Round(Progress(), 3)))
        {
            Events = _pendingEvents.Count > 0 ? [.. _pendingEvents] : null, ActiveEvents = [.. _world.Active.Select(e => e.Event.Id)],
            Sensing = [.. _members.Where(m => m.Swept.Length > 0).Select(m => new FleetSensingV1(m.Spec.Id, [.. (_relief is null ? m.Returns : m.Looks.Values.SelectMany(r => r)).Select(r => new FleetReturnV1(r.Sensor, r.Kind, Math.Round(r.RangeM, 2), Math.Round(r.BearingDeg, 1), Math.Round(r.ElevationDeg, 1), Math.Round(r.WidthM, 2), Math.Round(r.Score, 2), r.Label))], _relief is null ? m.Swept : [.. m.Looks.Keys]))],
            Basin = BasinFrame(), Supports = full && _relief is not null ? [.. _relief.Supports.Select(View)] : null,
            Docks = _docks.Count > 0 ? [.. _docks.Select(q => View(q.Dock, q.Guest))] : null
        };
        if (full)
        {
            Measure();
            var tail = _loopTail.Order().ToArray();
            frame = frame with
            {
                Tasks = [.. _operation.Tasks.Select(q => new FleetTaskV1(q.Id, q.Kind, q.Domain, q.State.ToString(), q.Owner, q.Revision, q.Progress, q.Reason, Math.Round(q.Target.X, 1), Math.Round(q.Target.Y, 1), Math.Round(q.Target.Z, 1), q.DependsOn, Math.Round(q.CreatedS, 1), q.StartedS is { } a ? Math.Round(a, 1) : null, q.EndedS is { } b ? Math.Round(b, 1) : null))],
                Candidates = [.. _operation.Candidates.Select(q => new FleetCandidateV1(q.Id, Math.Round(q.Position.X, 1), Math.Round(q.Position.Y, 1), Math.Round(q.StdM, 1), q.Status, Math.Round(q.Confidence, 3), q.FirstSeenBy, Math.Round(q.FirstSeenS, 1), q.ObjectKind))],
                Performance = tail.Length == 0 ? null : new(Math.Round(tail.Average(), 3), Math.Round(tail[(int)(tail.Length * 0.95)], 3), Math.Round(Time / Math.Max(0.01, _wall.Elapsed.TotalSeconds), 2), Math.Round(_cpuPercent, 1), Math.Round(_runtimeMb, 1), Math.Round(Environment.WorkingSet / 1048576.0, 1))
            };
        }
        if ((takeEvents || full) && !keepEvents) _pendingEvents.Clear();
        return frame;
    }

    /// <summary>A case for a viewer. The runtime writes its own calls in the same form.</summary>
    private static FleetSupportV1 View(SupportCase c) => new(c.Call.CallId, c.Call.Revision, c.Call.Caller, c.Call.Kind, c.Call.X, c.Call.Y, c.Call.Urgency, c.State.ToString(), c.Helper, c.Reason, Math.Round(c.OpenedS, 1), Math.Round(c.UntilS, 1), Math.Round(c.Progress, 2),
        [.. c.Offers.Select(o => new FleetSupportOfferV1(o.Helper, o.Reason, o.ArrivesInS, o.WorkS, o.EnergyWh, o.ReserveAfterWh, o.OwnImportance, o.Confidence, o.Possible ? Math.Round(SupportDesk.Weight(c.Call, o), 1) : null))]);

    private void Measure()
    {
        double wall = _wall.Elapsed.TotalSeconds;
        if (wall - _cpuAt < 2) return;
        double cpu = Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds, mb = 0;
        foreach (var m in _members)
            try { m.Process.Process.Refresh(); cpu += m.Process.Process.TotalProcessorTime.TotalSeconds; mb += m.Process.Process.WorkingSet64 / 1048576.0; } catch (InvalidOperationException) { }
        if (_cpuAt > 0) _cpuPercent = 100 * (cpu - _cpuBefore) / (wall - _cpuAt) / Environment.ProcessorCount;
        (_cpuAt, _cpuBefore, _runtimeMb) = (wall, cpu, mb);
    }

    public void Fail(Exception e)
    {
        Failure = e.Message;
        Finish("RuntimeFailure");
    }

    private void Finish(string? forced)
    {
        if (Finished) return;
        Finished = true;
        // A run that never got its vehicles has no state to describe.
        bool began = _members.All(m => m.Report is not null);
        if (forced is not null && Failure is null && forced == "RuntimeFailure") Failure = "ALL_VEHICLES_LOST";
        ResultClass = forced ?? "Unevaluated";
        if (began)
        {
            // The evaluator gets the record and nothing else, so an old record can be judged again in the same way.
            _frames.Flush();
            string closing = JsonSerializer.Serialize(Frame(full: true, takeEvents: false));
            if (_relief is not null)
            {
                _frames.WriteLine(closing);
                _frames.Flush();
                _events.Flush();
                Relieved = ReliefEvaluator.Evaluate(_o.OutFolder, JsonSerializer.Serialize(Summary()), _scenario);
                ResultClass = Relieved.Result;
                File.WriteAllText(Path.Combine(_o.OutFolder, "evaluation.json"), JsonSerializer.Serialize(Relieved, Indented));
            }
            else
            {
            using (var written = new StreamReader(new FileStream(Path.Combine(_o.OutFolder, "frames.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                Evaluation = MissionEvaluator.Evaluate(RunEvidence.Read(JsonSerializer.Serialize(Summary()), Lines(written).Append(closing), _scenario));
            ResultClass = Evaluation.Result;
            File.WriteAllText(Path.Combine(_o.OutFolder, "evaluation.json"), JsonSerializer.Serialize(Evaluation, Indented));
            }
        }
        Log(new(Math.Round(Time, 2), "result", ResultClass, _o.RunId, Failure ?? (Evaluation is { } e ? $"declared {e.Declared}{(e.FailedCriteria.Count > 0 ? "; not met: " + string.Join(", ", e.FailedCriteria) : "")}" : "no evaluation")));
        if (began)
        {
            _frames.WriteLine(JsonSerializer.Serialize(Frame(full: true)));
            File.WriteAllText(Path.Combine(_o.OutFolder, "summary.json"), JsonSerializer.Serialize(Summary(), Indented));
        }
        _frames.Flush();
        _events.Flush();
        _messages.Flush();
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static IEnumerable<string> Lines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line) yield return line;
    }

    private object Summary()
    {
        double Pct(List<double> l, double p) => l.Count == 0 ? 0 : Math.Round(l.Order().ElementAt((int)Math.Min(l.Count - 1, l.Count * p)), 3);
        var stats = _channel.Stats;
        return new
        {
            _o.ExperimentId, _o.RunId, ScenarioId = _scenario.Id, GitCommit = _commit, _o.Seed, DigitalTwinMode = _o.TwinMode, _o.LearningMode, _o.AuthorizeNext, Order = _o.NearestFirst ? "nearest" : "tour", TerminalStatus = ResultClass, OperationOutcome = _operation.Outcome, ReliefMode = _relief is null ? null : _o.Relief.ToString(), Variant = _scenario.Basin?.Variant, Evaluation, Relieved, Failure,
            SimSeconds = Math.Round(Time, 2), WallSeconds = Math.Round(_wall.Elapsed.TotalSeconds, 1), StepSeconds = StepS, Phase = _operation.Phase,
            Phases = _operation.Events.Where(e => e.Kind == "phase").Select(e => new { e.Subject, e.AtS }).ToArray(),
            Vehicles = _members.Select(m => new
            {
                VehicleId = m.Spec.Id, m.Spec.Name, DistanceM = Math.Round(m.Distance, 1), ActiveS = Math.Round(m.ActiveS, 1), IdleS = Math.Round(m.IdleS, 1), OnTaskS = Math.Round(m.TaskS, 1),
                Energy = m.Detail?.Energy, SaturatedS = Math.Round(m.SaturatedS, 1), MeanPositionErrorM = Mean(m.ErrorSum, m.ErrorCount), MaxPositionErrorM = Math.Round(m.ErrorMax, 3),
                MeanCrossTrackM = Mean(m.CrossSum, m.CrossCount), MaxCrossTrackM = Math.Round(m.CrossMax, 3), TwinForecasts = m.TwinForecasts, MeanTwinErrorM = Mean(m.TwinErrorSum, m.TwinErrorCount), TwinRisks = m.TwinRisks, TwinInterventions = m.TwinInterventions,
                DecisionTruthReadCount = m.TruthReads, PhysicalOutputCount = m.PhysicalOutputs, CSharpAllocationCount = m.CSharpAllocations, m.HydRustCommands, HydRustSucceeded = m.HydRustCommands - m.HydRustFailed, m.HydRustFailed, RuntimePid = m.Process.Pid, m.Process.HydRustPid,
                MeanComputeMsPerStep = Mean(m.ComputeSum, m.DetailCount * m.Process.Config.DetailEvery), ActivityS = m.ActivityS.ToDictionary(a => a.Key, a => Math.Round(a.Value, 1)),
                FinalPosition = m.Report.TruePosition, TasksCompleted = _operation.Tasks.Count(q => q.Owner == m.Spec.Id && q.State == OperationTaskState.Completed && !q.Yields)
            }).ToArray(),
            WindowedExecutionSteps = _windowedSteps,
            RuntimeMessages = _wireCounts,
            SupportEvents = _operation.Events.Where(e => e.Kind.StartsWith("support-", StringComparison.Ordinal) || e.Kind == "recovery-support").ToArray(),
            Assistance = _aidEvidence,
            SensorOutages = _recovery.Episodes,
            ExecutionIncidents = _execution.Incidents,
            Tasks = _operation.Tasks.Select(q => new { q.Id, State = q.State.ToString(), q.Owner, q.Revision, q.Reason, q.CreatedS, q.StartedS, q.EndedS, q.Handovers, q.Result }).ToArray(),
            Fleet = new
            {
                _operation.Reassignments, _operation.Refusals, _operation.DuplicateOwnershipCount, _operation.StationDuplicates, _operation.StationExpired,
                Collisions = _world.Contacts.Count(c => c.Kind is "Collision" or "Grounding"), NearMisses = _world.Contacts.Count(c => c.Kind == "NearMiss"), HardLandings = _world.Contacts.Count(c => c.Kind == "HardLanding"),
                MinVehicleSeparationM = double.IsFinite(_world.MinVehicleSeparationM) ? Math.Round(_world.MinVehicleSeparationM, 2) : (double?)null, MinObstacleSeparationM = double.IsFinite(_world.MinObstacleSeparationM) ? Math.Round(_world.MinObstacleSeparationM, 2) : (double?)null
            },
            Contacts = _world.Contacts,
            Deliveries = _relief is null ? null : _world.Deliveries,
            Decks = _docks.Count == 0 ? null : _docks.Select(q => new { q.Dock.Boat, q.Dock.Aircraft, FromWh = Math.Round(q.Dock.FromWh, 3), ToWh = Math.Round(q.Dock.ToWh, 3), HeatWh = Math.Round(q.Dock.HeatWh, 3), q.Dock.Events }).ToArray(),
            Chargers = _pads.Count == 0 ? null : _pads.Select(q => new { Id = q.Key, FromWh = Math.Round(q.Value.From, 3), ToWh = Math.Round(q.Value.To, 3), HeatWh = Math.Round(q.Value.Heat, 3) }).ToArray(),
            Supports = _relief?.Supports.Select(c => new { c.Call, State = c.State.ToString(), c.Helper, c.Reason, c.OpenedS, c.AwardedS, c.EndedS, c.Awards, c.Result, Steps = c.Steps.Select(q => new { q.AtS, State = q.State.ToString(), q.By, q.Reason }) }).ToArray(),
            Communication = new
            {
                stats.Offered, stats.Transmitted, stats.Delivered, stats.Lost, stats.OutOfRange, stats.Duplicates, stats.QueueDrops, stats.OutOfOrder, stats.BytesSent,
                LossShare = Math.Round(stats.Lost / Math.Max(1.0, stats.Lost + stats.Delivered), 4),
                LatencyMs = stats.LatencyS.ToDictionary(l => l.Key, l => new { Mean = Math.Round(l.Value.Average() * 1000, 1), P50 = Math.Round(Pct(l.Value, 0.50) * 1000, 1), P95 = Math.Round(Pct(l.Value, 0.95) * 1000, 1), P99 = Math.Round(Pct(l.Value, 0.99) * 1000, 1), Max = Math.Round(l.Value.Max() * 1000, 1), Count = l.Value.Count })
            },
            WorldEvents = _world.Started.Select(e => new { e.Event.Id, e.Event.Kind, e.Event.Target, e.StartS, EndS = double.IsFinite(e.EndS) ? e.EndS : (double?)null }).ToArray(),
            Performance = new { StepWallMeanMs = _stepMs.Count == 0 ? 0 : Math.Round(_stepMs.Average(), 3), StepWallP95Ms = Pct(_stepMs, 0.95), StepWallP99Ms = Pct(_stepMs, 0.99), StepWallMaxMs = Pct(_stepMs, 1), RealTimeFactor = Math.Round(Time / Math.Max(0.01, _wall.Elapsed.TotalSeconds), 2), CpuPercent = Math.Round(_cpuPercent, 1), RuntimeMb = Math.Round(_runtimeMb, 1) }
        };
        static double? Mean(double sum, long n) => n == 0 ? null : Math.Round(sum / n, 4);
    }

    public async ValueTask DisposeAsync()
    {
        if (!Finished) Finish("Stopped");
        await Task.WhenAll(_members.Select(m => m.Process.DisposeAsync().AsTask()));
        await _frames.DisposeAsync();
        await _events.DisposeAsync();
        await _messages.DisposeAsync();
        if (ResultClass == "RuntimeFailure") File.WriteAllText(Path.Combine(_o.OutFolder, "failure.txt"), string.Join("\n\n", _members.Select(m => $"== {m.Spec.Id}\n{m.Process.LastErrors}")));
    }
}
