using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Simulation;

public enum SimulationOutcome { Unfinished, MissionCompleted, StoppedByOperator, TimeLimit, RuntimeFailure }

/// <summary>Judgement derived only from recorded observations.</summary>
public sealed record SimulationResult(SimulationOutcome Outcome, double SimulatedSeconds, double? CompletedAtSeconds, int WaypointsReached,
    int WaypointCount, double PathLengthM, double MaxSpeedMps, double MaxEstimateErrorM, double? MinObstacleClearanceM,
    bool CollisionEnvelopeEntered, bool LeftGeofence, string LastPhase, string LastReason, string? Error, bool LeftVerticalLimits = false, double? EnergyWh = null);

/// <summary>Append-only observation log. One writer; any number of lock-free readers.</summary>
public sealed class SimulationRun
{
    public const double TickSeconds = 0.05;
    public const int MaxObservations = 36_000; // 30 simulated minutes

    private SilObservationV1[] _items = new SilObservationV1[1024];
    private int _count;
    private double _path, _maxSpeed, _maxError, _maxRadius, _minZ, _maxZ;
    private double? _clearance, _completedAt;
    private int _reached;

    public SimulationRun(SilMissionV2 mission, double collisionRadiusM, DateTimeOffset startedUtc)
    {
        Mission = mission ?? throw new ArgumentNullException(nameof(mission));
        CollisionRadiusM = collisionRadiusM;
        StartedUtc = startedUtc;
    }

    public SilMissionV2 Mission { get; }
    public double CollisionRadiusM { get; }
    public DateTimeOffset StartedUtc { get; }
    /// <summary>Placed objects, for the picture and for Studio's evaluation. The Runtime received only <see cref="SilMissionV2.Obstacles"/>.</summary>
    public IReadOnlyList<WorldObject> World { get; init; } = [];
    public string? Error { get; set; }
    public SimulationOutcome Outcome { get; set; }

    public int Count => Volatile.Read(ref _count);
    public SilObservationV1 this[int index] => index < Count ? Volatile.Read(ref _items)[index] : throw new ArgumentOutOfRangeException(nameof(index));
    public SilObservationV1? Last => Count is > 0 and var n ? this[n - 1] : null;
    public double EndSeconds => Last?.Seconds ?? 0;

    public void Append(SilObservationV1 sample)
    {
        int n = _count;
        if (n >= MaxObservations) throw new InvalidOperationException("Recording limit reached");
        if (n > 0 && (sample.Seconds <= _items[n - 1].Seconds || sample.VehicleId != _items[n - 1].VehicleId))
            throw new InvalidDataException("Observation is out of order");
        if (n == _items.Length)
        {
            var grown = new SilObservationV1[n * 2];
            Array.Copy(_items, grown, n);
            Volatile.Write(ref _items, grown);
        }
        _items[n] = sample;
        Measure(n > 0 ? _items[n - 1] : null, sample);
        Volatile.Write(ref _count, n + 1);
    }

    private void Measure(SilObservationV1? previous, SilObservationV1 s)
    {
        if (previous != null) _path += Distance(previous.Position, s.Position);
        _maxRadius = Math.Max(_maxRadius, Math.Sqrt(s.Position.X * s.Position.X + s.Position.Y * s.Position.Y));
        (_minZ, _maxZ) = (Math.Min(_minZ, s.Position.Z), Math.Max(_maxZ, s.Position.Z));
        foreach (var o in Mission.Obstacles ?? [])
        {
            double gap = Math.Sqrt(Math.Pow(s.Position.X - o.X, 2) + Math.Pow(s.Position.Y - o.Y, 2)) - o.RadiusM - CollisionRadiusM;
            _clearance = Math.Min(_clearance ?? double.MaxValue, gap);
        }
        if (s.Detail is not { } d) return;
        _maxSpeed = Math.Max(_maxSpeed, Speed(d));
        if (d.Estimate is { } e) _maxError = Math.Max(_maxError, Distance(e.Position, s.Position));
        if (d.Task.Completed) { _completedAt ??= s.Seconds; _reached = Mission.Legs.Length; }
        else _reached = Math.Max(_reached, d.Task.WaypointIndex);
    }

    public SimulationResult Summarize()
    {
        var task = Last?.Detail?.Task;
        return new(Outcome, EndSeconds, _completedAt, _reached, Mission.Legs.Length, _path, _maxSpeed, _maxError, _clearance,
            _clearance < 0, Mission.RadiusM > 0 && _maxRadius > Mission.RadiusM, task?.Phase ?? "—", task?.Reason ?? "—", Error,
            Mission.MaxZ > Mission.MinZ && (_minZ < Mission.MinZ || _maxZ > Mission.MaxZ), Last?.Detail?.Energy?.TotalWh);
    }

    /// <summary>
    /// Pose at a display time. Between two recorded ticks the pose is interpolated for drawing only;
    /// all other values belong to the earlier tick and the log is never changed.
    /// </summary>
    public SilObservationV1? Sample(double seconds)
    {
        int n = Count;
        if (n == 0) return null;
        int i = IndexAt(seconds);
        var a = this[i];
        if (i + 1 >= n || seconds <= a.Seconds) return a;
        var b = this[i + 1];
        double t = Math.Clamp((seconds - a.Seconds) / (b.Seconds - a.Seconds), 0, 1);
        double Mix(double x, double y) => x + (y - x) * t;
        double Turn(double x, double y) => x + Math.IEEERemainder(y - x, 360) * t;
        return a with
        {
            Seconds = Mix(a.Seconds, b.Seconds),
            Position = new(Mix(a.Position.X, b.Position.X), Mix(a.Position.Y, b.Position.Y), Mix(a.Position.Z, b.Position.Z)),
            RollDeg = Turn(a.RollDeg, b.RollDeg), PitchDeg = Turn(a.PitchDeg, b.PitchDeg), YawDeg = Turn(a.YawDeg, b.YawDeg)
        };
    }

    /// <summary>Index of the last observation at or before <paramref name="seconds"/>, or 0.</summary>
    public int IndexAt(double seconds)
    {
        int lo = 0, hi = Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (this[mid].Seconds <= seconds + 1e-9) lo = mid; else hi = mid - 1;
        }
        return Math.Max(0, lo);
    }

    /// <summary>Recorded positions up to <paramref name="lastIndex"/>, thinned evenly to the given budget.</summary>
    public double[] Trail(int lastIndex, int maxPoints = 4000)
    {
        int n = Math.Min(lastIndex + 1, Count);
        if (n <= 1) return [];
        int stride = Math.Max(1, (n + maxPoints - 1) / maxPoints), kept = (n - 1) / stride + 1;
        bool addLast = (kept - 1) * stride != n - 1;
        var xyz = new double[(kept + (addLast ? 1 : 0)) * 3];
        void Put(int slot, int index)
        {
            var p = this[index].Position;
            (xyz[slot * 3], xyz[slot * 3 + 1], xyz[slot * 3 + 2]) = (p.X, p.Y, p.Z);
        }
        for (int k = 0; k < kept; k++) Put(k, k * stride);
        if (addLast) Put(kept, n - 1);
        return xyz;
    }

    /// <summary>Reported twin positions up to <paramref name="lastIndex"/>, thinned evenly to the given budget.</summary>
    public VizPointV1[] TwinPath(int lastIndex, int maxPoints = 600)
    {
        int n = Math.Min(lastIndex + 1, Count), stride = Math.Max(1, (n + maxPoints - 1) / maxPoints);
        var path = new List<VizPointV1>(maxPoints + 1);
        for (int i = 0; i < n; i += stride) if (this[i].Detail?.Twin is { } t) path.Add(new(t.Position.X, t.Position.Y, t.Position.Z));
        if (n > 0 && (n - 1) % stride != 0 && this[n - 1].Detail?.Twin is { } last) path.Add(new(last.Position.X, last.Position.Y, last.Position.Z));
        return [.. path];
    }

    public static double Speed(SilDetailV1 d) => Length(d.VelocityWorldMps);
    public static double Length(Vector3SiV1 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    public static double Distance(Vector3SiV1 a, Vector3SiV1 b) => Length(new(a.X - b.X, a.Y - b.Y, a.Z - b.Z));
}

public static class SimulationScene
{
    /// <summary>Builds the visual scene for one observation. Quantities the Runtime did not report stay absent.</summary>
    public static VizSceneDeltaV1 Build(SilObservationV1 s, SilMissionV2 mission, VizSceneDomainV1 domain, long sequence, double waveAmplitudeM = 0, IReadOnlyList<WorldObject>? world = null, IReadOnlyList<VizPointV1>? twinPath = null)
    {
        // An obstacle is always drawn where the Runtime has it. The placed object adds only its look.
        IEnumerable<VizObstacleNodeV1> obstacles = (mission.Obstacles ?? []).Select(o => (world?.FirstOrDefault(w => w.Id == o.Id && w.AffectsRuntime) is { } w
            ? w with { X = o.X, Y = o.Y, RadiusM = o.RadiusM } : WorldObject.From(o)).ToNode());
        static VizPointV1 P(Vector3SiV1 v) => new(v.X, v.Y, v.Z);
        var d = s.Detail;
        return new VizSceneDeltaV1
        {
            Epoch = 1, BaseRevision = 0, Sequence = sequence, IsFullSnapshot = true, SimTimeSeconds = s.Seconds,
            Domain = domain, CameraMode = VizCameraModeV1.Follow, VisualWaveAmplitudeM = waveAmplitudeM,
            UnderwaterFogDensity = domain == VizSceneDomainV1.Underwater ? 0.45 : 0,
            Vehicles = [new VizVehicleNodeV1(s.VehicleId, s.ProfileId, s.Position.X, s.Position.Y, s.Position.Z, s.RollDeg, s.PitchDeg, s.YawDeg, 0, true)],
            Route = MissionGeometry.Path(mission.Legs).Select(P).ToArray(),
            Obstacles = obstacles.Concat((world ?? []).Where(w => !w.AffectsRuntime).Select(w => w.ToNode())).ToArray(),
            Overlay = new VizOverlayV1
            {
                GeofenceRadiusM = mission.RadiusM > 0 ? mission.RadiusM : null,
                ActiveWaypoint = d is { Task: { Completed: false, WaypointIndex: >= 0 } task } ? task.WaypointIndex : null,
                RouteCompleted = d?.Task.Completed == true,
                Estimate = d?.Estimate is { } e
                    ? new(P(e.Position), e.RollDeg, e.PitchDeg, e.YawDeg, 0) : null, // The Runtime reports no uncertainty for its estimate.
                Twin = d?.Twin is { } twin ? new(P(twin.Position), 0, 0, twin.YawDeg, twin.PositionStdM) : null,
                TwinPath = twinPath,
                VelocityWorldMps = d is null ? null : P(d.VelocityWorldMps),
                ForceBodyN = d is null ? null : P(d.ForceBodyN),
                RudderDeg = d?.Sail?.RudderDeg,
                Thrusters = d?.Thrusters.Select(t => new VizThrustV1(t.Id, t.ThrustN)).ToArray()
            }
        };
    }
}

/// <summary>Run files: <c>run.json</c> (request and result), <c>observations.ndjson</c> (raw samples), <c>scene.ndjson</c> on demand.</summary>
public static class SimulationRunArchive
{
    public const string ManifestName = "run.json", ObservationsName = "observations.ndjson";
    public const long MaxObservationBytes = 256L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public sealed record Manifest(int Version, string ProfileId, DateTimeOffset StartedUtc, double CollisionRadiusM, SilRouteV1? Route,
        SimulationResult Result, int ObservationCount, SilMissionV2? Mission = null, IReadOnlyList<WorldObject>? World = null)
    {
        /// <summary>Version 1 recordings hold a planar route; it reads as the same mission.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public SilMissionV2? Request => Mission ?? (Route is { } r ? SilMissionV2.FromV1(r) : null);
    }

    public sealed record Entry(string Directory, Manifest? Manifest, string? Error);

    public static string Save(SimulationRun run, string root)
    {
        if (run.Count == 0) throw new InvalidOperationException("Nothing was recorded");
        string name = $"{run.StartedUtc:yyyyMMdd-HHmmss-fff}_{run.Mission.ProfileId}";
        string target = Path.Combine(root, name), temporary = target + ".partial";
        if (Directory.Exists(target)) throw new IOException($"Recording already exists: {target}");
        Directory.CreateDirectory(temporary);
        int count = run.Count;
        using (var stream = new BufferedStream(new FileStream(Path.Combine(temporary, ObservationsName), FileMode.Create, FileAccess.Write), 1 << 16))
            for (int i = 0; i < count; i++)
            {
                JsonSerializer.Serialize(stream, run[i]);
                stream.WriteByte((byte)'\n');
            }
        var manifest = new Manifest(2, run.Mission.ProfileId, run.StartedUtc, run.CollisionRadiusM, null, run.Summarize(), count, run.Mission, run.World);
        File.WriteAllText(Path.Combine(temporary, ManifestName), JsonSerializer.Serialize(manifest, Options));
        Directory.Move(temporary, target);
        return target;
    }

    public static IReadOnlyList<Entry> List(string root) => !Directory.Exists(root) ? [] :
        Directory.EnumerateDirectories(root).Where(d => !d.EndsWith(".partial", StringComparison.Ordinal)).OrderDescending(StringComparer.Ordinal).Select(d =>
        {
            try { return new Entry(d, ReadManifest(d), null); }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException) { return new Entry(d, null, e.Message); }
        }).ToArray();

    private static Manifest ReadManifest(string directory)
    {
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(directory, ManifestName)), Options);
        return m is { Version: 1 or 2, ObservationCount: > 0 and <= SimulationRun.MaxObservations } && m.Request?.IsValid() == true && m.World?.All(o => o?.IsValid() == true) != false && m.Result is not null
            ? m : throw new InvalidDataException("Invalid recording manifest");
    }

    /// <summary>Loads and re-checks every sample. The result is recomputed from the samples.</summary>
    public static SimulationRun Load(string directory)
    {
        var m = ReadManifest(directory);
        string file = Path.Combine(directory, ObservationsName);
        if (new FileInfo(file).Length > MaxObservationBytes) throw new InvalidDataException("Recording is too large");
        var run = new SimulationRun(m.Request!, m.CollisionRadiusM, m.StartedUtc) { Outcome = m.Result.Outcome, Error = m.Result.Error, World = m.World ?? [] };
        foreach (string line in File.ReadLines(file))
        {
            var s = JsonSerializer.Deserialize<SilObservationV1>(line);
            if (s is not { Version: 1 } || s.ProfileId != m.ProfileId || s.Position?.IsFinite() != true || !double.IsFinite(s.Seconds) ||
                !double.IsFinite(s.RollDeg) || !double.IsFinite(s.PitchDeg) || !double.IsFinite(s.YawDeg))
                throw new InvalidDataException($"Invalid observation {run.Count + 1}");
            run.Append(s);
        }
        return run.Count == m.ObservationCount ? run : throw new InvalidDataException("Recording is incomplete");
    }

    /// <summary>Writes renderer scenes for the video worker. The file must not exist.</summary>
    public static void ExportScene(SimulationRun run, VizSceneDomainV1 domain, string file, double waveAmplitudeM)
    {
        using var stream = new BufferedStream(new FileStream(file, FileMode.CreateNew, FileAccess.Write), 1 << 16);
        for (int i = 0; i < run.Count; i++)
        {
            stream.Write(SimulationScene.Build(run[i], run.Mission, domain, i + 1, waveAmplitudeM, run.World).ToCanonicalUtf8());
            stream.WriteByte((byte)'\n');
        }
    }
}
