using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>
/// Compares missions flown with and without the vehicles helping each other. A measure without samples stays empty; it is never written as 0. A mission
/// without a summary is listed and never counts as a success. The same seed does not mean the same lost packets: the vehicles say other things at other
/// times, so the radio draws other numbers. A pair shares the map, the weather, the events and the sensor errors, not each roll of the dice.
/// </summary>
public static class AssistanceComparison
{
    private const double On = 1, Off = 0;

    /// <summary>One mission. A measure is a number or nothing.</summary>
    public sealed record Mission(string RunId, string Map, int Seed, string Twin, bool Assistance, bool AuthorizeNext, string Commit, string Independent, string Coordinator, string FailedCriteria,
        IReadOnlyList<(string Name, double? Value)> Measures);

    public sealed record Difference(int Pairs, double MeanOnMinusOff, double MedianOnMinusOff, int Lower, int Same, int Higher);

    /// <summary>Writes runs.csv, pairs.csv and comparison.json and prints the differences.</summary>
    public static int Compare(string source, string output)
    {
        var folders = Directory.EnumerateFiles(source, "manifest.json", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }).Select(f => Path.GetDirectoryName(f)!)
            .Where(f => !string.Equals(f, source, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToArray();
        var broken = folders.Where(f => !File.Exists(Path.Combine(f, "summary.json"))).Select(f => Path.GetFileName(f)).ToArray();
        var missions = folders.Where(f => File.Exists(Path.Combine(f, "summary.json"))).AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(Read).ToArray();
        if (missions.Length == 0) throw new InvalidDataException("There is no finished mission in this folder");
        var pairs = Pairs(missions);
        var differences = Differences(pairs);
        Directory.CreateDirectory(output);
        string[] names = [.. missions.SelectMany(m => m.Measures.Select(x => x.Name)).Distinct()];
        Write(Path.Combine(output, "runs.csv"), ["RunId", "Map", "Seed", "Twin", "Assistance", "AuthorizeNext", "Commit", "Independent", "Coordinator", "FailedCriteria", .. names],
            missions.Select(m => (string[])[m.RunId, m.Map, N(m.Seed), m.Twin, m.Assistance ? "on" : "off", m.AuthorizeNext.ToString(), m.Commit, m.Independent, m.Coordinator, m.FailedCriteria, .. names.Select(n => N(Value(m, n)))]));
        if (pairs.Length > 0)
            Write(Path.Combine(output, "pairs.csv"), ["Map", "Seed", "Twin", "AuthorizeNext", "IndependentOff", "IndependentOn", .. names],
                pairs.Select(p => (string[])[p.Off.Map, N(p.Off.Seed), p.Off.Twin, p.Off.AuthorizeNext.ToString(), p.Off.Independent, p.On.Independent, .. names.Select(n => N(Value(p.On, n) - Value(p.Off, n)))]));
        var results = missions.GroupBy(m => $"{m.Map} assistance {(m.Assistance ? "on" : "off")}").ToDictionary(g => g.Key, g => g.GroupBy(m => m.Independent).ToDictionary(x => x.Key, x => x.Count()));
        File.WriteAllText(Path.Combine(output, "comparison.json"),
            JsonSerializer.Serialize(new { Runs = missions.Length, WithoutSummary = broken, Pairs = pairs.Length, Results = results, Difference = differences }, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var (group, counts) in results) Console.WriteLine($"{group}: {string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}"))}");
        Console.WriteLine($"{pairs.Length} pairs, with help minus without:");
        foreach (var (name, d) in differences) Console.WriteLine($"  {name,-28} mean {N(d.MeanOnMinusOff),12}  median {N(d.MedianOnMinusOff),12}  lower {d.Lower}  same {d.Same}  higher {d.Higher}");
        if (broken.Length > 0) Console.WriteLine($"without a summary: {string.Join(", ", broken)}");
        return 0;
    }

    /// <exception cref="InvalidDataException">Two missions are the same case, so nobody could say which one belongs to a pair.</exception>
    public static (Mission Off, Mission On)[] Pairs(IReadOnlyList<Mission> missions)
    {
        var pairs = new List<(Mission, Mission)>();
        foreach (var same in missions.GroupBy(m => (m.Map, m.Seed, m.Twin, m.AuthorizeNext)).OrderBy(g => g.Key.Map, StringComparer.Ordinal).ThenBy(g => g.Key.Seed).ThenBy(g => g.Key.Twin, StringComparer.Ordinal))
        {
            Mission[] off = [.. same.Where(m => !m.Assistance)], on = [.. same.Where(m => m.Assistance)];
            if (off.Length > 1 || on.Length > 1) throw new InvalidDataException($"{(off.Length > 1 ? off : on)[0].RunId} and {(off.Length > 1 ? off : on)[1].RunId} are the same case: compare one group of events at a time");
            if (off.Length == 1 && on.Length == 1) pairs.Add((off[0], on[0]));
        }
        return [.. pairs];
    }

    public static IReadOnlyDictionary<string, Difference> Differences((Mission Off, Mission On)[] pairs)
    {
        var all = new Dictionary<string, Difference>();
        foreach (string name in pairs.SelectMany(p => p.On.Measures.Select(m => m.Name)).Distinct())
        {
            double[] d = [.. pairs.Select(p => Value(p.On, name) - Value(p.Off, name)).OfType<double>().Select(x => Math.Round(x, 3)).Order()];
            if (d.Length == 0) continue;
            all[name] = new(d.Length, Math.Round(d.Average(), 3), Math.Round((d[(d.Length - 1) / 2] + d[d.Length / 2]) / 2, 3), d.Count(x => x < 0), d.Count(x => x == 0), d.Count(x => x > 0));
        }
        return all;
    }

    /// <summary>The smallest value that at least this share of the samples does not exceed.</summary>
    public static double? Percentile(IReadOnlyList<double> sorted, double share) => sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Count) - 1, 0, sorted.Count - 1)];

    public static Mission Read(string folder)
    {
        using var summary = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "summary.json")).AsMemory(Mark(Path.Combine(folder, "summary.json"))));
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "manifest.json")).AsMemory(Mark(Path.Combine(folder, "manifest.json"))));
        var s = summary.RootElement;
        string run = s.GetProperty("RunId").GetString()!;
        // Records from before the manifest named the settings say it only in their run id.
        bool helps = manifest.RootElement.TryGetProperty("Settings", out var settings) && settings.ValueKind == JsonValueKind.Object
            ? !settings.EnumerateObject().Any(v => v.Value.TryGetProperty("Fleet:PeerAssistance", out var h) && string.Equals(h.GetString(), "false", StringComparison.OrdinalIgnoreCase))
            : !run.Contains("assist_off", StringComparison.Ordinal);
        var e = s.GetProperty("Evaluation");
        var m = e.GetProperty("Metrics");
        var fleet = s.GetProperty("Fleet");
        var radio = s.GetProperty("Communication");
        double seconds = s.GetProperty("SimSeconds").GetDouble();
        var measures = new List<(string, double?)> { ("FalseCompletion", e.GetProperty("FalseCompletion").GetBoolean() ? On : Off), ("Correct", Get(m, "CorrectObjectives")), ("Required", Get(m, "RequiredObjectives")), ("Missed", Get(m, "MissedDetections")) };
        foreach (string name in new[] { "Unresolved", "FalsePositives", "Collisions", "HardLandings", "NearMisses" }) measures.Add((name, Get(m, name)));
        foreach (string name in new[] { "MinVehicleSeparationM", "MinObstacleSeparationM" }) measures.Add((name, Get(fleet, name)));
        measures.Add(("Seconds", Math.Round(seconds)));
        foreach (string name in new[] { "Reassignments", "Refusals" }) measures.Add((name, Get(fleet, name)));
        foreach (var v in s.GetProperty("Vehicles").EnumerateArray())
        {
            string id = v.GetProperty("VehicleId").GetString()!;
            var energy = v.GetProperty("Energy");
            measures.Add(($"{id}.OffTaskS", Round(seconds - Get(v, "OnTaskS"), 0)));
            measures.Add(($"{id}.UsedWh", Round(Get(energy, "InitialWh") - Get(energy, "RemainingWh"), 1)));
            measures.Add(($"{id}.AboveReserveWh", Round(Get(energy, "RemainingWh") - Get(energy, "ReserveWh"), 1)));
            measures.Add(($"{id}.CommsWh", Round(Get(energy, "CommsWh"), 2)));
            measures.Add(($"{id}.MeanPositionErrorM", Get(v, "MeanPositionErrorM")));
            measures.Add(($"{id}.MaxPositionErrorM", Get(v, "MaxPositionErrorM")));
        }
        measures.AddRange([("Bytes", Get(radio, "BytesSent")), ("Lost", Get(radio, "Lost")), ("QueueDrops", Get(radio, "QueueDrops"))]);

        var latency = new SortedDictionary<string, List<double>>(StringComparer.Ordinal) { ["acoustic"] = [], ["rf"] = [] };
        bool recorded = false;
        foreach (var x in Lines(Path.Combine(folder, "messages.jsonl")))
        {
            recorded = true;
            if (x.GetProperty("what").GetString() == "delivered" && Get(x, "latencyMs") is { } ms) latency[x.GetProperty("Link").GetString()!].Add(ms);
        }
        foreach (var (link, values) in latency)
        {
            values.Sort();
            foreach (int p in new[] { 50, 95, 99 }) measures.Add(($"{link}.P{p}Ms", Round(Percentile(values, p / 100.0), 1)));
        }

        // Requests between vehicles: one key per request, whatever became of it.
        HashSet<string> asked = [], answered = [], help = [], granted = [];
        int outages = 0, warnings = 0;
        foreach (var x in Lines(Path.Combine(folder, "events.jsonl")))
        {
            string text = x.GetProperty("Text").GetString() ?? "", source = x.GetProperty("Source").GetString() ?? "";
            if (source == "world") { if (x.GetProperty("Kind").GetString() == "event" && (text.Contains("RfOutage", StringComparison.Ordinal) || text.Contains("AcousticNoise", StringComparison.Ordinal))) outages++; }
            else if (text.Contains("warned by", StringComparison.Ordinal)) warnings++;
            if (!x.TryGetProperty("Talk", out var talk) || talk.ValueKind != JsonValueKind.Object) continue;
            string key = Text(talk, "Exchange") is { Length: > 0 } exchange ? exchange : Text(talk, "MessageId") ?? "";
            switch (Text(talk, "Type"), Text(talk, "State"))
            {
                case ("TrackQuery", "sent"): asked.Add(key); break;
                case ("TrackAnswer", "accepted"): answered.Add(key); break;
                case ("AidRequest", "sent"): help.Add(key); break;
                case ("AidAnswer", "delivered") when string.Equals(Text(talk, "Verdict"), "accepted", StringComparison.OrdinalIgnoreCase): granted.Add(key); break;
            }
        }
        double? Told(int count) => recorded ? count : null; // Without a record of the messages nobody knows.
        measures.AddRange([("Outages", outages), ("Asked", Told(asked.Count)), ("Answered", Told(answered.Count)), ("AskedNotAnsweredInTime", Told(asked.Except(answered).Count())),
            ("HelpAsked", Told(help.Count)), ("HelpGiven", Told(granted.Count)), ("HazardWarningsTaken", warnings)]);
        return new(run, Text(s, "ScenarioId")!, s.GetProperty("Seed").GetInt32(), Text(s, "DigitalTwinMode")!, helps, s.TryGetProperty("AuthorizeNext", out var ahead) && ahead.ValueKind == JsonValueKind.True, Text(s, "GitCommit")![..8],
            Text(e, "Result")!, Text(e, "Declared")!, string.Join(' ', e.GetProperty("FailedCriteria").EnumerateArray().Select(c => c.GetString())), measures);
    }

    private static int Mark(string file)
    {
        using var f = File.OpenRead(file);
        return f.ReadByte() == 0xEF ? 3 : 0;
    }

    private static IEnumerable<JsonElement> Lines(string file)
    {
        if (!File.Exists(file)) yield break;
        foreach (string line in File.ReadLines(file))
        {
            if (line.Length == 0) continue;
            using var d = JsonDocument.Parse(line);
            yield return d.RootElement;
        }
    }

    private static double? Get(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static double? Round(double? v, int digits) => v is { } x ? Math.Round(x, digits) : null;
    private static double? Value(Mission m, string name) => m.Measures.FirstOrDefault(x => x.Name == name).Value;
    private static string N(double? v) => v is { } x ? Math.Round(x, 3).ToString(CultureInfo.InvariantCulture) : "";

    private static void Write(string file, string[] head, IEnumerable<string[]> rows) =>
        File.WriteAllLines(file, rows.Prepend(head).Select(r => string.Join(',', r.Select(c => c.AsSpan().ContainsAny(",\"\n") ? $"\"{c.Replace("\"", "\"\"")}\"" : c))), new UTF8Encoding(true));
}
