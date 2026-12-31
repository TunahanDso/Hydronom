using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>
/// What a trial of the relay chains shows, from the record of each single frame on the air: who sent it, who had written it, and who heard it. A word that reaches the
/// station from another antenna than that of its writer was passed on.
/// </summary>
public static class RelayRecords
{
    private const string Station = "GROUND";

    private static StreamReader Open(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        return new(File.Exists(path) ? File.OpenRead(path) : new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress));
    }

    private static string N(double v, string format = "0.#") => double.IsFinite(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "";

    /// <summary>Seconds without a word: the sum of all pauses beyond the usual one, and the longest pause.</summary>
    public static (double SilentS, double LongestS) Pauses(IEnumerable<double> heard, double from, double to, double usualS = 15)
    {
        double silent = 0, longest = 0, last = from;
        foreach (double t in heard.Where(t => t >= from && t <= to).Append(to))
        {
            if (t - last > usualS) silent += t - last - usualS;
            (longest, last) = (Math.Max(longest, t - last), t);
        }
        return (silent, longest);
    }

    private static double Middle(List<double> v) { v.Sort(); return v.Count == 0 ? double.NaN : v[v.Count / 2]; }

    public static string Table(CampaignRun[] runs, string output)
    {
        const string head = "Run,Group,Condition,Seed,Expects,Vehicle,WorkFromS,WorkToS,AskedAtS,Answers,AcceptedAtS,OnPostS,EndedAtS,End,DirectSilentS,DirectLongestS,SilentS,LongestS,PassedUp,PassedDown,DirectMs,PassedMs,GivenAtS,KnownAtS,LostCalls,Reassignments,DoubleKits,"
            + "Served,Result,Collisions,Groundings,LeastAirAboveReserveWh,Commit";
        return head + "\n" + string.Join('\n', runs.Select(r => Row(r, Path.Combine(output, r.Id)))) + "\n";
    }

    private static string Row(CampaignRun r, string folder)
    {
        var c = RelayTrialScenario.Conditions.First(q => q.Name == r.Relay);
        string group = r.Id[..1], start = $"{r.Id},{group},{r.Relay},{r.Seed},{c.Expects}";
        if (!File.Exists(Path.Combine(folder, "summary.json"))) return $"{start},,,,,NOT_FLOWN";
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json")));
        var s = doc.RootElement;
        string who = c.Diving ? ConfluenceScenario.Derun : ConfluenceScenario.Arazi, relayer = c.Diving ? ConfluenceScenario.Mavera : ConfluenceScenario.Demirag, role = "role-" + who;
        double end = s.GetProperty("SimSeconds").GetDouble(), from = double.NaN, to = double.NaN, asked = double.NaN, accepted = double.NaN, post = double.NaN, ended = double.NaN, known = double.NaN;
        string why = "";
        int lost = 0;
        var answers = new List<string>();
        using (var events = Open(folder, "events.jsonl"))
            while (events.ReadLine() is { } line)
            {
                using var e = JsonDocument.Parse(line);
                double t = e.RootElement.GetProperty("T").GetDouble();
                string source = e.RootElement.GetProperty("Source").GetString()!, kind = e.RootElement.GetProperty("Kind").GetString()!, subject = e.RootElement.GetProperty("Subject").GetString() ?? "", text = e.RootElement.GetProperty("Text").GetString() ?? "";
                bool work = c.Diving ? subject.StartsWith("olc-", StringComparison.Ordinal) : subject.StartsWith("ulastir-", StringComparison.Ordinal);
                if (source == "operation" && kind == "support" && work)
                {
                    if (double.IsNaN(from) && text.StartsWith("Accepted", StringComparison.Ordinal)) from = t;
                    if (text.StartsWith("Completed", StringComparison.Ordinal)) { to = t; if (double.IsNaN(known)) known = t; }
                }
                if (source == "operation" && kind == "lost") lost++;
                if (source == "operation" && subject == role && kind == "support")
                {
                    if (double.IsNaN(asked) && text.StartsWith("Requested", StringComparison.Ordinal)) asked = t;
                    if (double.IsNaN(accepted) && text.StartsWith("Accepted", StringComparison.Ordinal)) accepted = t;
                }
                if (source == "operation" && subject == role && kind == "refusal") { string a = text[(text.IndexOf(':') + 1)..].Trim(); if (!answers.Contains(a)) answers.Add(a); }
                if (source == relayer && text.StartsWith($"task {role} ended: ", StringComparison.Ordinal)) (ended, why) = (t, text[$"task {role} ended: ".Length..]);
            }
        // How long the vehicle was at work: until its work was known as done, or until the end.
        double a0 = double.IsNaN(from) ? 0 : from, a1 = double.IsNaN(to) ? end : to;
        var (direct, any, direct1, passed) = (new List<double>(), new List<double>(), new List<double>(), new List<double>());
        int up = 0, down = 0;
        using (var air = Open(folder, "messages.jsonl"))
            while (air.ReadLine() is { } line)
            {
                if (!line.Contains("\"delivered\"", StringComparison.Ordinal)) continue;
                using var m = JsonDocument.Parse(line);
                var q = m.RootElement;
                string id = q.GetProperty("MessageId").GetString()!, writer = id[..Math.Max(0, id.LastIndexOf('-'))], sender = q.GetProperty("From").GetString()!, at = q.GetProperty("at").GetString()!;
                double t = q.GetProperty("t").GetDouble(), ms = q.TryGetProperty("latencyMs", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetDouble() : double.NaN;
                if (at == Station && writer == who)
                {
                    any.Add(t);
                    if (sender == who) { direct.Add(t); if (double.IsFinite(ms)) direct1.Add(ms); }
                    else { up++; if (double.IsNaN(post) && t > accepted) post = t; if (double.IsFinite(ms)) passed.Add(ms); }
                }
                else if (at == who && sender != Station && sender != who && !writer.StartsWith("cf-", StringComparison.Ordinal)) down++;
            }
        var (silentDirect, longDirect) = Pauses(direct, a0, a1);
        var (silent, longest) = Pauses(any, a0, a1);
        double given = double.NaN;
        var kits = s.TryGetProperty("Deliveries", out var ds) && ds.ValueKind == JsonValueKind.Array ? ds.EnumerateArray().ToArray() : [];
        if (kits.Length > 0) given = kits[0].GetProperty("AtS").GetDouble();
        int twice = kits.Length - kits.Select(k => k.GetProperty("PersonId").GetString()).Distinct().Count();
        var e1 = s.TryGetProperty("Relieved", out var e2) && e2.ValueKind == JsonValueKind.Object ? e2 : default;
        double air1 = double.NaN;
        if (e1.ValueKind == JsonValueKind.Object) foreach (var v in e1.GetProperty("Vehicles").EnumerateArray()) if (v.GetProperty("VehicleId").GetString() == ConfluenceScenario.Demirag) air1 = v.GetProperty("LeastAboveReserveWh").GetDouble();
        string E(string name) => e1.ValueKind == JsonValueKind.Object ? e1.GetProperty(name).ToString() : "";
        return string.Join(',', start, who, N(from), N(to), N(asked), string.Join(' ', answers), N(accepted), N(post), N(ended), why, N(silentDirect), N(longDirect), N(silent), N(longest), up, down, N(Middle(direct1)), N(Middle(passed)), N(given), N(known),
            lost, s.GetProperty("Fleet").GetProperty("Reassignments").GetInt32(), twice, E("Served"), E("Result"), E("Collisions"), E("Groundings"), N(air1, "0.##"), s.GetProperty("GitCommit").GetString());
    }
}
