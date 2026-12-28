using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Simulation;

namespace Hydronom.Studio.Client.Experiments;

/// <summary>One recorded instant. Null means that the source has no such value.</summary>
public sealed record ComparedSample(double Seconds, long Tick, double X, double Y, double Z, double YawDeg, double? SpeedMps = null, double? ProgressPct = null,
    double? EnergyWh = null, double? EstimateErrorM = null, double? TwinErrorM = null, double? ClearanceM = null, string? Decision = null, int? Waypoint = null);

/// <param name="PredictionRmseM">As the source defines it; <paramref name="PredictionBasis"/> names the definition.</param>
public sealed record ComparedMetrics(string Outcome, bool Completed, double? ArrivalSeconds, double? PathM, double? EnergyWh, double? MinClearanceM, int? Waypoints, int? WaypointCount,
    double? PredictionRmseM, string PredictionBasis);

/// <summary>A run from a Studio recording or from a telemetry file of the Intelligence Lab, in one shape for comparison.</summary>
public sealed class ComparedRun
{
    public const long MaxLabBytes = 512L * 1024 * 1024;

    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string ProfileId { get; init; }
    /// <summary>What the experiment varies: twin mode, learning arm and simulation mode. Runs may differ here and still be matched.</summary>
    public required IReadOnlyDictionary<string, string> Treatment { get; init; }
    /// <summary>What has to be equal in matched runs.</summary>
    public required IReadOnlyDictionary<string, string> Conditions { get; init; }
    public required IReadOnlyList<ComparedSample> Samples { get; init; }
    public required ComparedMetrics Metrics { get; init; }
    public IReadOnlyList<SilObstacleV1> Obstacles { get; init; } = [];
    /// <summary>First sample time of each event.</summary>
    public IReadOnlyDictionary<string, double> Events { get; init; } = new Dictionary<string, double>();
    public (double X, double Y, double Z, double YawDeg) Start { get; init; }

    private static string N(double v) => Math.Round(v, 6).ToString("0.######", CultureInfo.InvariantCulture);

    // ---- Studio recording ---------------------------------------------------------------------------------------
    public static ComparedRun From(SimulationRun run, string id, string label)
    {
        if (run.Count == 0) throw new InvalidDataException("The recording has no samples");
        var mission = run.Mission;
        var route = MissionGeometry.Path(mission.Legs);
        var progress = new RouteProgress(route);
        var samples = new List<ComparedSample>(run.Count);
        double twinSquares = 0, propulsion = 0;
        int twinCount = 0;
        for (int i = 0; i < run.Count; i++)
        {
            var s = run[i];
            var d = s.Detail;
            double? twin = d?.Twin is { } t && t.Seconds <= s.Seconds + 1e-6 && t.Seconds >= run[0].Seconds ? SimulationRun.Distance(t.Position, run.Sample(t.Seconds)!.Position) : null;
            if (twin is { } e) { twinSquares += e * e; twinCount++; }
            if (d?.Energy is { } energy) propulsion = energy.TotalWh;
            double? clearance = null;
            foreach (var o in mission.Obstacles ?? []) clearance = Math.Min(clearance ?? double.MaxValue, Math.Sqrt(Math.Pow(o.X - s.Position.X, 2) + Math.Pow(o.Y - s.Position.Y, 2)) - o.RadiusM);
            samples.Add(new(s.Seconds, s.Sequence, s.Position.X, s.Position.Y, s.Position.Z, s.YawDeg, d is null ? null : SimulationRun.Speed(d), progress.Advance(s.Position), d?.Energy is null ? null : propulsion,
                d?.Estimate is { } est ? SimulationRun.Distance(est.Position, s.Position) : null, twin, clearance, d?.IntentKind,
                d is null || d.Unreported?.Contains("ActiveWaypoint") == true ? null : d.Task.Completed ? mission.Legs.Length : Math.Max(0, d.Task.WaypointIndex)));
        }
        var r = run.Summarize();
        var env = mission.Environment;
        return new()
        {
            Id = id, Label = label, ProfileId = mission.ProfileId, Samples = samples, Obstacles = mission.Obstacles ?? [], Events = EventsOf(samples), Start = StartOf(samples),
            Treatment = new Dictionary<string, string> { ["twin"] = mission.TwinMode ?? "Shadow", ["mode"] = (run.Session?.Mode ?? SimulationMode.StandaloneSil).ToString() },
            Conditions = new Dictionary<string, string>
            {
                ["vehicle"] = mission.ProfileId,
                ["mission"] = SessionRecord.ScenarioOf(mission with { Environment = null, Obstacles = null }), ["seed"] = N(mission.Seed ?? 1337),
                ["current"] = $"{N(env?.CurrentEastMps ?? 0)}, {N(env?.CurrentNorthMps ?? 0)} m/s", ["wind"] = $"{N(env?.WindNorthMps ?? 0)} m/s",
                ["obstacles"] = string.Join(" ", (mission.Obstacles ?? []).Select(o => $"({N(o.X)}, {N(o.Y)}, r {N(o.RadiusM)})")) is { Length: > 0 } list ? list : "—",
                ["timestep"] = N(SimulationRun.TickSeconds) + " s"
            },
            Metrics = new(r.Outcome.ToString(), r.Outcome == SimulationOutcome.MissionCompleted, r.CompletedAtSeconds, r.PathLengthM, r.EnergyWh, r.MinObstacleClearanceM, r.WaypointsReached, r.WaypointCount,
                twinCount > 0 ? Math.Sqrt(twinSquares / twinCount) : null, "twin")
        };
    }

    // ---- Intelligence Lab ---------------------------------------------------------------------------------------
    /// <summary>
    /// Reads <c>telemetry_runs_v1.json</c>. Values that the file gives only once for a whole run (energy, held-out error) stay totals; they are
    /// not spread over the samples.
    /// </summary>
    public static IReadOnlyList<ComparedRun> LoadLab(string file)
    {
        if (new FileInfo(file).Length > MaxLabBytes) throw new InvalidDataException("Laboratory file is too large");
        using var stream = File.OpenRead(file);
        using var json = JsonDocument.Parse(stream);
        if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() == 0) throw new InvalidDataException("The file has no laboratory runs");
        return json.RootElement.EnumerateArray().Select(FromLab).ToArray();
    }

    private static ComparedRun FromLab(JsonElement r)
    {
        if (Text(r, "schema_version") != "1.0") throw new InvalidDataException($"Unsupported laboratory schema {Text(r, "schema_version")}");
        string id = Text(r, "run_id") ?? throw new InvalidDataException("Laboratory run without run_id");
        string profile = Text(r, "profile_id") ?? throw new InvalidDataException($"{id}: profile_id is missing");
        var samples = new List<ComparedSample>();
        foreach (var s in r.GetProperty("samples").EnumerateArray())
        {
            var truth = s.GetProperty("truth");
            double Need(string name) => Number(truth, name) ?? throw new InvalidDataException($"{id}: sample without truth.{name}");
            var (x, y, z) = (Need("x"), Need("y"), Need("z"));
            double seconds = Number(s, "simTimeSec") ?? throw new InvalidDataException($"{id}: sample without simTimeSec");
            if (samples.Count > 0 && seconds <= samples[^1].Seconds) throw new InvalidDataException($"{id}: samples are out of order");
            double? estimate = Number(s, "estX") is { } ex && Number(s, "estY") is { } ey ? Math.Sqrt(Math.Pow(ex - x, 2) + Math.Pow(ey - y, 2) + Math.Pow((Number(s, "estZ") ?? z) - z, 2)) : null;
            double? speed = Number(truth, "vx") is { } vx && Number(truth, "vy") is { } vy ? Math.Sqrt(vx * vx + vy * vy + Math.Pow(Number(truth, "vz") ?? 0, 2)) : null;
            samples.Add(new(seconds, (long)(Number(s, "tick") ?? 0), x, y, z, Need("yawDeg"), speed, EstimateErrorM: estimate,
                Decision: s.TryGetProperty("selectedDecision", out var d) ? Text(d, "kind") : null));
        }
        if (samples.Count == 0) throw new InvalidDataException($"{id}: no samples");
        string arm = Text(r, "learning_arm") ?? "—", mode = Text(r, "adt_mode") ?? "—";
        var conditions = new Dictionary<string, string>();
        void Condition(string key, string? value) { if (!string.IsNullOrEmpty(value)) conditions[key] = value; }
        Condition("vehicle", profile);
        Condition("profileDigest", Text(r, "profile_digest"));
        Condition("mission", Text(r, "scenario_digest"));
        Condition("seed", Number(r, "seed") is { } seed ? N(seed) : null);
        Condition("environment", r.TryGetProperty("environment", out var env) ? env.GetRawText().Replace("\n", "").Replace("\r", "").Replace(" ", "") : null);
        Condition("timestep", Number(r, "timestep") is { } step ? N(step) + " s" : null);
        bool completed = r.TryGetProperty("missionCompleted", out var done) && done.ValueKind == JsonValueKind.True;
        var start = r.TryGetProperty("initial_state", out var at) ? (Number(at, "x") ?? 0, Number(at, "y") ?? 0, Number(at, "z") ?? 0, Number(at, "yawDeg") ?? 0) : StartOf(samples);
        return new()
        {
            Id = id, Label = $"{Text(r, "family") ?? profile} · {arm} · {mode} · {N(Number(r, "seed") ?? 0)}", ProfileId = profile, Samples = samples, Conditions = conditions, Start = start, Events = EventsOf(samples),
            Treatment = new Dictionary<string, string> { ["twin"] = mode, ["arm"] = arm },
            Metrics = new(Text(r, "terminalStatus") ?? "—", completed, completed ? Number(r, "missionDurationSec") : null, Number(r, "totalPathLengthM"), Number(r, "energy_wh"), null,
                (int?)Number(r, "waypointsCompleted"), (int?)Number(r, "waypointsTotal"), Number(r, "heldOutPosRmseM"), "heldOut")
        };
    }

    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static double? Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && double.IsFinite(v.GetDouble()) ? v.GetDouble() : null;

    private static (double, double, double, double) StartOf(List<ComparedSample> s) => (s[0].X, s[0].Y, s[0].Z, s[0].YawDeg);

    private static Dictionary<string, double> EventsOf(List<ComparedSample> samples)
    {
        var events = new Dictionary<string, double>();
        for (int i = 1; i < samples.Count; i++)
        {
            for (int w = (samples[i - 1].Waypoint ?? 0) + 1; w <= (samples[i].Waypoint ?? 0); w++) events.TryAdd($"waypoint:{w}", samples[i].Seconds);
            if (samples[i].Decision is { } next && samples[i - 1].Decision is { } last && next != last) events.TryAdd($"decision:{next}", samples[i].Seconds);
        }
        if (samples.Find(s => s.SpeedMps > 0.1) is { } moving) events.TryAdd("moving", moving.Seconds);
        return events;
    }

    /// <summary>Share of the planned path that the vehicle has passed. It searches near the last place only, so a crossing route cannot jump, and it never goes back.</summary>
    private sealed class RouteProgress
    {
        private readonly IReadOnlyList<Vector3SiV1> _path;
        private readonly double[] _length;
        private double _at;

        public RouteProgress(IReadOnlyList<Vector3SiV1> legs)
        {
            _path = [new(0, 0, 0), .. legs];
            _length = new double[_path.Count];
            for (int i = 1; i < _path.Count; i++) _length[i] = _length[i - 1] + SimulationRun.Distance(_path[i], _path[i - 1]);
        }

        public double? Advance(Vector3SiV1 p)
        {
            if (_length[^1] <= 0) return null;
            double best = double.MaxValue, at = _at, window = _at + Math.Max(3, _length[^1] * 0.1);
            for (int i = 1; i < _path.Count; i++)
            {
                double span = _length[i] - _length[i - 1];
                if (span <= 0 || _length[i] < _at || _length[i - 1] > window) continue;
                var (a, b) = (_path[i - 1], _path[i]);
                double t = Math.Clamp(((p.X - a.X) * (b.X - a.X) + (p.Y - a.Y) * (b.Y - a.Y) + (p.Z - a.Z) * (b.Z - a.Z)) / (span * span), 0, 1);
                double place = Math.Clamp(_length[i - 1] + t * span, _at, window), u = (place - _length[i - 1]) / span;
                double distance = SimulationRun.Distance(p, new(a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u, a.Z + (b.Z - a.Z) * u));
                if (distance < best - 1e-9) (best, at) = (distance, place);
            }
            _at = Math.Max(_at, at);
            return 100 * _at / _length[^1];
        }
    }
}

public enum ComparisonAxis { SimulationTime, Tick, Progress, Event }

public enum ComparisonQuantity { Speed, Progress, Energy, EstimateError, TwinError, Clearance, Height, Yaw }

/// <summary>Differences in one condition. A null value was not given by that run.</summary>
public sealed record ConditionDifference(string Key, IReadOnlyList<string?> Values)
{
    public bool IsUnknown => Values.Any(v => v is null);
}

public static class RunComparison
{
    /// <summary>More runs would need colours that people with colour-vision deficiency cannot tell apart.</summary>
    public const int MaxRuns = 4;

    /// <summary>
    /// Conditions that keep the runs from being matched. A condition that only some of the runs give is unknown, and unknown is not equal.
    /// </summary>
    public static IReadOnlyList<ConditionDifference> Differences(IReadOnlyList<ComparedRun> runs)
    {
        if (runs.Count < 2) return [];
        var found = runs.SelectMany(r => r.Conditions.Keys).Distinct().Select(key => new ConditionDifference(key, runs.Select(r => r.Conditions.GetValueOrDefault(key)).ToArray()))
            .Where(d => d.Values.Distinct().Count() > 1).ToList();
        var first = runs[0].Start;
        if (runs.Any(r => Math.Sqrt(Math.Pow(r.Start.X - first.X, 2) + Math.Pow(r.Start.Y - first.Y, 2) + Math.Pow(r.Start.Z - first.Z, 2)) > 0.05 || Math.Abs(Math.IEEERemainder(r.Start.YawDeg - first.YawDeg, 360)) > 1))
            found.Add(new("start", runs.Select(r => (string?)FormattableString.Invariant($"{r.Start.X:0.##}, {r.Start.Y:0.##}, {r.Start.Z:0.##} m, {r.Start.YawDeg:0.#}°")).ToArray()));
        return found;
    }

    public static IReadOnlyList<string> CommonEvents(IReadOnlyList<ComparedRun> runs) => runs.Count == 0 ? [] :
        runs[0].Events.OrderBy(e => e.Value).Select(e => e.Key).Where(k => runs.All(r => r.Events.ContainsKey(k))).ToArray();

    /// <summary>Position of a sample on the chosen axis, or null when the run has none.</summary>
    public static double? At(ComparedRun run, ComparedSample s, ComparisonAxis axis, string? alignedEvent) => axis switch
    {
        ComparisonAxis.SimulationTime => s.Seconds,
        ComparisonAxis.Tick => s.Tick,
        ComparisonAxis.Progress => s.ProgressPct,
        _ => alignedEvent != null && run.Events.TryGetValue(alignedEvent, out double zero) ? s.Seconds - zero : null
    };

    public static double? Read(ComparedSample s, ComparisonQuantity q) => q switch
    {
        ComparisonQuantity.Speed => s.SpeedMps, ComparisonQuantity.Progress => s.ProgressPct, ComparisonQuantity.Energy => s.EnergyWh, ComparisonQuantity.EstimateError => s.EstimateErrorM,
        ComparisonQuantity.TwinError => s.TwinErrorM, ComparisonQuantity.Clearance => s.ClearanceM, ComparisonQuantity.Height => s.Z, _ => s.YawDeg
    };
}
