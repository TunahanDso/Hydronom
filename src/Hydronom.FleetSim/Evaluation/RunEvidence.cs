using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>What the operation itself says at its end. The evaluator reports it and never believes it.</summary>
public sealed record OperationDeclaration(string Outcome, bool Ended);

public sealed record EvidenceTask(string Id, string Kind, string State, string? Owner, double X, double Y, double Z, double? EndedS);
public sealed record EvidenceContact(double AtS, string VehicleId, string OtherId, string Kind, double SeparationM)
{
    public double? ImpactMps { get; init; }
    /// <summary>True when the record names no such contact and only the recorded motion shows it. The speed then follows from the last frames before it.</summary>
    public bool FromMotion { get; init; }
}

/// <summary>Counters of one vehicle that make an experiment valid or not.</summary>
public sealed record EvidenceCounters(string VehicleId, long DecisionTruthReads, long PhysicalOutputs, long CSharpAllocations, long HydRustCommands);

/// <summary>
/// The record of a finished run. The evaluator gets nothing else: neither the station nor a vehicle nor the running world.
/// So a new run and an old record are judged by the same rules.
/// </summary>
public sealed record RunEvidence(FleetScenario Scenario, string RunId, int Seed, string TwinMode, string LearningMode, string Commit, OperationDeclaration Declared, string? Failure, double SimSeconds,
    IReadOnlyList<FleetCandidateV1> Candidates, IReadOnlyList<EvidenceTask> Tasks, IReadOnlyList<FleetVehicleFrameV1> Vehicles, IReadOnlyList<EvidenceContact> Contacts,
    IReadOnlyDictionary<string, double> StartedEvents, IReadOnlyList<EvidenceCounters> Counters, int DuplicateOwnership)
{
    /// <summary>True state of the owner when each task ended, for the check of the arrivals. Taken from the recorded frame nearest to that time.</summary>
    public IReadOnlyDictionary<string, FleetVehicleFrameV1> AtEndOfTask { get; init; } = new Dictionary<string, FleetVehicleFrameV1>();

    /// <summary>Reads summary.json and frames.jsonl of a run folder.</summary>
    /// <exception cref="InvalidDataException">The record lacks something that the evaluation needs.</exception>
    public static RunEvidence Read(string folder, FleetScenario scenario)
    {
        string summary = Path.Combine(folder, "summary.json"), frames = Path.Combine(folder, "frames.jsonl");
        if (!File.Exists(summary) || !File.Exists(frames)) throw new InvalidDataException("The record has no summary or no frames");
        return Read(File.ReadAllText(summary), File.ReadLines(frames), scenario);
    }

    /// <summary>The same for a record that is not on the disk yet or only in part.</summary>
    public static RunEvidence Read(string summary, IEnumerable<string> frames, FleetScenario scenario)
    {
        using var doc = JsonDocument.Parse(summary);
        var s = doc.RootElement;
        string id = s.GetProperty("ScenarioId").GetString()!;
        if (id != scenario.Id) throw new InvalidDataException($"The record belongs to {id}, not to {scenario.Id}");
        string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        double? Value(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        var ends = s.GetProperty("Tasks").EnumerateArray().Where(t => Text(t, "Owner") is not null && Value(t, "EndedS") is not null)
            .Select(t => (Id: Text(t, "Id")!, Owner: Text(t, "Owner")!, At: Value(t, "EndedS")!.Value)).ToArray();
        var near = new Dictionary<string, (double Off, FleetVehicleFrameV1 State)>();
        FleetFrameV1? last = null, full = null;
        var motion = new TouchdownsInFrames(scenario);
        foreach (string line in frames)
        {
            if (line.Length == 0) continue;
            // Only the frames around the end of a task and the last ones need to be understood whole.
            double t = TimeOf(line);
            motion.Read(t, line);
            var wanted = ends.Where(e => Math.Abs(e.At - t) < 1.01 && (!near.TryGetValue(e.Id, out var n) || Math.Abs(e.At - t) < n.Off)).ToArray();
            bool closing = t > s.GetProperty("SimSeconds").GetDouble() - 3;
            if (wanted.Length == 0 && !closing) continue;
            var frame = JsonSerializer.Deserialize<FleetFrameV1>(line) ?? throw new InvalidDataException("An empty frame");
            foreach (var e in wanted) if (Array.Find(frame.Vehicles, v => v.Id == e.Owner) is { } v) near[e.Id] = (Math.Abs(e.At - t), v);
            last = frame;
            if (frame.Tasks is not null) full = frame;
        }
        if (last is null || full is null) throw new InvalidDataException("The record has no final frame");
        // The runs before the evaluator wrote the word of the operation into TerminalStatus as well.
        string outcome = Text(s, "OperationOutcome") ?? "Running";
        EvidenceContact[] told = [.. s.GetProperty("Contacts").EnumerateArray().Select(c => new EvidenceContact(Value(c, "AtS") ?? 0, Text(c, "VehicleId")!, Text(c, "OtherId")!, Text(c, "Kind")!, Value(c, "SeparationM") ?? 0) { ImpactMps = Value(c, "ImpactMps") })];
        return new(scenario, Text(s, "RunId")!, s.GetProperty("Seed").GetInt32(), Text(s, "DigitalTwinMode") ?? "", Text(s, "LearningMode") ?? "", Text(s, "GitCommit") ?? "",
            new(outcome, outcome != "Running"), Text(s, "Failure"), s.GetProperty("SimSeconds").GetDouble(), full.Candidates ?? [],
            [.. full.Tasks!.Select(t => new EvidenceTask(t.Id, t.Kind, t.State, t.Owner, t.X, t.Y, t.Z, t.EndedS))], last.Vehicles,
            [.. told, .. motion.Found.Where(f => !told.Any(c => c.VehicleId == f.VehicleId && c.OtherId is "ground" or "sea" && c.VehicleId == f.VehicleId && Math.Abs(c.AtS - f.AtS) < 2))],
            s.GetProperty("WorldEvents").EnumerateArray().GroupBy(e => Text(e, "Id")!).ToDictionary(g => g.Key, g => g.Min(e => Value(e, "StartS") ?? 0)),
            [.. s.GetProperty("Vehicles").EnumerateArray().Select(v => new EvidenceCounters(Text(v, "VehicleId")!, (long)Value(v, "DecisionTruthReadCount")!, (long)Value(v, "PhysicalOutputCount")!, (long)Value(v, "CSharpAllocationCount")!, (long)Value(v, "HydRustCommands")!))],
            s.GetProperty("Fleet").GetProperty("DuplicateOwnershipCount").GetInt32())
        { AtEndOfTask = near.ToDictionary(n => n.Key, n => n.Value.State) };
    }

    private static double TimeOf(string line)
    {
        int a = line.IndexOf("\"T\":", StringComparison.Ordinal) + 4, b = a < 4 ? -1 : line.IndexOf(',', a);
        return b > a && double.TryParse(line.AsSpan(a, b - a), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double t) ? t : throw new InvalidDataException("A frame without a time");
    }
}
