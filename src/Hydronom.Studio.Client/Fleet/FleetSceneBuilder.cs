using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Fleet;

[Flags]
public enum FleetLayers
{
    None = 0, Trails = 1, Plans = 2, Twin = 4, SensorVolumes = 8, Returns = 16, Estimates = 32, Links = 64, Labels = 128, Thrust = 256, Marks = 512, Zones = 1024, Beams = 2048, ClearSea = 4096, Grid = 8192, Flow = 16384,
    Default = Trails | Plans | Twin | Returns | Labels | Marks | Zones | Beams | Links
}

/// <summary>What one viewport shows of a frame.</summary>
public sealed record FleetPicture(byte[] SceneUtf8, IReadOnlyList<byte[]> Paths, IReadOnlyList<SceneLabel> Labels, byte[]? Weather = null);

/// <summary>
/// Turns frames of an operation into scenes of the renderer. Positions, routes, forecasts and returns are the reported ones;
/// a frame is shown as it is, without positions in between.
/// </summary>
public sealed class FleetSceneBuilder
{
    /// <summary>Line colours by the order of the vehicles in the operation, the same as in the charts.</summary>
    public static readonly IReadOnlyList<string> Colors = ["#4C9BE8", "#1FA890", "#D08A2E", "#C46BC0"];
    private static readonly byte[] NoPaths = "[]"u8.ToArray();
    private const double WakeSeconds = 45;

    private readonly FleetSceneV1 _scene;
    private readonly IReadOnlyList<VehicleProfileSummary?> _profiles;
    private readonly VizObstacleNodeV1[] _still;
    private readonly HashSet<string> _houses;
    private readonly byte[] _zones;
    private readonly Dictionary<string, List<(double T, double X, double Y)>> _boatWakes = [];
    private const double RecentTrailS = 150;
    private byte[] _trails = NoPaths;
    private (int From, int To) _trailRange = (-1, -1);
    private long _sequence;
    private FleetWaveV1[] _waves = [];

    /// <param name="profilesRoot">Folder with the packages that the vehicles of the operation name. A vehicle without a package gets the neutral stand-in of the renderer.</param>
    public FleetSceneBuilder(FleetSceneV1 scene, string? profilesRoot)
    {
        _scene = scene;
        _profiles = scene.Vehicles.Select(v => profilesRoot is not null && Path.Combine(profilesRoot, v.ProfileId) is var folder && Directory.Exists(folder) ? VehicleProfileCatalog.Load(folder) : null).ToArray();
        Models = _profiles.OfType<VehicleProfileSummary>().Select(p => p.RenderModelUtf8).ToArray();
        Ground = new(scene.GridMinX, scene.GridMinY, scene.GridStepM, scene.GridColumns, scene.GridRows, scene.GroundZ);
        _still = [.. scene.Solids.Select(Solid), .. scene.Sites.Where(s => s.ObjectKind != "none").Select(s => new VizObstacleNodeV1("object-" + s.Id, s.X, s.Y, s.GroundZ, 1.1, 1.3, s.ObjectKind)), .. Places()];
        _houses = [.. scene.Solids.Where(s => s.Kind == "building").Select(s => s.Id)];
        _zones = Encode(w =>
        {
            if (scene.Basin is null)
            foreach (var z in scene.Zones)
            {
                double x = z.WidthM / 2, y = z.HeightM / 2;
                Draw(w, [z.X - x, z.Y - y, 0.6, z.X + x, z.Y - y, 0.6, z.X + x, z.Y + y, 0.6, z.X - x, z.Y + y, 0.6, z.X - x, z.Y - y, 0.6], "#E3E9F0", 0.75f, 1.6f);
            }
        });
    }

    public FleetSceneV1 Scene => _scene;
    /// <summary>Word for a kind of object in the language of the operator.</summary>
    public Func<string, string> NameOf { get; set; } = kind => kind;
    public SceneGround Ground { get; }
    /// <summary>The whole valley, once it is there. It draws the houses itself.</summary>
    public SceneLand? Land { get; set; }
    public IReadOnlyList<byte[]> Models { get; }
    public double LengthOf(int vehicle) => _profiles[vehicle]?.LengthM ?? 1.2;
    public VehicleProfileSummary? ProfileOf(int vehicle) => _profiles[vehicle];

    private static VizObstacleNodeV1 Solid(FleetSceneSolidV1 s)
    {
        string kind = s.Kind == "buoy" ? s.TopZ - s.BottomZ > 2 ? "sea_buoy" : "small_buoy" : s.Kind;
        return new(s.Id, s.X, s.Y, s.BottomZ, s.RadiusM, s.TopZ - s.BottomZ, kind) { YawDeg = Math.Abs(s.Id.Sum(c => c * 37)) % 360 };
    }

    /// <summary>The places of the operation on the shore. Their size is a picture; the physics knows them as points.</summary>
    private IEnumerable<VizObstacleNodeV1> Places()
    {
        double At(double x, double y)
        {
            int i = (int)Math.Clamp((x - _scene.GridMinX) / _scene.GridStepM, 0, _scene.GridColumns - 1), j = (int)Math.Clamp((y - _scene.GridMinY) / _scene.GridStepM, 0, _scene.GridRows - 1);
            return _scene.GroundZ[j * _scene.GridColumns + i];
        }
        var (pad, dock, home) = (_scene.Pad, _scene.Dock, _scene.Base);
        yield return new("place-pad", pad.X, pad.Y, Math.Min(At(pad.X, pad.Y), pad.Z - 0.25), 3.2, Math.Max(0.25, pad.Z - Math.Min(At(pad.X, pad.Y), pad.Z - 0.25)), "pad");
        yield return new("place-dock", dock.X - 5, dock.Y - 6, At(dock.X, dock.Y), 2, Math.Max(1, 0.9 - At(dock.X, dock.Y)), "dock") { WidthM = 16 };
        yield return new("place-base", home.X - 9, home.Y - 6, At(home.X - 9, home.Y - 6), 6, 7, "house");
    }

    /// <param name="index">Index of the frame in the history, for the trails.</param>
    /// <param name="focus">Vehicle that the camera follows, or -1.</param>
    public FleetPicture Build(FleetFrameV1 frame, FleetHistory history, int index, FleetLayers layers, int focus, double? waterVisibilityM = null)
    {
        if (frame.Sea.Waves is { } waves) _waves = waves;
        UpdateWakes(frame);
        var nodes = new List<VizObstacleNodeV1>(_still.Length + frame.Boats.Length);
        nodes.AddRange(Land is null ? _still : _still.Where(s => !_houses.Contains(s.ObstacleId)));
        foreach (var b in frame.Boats)
            if (Array.Find(_scene.Boats, s => s.Id == b.Id) is { } boat)
                nodes.Add(new("boat-" + b.Id, b.X, b.Y, 0, boat.LengthM / 2, boat.HeightM, "boat_" + boat.Kind) { WidthM = boat.BeamM, YawDeg = b.YawDeg });
        foreach (var p in frame.Basin?.People ?? [])
        {
            nodes.Add(new("person-" + p.Id, p.X, p.Y, p.Z, 0.42, 1.75, "person") { YawDeg = Math.Abs(p.Id.Sum(c => c * 37)) % 360 });
            // Whoever drifts holds on to what is left of their boat.
            if (p.Drifts) nodes.Add(new("raft-" + p.Id, p.X, p.Y, p.Z - 0.2, 1.25, 0.42, "raft") { WidthM = 1.5, YawDeg = Math.Abs(p.Id.Sum(c => c * 37)) % 360 });
            // The kit stays with them.
            if (p.SuppliedS is { } at && at <= frame.T) nodes.Add(new("kit-" + p.Id, p.X + 0.9, p.Y + 0.3, p.Z, 0.35, 0.4, "kit"));
        }
        var overlays = new Dictionary<string, VizOverlayV1>();
        for (int i = 0; i < frame.Vehicles.Length; i++) overlays[frame.Vehicles[i].Id] = OverlayOf(frame, frame.Vehicles[i], layers);
        var scene = new VizSceneDeltaV1
        {
            Epoch = 1, BaseRevision = 0, Sequence = ++_sequence, IsFullSnapshot = true, SimTimeSeconds = frame.T, Domain = VizSceneDomainV1.SurfaceSea,
            VisualWaveAmplitudeM = frame.Sea.SignificantWaveM / 4,
            Vehicles = [.. frame.Vehicles.Select(v => new VizVehicleNodeV1(v.Id, ProfileId(v.Id), v.Position.X, v.Position.Y, v.Position.Z, v.RollDeg, v.PitchDeg, v.YawDeg, 0, IsSimulated: true))],
            Obstacles = nodes, VehicleOverlays = overlays, FocusVehicleId = focus >= 0 && focus < _scene.Vehicles.Length ? _scene.Vehicles[focus].Id : null,
            Waves = [.. _waves.Where(w => w.AmplitudeM > 0).Take(16).Select(w => new VizWaveV1(w.AmplitudeM, w.WavelengthM, w.DirectionRad, w.PhaseRad))],
            WaterVisibilityM = frame.Basin?.WaterVisibilityM ?? waterVisibilityM
        };
        return new(scene.ToCanonicalUtf8(),
            [layers.HasFlag(FleetLayers.Zones) ? _zones : NoPaths, layers.HasFlag(FleetLayers.Trails) ? Trails(history, index, focus >= 0) : NoPaths, Moving(frame, history, index, layers, focus)],
            layers.HasFlag(FleetLayers.Labels) ? LabelsOf(frame, layers, focus) : [], WeatherOf(frame));
    }

    /// <summary>What the sky and the river of a basin look like now.</summary>
    private static byte[]? WeatherOf(FleetFrameV1 frame) => frame.Basin is not { } b ? null : JsonSerializer.SerializeToUtf8Bytes(new
    {
        riseM = b.RiseM, rainMmPerHour = b.RainMmPerHour, cloudShare = b.CloudShare, flowFactor = b.FlowFactor ?? 1, soilWater = b.SoilWater,
        windEast = frame.Sea.WindEast, windNorth = frame.Sea.WindNorth, bridgesDown = b.BridgesDown
    });

    private string ProfileId(string vehicle) => Array.Find(_scene.Vehicles, v => v.Id == vehicle)?.ProfileId is { Length: > 0 } p ? p : "generic";
    private int IndexOf(string vehicle) => Array.FindIndex(_scene.Vehicles, v => v.Id == vehicle);
    public static string ColorOf(int vehicle) => Colors[Math.Clamp(vehicle, 0, Colors.Count - 1)];

    private VizOverlayV1 OverlayOf(FleetFrameV1 frame, FleetVehicleFrameV1 v, FleetLayers layers)
    {
        static VizPointV1 P(Vector3SiV1 p) => new(p.X, p.Y, p.Z);
        var d = v.Detail;
        int i = IndexOf(v.Id);
        var actuators = i >= 0 ? _profiles[i]?.Actuators : null;
        return new()
        {
            VelocityWorldMps = P(v.Velocity), Kits = d?.Relief?.Kits,
            Estimate = layers.HasFlag(FleetLayers.Estimates) && d?.Estimate is { } e ? new(P(e), v.RollDeg, v.PitchDeg, d.EstimateYawDeg ?? v.YawDeg, d.PositionStdM) : null,
            // The forecast has no heading of its own, so the ghost keeps the present one.
            Twin = layers.HasFlag(FleetLayers.Twin) && d?.Twin.Forecast is { } f ? new(P(f), v.RollDeg, v.PitchDeg, v.YawDeg, d.Twin.PositionStdM ?? 0) : null,
            Thrusters = d is null || actuators is null ? null : [.. d.ThrustersN.Take(actuators.Count).Select((n, k) => new VizThrustV1(actuators[k].Id, n) { Failed = k < d.ThrustersHealthy.Length && !d.ThrustersHealthy[k] })],
            WindWorldMps = layers.HasFlag(FleetLayers.Flow) ? new(frame.Sea.WindEast, frame.Sea.WindNorth, 0) : null,
            CurrentWorldMps = layers.HasFlag(FleetLayers.Flow) ? new(frame.Sea.CurrentEast, frame.Sea.CurrentNorth, 0) : null
        };
    }

    // ---- Paths ----------------------------------------------------------------------------------------------------

    /// <param name="recent">Close to a vehicle only the last minutes are drawn: the lines of an hour would hide the picture.</param>
    private byte[] Trails(FleetHistory history, int index, bool recent)
    {
        if (index < 0) return NoPaths;
        // A long trail is sent again only when it grew by a visible piece.
        int shown = index - index % Math.Max(1, history.T.Count > 20_000 ? 10 : history.T.Count > 4000 ? 4 : 1);
        int first = recent ? Math.Max(0, history.T.FindIndex(t => t >= history.T[index] - RecentTrailS)) : 0;
        first -= first % 20;
        if (_trailRange == (first, shown)) return _trails;
        _trailRange = (first, shown);
        return _trails = Encode(w =>
        {
            for (int k = 0; k < history.Tracks.Count; k++)
            {
                var t = history.Tracks[k];
                var points = new List<double>();
                double lx = double.NaN, ly = 0, lz = 0;
                for (int i = first; i <= shown; i++)
                {
                    if (double.IsNaN(t.X[i])) continue;
                    if (!double.IsNaN(lx) && Math.Abs(t.X[i] - lx) + Math.Abs(t.Y[i] - ly) + Math.Abs(t.Z[i] - lz) < 0.8) continue;
                    (lx, ly, lz) = (t.X[i], t.Y[i], t.Z[i]);
                    points.AddRange([lx, ly, lz + 0.25]);
                }
                if (points.Count >= 6) Draw(w, points, ColorOf(k), 0.85f, 2.2f, through: true);
            }
        });
    }

    private void UpdateWakes(FleetFrameV1 frame)
    {
        foreach (var b in frame.Boats)
        {
            if (!_boatWakes.TryGetValue(b.Id, out var past)) _boatWakes[b.Id] = past = [];
            if (past.Count > 0 && (frame.T < past[^1].T || frame.T - past[^1].T > 30)) past.Clear();
            if (past.Count == 0 || Math.Abs(b.X - past[^1].X) + Math.Abs(b.Y - past[^1].Y) > 0.3) past.Add((frame.T, b.X, b.Y));
            past.RemoveAll(p => p.T < frame.T - WakeSeconds);
        }
    }

    private byte[] Moving(FleetFrameV1 frame, FleetHistory history, int index, FleetLayers layers, int focus) => Encode(w =>
    {
        if (layers.HasFlag(FleetLayers.Marks))
            foreach (var s in _scene.Sites)
            {
                if (s.MarkKind == "person") continue; // They stand there themselves.
                if (s.AppearsWith is { } cause && !history.Events.Exists(e => e.Kind == "event" && e.Subject == cause && e.T <= frame.T)) continue;
                var (color, fill) = s.MarkKind switch
                {
                    "tarpaulin" => ("#C9582B", 0.9f), "sheen" => ("#B9A7D9", 0.34f), "algae" => ("#4F8A3A", 0.42f), "bubbles" => ("#D8F1F5", 0.38f), "foam" => ("#F4F7F8", 0.5f), _ => ("#7C5A34", 0.36f)
                };
                Draw(w, Circle(s.X, s.Y, Math.Max(0, s.GroundZ + 0.1), s.MarkRadiusM, 28), color, 0, 0, fill: fill);
            }
        foreach (var b in frame.Boats)
            if (_boatWakes.TryGetValue(b.Id, out var past) && past.Count > 2 && Array.Find(_scene.Boats, s => s.Id == b.Id) is { } boat)
            {
                var (sin, cos) = Math.SinCos(b.YawDeg * Math.PI / 180);
                double back = boat.LengthM * 0.46;
                Draw(w, [.. past.SelectMany(p => new[] { p.X - cos * back, p.Y - sin * back, 0 }), b.X - cos * back, b.Y - sin * back, 0], "#FFFFFF", 1, 1, wakeBeam: boat.BeamM, wakeStrength: Math.Min(1, b.SpeedMps / 3.5));
            }
        for (int k = 0; k < frame.Vehicles.Length; k++)
        {
            var v = frame.Vehicles[k];
            int i = IndexOf(v.Id);
            if (i < 0) continue;
            string color = ColorOf(i);
            var (p, d, track) = (v.Position, v.Detail, history.Tracks[i]);
            double speed = Math.Sqrt(v.Velocity.X * v.Velocity.X + v.Velocity.Y * v.Velocity.Y);
            if (_scene.Vehicles[i].Medium == "surface" && speed > 0.15 && index > 2)
            {
                var past = new List<double>();
                for (int j = Math.Max(0, history.IndexAt(frame.T - 20)); j < index; j++) if (!double.IsNaN(track.X[j])) past.AddRange([track.X[j], track.Y[j], 0]);
                past.AddRange([p.X, p.Y, 0]);
                if (past.Count > 9) Draw(w, past, "#FFFFFF", 1, 1, wakeBeam: _profiles[i]?.WidthM ?? 0.7, wakeStrength: Math.Min(1, speed / 1.2));
            }
            if (layers.HasFlag(FleetLayers.Beams) && i != focus && (focus < 0 || Math.Pow(frame.Vehicles[focus].Position.X - p.X, 2) + Math.Pow(frame.Vehicles[focus].Position.Y - p.Y, 2) > 225)) Draw(w, [p.X, p.Y, p.Z + 1.2, p.X, p.Y, p.Z + 26], color, 0.8f, 2.4f, through: true);
            if (d is null) continue;
            if (layers.HasFlag(FleetLayers.Plans))
            {
                double lift = p.Z > -0.6 && p.Z < 0.6 ? 0.35 : 0;
                var way = d.Way is { Length: > 1 } planned ? planned : d.Target is { } target ? [target] : [];
                if (way.Length > 0) Draw(w, [p.X, p.Y, p.Z + lift, .. way.Skip(way.Length > 1 ? 1 : 0).SelectMany(q => new[] { q.X, q.Y, q.Z + lift })], color, 0.95f, 3f, through: true);
                if (way.Length > 0) Draw(w, Circle(way[^1].X, way[^1].Y, way[^1].Z + lift, 1.6, 24), color, 0.95f, 2.4f, through: true);
                if (d.Route is { Length: > 1 } rest) Draw(w, [.. rest.SelectMany(q => new[] { q.X, q.Y, q.Z + lift })], color, 0.35f, 1.6f, through: true);
            }
            if (layers.HasFlag(FleetLayers.Twin) && d.Twin.Forecast is { } f) Draw(w, [p.X, p.Y, p.Z + 0.3, f.X, f.Y, f.Z + 0.3], "#C78BFA", 0.95f, 3f, through: true);
        }
        if (layers.HasFlag(FleetLayers.Returns))
            foreach (var s in frame.Sensing ?? [])
                if (Array.Find(frame.Vehicles, v => v.Id == s.VehicleId) is { } v)
                {
                    var beams = new List<double>();
                    var hits = new List<double>();
                    foreach (var r in s.Returns)
                    {
                        var (sb, cb) = Math.SinCos((v.YawDeg + r.BearingDeg) * Math.PI / 180);
                        var (se, ce) = Math.SinCos(r.ElevationDeg * Math.PI / 180);
                        double x = v.Position.X + cb * ce * r.RangeM, y = v.Position.Y + sb * ce * r.RangeM, z = v.Position.Z + se * r.RangeM;
                        beams.AddRange([v.Position.X, v.Position.Y, v.Position.Z + 0.2, x, y, z + 0.2]);
                        hits.AddRange([x, y, z - 0.6, x, y, z + 1.4]);
                    }
                    if (beams.Count == 0) continue;
                    Draw(w, beams, "#59FFA0", 0.35f, 1.3f, pairs: true, through: true);
                    Draw(w, hits, "#59FFA0", 1, 5, pairs: true, through: true);
                }
        if (layers.HasFlag(FleetLayers.Links))
            for (int a = 0; a < frame.Vehicles.Length; a++)
                for (int b = a + 1; b < frame.Vehicles.Length; b++)
                {
                    var (u, v) = (frame.Vehicles[a], frame.Vehicles[b]);
                    double? age = Age(u, v.Id, frame.T) is { } x ? Age(v, u.Id, frame.T) is { } y ? Math.Max(x, y) : x : Age(v, u.Id, frame.T);
                    if (age is { } s && s < 12) Draw(w, [u.Position.X, u.Position.Y, u.Position.Z + 0.8, v.Position.X, v.Position.Y, v.Position.Z + 0.8], "#9FB3C8", (float)(0.55 * (1 - s / 14)), 1.3f, through: true);
                }
        if (layers.HasFlag(FleetLayers.Marks))
            foreach (var c in frame.Candidates ?? [])
                Draw(w, Circle(c.X, c.Y, 0.5, Math.Clamp(2 * c.StdM, 1.5, 25), 36), CandidateColor(c.Status), 0.95f, 2.4f, through: true);
    });

    /// <summary>Seconds since a vehicle last heard another one. Null when it never did.</summary>
    public static double? Age(FleetVehicleFrameV1 vehicle, string peer, double t) =>
        vehicle.Detail is { Peers: { } peers, PeersHeardS: { } heard } && Array.IndexOf(peers, peer) is >= 0 and var i && i < heard.Length ? Math.Max(0, t - heard[i]) : null;

    public static string CandidateColor(string status) => status switch
    {
        "Inspected" => "#3FB37F", "FalsePositive" or "NotFound" => "#93A1B1", "Confirmed" => "#E0A33A", _ => "#F2D35C"
    };

    private List<SceneLabel> LabelsOf(FleetFrameV1 frame, FleetLayers layers, int focus)
    {
        var labels = new List<SceneLabel>();
        foreach (var v in frame.Vehicles)
            if (IndexOf(v.Id) is >= 0 and var i && i != focus)
                labels.Add(new(v.Position.X, v.Position.Y, v.Position.Z + (layers.HasFlag(FleetLayers.Beams) ? 26 : 1.4), _scene.Vehicles[i].Name, ColorOf(i), Strong: true));
        if (layers.HasFlag(FleetLayers.Marks))
            foreach (var c in frame.Candidates ?? []) labels.Add(new(c.X, c.Y, 1.5, c.ObjectKind is { } kind && c.Status == "Inspected" ? $"{c.Id} · {NameOf(kind)}" : c.Id, CandidateColor(c.Status)));
        if (layers.HasFlag(FleetLayers.Zones))
            foreach (var z in _scene.Zones) labels.Add(new(z.X - z.WidthM / 2, z.Y + z.HeightM / 2, 1, z.Id, "#E3E9F0"));
        return labels;
    }

    // ---- Encoding --------------------------------------------------------------------------------------------------

    private static double[] Circle(double x, double y, double z, double radius, int n) =>
        [.. Enumerable.Range(0, n + 1).SelectMany(i => new[] { x + radius * Math.Cos(i * Math.Tau / n), y + radius * Math.Sin(i * Math.Tau / n), z })];

    private static byte[] Encode(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            write(w);
            w.WriteEndArray();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void Draw(Utf8JsonWriter w, IReadOnlyList<double> points, string color, float alpha, float width, bool pairs = false, bool through = false, double wakeBeam = 0, double wakeStrength = 0, float fill = 0)
    {
        w.WriteStartObject();
        w.WriteStartArray("points");
        foreach (double p in points) w.WriteNumberValue(Math.Round(p, 3));
        w.WriteEndArray();
        w.WriteStartArray("color");
        for (int i = 1; i < 7; i += 2) w.WriteNumberValue(byte.Parse(color.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f);
        w.WriteNumberValue(alpha);
        w.WriteEndArray();
        w.WriteNumber("width", width);
        if (pairs) w.WriteBoolean("pairs", true);
        if (through) w.WriteBoolean("through", true);
        if (wakeBeam > 0) { w.WriteNumber("wakeBeamM", wakeBeam); w.WriteNumber("wakeStrength", wakeStrength); }
        if (fill > 0) w.WriteNumber("fill", fill);
        w.WriteEndObject();
    }
}
