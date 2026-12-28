using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Simulation;

public enum SimulationOutcome { Unfinished, MissionCompleted, StoppedByOperator, TimeLimit, RuntimeFailure, MissionFailed, MissionAborted, Interrupted }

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
    public SessionRecord? Session { get; set; }
    /// <summary>Whether the samples are still those that were recorded.</summary>
    public RunIntegrity Integrity { get; set; }
    /// <summary>First record that could not be read. The run ends before it.</summary>
    public string? Damage { get; set; }
    /// <summary>For a part of a longer recording: which part.</summary>
    public string? PartOf { get; init; }
    /// <summary>The Runtime reported at least one forecast.</summary>
    public bool HasForecasts { get; private set; }
    /// <summary>Closing record of a batch session.</summary>
    public SessionTerminal? Terminal { get; set; }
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
        if (sample.Detail?.Forecasts is { Length: > 0 }) HasForecasts = true;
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
        else _reached = Math.Max(_reached, d.Task.WaypointIndex); // -1 when not reported
    }

    public SimulationResult Summarize()
    {
        var task = Last?.Detail?.Task;
        // A batch trace does not name the active waypoint. Its closing record does.
        if (Terminal is { } end)
            return new(Outcome, EndSeconds, end.MissionCompleted == true ? end.DurationSeconds : null, end.WaypointsCompleted ?? 0, Mission.Legs.Length, _path, _maxSpeed, _maxError, _clearance,
                _clearance < 0, Mission.RadiusM > 0 && _maxRadius > Mission.RadiusM, "—", end.Status, Error,
                Mission.MaxZ > Mission.MinZ && (_minZ < Mission.MinZ || _maxZ > Mission.MaxZ), end.EnergyWh);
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

    /// <summary>The samples between two times as a run of their own. Its result covers this part only.</summary>
    public SimulationRun Slice(double from, double to)
    {
        var part = new SimulationRun(Mission, CollisionRadiusM, StartedUtc) { World = World, PartOf = FormattableString.Invariant($"{Session?.SessionId ?? StartedUtc.ToString("yyyyMMdd-HHmmss-fff")} {from:0.00}-{to:0.00} s") };
        for (int i = 0; i < Count && this[i].Seconds <= to + 1e-9; i++) if (this[i].Seconds >= from - 1e-9) part.Append(this[i]);
        if (part.Count == 0) throw new InvalidOperationException("The range has no samples");
        if (part.EndSeconds >= EndSeconds) part.Outcome = Outcome;
        return part;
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
    /// <summary>A command of this size leaves the actuator no reserve.</summary>
    public const double SaturatedCommand = 0.99;

    /// <summary>Builds the visual scene for one observation. Quantities the Runtime did not report stay absent.</summary>
    public static VizSceneDeltaV1 Build(SilObservationV1 s, SilMissionV2 mission, VizSceneDomainV1 domain, long sequence, double waveAmplitudeM = 0, IReadOnlyList<WorldObject>? world = null,
        IReadOnlyList<VizPointV1>? twinPath = null, SimulationRun? run = null)
    {
        // An obstacle is always drawn where the Runtime has it. The placed object adds only its look.
        IEnumerable<VizObstacleNodeV1> obstacles = (mission.Obstacles ?? []).Select(o => (world?.FirstOrDefault(w => w.Id == o.Id && w.AffectsRuntime) is { } w
            ? w with { X = o.X, Y = o.Y, RadiusM = o.RadiusM } : WorldObject.From(o)).ToNode());
        static VizPointV1 P(Vector3SiV1 v) => new(v.X, v.Y, v.Z);
        static VizPointV1? F(SilWrenchV1? w) => w is { Fx: { } x, Fy: { } y, Fz: { } z } ? new(x, y, z) : null;
        static VizPointV1? T(SilWrenchV1? w) => w is { Tz: { } z } ? new(w.Tx ?? 0, w.Ty ?? 0, z) : null;
        var d = s.Detail;
        // Wind and current are inputs of the simulation. The sail report has the wind that the physics used.
        var env = mission.Environment;
        double north = d?.Sail?.WindNorthMps ?? env?.WindNorthMps ?? 0;
        var measured = (d?.Sensors ?? []).Where(q => q.Measurement != null).Select(q => q.Measurement!).ToArray();
        SilObservationV1 Then(double seconds) => run is { Count: > 0 } ? run.Sample(seconds)! : s;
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
                Thrusters = d?.Thrusters.Select(t => new VizThrustV1(t.Id, t.ThrustN, Math.Abs(t.Command) >= SaturatedCommand, !t.Healthy)).ToArray(),
                TorqueBodyNm = d is null ? null : P(d.TorqueBodyNm),
                RequestedForceBodyN = F(d?.Requested), RequestedTorqueBodyNm = T(d?.Requested),
                WindWorldMps = d != null && north != 0 ? new(0, north, 0) : null,
                ApparentWindWorldMps = d != null && north != 0 ? new(-d.VelocityWorldMps.X, north - d.VelocityWorldMps.Y, -d.VelocityWorldMps.Z) : null,
                CurrentWorldMps = d != null && env is { } c && (c.CurrentEastMps != 0 || c.CurrentNorthMps != 0) ? new(c.CurrentEastMps, c.CurrentNorthMps, 0) : null,
                Sensors = d?.Sensors?.Select(q => new VizSensorV1(q.Id, q.Health switch { "Healthy" or "Simulated" => 0, "Degraded" or "Stale" or "Unknown" => 1, _ => 2 })).ToArray(),
                Fixes = measured.Where(m => m.PositionM != null).Select(m => new VizFixV1(P(m.PositionM!), s.Seconds - m.Seconds)).ToArray(),
                Scans = measured.Where(m => m.Scan != null).Select(m => (m, at: Then(m.Seconds))).Select(x =>
                    new VizScanV1(P(x.at.Position), x.at.YawDeg, x.m.Scan!.FirstAngleDeg, x.m.Scan.StepDeg, x.m.Scan.RangesM, s.Seconds - x.m.Seconds)).ToArray(),
                Forecast = d?.Forecasts?.Where(q => q.TargetSeconds > s.Seconds).OrderBy(q => q.TargetSeconds).Select(q => new VizForecastV1(P(q.Position), q.PositionStdM)).ToArray()
            }
        };
    }
}
