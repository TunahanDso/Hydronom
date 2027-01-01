using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Client.Fleet;

public enum InsightTone { Plain, Good, Warn, Bad, Absent }
/// <summary>A value with its tone. What no record holds is Absent, never a zero.</summary>
public sealed record InsightCell(string Text, InsightTone Tone = InsightTone.Plain) { public static implicit operator InsightCell(string text) => new(text); }

/// <summary>Where the energy of a vehicle is and went, at one moment.</summary>
public sealed record EnergyAccount(string Vehicle, double InitialWh, double RemainingWh, double ReserveWh, double ReturnWh, double PropulsionWh, double SensorsWh, double ComputeWh, double CommsWh, double ChargedWh, double PowerW)
{
    public double FreeWh => RemainingWh - ReserveWh - ReturnWh;
    /// <summary>What the account does not explain: drawn from the battery, and in none of the columns. It is shown, not hidden.</summary>
    public double UnexplainedWh => InitialWh + ChargedWh - RemainingWh - PropulsionWh - SensorsWh - ComputeWh - CommsWh - OtherWh;
    public double OtherWh { get; init; }
}

/// <summary>One vehicle that was asked, as the one who asked compared it.</summary>
public sealed record OfferRow(string Helper, bool Possible, bool Chosen, double ArrivesInS, double EnergyWh, double ReserveAfterWh, double Confidence, double? Cost, string Reason);

/// <summary>A link of the chain from the sensors to the motion. Without a value the link stands there as not recorded.</summary>
public sealed record ChainLink(string Key, string? Value, string? Time);

/// <summary>A place that the world has, beside what somebody knows about it.</summary>
public sealed record TruthRow(string Name, string Kind, double X, double Y, string? KnownAs, double? ErrorM, double? StdM, string State);

/// <summary>All that was said about one request, as one conversation.</summary>
public sealed record TalkThread(string Exchange, string Id, double From, double To, int Messages, int Lost, string State);

/// <summary>One finished run of a campaign as its summary tells it.</summary>
public sealed record ExperimentRow(string Folder, string RunId, string Group, string Variant, int Seed, string Result, int Served, int People, int Collisions, int Groundings, int ReserveViolations, double? LeastReserveWh, double? DeckWh, double EndS, double DistanceKm, string Commit, double Loss)
{
    public bool Safe => Collisions + Groundings + ReserveViolations == 0;
}

/// <summary>Reads out of a record what the pages of the operation show. Each function takes the shown time, so a replay and a live run look the same.</summary>
public static class FleetInsight
{
    public static (double T, FleetReliefDetailV1 Detail)? KnowledgeAt(FleetHistory history, string vehicle, double t)
    {
        if (history.Tracks.FirstOrDefault(k => k.Id == vehicle) is not { } track) return null;
        int i = track.Knowledge.FindLastIndex(k => k.T <= t);
        return i < 0 ? null : track.Knowledge[i];
    }

    public static EnergyAccount? Account(FleetVehicleFrameV1 v) => v.Detail is not { } d ? null
        : new(v.Id, d.Energy.InitialWh, d.Energy.RemainingWh, d.Energy.ReserveWh, d.Energy.ReturnForecastWh, d.Energy.PropulsionWh, d.Energy.SensorsWh, d.Energy.ComputeWh, d.Energy.CommsWh, d.Energy.ChargedWh, d.PowerW)
        { OtherWh = (d.Energy.ServoWh ?? 0) + d.Energy.TwinWh + d.Energy.LearningWh + d.Energy.LostWh };

    public static IReadOnlyList<OfferRow> Offers(FleetSupportV1 call) =>
        [.. call.Offers.Select(o => new OfferRow(o.Helper, o.Reason.Length == 0, o.Helper == call.Helper, o.ArrivesInS, o.EnergyWh, o.ReserveAfterWh, o.Confidence, o.Cost, o.Reason)).OrderBy(o => o.Chosen ? 0 : o.Possible ? 1 : 2).ThenBy(o => o.Cost ?? double.MaxValue)];

    /// <summary>Calls of the station and of all vehicles, open ones and the most urgent first.</summary>
    public static IReadOnlyList<(string Asker, FleetSupportV1 Call)> Calls(FleetHistory history, FleetFrameV1 frame)
    {
        var all = new List<(string, FleetSupportV1)>();
        foreach (var c in frame.Supports ?? []) all.Add(("GROUND", c));
        foreach (var v in frame.Vehicles) if (KnowledgeAt(history, v.Id, frame.T) is { } k) foreach (var c in k.Detail.Calls) all.Add((v.Id, c));
        return [.. all.OrderBy(c => IsOpen(c.Item2.State) ? 0 : 1).ThenByDescending(c => IsOpen(c.Item2.State) ? c.Item2.Urgency : 0).ThenByDescending(c => c.Item2.OpenedS)];
    }

    public static bool IsOpen(string state) => state is not ("Completed" or "Failed" or "Cancelled" or "Expired" or "Rejected");

    /// <summary>The links in the order of the decision, each with what the vehicle itself had at that moment.</summary>
    public static IReadOnlyList<ChainLink> Chain(FleetCausalTraceV1? t, FleetNodeDetailV1? d, FleetReliefDetailV1? k, Localizer text)
    {
        string N(double v, string format = "0.0") => v.ToString(format, CultureInfo.InvariantCulture);
        string Wrench(CausalWrenchV1 w) => $"F ({N(w.Fx)}, {N(w.Fy)}, {N(w.Fz)}) N · M ({N(w.Tx, "0.00")}, {N(w.Ty, "0.00")}, {N(w.Tz, "0.00")}) Nm";
        string? at = t is null ? null : N(t.AtS, "0.00") + " s";
        return
        [
            new("sensors", t?.Observations is { Length: > 0 } o ? string.Join(" · ", o.Select(x => $"{text.Find("fleet.part." + x.Part) ?? x.Part}: {x.SensorId ?? "—"} ({text.Find("fleet.mode." + x.Mode) ?? x.Mode})")) : null, t?.Observations.Max(x => x.CapturedS) is { } s ? N(s, "0.00") + " s" : null),
            new("perception", d is null ? null : text.Format("fleet.chain.perceived", d.LocalObservations, d.SharedObservations, d.RejectedObservations), null),
            new("estimate", t?.State is { } e ? text.Format("fleet.chain.estimated", e.X, e.Y, e.Z, e.YawDeg, e.PositionStdM) : null, t?.State?.AtS is { } a ? N(a, "0.00") + " s" : null),
            new("world", k is null ? null : text.Format("fleet.chain.knows", k.People.Length, k.Ways.Length, k.RiseM), null),
            new("mission", t is null ? null : t.Task.Id is { } id ? $"{id} r{t.Task.Revision}{(t.Task.Leg is { } leg ? " · " + leg : "")}" : text["fleet.noTask"], at),
            new("cooperation", k is null ? null : text.Format("fleet.chain.calls", k.Calls.Count(c => IsOpen(c.State)), k.Queued ?? "—", k.Relayed), null),
            new("decision", t is null ? null : string.Join(" · ", new[] { text.Find("fleet.activity." + t.Decision.Activity) ?? t.Decision.Activity, t.Decision.LocalReason, t.Decision.TwinRisk is { } r ? text.Format("fleet.chain.twin", r) : null }.Where(x => x is not null)), at),
            new("guidance", t is null ? null : $"{FleetViewModel.Reason(t.Guidance.Reason, text)}{(t.Guidance.TargetX is { } x1 && t.Guidance.TargetY is { } y1 ? $" → ({N(x1)}, {N(y1)})" : "")} · {N(t.Guidance.SpeedMps, "0.00")} m/s", at),
            new("control", t is null ? null : Wrench(t.Request), at),
            new("safety", t is null ? null : t.Limits.Length > 0 ? string.Join(" · ", t.Limits) : text["fleet.chain.noLimit"], at),
            new("hydrust", t?.Allocation is { } c1 ? text.Format("fleet.chain.allocated", c1.Command, c1.Succeeded ? "✓" : "✗", c1.ElapsedUs) : null, at),
            new("actuation", t?.Allocation is { } c2 ? string.Join(" · ", c2.ThrustsN.Select(f => N(f))) + " N" : null, at),
            new("feedback", t?.Motion is { } m ? text.Format("fleet.chain.moved", m.Seconds, m.MovedM, m.SpeedChangeMps, m.YawChangeDeg) : null, at)
        ];
    }

    // ---- The world beside what is known of it ----

    /// <param name="who">GROUND or a vehicle. Only what this one had been told or had seen itself counts as known.</param>
    public static IReadOnlyList<TruthRow> Truth(FleetSceneV1 scene, FleetFrameV1 frame, FleetHistory history, string who, Localizer text)
    {
        if (scene.Basin is not { } basin || frame.Basin is not { } now) return [];
        var people = new List<(string Id, double X, double Y, double? Std, string State)>();
        var ways = new List<FleetKnownWayV1>();
        if (who == "GROUND")
        {
            people.AddRange((frame.Candidates ?? []).Select(c => (c.Id, c.X, c.Y, (double?)c.StdM, text.Find("fleet.status." + c.Status) ?? c.Status)));
            foreach (var e in history.Events) { if (e.T > frame.T) break; if (e is { Source: "operation", Kind: "way" } && Way(e) is { } w) ways.Add(w); }
        }
        else if (KnowledgeAt(history, who, frame.T) is { } k)
        {
            people.AddRange(k.Detail.People.Select(p => (p.Id, p.X, p.Y, (double?)p.StdM, p.Supplied ? text["fleet.status.Served"] : text["fleet.status.Located"])));
            ways.AddRange(k.Detail.Ways);
        }
        var rows = new List<TruthRow>();
        foreach (var p in now.People)
        {
            var near = people.Select(q => (Q: q, D: Math.Sqrt(Math.Pow(q.X - p.X, 2) + Math.Pow(q.Y - p.Y, 2)))).Where(q => q.D < Math.Max(40, 3 * (q.Q.Std ?? 0))).OrderBy(q => q.D).Cast<((string Id, double X, double Y, double? Std, string State) Q, double D)?>().FirstOrDefault();
            rows.Add(new(ReliefText.Place(p.Id, scene, text), "person", p.X, p.Y, near?.Q.Id, near?.D, near?.Q.Std, p.SuppliedS is not null ? text["fleet.status.Served"] : near?.Q.State ?? text["fleet.truth.unknown"]));
        }
        foreach (string id in now.BridgesDown)
            if (Array.Find(basin.Bridges, b => b.Id == id) is { } bridge)
            {
                // What was down before the operation stands on the map that everybody gets.
                bool charted = history.Events.TakeWhile(e => e.T < 1).Any(e => e is { Source: "world", Kind: "event" } && e.Subject == id + "-down");
                var near = ways.Where(w => w.Kind == "bridge-down").Select(w => (double?)Math.Sqrt(Math.Pow(w.X - bridge.X, 2) + Math.Pow(w.Y - bridge.Y, 2))).Where(x => x < bridge.HalfLengthM + 20).Min();
                rows.Add(new(bridge.Name, "bridge", bridge.X, bridge.Y, charted ? text["fleet.truth.charted"] : near is null ? null : text["fleet.truth.reported"], near, null, text["fleet.way.bridge-down"]));
            }
        foreach (string id in now.Slides)
        {
            var spots = scene.Solids.Where(s => s.Id.StartsWith(id, StringComparison.Ordinal)).ToArray();
            if (spots.Length == 0) continue;
            double x = spots.Average(s => s.X), y = spots.Average(s => s.Y);
            var near = ways.Where(w => w.Kind == "blocked").Select(w => (double?)Math.Sqrt(Math.Pow(w.X - x, 2) + Math.Pow(w.Y - y, 2))).Where(q => q < 60).Min();
            rows.Add(new(ReliefText.World(id, scene, text), "slide", x, y, near is null ? null : text["fleet.truth.reported"], near, null, text["fleet.way.blocked"]));
        }
        // What is believed and is not there.
        foreach (var q in people.Where(q => !rows.Exists(r => r.KnownAs == q.Id)))
            rows.Add(new("—", "phantom", q.X, q.Y, q.Id, null, q.Std, q.State));
        return rows;
    }

    private static FleetKnownWayV1? Way(FleetEventV1 e)
    {
        var m = System.Text.RegularExpressions.Regex.Match(e.Text, @"^([\w-]+) for (\w+) at \((-?[\d.]+),(-?[\d.]+)\), seen by (\S+)$");
        return m.Success ? new(e.Subject, m.Groups[1].Value, m.Groups[2].Value, double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture), 4, 0, m.Groups[5].Value) : null;
    }

    /// <summary>Ways that somebody reported up to now, as the station knows them.</summary>
    public static IReadOnlyList<FleetKnownWayV1> WaysAt(FleetHistory history, double t) => [.. history.Events.TakeWhile(e => e.T <= t).Where(e => e is { Source: "operation", Kind: "way" }).Select(Way).OfType<FleetKnownWayV1>()];

    // ---- Conversations ----

    public static IReadOnlyList<TalkThread> Threads(IReadOnlyList<FleetEventV1> events, int until)
    {
        var all = new Dictionary<string, (double From, double To, HashSet<string> Messages, int Lost, string State)>(StringComparer.Ordinal);
        for (int i = 0; i < until && i < events.Count; i++)
        {
            if (events[i].Talk is not { Exchange: { Length: > 0 } x } talk) continue;
            var row = all.TryGetValue(x, out var known) ? known : (events[i].T, events[i].T, new(StringComparer.Ordinal), 0, "Requested");
            if (talk.MessageId.Length > 0) row.Item3.Add(talk.MessageId);
            string state = talk.State != "delivered" ? row.Item5 : talk.Type switch
            {
                "SupportOffer" => row.Item5 is "Requested" ? (talk.Verdict == "accepted" ? "Offered" : "Evaluating") : row.Item5,
                "SupportAward" => "Negotiating", "SupportAnswer" => talk.Verdict == "accepted" ? "Accepted" : "Rejected", "SupportUpdate" when talk.Verdict is { } s => s, "SupportCancel" => "Cancelled",
                "AidAnswer" or "FleetCommandResult" => talk.Verdict == "accepted" ? "Accepted" : "Rejected", _ => row.Item5
            };
            all[x] = (row.Item1, events[i].T, row.Item3, row.Item4 + (talk.State == "lost" ? 1 : 0), state);
        }
        return [.. all.Select(a => new TalkThread(a.Key, a.Key[(a.Key.IndexOf('/') + 1)..], a.Value.From, a.Value.To, a.Value.Messages.Count, a.Value.Lost, a.Value.State)).OrderByDescending(a => a.To)];
    }

    // ---- Sensors ----

    /// <summary>Sensors of a vehicle with the state that it reported, and since when.</summary>
    public static IReadOnlyList<(string Sensor, string State, double SinceS)> Health(FleetHistory history, string vehicle, double t)
    {
        if (history.Tracks.FirstOrDefault(k => k.Id == vehicle) is not { } track) return [];
        int i = track.Sensors.FindLastIndex(s => s.T <= t);
        if (i < 0) return [];
        return [.. track.Sensors[i].Health.Select(h =>
        {
            int k = i;
            while (k > 0 && track.Sensors[k - 1].Health.Contains(h)) k--;
            string[] p = h.Split(':');
            return (p[0], p[^1], track.Sensors[k].T);
        })];
    }

    // ---- Experiments ----

    /// <summary>Finished runs below a folder. A run without a summary did not end and is counted by the caller, not shown as a result.</summary>
    public static IReadOnlyList<ExperimentRow> Experiments(string folder, out int unfinished)
    {
        unfinished = 0;
        var rows = new List<ExperimentRow>();
        if (!Directory.Exists(folder)) return rows;
        foreach (string run in Directory.EnumerateDirectories(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }))
        {
            if (!FleetRecording.IsRecording(run)) continue;
            string file = Path.Combine(run, "summary.json");
            if (!File.Exists(file)) { unfinished++; continue; }
            try { using var s = JsonDocument.Parse(File.ReadAllBytes(file)); if (Experiment(run, s.RootElement) is { } row) rows.Add(row); }
            catch (Exception e) when (e is JsonException or IOException or KeyNotFoundException or InvalidOperationException) { unfinished++; }
        }
        return [.. rows.OrderBy(r => r.Variant).ThenBy(r => r.Seed).ThenBy(r => r.Group)];
    }

    public static ExperimentRow? Experiment(string folder, JsonElement s)
    {
        string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        double? D(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        bool basin = s.TryGetProperty("Relieved", out var r) && r.ValueKind == JsonValueKind.Object;
        int Count(string kind) => s.TryGetProperty("Contacts", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Count(x => S(x, "Kind") == kind) : 0;
        double km = s.GetProperty("Vehicles").EnumerateArray().Sum(v => D(v, "DistanceM") ?? 0) / 1000;
        double? loss = s.TryGetProperty("Communication", out var talk) ? D(talk, "LossShare") : null;
        double? deck = s.TryGetProperty("Decks", out var decks) && decks.ValueKind == JsonValueKind.Array && decks.GetArrayLength() > 0 ? decks.EnumerateArray().Sum(d => D(d, "ToWh") ?? 0) : null;
        string mode = S(s, "ReliefMode");
        string group = mode switch { "Independent" => "A", "Sharing" => "B", "Support" => "C", "Energy" => "D", _ => "—" };
        string variant = S(s, "Variant") is { Length: > 0 } v0 ? v0 : S(s, "ScenarioId");
        if (!basin)
            return new(folder, S(s, "RunId"), group, variant, (int)(D(s, "Seed") ?? 0), S(s, "TerminalStatus"), 0, 0, Count("Collision"), Count("Grounding"), 0, null, deck, D(s, "SimSeconds") ?? 0, km, S(s, "GitCommit"), loss ?? double.NaN);
        string M(string id) => r.GetProperty("Criteria").EnumerateArray().Where(c => S(c, "Id") == id).Select(c => S(c, "Measured")).FirstOrDefault() ?? "";
        int I(string id) => int.TryParse(M(id), out int n) ? n : 0;
        var people = r.GetProperty("People").EnumerateArray().ToArray();
        // The boat and the ground vehicle have a wide margin. The one with the least decides.
        double? least = r.GetProperty("Vehicles").EnumerateArray().Select(v => D(v, "LeastAboveReserveWh")).Where(w => w is not null).Min();
        return new(folder, S(s, "RunId"), group, variant, (int)(D(s, "Seed") ?? 0), S(r, "Result"), people.Count(p => p.GetProperty("Served").GetBoolean()), people.Length, I("A-06"), I("A-07"), I("A-08"), least, deck, D(s, "SimSeconds") ?? 0, km, S(s, "GitCommit"), loss ?? double.NaN);
    }

    /// <summary>Mean of each group over the seeds that all of the shown groups flew. Unpaired runs would compare different worlds.</summary>
    public static IReadOnlyList<(string Group, int Runs, double Served, double People, int Unsafe, double? DeckWh, double Km)> Groups(IReadOnlyList<ExperimentRow> rows)
    {
        var groups = rows.Select(r => r.Group).Distinct().Order(StringComparer.Ordinal).ToArray();
        var paired = rows.GroupBy(r => (r.Variant, r.Seed)).Where(g => groups.All(k => g.Any(r => r.Group == k))).SelectMany(g => g).ToArray();
        return [.. groups.Select(k => paired.Where(r => r.Group == k).ToArray()).Where(g => g.Length > 0)
            .Select(g => (g[0].Group, g.Length, g.Average(r => r.Served), g.Average(r => r.People), g.Count(r => !r.Safe), g.Any(r => r.DeckWh is not null) ? g.Average(r => r.DeckWh ?? 0) : (double?)null, g.Average(r => r.DistanceKm)))];
    }
}
