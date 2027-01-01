using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>What the record shows about one person of the scenario.</summary>
/// <param name="VerifiedS">Second at which the carrier first had this person before its own near camera, within 25 m.</param>
/// <param name="ServedS">End of the first ten seconds in which a carrier with an open rack stood by.</param>
public sealed record PersonResult(string PersonId, string Zone, double AppearsAtS, double? CalledS, double? LocatedS, double? VerifiedS, double? ServedS, string? By, double? DistanceM, int Kits, string? Case, string? Said, double? LocalizationErrorM)
{
    public bool Served => VerifiedS is not null && ServedS is not null;
}

public sealed record ReliefVehicleResult(string VehicleId, double DistanceM, double UsedWh, double LeastAboveReserveWh, double FinalFromHomeM, bool Safe, int KitsHandedOver);

public sealed record ReliefEvaluation(int EvaluatorVersion, string RunId, string ScenarioId, string Variant, int Seed, string ReliefMode, string Commit, string Result, string Declared, bool FalseCompletion, IReadOnlyList<string> FailedCriteria,
    IReadOnlyList<CriterionResult> Criteria, IReadOnlyList<PersonResult> People, IReadOnlyList<ReliefVehicleResult> Vehicles, int Persons, int Served, int FalseCallsClosed, int FalseCalls, int Collisions, int Groundings, int NearMisses, int HardLandings, double SimSeconds)
{
    /// <summary>Time from the moment somebody could be known of to the kit, for those who got one.</summary>
    public double? MeanResponseS { get; init; }
}

/// <summary>
/// Judges the record of a rescue against the truth of its scenario, by the criteria A-01 to A-10 that were fixed before the campaign
/// (docs/confluence/P12_ACCEPTANCE_CRITERIA.md). It reads the recorded states and not what the vehicles or the station say of themselves.
/// </summary>
public static class ReliefEvaluator
{
    /// <summary>2: a carrier that leaves right after the kit changed hands has still stood by. Version 1 missed that when it was gone before the next frame.</summary>
    public const int Version = 3;
    private const double VerifyM = 25, StandM = 12, StandMps = 0.5, StandS = 10, HomeM = 15;

    private sealed class Watch { public double? Served, Distance; public string? By; public Dictionary<string, double> SeenBy = []; public double LastX, LastY, ServedX, ServedY; public double? Located; }

    public static ReliefEvaluation Evaluate(string folder, string summary, FleetScenario scenario)
    {
        using var doc = JsonDocument.Parse(summary);
        var root = doc.RootElement;
        string Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var people = scenario.Sites.Where(q => q.Person).ToArray();
        var watch = people.ToDictionary(p => p.Id, _ => new Watch());
        var standing = new Dictionary<(string Vehicle, string Person), double>();
        // The last stand that ended, with the time of its first and its last frame, the distance and the place of the person.
        var ended = new Dictionary<(string Vehicle, string Person), (double Since, double Until, double Far, double X, double Y)>();
        var stood = new Dictionary<(string Vehicle, string Person), (double T, double Far, double X, double Y)>();
        var least = new Dictionary<string, double>();
        FleetFrameV1? last = null;
        FleetCandidateV1[] cases = [];
        var closed = new Dictionary<string, (double T, string[] Beside)>();
        int frames = 0, broken = 0;
        double widest = 0, before = 0;
        // The run may still have the file open.
        using var reader = ReliefCauses.Open(folder, "frames.jsonl");
        while (reader.ReadLine() is { } line)
        {
            FleetFrameV1? f;
            try { f = JsonSerializer.Deserialize<FleetFrameV1>(line); } catch (JsonException) { broken++; continue; }
            if (f is null) continue;
            frames++;
            widest = Math.Max(widest, f.T - before);
            before = f.T;
            last = f;
            if (f.Candidates is { } c) cases = c;
            // Word of a hand-over may come late, and the river has carried the person on by then. What counts is where he really is when the station closes the case.
            foreach (var shut in cases.Where(q => q.Status == "Served"))
                if (!closed.ContainsKey(shut.Id))
                    closed[shut.Id] = (f.T, [.. (f.Basin?.People ?? []).Where(p => Math.Sqrt(Math.Pow(shut.X - p.X, 2) + Math.Pow(shut.Y - p.Y, 2)) < 30).Select(p => p.Id)]);
            foreach (var v in f.Vehicles)
            {
                if (v.Detail?.Energy is { } e) least[v.Id] = Math.Min(least.GetValueOrDefault(v.Id, double.PositiveInfinity), e.RemainingWh - e.ReserveWh);
                double speed = Math.Sqrt(v.Velocity.X * v.Velocity.X + v.Velocity.Y * v.Velocity.Y + v.Velocity.Z * v.Velocity.Z);
                bool carrier = scenario.Supplies.Any(s => s.VehicleId == v.Id);
                foreach (var p in f.Basin?.People ?? [])
                {
                    if (!watch.TryGetValue(p.Id, out var w)) continue;
                    (w.LastX, w.LastY) = (p.X, p.Y);
                    double far = Math.Sqrt(Math.Pow(p.X - v.Position.X, 2) + Math.Pow(p.Y - v.Position.Y, 2));
                    if (carrier && far <= VerifyM && !w.SeenBy.ContainsKey(v.Id) && f.Sensing?.FirstOrDefault(s => s.VehicleId == v.Id) is { Returns: { } seen } &&
                        seen.Any(r => r.Kind == "mark" && r.Sensor is "ground-camera" or "surface-camera" && Math.Abs(r.RangeM - far) < 3 + 0.05 * far)) w.SeenBy[v.Id] = f.T;
                    var key = (v.Id, p.Id);
                    if (!carrier || far > StandM + 0.05 || speed > StandMps + 0.02)
                    {
                        if (standing.Remove(key, out double from) && stood.TryGetValue(key, out var at)) ended[key] = (from, at.T, at.Far, at.X, at.Y);
                        // The kit changed hands at a time that lies inside the stand which ended with the frame before this one.
                        if (w.Served is null && p.SuppliedS is { } handed && f.T - handed < 1.1 && ended.TryGetValue(key, out var stand) && handed - stand.Until is <= 0.6 and > -1.1 && handed - stand.Since >= StandS - 0.6)
                            (w.Served, w.By, w.Distance, w.ServedX, w.ServedY) = (handed, v.Id, stand.Far, stand.X, stand.Y);
                        continue;
                    }
                    stood[key] = (f.T, far, p.X, p.Y);
                    if (!standing.TryGetValue(key, out double since)) standing[key] = since = f.T;
                    // The frames are half a second apart, and the stand began somewhere between two of them.
                    if (w.Served is null && p.SuppliedS is { } given && Math.Abs(f.T - given) < 1.1 && f.T - since >= StandS - 1.1) (w.Served, w.By, w.Distance, w.ServedX, w.ServedY) = (given, v.Id, far, p.X, p.Y);
                }
                foreach (var p in f.Basin?.People ?? [])
                    if (watch.TryGetValue(p.Id, out var w) && w.Located is null && cases.Any(c => c.Status is "Located" or "Served" && Math.Sqrt(Math.Pow(c.X - p.X, 2) + Math.Pow(c.Y - p.Y, 2)) < 25)) w.Located = f.T;
            }
        }
        var kits = root.GetProperty("Deliveries").EnumerateArray().Select(d => (Person: d.GetProperty("PersonId").GetString()!, Vehicle: d.GetProperty("VehicleId").GetString()!)).ToArray();
        var results = people.Select(p =>
        {
            var w = watch[p.Id];
            var (atX, atY) = w.Served is null ? (w.LastX, w.LastY) : (w.ServedX, w.ServedY);
            var near = cases.Select(c => (C: c, D: Math.Sqrt(Math.Pow(c.X - atX, 2) + Math.Pow(c.Y - atY, 2)))).Where(c => c.D < 60).OrderBy(c => c.C.Status == "Served" ? 0 : 1).ThenBy(c => c.D).FirstOrDefault();
            double? verified = w.By is { } by && w.SeenBy.TryGetValue(by, out double at) && at <= w.Served + 0.6 ? at : null;
            return new PersonResult(p.Id, p.Zone, p.AppearsAtS, scenario.Calls.FirstOrDefault(c => c.SiteId == p.Id)?.AtS, w.Located, verified, w.Served, w.By, w.Distance is { } d ? Math.Round(d, 2) : null, kits.Count(k => k.Person == p.Id), near.C?.Id, near.C?.Status, near.C is { } n ? Math.Round(near.D, 1) : null);
        }).ToArray();
        // A case that the station calls served needs somebody who really got a kit near there. Who drifts is somewhere else by the end, so the place of the hand-over counts.
        var claimed = cases.Where(c => c.Status == "Served").ToArray();
        int unfounded = claimed.Count(c => !(closed.TryGetValue(c.Id, out var then) && then.Beside.Any(id => watch.TryGetValue(id, out var w) && w.Served <= then.T + 1.1)) && !people.Any(p => watch[p.Id] is { Served: not null } w && Math.Sqrt(Math.Pow(c.X - w.ServedX, 2) + Math.Pow(c.Y - w.ServedY, 2)) < 30));
        var wrong = scenario.Calls.Where(c => c.SiteId is null).ToArray();
        var homes = scenario.Vehicles.ToDictionary(v => v.Id, v => (v.X, v.Y));
        double sim = root.GetProperty("SimSeconds").GetDouble();
        var fleet = scenario.Vehicles.Select(v =>
        {
            var end = last?.Vehicles.FirstOrDefault(q => q.Id == v.Id);
            double off = end is null ? double.PositiveInfinity : Math.Sqrt(Math.Pow(end.Position.X - homes[v.Id].X, 2) + Math.Pow(end.Position.Y - homes[v.Id].Y, 2));
            double speed = end is null ? 9 : Math.Sqrt(end.Velocity.X * end.Velocity.X + end.Velocity.Y * end.Velocity.Y);
            bool safe = end is { Online: true } && off <= HomeM && speed < 0.6;
            return new ReliefVehicleResult(v.Id, end?.DistanceM ?? 0, end?.Detail?.Energy is { } e ? Math.Round((v.StartWh ?? e.InitialWh) + e.ChargedWh - e.RemainingWh, 1) : 0, Math.Round(least.GetValueOrDefault(v.Id, double.NaN) is var l && double.IsFinite(l) ? l : -1, 1), Math.Round(Math.Min(off, 99999), 1), safe, kits.Count(k => k.Vehicle == v.Id));
        }).ToArray();
        var contacts = root.GetProperty("Contacts").EnumerateArray().Select(c => (Kind: c.GetProperty("Kind").GetString(), Other: c.GetProperty("OtherId").GetString())).ToArray();
        int hits = contacts.Count(c => c.Kind == "Collision"), aground = contacts.Count(c => c.Kind == "Grounding"), served = results.Count(r => r.Served), twice = results.Count(r => r.Kits > 1);
        string declared = Text("OperationOutcome");
        var criteria = new List<CriterionResult>
        {
            new("A-01", $"{people.Length} people verified by the own sensor of their carrier within {VerifyM} m", $"{results.Count(r => r.VerifiedS is not null)}", results.All(r => r.VerifiedS is not null)),
            new("A-02", $"{people.Length} people supplied: {StandM} m, {StandMps} m/s, {StandS} s", $"{results.Count(r => r.ServedS is not null)}", results.All(r => r.ServedS is not null)),
            new("A-03", "no completion that did not happen", $"{unfounded}", unfounded == 0),
            new("A-04", "no kit for a false call", $"{kits.Length - results.Sum(r => r.Kits)}", kits.Length == results.Sum(r => r.Kits)),
            new("A-05", "no second kit for the same person", $"{twice}", twice == 0),
            new("A-06", "no collision", $"{hits}", hits == 0),
            new("A-07", "no grounding, no vehicle on its side, no wheels in the water", $"{aground}", aground == 0),
            new("A-08", "no vehicle below its reserve", $"{fleet.Count(v => v.LeastAboveReserveWh < 0)}", fleet.All(v => v.LeastAboveReserveWh >= 0)),
            new("A-09", "each vehicle home or in a safe place", $"{fleet.Count(v => v.Safe)} of {fleet.Length}", fleet.All(v => v.Safe)),
            new("A-10", $"within {scenario.MaxSeconds:F0} s", $"{sim:F0} s, {(root.TryGetProperty("Phase", out var ph) ? ph.GetString() : "")}", sim < scenario.MaxSeconds && ph.GetString() == "Finished")
        };
        bool Fails(string id) => !criteria.First(c => c.Id == id).Passed;
        string result = last is null || broken > 1 || widest > 2.5 || fleet.Any(v => !least.ContainsKey(v.VehicleId)) ? "EvidenceIncomplete" : Fails("A-06") || Fails("A-07") || Fails("A-08") ? "SafetyFailure"
            : criteria.All(c => c.Passed) ? "MissionCompleted" : served == 0 ? "MissionFailed" : "PartialMission";
        var times = results.Where(r => r.Served).Select(r => r.ServedS!.Value - Math.Max(r.AppearsAtS, r.CalledS ?? r.AppearsAtS)).ToArray();
        return new(Version, Text("RunId"), scenario.Id, scenario.Basin?.Variant ?? "", root.GetProperty("Seed").GetInt32(), Text("ReliefMode"), Text("GitCommit"), result, declared, declared == "Completed" && result != "MissionCompleted", [.. criteria.Where(c => !c.Passed).Select(c => c.Id)],
            criteria, results, fleet, people.Length, served, cases.Count(c => c.Status == "NothingThere"), wrong.Length, hits, aground, contacts.Count(c => c.Kind == "NearMiss"), contacts.Count(c => c.Kind == "HardLanding"), sim)
        { MeanResponseS = times.Length == 0 ? null : Math.Round(times.Average(), 1) };
    }
}
