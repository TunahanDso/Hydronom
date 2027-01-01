using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Simulation.Basin;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>Why one person got no kit, or how the time went for one who did.</summary>
/// <param name="Cause">The first link of the chain that did not hold. Empty for a person who was supplied.</param>
/// <param name="Proof">What in the record shows it.</param>
/// <param name="Runtime">What the station says of this case.</param>
/// <param name="Referee">What the recorded states show.</param>
/// <param name="WorldWay">Departures, seconds after the start, from which a carrier could really have come to this person in time, from where it was then. closed: from none.</param>
public sealed record PersonCause(string RunId, string Group, string Variant, int Seed, string PersonId, string Zone, bool Served, string Cause, string Proof, string Runtime, string Referee, string WorldWay,
    double? CalledS, double? SearchedS, double? SeenS, double? LocatedS, double? AssignedS, double? ArrivedS, double? ServedS, double NearestM, string NearestBy, string Refusals);

/// <summary>
/// Follows each person through a record: call, search, sight, place, award, way, hand-over. Truth and the statements of the vehicles are kept apart. The way to the
/// person is reckoned once more on the real ground, with the real height of the river and the bridges that stood, so that a vehicle that wrongly saw no way is told
/// from a place that nobody could reach.
/// </summary>
public static class ReliefCauses
{
    public const string NeverDetected = "NEVER_DETECTED", Misclassified = "MISCLASSIFIED", Position = "POSITION_ESTIMATE", NotAssigned = "NOT_ASSIGNED", OwnerLost = "OWNER_LOST", Refused = "AID_REFUSED",
        NoWay = "NO_REACHABLE_WAY", Energy = "ENERGY", Radio = "COMMUNICATION", NotDelivered = "ARRIVED_NOT_DELIVERED", Rejected = "REJECTED_BY_REFEREE", Late = "OUT_OF_TIME";
    private const double HandOverM = 12, DryM = 0.05, KeelM = 0.1, LookS = 120;

    private sealed record Step(double AtS, string State, string By, string Reason);
    private sealed record Case(string Id, string Kind, string State, string Reason, Step[] Steps);
    private readonly record struct Ground(double RiseM, double Soil, double Rain, string Down, string Slides);

    /// <summary>A file of a record, packed or not.</summary>
    public static TextReader Open(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        return File.Exists(path) ? new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) : new StreamReader(new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress));
    }

    public static IReadOnlyList<PersonCause> Explain(string folder)
    {
        var scenario = FleetScenario.Load(Path.Combine(folder, "scenario.json"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json")));
        var root = doc.RootElement;
        // Judged again from the record, so that older records are measured with the referee of today.
        var judged = ReliefEvaluator.Evaluate(folder, File.ReadAllText(Path.Combine(folder, "summary.json")), scenario);
        var cases = root.GetProperty("Supports").EnumerateArray().Select(s => new Case(s.GetProperty("Call").GetProperty("CallId").GetString()!, s.GetProperty("Call").GetProperty("Kind").GetString()!, s.GetProperty("State").GetString()!, s.GetProperty("Reason").GetString() ?? "",
            [.. s.GetProperty("Steps").EnumerateArray().Select(q => new Step(q.GetProperty("AtS").GetDouble(), q.GetProperty("State").GetString()!, q.GetProperty("By").GetString() ?? "", q.GetProperty("Reason").GetString() ?? ""))])).ToArray();
        var people = judged.People.ToDictionary(p => p.PersonId);
        string[] carriers = [.. scenario.Supplies.Select(s => s.VehicleId)];
        var near = people.Keys.ToDictionary(k => k, _ => (M: double.PositiveInfinity, By: ""));
        var (seen, arrived) = (new Dictionary<string, double>(), new Dictionary<string, double>());
        var looks = new List<(double T, Ground Ground, Dictionary<string, (double X, double Y)> People, Dictionary<string, (double X, double Y)> Carriers)>();
        FleetCandidateV1[] last = [];
        double end = 0, next = 0;
        using (var reader = Open(folder, "frames.jsonl"))
            while (reader.ReadLine() is { } line)
            {
                FleetFrameV1? f;
                try { f = JsonSerializer.Deserialize<FleetFrameV1>(line); } catch (JsonException) { continue; }
                if (f?.Basin is not { } basin) continue;
                (end, last) = (f.T, f.Candidates ?? last);
                foreach (var p in basin.People)
                    foreach (var v in f.Vehicles)
                    {
                        double far = Math.Sqrt(Math.Pow(p.X - v.Position.X, 2) + Math.Pow(p.Y - v.Position.Y, 2)), slant = Math.Sqrt(far * far + Math.Pow(p.Z - v.Position.Z, 2));
                        if (carriers.Contains(v.Id) && far < near[p.Id].M) near[p.Id] = (far, v.Id);
                        if (carriers.Contains(v.Id) && far <= HandOverM) arrived.TryAdd(p.Id, f.T);
                        // A return says distance and direction only. One that fits to this person and to nobody else counts as a sight of them.
                        if (!seen.ContainsKey(p.Id) && f.Sensing?.FirstOrDefault(s => s.VehicleId == v.Id)?.Returns.Any(r => r.Kind == "mark" && Math.Abs(r.RangeM - slant) < 3 + 0.05 * slant && Fits(v, r, p.X, p.Y)) == true) seen[p.Id] = f.T;
                    }
                if (f.T < next) continue;
                next = f.T + LookS;
                looks.Add((f.T, new(Math.Round(basin.RiseM, 1), Math.Round(basin.SoilWater * 20) / 20, basin.RainMmPerHour > 2 ? 4 : 0, string.Join(' ', basin.BridgesDown), string.Join(' ', basin.Slides)), basin.People.ToDictionary(p => p.Id, p => (p.X, p.Y)),
                    f.Vehicles.Where(v => carriers.Contains(v.Id)).ToDictionary(v => v.Id, v => (v.Position.X, v.Position.Y))));
            }
        // Somebody nobody told of could be fetched from the moment they were in need.
        var open = new TrueWays(scenario, looks, end).Departures(judged.People.Where(p => !p.Served).ToDictionary(p => p.PersonId, p => p.CalledS ?? p.AppearsAtS));
        string World(string who) => open[who] is { Count: > 0 } ways ? string.Join(' ', ways.Select(w => FormattableString.Invariant($"{w.Key}:{w.Value[0]:F0}-{w.Value[^1]:F0}"))) : "closed";
        string run = root.GetProperty("RunId").GetString()!, group = judged.ReliefMode switch { "Independent" => "A", "Sharing" => "B", "Support" => "C", _ => "D" };
        return [.. judged.People.Select(p =>
        {
            string? call = scenario.Calls.FirstOrDefault(c => c.SiteId == p.PersonId)?.Id;
            // Its own case, and every other one that the station opened at the same place.
            var ids = new HashSet<string>(((string?[])[call, p.Case]).OfType<string>());
            var search = cases.Where(c => c.Kind == "search" && ids.Any(i => c.Id.EndsWith("-" + i, StringComparison.Ordinal))).ToArray();
            var bring = cases.Where(c => c.Kind == "deliver" && ids.Any(i => c.Id.EndsWith("-" + i, StringComparison.Ordinal))).ToArray();
            var sweep = cases.Where(c => c.Kind == "sweep" && c.Id.EndsWith("-" + p.Zone, StringComparison.Ordinal)).ToArray();
            double? First(Case[] of, params string[] states) => of.SelectMany(c => c.Steps).Where(s => states.Contains(s.State)).Select(s => (double?)s.AtS).Min();
            // Whoever drifts may pass the place of another case, so the own call goes first.
            string status = (last.FirstOrDefault(c => c.Id == call) ?? last.FirstOrDefault(c => c.Id == p.Case))?.Status ?? "none";
            string world = p.Served ? "" : World(p.PersonId);
            double? assigned = First(bring, "Assigned", "EnRoute", "Assisting");
            var (cause, proof) = p.Served ? ("", "") : Judge(p, status, search, bring, sweep, seen.TryGetValue(p.PersonId, out double sight) ? sight : null, near[p.PersonId].M, world);
            return new PersonCause(run, group, judged.Variant, judged.Seed, p.PersonId, p.Zone, p.Served, cause, proof, status, p.Served ? "supplied" : p.ServedS is not null ? "kit without a sight" : "no kit", world,
                p.CalledS, First(search, "Assisting") ?? First(sweep, "Assisting"), seen.TryGetValue(p.PersonId, out double t) ? t : null, p.LocatedS, assigned, arrived.TryGetValue(p.PersonId, out double a) ? a : null, p.ServedS,
                Math.Round(near[p.PersonId].M, 1), near[p.PersonId].By, Count(bring.Length > 0 ? bring : search.Length > 0 ? search : sweep));
        })];
    }

    private static bool Fits(FleetVehicleFrameV1 v, FleetReturnV1 r, double x, double y)
    {
        double to = Math.Atan2(y - v.Position.Y, x - v.Position.X) * 180 / Math.PI - v.YawDeg - r.BearingDeg, off = Math.Abs(Math.IEEERemainder(to, 360));
        return Math.Sqrt(Math.Pow(x - v.Position.X, 2) + Math.Pow(y - v.Position.Y, 2)) < 8 || off < 12;
    }

    /// <summary>Reasons with which vehicles said no, by vehicle, most frequent first. Numbers in a reason are left out.</summary>
    private static string Count(Case[] of) => string.Join(' ', of.SelectMany(c => c.Steps).Where(s => s.State == "Evaluating" && s.By is not ("" or "GROUND") && s.Reason.Length > 0)
        .GroupBy(s => $"{s.By}:{Plain(s.Reason)}").OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}x{g.Count()}"));

    private static string Plain(string reason)
    {
        string r = reason.Replace("HELPER_GAVE_UP ", "", StringComparison.Ordinal);
        return r.StartsWith("ENERGY", StringComparison.Ordinal) ? "ENERGY" : r.StartsWith("LEFT_FOR", StringComparison.Ordinal) ? "LEFT_FOR_OTHER" : r;
    }

    /// <summary>The cause that belongs to a reason of a vehicle or of the station.</summary>
    internal static string Of(string reason) => Plain(reason) switch
    {
        "NO_WAY" => NoWay, "TOO_LATE" => Late, "OPERATION_ENDS" or "RECALLED" => Late, "ENERGY" or "ENERGY_RETURN" or "BATTERY_FAILING" => Energy, "BUSY" or "LEFT_FOR_OTHER" or "NOBODY_CAN" or "NO_OFFER" => NotAssigned,
        "LEASE_ENDED" or "HELPER_SILENT" => OwnerLost, "NO_CONTACT" => Radio, "HAND_OVER_FAILED" => NotDelivered, "NOT_FOUND" or "NOBODY_THERE" => Position, _ => Refused
    };

    private static (string Cause, string Proof) Judge(PersonResult p, string status, Case[] search, Case[] bring, Case[] sweep, double? seenS, double nearestM, string world)
    {
        if (p.ServedS is not null) return (Rejected, "a kit was handed over, but the carrier never had this person before its own camera");
        if (status == "Served") return (Rejected, "the station calls the case served; no carrier stood by this person");
        if (status == "NothingThere") return (Misclassified, "the call was closed as false");
        if (p.LocatedS is null)
        {
            var of = search.Length > 0 ? search : sweep;
            // A single return is not a person yet. Only a search that came to its end and said "nothing" was wrong; one that was broken off had no time for a second look.
            if (seenS is { } s && of.Any(c => c.Steps.Any(q => q.State == "Completed" && q.AtS > s))) return p.LocalizationErrorM is > 25 ? (Position, $"seen at {s:F0} s, placed {p.LocalizationErrorM:F0} m off") : (Misclassified, $"in the picture at {s:F0} s, and the search ended with nothing");
            if (seenS is { } once) return (NeverDetected, $"in the picture at {once:F0} s, but the search was broken off before a second look: {Ends(of)}{(Mostly(of) is { } later ? $", then {later}" : "")}");
            string what = search.Length > 0 ? "search" : "sweep";
            if (of.Length == 0) return (NotAssigned, "no call and no sweep for this place");
            var worked = of.SelectMany(c => c.Steps).Where(q => q.State == "Assisting").ToArray();
            string ends = Ends(of);
            if (worked.Length == 0) return Mostly(of) is { } no ? (Of(no), $"{what} never begun, mostly {no}") : (NotAssigned, $"{what} never begun");
            return (NeverDetected, $"{what} begun at {worked[0].AtS:F0} s{(ends.Length > 0 ? ", ended " + ends : "")}{(Mostly(of) is { } then ? $", then {then}" : "")}");
        }
        if (bring.Length == 0) return (NotAssigned, "located, and no delivery was opened");
        bool begun = bring.SelectMany(c => c.Steps).Any(q => q.State is "Assigned" or "EnRoute" or "Assisting");
        var failed = bring.SelectMany(c => c.Steps).Where(q => q.State is "Failed" or "Cancelled" or "Reassigned" && q.By is not ("" or "GROUND") && q.Reason.Length > 0).ToArray();
        // Of those who could really have come there. That a boat finds no way over land says nothing.
        string? refused = Mostly(bring, world) ?? Mostly(bring);
        if (begun && failed.Length > 0 && failed[^1] is { } last && Plain(last.Reason).Contains("RECALL", StringComparison.Ordinal)) return (Late, $"{last.By} was on its way when the operation ended at {last.AtS:F0} s");
        if (nearestM <= HandOverM && begun) return (NotDelivered, $"a carrier was {nearestM:F1} m away; {Ends(bring)}");
        if (begun && failed.Length > 0 && Plain(failed[^1].Reason) is var why && why != "LEFT_FOR_OTHER" && (refused is null || Of(why) != Late))
            return (Of(why), $"{failed[^1].By} gave up at {failed[^1].AtS:F0} s: {why}{(refused is null ? "" : $"; afterwards {refused}")}");
        if (refused is not null) return (Of(refused), $"located at {p.LocatedS:F0} s, {(begun ? "given up, then refused" : "never accepted")}, mostly {refused}");
        return (Late, $"located at {p.LocatedS:F0} s, still under way at the end");
    }

    private static string Ends(Case[] of) => string.Join(' ', of.SelectMany(c => c.Steps).Where(q => q.State is "Failed" or "Completed" or "Cancelled" && q.By is not ("" or "GROUND")).GroupBy(q => Plain(q.Reason)).Select(g => g.Count() == 1 ? g.Key : $"{g.Key}x{g.Count()}"));

    /// <summary>The reason that stands most often for a no, of vehicles that could do such work at all.</summary>
    private static string? Mostly(Case[] of, string? could = null) => of.SelectMany(c => c.Steps).Where(s => s.State == "Evaluating" && s.By is not ("" or "GROUND") && (could is null || could.Contains(s.By + ":", StringComparison.Ordinal)) && s.Reason.Length > 0 && !s.Reason.StartsWith("CANNOT_", StringComparison.Ordinal) && s.Reason != "NOT_NEEDED")
        .GroupBy(s => Plain(s.Reason)).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

    /// <summary>
    /// Whether somebody could really be reached. The search runs forward in time on the real ground: a cell counts only when it is dry, or deep enough, at the very
    /// second in which the vehicle would be there, a bridge only while it stands, a slide from the second in which it came down, and somebody who drifts is met where
    /// they are then. No margins of a planner: only what the referee calls dry and afloat, and the grip of the tyres.
    /// </summary>
    private sealed class TrueWays(FleetScenario s, IReadOnlyList<(double T, Ground Now, Dictionary<string, (double X, double Y)> People, Dictionary<string, (double X, double Y)> Carriers)> looks, double end)
    {
        private const double CellM = 3;
        private static readonly (int X, int Y, double M)[] Moves = [.. from x in Enumerable.Range(-1, 3) from y in Enumerable.Range(-1, 3) where x != 0 || y != 0 select (x, y, CellM * Math.Sqrt(x * x + y * y))];
        private readonly int _n = (int)Math.Ceiling(2 * s.AreaHalfM / CellM);

        private (T At, T Next, double Share) Around<T>(double t, Func<int, T> of)
        {
            int k = 0;
            while (k + 1 < looks.Count && looks[k + 1].T <= t) k++;
            int l = Math.Min(k + 1, looks.Count - 1);
            return (of(k), of(l), l == k ? 0 : Math.Clamp((t - looks[k].T) / (looks[l].T - looks[k].T), 0, 1));
        }

        /// <summary>For each person the departures, seconds after the start, from which a carrier would have come within reach before the end.</summary>
        public Dictionary<string, Dictionary<string, List<double>>> Departures(IReadOnlyDictionary<string, double> since)
        {
            var found = since.Keys.ToDictionary(k => k, _ => new Dictionary<string, List<double>>());
            if (since.Count == 0 || looks.Count == 0) return found;
            double first = since.Values.Min();
            foreach (var v in s.Vehicles.Where(v => s.Supplies.Any(k => k.VehicleId == v.Id)))
            {
                bool wheels = s.GroundZ(v.X, v.Y) > 0.3;
                var (z, slow, until) = Lay(wheels);
                for (int k = 0; k < looks.Count; k += 2)
                {
                    if (looks[k].T < first - LookS || !looks[k].Carriers.TryGetValue(v.Id, out var at)) continue;
                    foreach (string who in Reached(looks[k].T, at, wheels, z, slow, until, since)) (found[who].TryGetValue(v.Id, out var list) ? list : found[who][v.Id] = []).Add(looks[k].T);
                }
            }
            return found;
        }

        private double Middle(int i) => -s.AreaHalfM + (i + 0.5) * CellM;

        /// <summary>Height, seconds per meter, and the time until which a cell can be used.</summary>
        private (float[] Z, float[] Slow, float[] Until) Lay(bool wheels)
        {
            var (z, slow, until) = (new float[_n * _n], new float[_n * _n], new float[_n * _n]);
            Array.Fill(until, float.PositiveInfinity);
            var soil = looks[looks.Count / 2].Now;
            var land = s.Land;
            double Gone(Func<Ground, bool> gone) => looks.Where(l => gone(l.Now)).Select(l => l.T - LookS / 2).DefaultIfEmpty(double.PositiveInfinity).First();
            Parallel.For(0, _n, new() { MaxDegreeOfParallelism = 4 }, j =>
            {
                for (int i = 0; i < _n; i++)
                {
                    double x = Middle(i), y = Middle(j);
                    int c = j * _n + i;
                    if (!wheels)
                    {
                        double top = double.NegativeInfinity;
                        for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) top = Math.Max(top, s.GroundZ(x + 1.3 * a, y + 1.3 * b));
                        (z[c], slow[c]) = ((float)top, 1 / 1.8f);
                        continue;
                    }
                    var cover = land!.CoverAt(x, y);
                    var (grip, rolling) = BasinWeather.Tyre(cover, soil.Soil, soil.Rain);
                    double slope = land.Slope(x, y);
                    z[c] = (float)s.GroundZ(x, y);
                    slow[c] = grip - rolling < slope ? float.PositiveInfinity : (float)LandTravel.SecondsPerMeter((byte)cover, Math.Min(LandTravel.MaxSlope, slope));
                }
            });
            if (wheels)
                foreach (var b in land!.Bridges)
                {
                    float falls = (float)Gone(g => g.Down.Split(' ').Contains(b.Id));
                    double l = b.HalfLengthM + 6;
                    Round(b.X, b.Y, l + 3, (c, x, y) => { if (b.Deck(x, y, 1) is { } deck) (z[c], slow[c], until[c]) = ((float)deck, 1 / 2.2f, falls); });
                }
            foreach (var o in s.Solids.Where(o => wheels ? o.TopZ > s.GroundZ(o.X, o.Y) + 0.2 : o.TopZ > -0.6))
            {
                double r = o.RadiusM + (wheels ? 0.6 : 1.3);
                float comes = o.AppearsWith is null ? float.NegativeInfinity : (float)Gone(g => g.Slides.Split(' ').Contains(o.AppearsWith));
                Round(o.X, o.Y, r, (c, x, y) => { if (Math.Pow(x - o.X, 2) + Math.Pow(y - o.Y, 2) <= r * r) until[c] = Math.Min(until[c], comes); });
            }
            return (z, slow, until);
        }

        private void Round(double x, double y, double r, Action<int, double, double> each)
        {
            for (int j = Math.Max(0, Index(y - r)); j <= Math.Min(_n - 1, Index(y + r)); j++) for (int i = Math.Max(0, Index(x - r)); i <= Math.Min(_n - 1, Index(x + r)); i++) each(j * _n + i, Middle(i), Middle(j));
        }

        private int Index(double v) => (int)Math.Floor((v + s.AreaHalfM) / CellM);

        private HashSet<string> Reached(double start, (double X, double Y) at, bool wheels, float[] z, float[] slow, float[] until, IReadOnlyDictionary<string, double> since)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var time = new float[z.Length];
            Array.Fill(time, float.PositiveInfinity);
            var open = new PriorityQueue<int, float>();
            // The state of river and people in steps of ten seconds.
            int steps = Math.Max(1, (int)((end - start) / 10) + 1);
            var rise = Enumerable.Range(0, steps).Select(k => Around(start + 10 * k, i => looks[i].Now.RiseM) is var q ? (float)(q.At + (q.Next - q.At) * q.Share) : 0).ToArray();
            string[] who = [.. since.Keys];
            var place = who.Select(w => Enumerable.Range(0, steps).Select(k => Around(start + 10 * k, i => looks[i].People.TryGetValue(w, out var p) ? p : (X: double.NaN, Y: double.NaN)) is var q ? (X: q.At.X + (q.Next.X - q.At.X) * q.Share, Y: q.At.Y + (q.Next.Y - q.At.Y) * q.Share) : default).ToArray()).ToArray();
            bool Usable(int c, float t)
            {
                float water = rise[Math.Clamp((int)((t - start) / 10), 0, steps - 1)];
                return float.IsFinite(slow[c]) && t < until[c] && (wheels ? z[c] - water >= DryM : z[c] - water + 0.45 + KeelM < 0);
            }
            // The vehicle may stand on a cell that is half slope: whatever is usable around it is where it begins.
            Round(at.X, at.Y, 9, (c, _, _) => { if (Usable(c, (float)start)) { time[c] = (float)start; open.Enqueue(c, (float)start); } });
            while (open.TryDequeue(out int c, out float t) && reached.Count < who.Length)
            {
                if (t > time[c] || t > end) continue;
                int cx = c % _n, cy = c / _n, k = Math.Clamp((int)((t - start) / 10), 0, steps - 1);
                for (int w = 0; w < who.Length; w++)
                    if (t >= since[who[w]] && Math.Pow(place[w][k].X - Middle(cx), 2) + Math.Pow(place[w][k].Y - Middle(cy), 2) < Math.Pow(HandOverM - 1, 2)) reached.Add(who[w]);
                foreach (var (dx, dy, m) in Moves)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || y < 0 || x >= _n || y >= _n) continue;
                    int to = y * _n + x;
                    // Not between two closed corners: a body has a width.
                    if (dx != 0 && dy != 0 && !(Usable(cy * _n + x, t) && Usable(y * _n + cx, t))) continue;
                    float then = t + (float)(m * 0.5 * (slow[c] + slow[to]));
                    if (then < time[to] && Usable(to, then)) { time[to] = then; open.Enqueue(to, then); }
                }
            }
            return reached;
        }
    }

    private static string Cell(object? v) => v switch
    {
        null => "", double d => double.IsFinite(d) ? d.ToString("0.#", CultureInfo.InvariantCulture) : "", bool b => b ? "1" : "0", string s when s.Contains(',') || s.Contains('"') => $"\"{s.Replace("\"", "\"\"")}\"", _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
    };

    /// <summary>Goes through all records below a folder and writes causes.csv there.</summary>
    public static int Write(string folder, TextWriter log)
    {
        string[] runs = [.. Directory.EnumerateFiles(folder, "evaluation.json", SearchOption.AllDirectories).Select(f => Path.GetDirectoryName(f)!).Where(d => File.Exists(Path.Combine(d, "scenario.json"))).Order(StringComparer.Ordinal)];
        var rows = new PersonCause[runs.Length][];
        Parallel.For(0, runs.Length, new() { MaxDegreeOfParallelism = 4 }, i => rows[i] = [.. Explain(runs[i])]);
        var fields = typeof(PersonCause).GetProperties();
        var all = rows.SelectMany(r => r).ToArray();
        File.WriteAllText(Path.Combine(folder, "causes.csv"), string.Join(',', fields.Select(f => f.Name)) + "\n" + string.Concat(all.Select(r => string.Join(',', fields.Select(f => Cell(f.GetValue(r)))) + "\n")), new UTF8Encoding(false));
        foreach (var p in all.Where(p => !p.Served)) log.WriteLine($"{p.RunId} {p.PersonId}: {p.Cause}. {p.Proof}. World: {p.WorldWay}");
        foreach (var g in all.Where(p => !p.Served).GroupBy(p => p.Cause).OrderByDescending(g => g.Count())) log.WriteLine($"{g.Count(),4} {g.Key}");
        return runs.Length == 0 ? 1 : 0;
    }
}
