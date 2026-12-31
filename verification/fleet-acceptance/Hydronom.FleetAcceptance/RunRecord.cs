using System.Globalization;
using System.Text.Json;

namespace Hydronom.FleetAcceptance;

public sealed record RecordedVehicle(string Id, int? RuntimePid, int? HydRustPid, double DistanceM, double? ActiveS, double? IdleS, long? DecisionTruthReads, long? HydRustCommands, long? PhysicalOutputs);

public sealed record RecordedCandidate(string Id, double X, double Y, string Status, string FirstSeenBy, string? ObjectKind);

public sealed record RecordedTask(string Id, string Kind, string State, string? Owner, int Handovers);

public sealed record RecordedEvent(double T, string Source, string Kind, string Subject, string Text);

public sealed record FrameVehicle(string Id, double X, double Y, double Z, double SpeedMps, bool Online, double? EstimateErrorM, string? TaskId, string? Activity, int? GcCollections, double? WorkingSetMb, int SharedObservations, int LocalObservations, long? DecisionTruthReads);

public sealed record FrameSample(double T, string Phase, string Outcome, FrameVehicle[] Vehicles, long? Lost, long? Delivered, long? QueueDrops, double? RfLatencyMs, double? AcousticLatencyMs, double? MinSeparationM, RecordedCandidate[] Candidates, RecordedTask[] Tasks);

/// <summary>Reads a FleetSim record folder without calling FleetSim's evaluator.</summary>
public sealed class RunRecord
{
    public required string Folder { get; init; }
    public required string RunId { get; init; }
    public required int Seed { get; init; }
    public required string GitCommit { get; init; }
    public required string TwinMode { get; init; }
    public required string LearningMode { get; init; }
    public required string TerminalStatus { get; init; }
    public required string OperationOutcome { get; init; }
    public required double SimSeconds { get; init; }
    public required double WallSeconds { get; init; }
    public required string? Failure { get; init; }
    public required RecordedVehicle[] Vehicles { get; init; }
    public required RecordedTask[] Tasks { get; init; }
    public required RecordedCandidate[] Candidates { get; init; }
    public required RecordedEvent[] Events { get; init; }
    public required FrameSample[] Frames { get; init; }
    public required int Collisions { get; init; }
    public required int Groundings { get; init; }
    public required double? MinVehicleSeparationM { get; init; }
    public required int DuplicateOwnership { get; init; }
    public required long? MessagesLost { get; init; }
    public required long? MessagesDelivered { get; init; }
    public required long? QueueDrops { get; init; }
    public required Dictionary<string, (double Mean, double P95, double Max, int Count)> LatencyMs { get; init; }
    public required double[] MessageLatenciesMs { get; init; }
    public required HashSet<string> StartedEvents { get; init; }
    public required Dictionary<string, JsonElement> NodeConfigs { get; init; }

    public static RunRecord Read(string folder)
    {
        string summaryPath = Path.Combine(folder, "summary.json");
        if (!File.Exists(summaryPath)) throw new InvalidDataException($"No summary.json in {folder}");
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        var s = doc.RootElement;
        var vehicles = s.GetProperty("Vehicles").EnumerateArray().Select(v => new RecordedVehicle(
            v.GetProperty("VehicleId").GetString()!,
            Int(v, "RuntimePid"), Int(v, "HydRustPid"),
            Num(v, "DistanceM") ?? 0,
            Num(v, "ActiveS"), Num(v, "IdleS"),
            Long(v, "DecisionTruthReadCount"), Long(v, "HydRustCommands"), Long(v, "PhysicalOutputCount"))).ToArray();
        var tasks = s.TryGetProperty("Tasks", out var ts) ? ts.EnumerateArray().Select(ReadTask).ToArray() : [];
        var started = new HashSet<string>(StringComparer.Ordinal);
        if (s.TryGetProperty("WorldEvents", out var we))
            foreach (var e in we.EnumerateArray())
                if (e.TryGetProperty("Id", out var id) && id.GetString() is { } name) started.Add(name);

        var frames = ReadFrames(Path.Combine(folder, "frames.jsonl"));
        var lastFull = frames.LastOrDefault(f => f.Candidates.Length > 0 || f.Tasks.Length > 0) ?? frames.LastOrDefault();
        var events = ReadEvents(Path.Combine(folder, "events.jsonl"));
        var (msgLat, _) = ReadMessages(Path.Combine(folder, "messages.jsonl"));
        var latency = new Dictionary<string, (double, double, double, int)>(StringComparer.Ordinal);
        if (s.TryGetProperty("Communication", out var comm) && comm.TryGetProperty("LatencyMs", out var lat))
        {
            foreach (var p in lat.EnumerateObject())
            {
                latency[p.Name] = (
                    Num(p.Value, "Mean") ?? double.NaN,
                    Num(p.Value, "P95") ?? double.NaN,
                    Num(p.Value, "Max") ?? double.NaN,
                    (int)(Num(p.Value, "Count") ?? 0));
            }
        }

        var nodes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(folder, "node-*.json"))
        {
            using var nd = JsonDocument.Parse(File.ReadAllText(file));
            nodes[Path.GetFileName(file)] = nd.RootElement.Clone();
        }

        int collisions = 0, groundings = 0;
        if (s.TryGetProperty("Contacts", out var contacts))
        {
            foreach (var c in contacts.EnumerateArray())
            {
                string kind = c.GetProperty("Kind").GetString() ?? "";
                if (kind == "Collision") collisions++;
                if (kind == "Grounding") groundings++;
            }
        }

        return new RunRecord
        {
            Folder = folder,
            RunId = Str(s, "RunId") ?? Path.GetFileName(folder),
            Seed = (int)(Num(s, "Seed") ?? 0),
            GitCommit = Str(s, "GitCommit") ?? "unknown",
            TwinMode = Str(s, "DigitalTwinMode") ?? "",
            LearningMode = Str(s, "LearningMode") ?? "",
            TerminalStatus = Str(s, "TerminalStatus") ?? "",
            OperationOutcome = Str(s, "OperationOutcome") ?? "",
            SimSeconds = Num(s, "SimSeconds") ?? 0,
            WallSeconds = Num(s, "WallSeconds") ?? 0,
            Failure = Str(s, "Failure"),
            Vehicles = vehicles,
            Tasks = tasks,
            Candidates = lastFull?.Candidates ?? [],
            Events = events,
            Frames = frames,
            Collisions = collisions,
            Groundings = groundings,
            MinVehicleSeparationM = s.TryGetProperty("Fleet", out var fleet) ? Num(fleet, "MinVehicleSeparationM") : null,
            DuplicateOwnership = s.TryGetProperty("Fleet", out var fl) ? (int)(Num(fl, "DuplicateOwnershipCount") ?? 0) : 0,
            MessagesLost = s.TryGetProperty("Communication", out var cmm) ? Long(cmm, "Lost") : null,
            MessagesDelivered = s.TryGetProperty("Communication", out var cmd) ? Long(cmd, "Delivered") : null,
            QueueDrops = s.TryGetProperty("Communication", out var cq) ? Long(cq, "QueueDrops") : null,
            LatencyMs = latency,
            MessageLatenciesMs = msgLat,
            StartedEvents = started,
            NodeConfigs = nodes
        };
    }

    public double IndependentMinSeparationM()
    {
        double min = double.PositiveInfinity;
        foreach (var frame in Frames)
        {
            var live = frame.Vehicles.Where(v => v.Online).ToArray();
            for (int i = 0; i < live.Length; i++)
                for (int j = i + 1; j < live.Length; j++)
                {
                    double d = Math.Sqrt(Sq(live[i].X - live[j].X) + Sq(live[i].Y - live[j].Y) + Sq(live[i].Z - live[j].Z));
                    if (d < min) min = d;
                }
        }
        return min;
    }

    public MissionClock ClassifyTime()
    {
        var clock = new MissionClock();
        for (int i = 1; i < Frames.Length; i++)
        {
            double dt = Frames[i].T - Frames[i - 1].T;
            bool running = Frames[i - 1].Outcome is "Running" or "";
            var motion = Frames[i - 1].Vehicles.Select(v => new VehicleMotion(v.Id, v.Online, v.SpeedMps, v.TaskId)).ToArray();
            clock.Observe(dt, running, motion);
        }
        return clock;
    }

    private static FrameSample[] ReadFrames(string path)
    {
        if (!File.Exists(path)) return [];
        var list = new List<FrameSample>();
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var f = doc.RootElement;
            var vehicles = f.GetProperty("Vehicles").EnumerateArray().Select(v =>
            {
                var pos = v.GetProperty("Position");
                var vel = v.GetProperty("Velocity");
                double speed = Math.Sqrt(Sq(vel.GetProperty("X").GetDouble()) + Sq(vel.GetProperty("Y").GetDouble()) + Sq(vel.GetProperty("Z").GetDouble()));
                JsonElement? detail = v.TryGetProperty("Detail", out var d) && d.ValueKind == JsonValueKind.Object ? d : null;
                return new FrameVehicle(
                    v.GetProperty("Id").GetString()!,
                    pos.GetProperty("X").GetDouble(), pos.GetProperty("Y").GetDouble(), pos.GetProperty("Z").GetDouble(),
                    speed, v.GetProperty("Online").GetBoolean(),
                    Num(v, "EstimateErrorM"),
                    detail is { } dd ? Str(dd, "TaskId") : null,
                    detail is { } da ? Str(da, "Activity") : null,
                    detail is { } dg ? Int(dg, "GcCollections") : null,
                    detail is { } dw ? Num(dw, "WorkingSetMb") : null,
                    detail is { } ds ? (int)(Num(ds, "SharedObservations") ?? 0) : 0,
                    detail is { } dl ? (int)(Num(dl, "LocalObservations") ?? 0) : 0,
                    detail is { } dt ? Long(dt, "DecisionTruthReads") : null);
            }).ToArray();
            JsonElement? links = f.TryGetProperty("Links", out var l) ? l : null;
            JsonElement? score = f.TryGetProperty("Score", out var sc) ? sc : null;
            var candidates = f.TryGetProperty("Candidates", out var cs) && cs.ValueKind == JsonValueKind.Array
                ? cs.EnumerateArray().Select(c => new RecordedCandidate(Str(c, "Id")!, Num(c, "X") ?? 0, Num(c, "Y") ?? 0, Str(c, "Status") ?? "", Str(c, "FirstSeenBy") ?? "", Str(c, "ObjectKind"))).ToArray()
                : [];
            var tasks = f.TryGetProperty("Tasks", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Select(ReadTask).ToArray() : [];
            list.Add(new FrameSample(
                Num(f, "T") ?? 0, Str(f, "Phase") ?? "", Str(f, "Outcome") ?? "",
                vehicles,
                links is { } ll ? Long(ll, "Lost") : null,
                links is { } ld ? Long(ld, "Delivered") : null,
                links is { } lq ? Long(lq, "QueueDrops") : null,
                links is { } lr ? Num(lr, "RfLatencyMs") : null,
                links is { } la ? Num(la, "AcousticLatencyMs") : null,
                score is { } ss ? Num(ss, "MinVehicleSeparationM") : null,
                candidates, tasks));
        }
        return [.. list];
    }

    private static RecordedEvent[] ReadEvents(string path)
    {
        if (!File.Exists(path)) return [];
        return File.ReadLines(path).Where(l => l.Length > 0).Select(line =>
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            return new RecordedEvent(Num(e, "T") ?? 0, Str(e, "Source") ?? "", Str(e, "Kind") ?? "", Str(e, "Subject") ?? "", Str(e, "Text") ?? "");
        }).ToArray();
    }

    private static (double[] Latencies, int Count) ReadMessages(string path)
    {
        if (!File.Exists(path)) return ([], 0);
        var lat = new List<double>();
        int n = 0;
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0) continue;
            n++;
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("latencyMs", out var v) && v.ValueKind == JsonValueKind.Number)
                lat.Add(v.GetDouble());
        }
        return ([.. lat], n);
    }

    private static RecordedTask ReadTask(JsonElement t) => new(
        Str(t, "Id") ?? "", Str(t, "Kind") ?? "", Str(t, "State") ?? "", Str(t, "Owner"),
        (int)(Num(t, "Handovers") ?? 0));

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;

    private static double Sq(double v) => v * v;
}
