using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>The campaigns of the rescue in the basin: whole operations in groups that share seeds, and landings of the aircraft on the boat.</summary>
public static partial class ConfluenceCampaigns
{
    /// <summary>Group letters of the experiment plan: what the vehicles may do for each other.</summary>
    public static readonly (string Group, string Relief)[] Groups = [("A", "Independent"), ("B", "Sharing"), ("C", "Support"), ("D", "Energy")];

    /// <summary>The same basin, people, calls, events and noise for each group; only what the vehicles may do for each other differs.</summary>
    public static CampaignRun[] Operations(IEnumerable<int> seeds, string[]? variants, string[]? groups) =>
    [
        .. from seed in seeds from variant in variants ?? ConfluenceScenario.Variants from g in Groups
           where groups is null || groups.Contains(g.Group)
           select new CampaignRun($"{g.Group}-{variant}-s{seed}", seed, "Disabled", "Fixed", []) { Options = ["--variant", variant, "--relief", g.Relief] }
    ];

    private const string Aircraft = ConfluenceScenario.Demirag, Boat = ConfluenceScenario.Mavera, Diver = ConfluenceScenario.Derun, Rover = ConfluenceScenario.Arazi;

    /// <summary>Group E: everything the vehicles can do for each other, and five to seven faults more than the events of the variant. The seed draws them, so they are known before the flight.</summary>
    public static CampaignRun[] Mixed(IEnumerable<int> seeds, string[]? variants) =>
    [
        .. from seed in seeds from variant in variants ?? ConfluenceScenario.Variants
           select new CampaignRun($"E-{variant}-s{seed}", seed, "Disabled", "Fixed", Faults(seed, variant)) { Options = ["--variant", variant, "--relief", "Energy"] }
    ];

    private static FleetEvent[] Faults(int seed, string variant)
    {
        var dice = new Random(7919 * seed + Array.IndexOf(ConfluenceScenario.Variants, variant));
        double In(double a, double b) => Math.Round(a + (b - a) * dice.NextDouble(), 1);
        FleetEvent[] pool =
        [
            new("e-uydu-mavera", "GnssLost", "time", In(400, 2200), In(60, 150), Boat), new("e-uydu-demirag", "GnssDegraded", "time", In(400, 2200), In(90, 240), Aircraft, In(2, 4)),
            new("e-uydu-arazi", "GnssLost", "time", In(400, 2200), In(60, 150), Rover), new("e-kamera-demirag", "SensorLost", "time", In(400, 2200), In(120, 360), Aircraft + "/aerial-camera"),
            new("e-lidar-mavera", "SensorLost", "time", In(400, 2200), In(120, 360), Boat + "/lidar"), new("e-gec-arazi", "DelayedSensor", "time", In(400, 2200), In(120, 300), Rover, In(0.6, 1.4)),
            new("e-itici-mavera", "ActuatorWeak", "time", In(400, 2200), In(200, 900), Boat, dice.Next(2), In(0.45, 0.75)), new("e-telsiz", "RfOutage", "time", In(400, 2200), In(90, 240), null, In(0.8, 0.97)),
            new("e-batarya-arazi", "EnergyDrop", "time", In(400, 2200), 120, Rover, In(40, 120)), new("e-batarya-demirag", "EnergyDrop", "time", In(400, 2200), 120, Aircraft, In(10, 25))
        ];
        dice.Shuffle(pool);
        return [.. pool.Take(5 + dice.Next(3)).OrderBy(e => e.DelayS)];
    }

    /// <summary>Whole operations in which one sensor fails or tells late. The first of them begins while the search is at its busiest.</summary>
    public static CampaignRun[] Sensors(IEnumerable<int> seeds)
    {
        (string Name, FleetEvent Event)[] cases =
        [
            ("aerial-camera-lost", new("s", "SensorLost", "time", 500, 600, Aircraft + "/aerial-camera")), ("aircraft-satellites-poor", new("s", "GnssDegraded", "time", 400, 900, Aircraft, 3.5)),
            ("aircraft-late", new("s", "DelayedSensor", "time", 500, 600, Aircraft, 1)), ("boat-satellites-lost", new("s", "GnssLost", "time", 600, 180, Boat)),
            ("boat-lidar-lost", new("s", "SensorLost", "time", 500, 900, Boat + "/lidar")), ("boat-camera-lost", new("s", "SensorLost", "time", 500, 900, Boat + "/surface-camera")),
            ("rover-lidar-lost", new("s", "SensorLost", "time", 300, 600, Rover + "/lidar")), ("rover-satellites-lost", new("s", "GnssLost", "time", 400, 240, Rover)),
            ("diver-sonar-lost", new("s", "SensorLost", "time", 60, 600, Diver + "/sonar"))
        ];
        return Single("S", cases, seeds);
    }

    /// <summary>Whole operations in which one battery holds less than everybody planned with.</summary>
    public static CampaignRun[] Scarce(IEnumerable<int> seeds) => Single("L",
    [
        ("aircraft-loses-30wh", new("e", "EnergyDrop", "time", 600, 300, Aircraft, 30)), ("aircraft-loses-60wh", new("e", "EnergyDrop", "time", 600, 600, Aircraft, 60)),
        ("rover-loses-150wh", new("e", "EnergyDrop", "time", 600, 600, Rover, 150)), ("rover-loses-300wh", new("e", "EnergyDrop", "time", 600, 600, Rover, 300)),
        ("boat-loses-1200wh", new("e", "EnergyDrop", "time", 600, 600, Boat, 1200)), ("diver-loses-90wh", new("e", "EnergyDrop", "time", 200, 600, Diver, 90))
    ], seeds);

    private static CampaignRun[] Single(string letter, (string Name, FleetEvent Event)[] cases, IEnumerable<int> seeds) =>
        [.. from c in cases from seed in seeds select new CampaignRun($"{letter}-{c.Name}-s{seed}", seed, "Disabled", "Fixed", [c.Event]) { Options = ["--variant", "normal", "--relief", "Energy"] }];

    public static CampaignRun[] Decks(IEnumerable<int> seeds, string[]? conditions) =>
    [
        .. from c in DeckTrialScenario.Conditions where conditions is null || conditions.Contains(c.Name) from seed in seeds
           select new CampaignRun($"{c.Name}-s{seed}", seed, "Disabled", "Fixed", []) { Options = ["--deck-trial", c.Name, "--relief", "Energy"], Deck = c.Name }
    ];

    /// <summary>Trials of the chains that carry a word on, with the vehicles helping each other (C) and only sharing what they know (B).</summary>
    public static CampaignRun[] Relays(IEnumerable<int> seeds, string[]? conditions, string[]? groups) =>
    [
        .. from c in RelayTrialScenario.Conditions where conditions is null || conditions.Contains(c.Name)
           from g in Groups where (groups ?? c.Groups).Contains(g.Group) from seed in seeds
           select new CampaignRun($"{g.Group}-{c.Name}-s{seed}", seed, "Disabled", "Fixed", []) { Options = ["--relay-trial", c.Name, "--relief", g.Relief], Relay = c.Name }
    ];

    /// <summary>The records are judged. What was read is packed, so that hundreds of them fit on a disk; nothing of it is left out.</summary>
    public static void Pack(string folder)
    {
        foreach (string name in (string[])["frames.jsonl", "messages.jsonl"])
        {
            string from = Path.Combine(folder, name), to = from + ".gz";
            if (!File.Exists(from)) continue;
            using (var source = File.OpenRead(from))
            using (var target = new GZipStream(File.Create(to), CompressionLevel.Optimal)) source.CopyTo(target);
            File.Delete(from);
        }
    }

    private static string N(double? v, string format = "0.##") => v is { } x && double.IsFinite(x) ? x.ToString(format, CultureInfo.InvariantCulture) : "";

    public static string OperationTable(CampaignRun[] runs, string output)
    {
        const string head = "Run,Group,Variant,Seed,Result,FailedCriteria,Persons,Served,Located,FalseCalls,FalseCallsClosed,FalseCompletion,Collisions,Groundings,NearMisses,MeanResponseS,SimS,WallS,LeastAboveReserveWh,DemiragM,MaveraM,DerunM,AraziM,UsedWh,DeckContacts,DeckClamps,DeckGivenWh,DeckTakenWh,StationWh,SupportCalls,SupportsDone,Reassignments,Refusals,DoubleOwners,Delivered,LossShare,RfP50Ms,RfP95Ms,StepP95Ms,Commit";
        return head + "\n" + string.Join('\n', runs.Select(r =>
        {
            string folder = Path.Combine(output, r.Id), group = r.Id[..1];
            if (!File.Exists(Path.Combine(folder, "summary.json"))) return $"{r.Id},{group},,{r.Seed},NOT_FLOWN";
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json")));
            var s = doc.RootElement;
            if (!s.TryGetProperty("Relieved", out var e) || e.ValueKind != JsonValueKind.Object) return $"{r.Id},{group},,{r.Seed},NOT_JUDGED {s.GetProperty("TerminalStatus").GetString()}";
            var (fleet, talk) = (s.GetProperty("Fleet"), s.GetProperty("Communication"));
            var vehicles = e.GetProperty("Vehicles").EnumerateArray().ToDictionary(v => v.GetProperty("VehicleId").GetString()!);
            var decks = s.TryGetProperty("Decks", out var ds) && ds.ValueKind == JsonValueKind.Array ? ds.EnumerateArray().ToArray() : [];
            var deckEvents = decks.SelectMany(d => d.GetProperty("Events").EnumerateArray()).Select(q => q.GetProperty("Kind").GetString()).ToArray();
            var supports = s.TryGetProperty("Supports", out var su) && su.ValueKind == JsonValueKind.Array ? su.EnumerateArray().ToArray() : [];
            double Sum(JsonElement[] list, string name) => list.Sum(d => d.GetProperty(name).GetDouble());
            var pads = s.TryGetProperty("Chargers", out var ch) && ch.ValueKind == JsonValueKind.Array ? ch.EnumerateArray().ToArray() : [];
            double? Late(string p) => talk.GetProperty("LatencyMs").TryGetProperty("rf", out var l) ? l.GetProperty(p).GetDouble() : null;
            return string.Join(',', r.Id, group, e.GetProperty("Variant").GetString(), r.Seed, e.GetProperty("Result").GetString(), string.Join(' ', e.GetProperty("FailedCriteria").EnumerateArray().Select(q => q.GetString())),
                e.GetProperty("Persons").GetInt32(), e.GetProperty("Served").GetInt32(), e.GetProperty("People").EnumerateArray().Count(p => p.GetProperty("LocatedS").ValueKind == JsonValueKind.Number), e.GetProperty("FalseCalls").GetInt32(), e.GetProperty("FalseCallsClosed").GetInt32(),
                e.GetProperty("FalseCompletion").GetBoolean() ? 1 : 0, e.GetProperty("Collisions").GetInt32(), e.GetProperty("Groundings").GetInt32(), e.GetProperty("NearMisses").GetInt32(),
                e.GetProperty("MeanResponseS") is { ValueKind: JsonValueKind.Number } m ? N(m.GetDouble(), "0.#") : "", N(e.GetProperty("SimSeconds").GetDouble(), "0"), N(s.GetProperty("WallSeconds").GetDouble(), "0"),
                N(vehicles.Values.Min(v => v.GetProperty("LeastAboveReserveWh").GetDouble())), string.Join(',', ((string[])[ConfluenceScenario.Demirag, ConfluenceScenario.Mavera, ConfluenceScenario.Derun, ConfluenceScenario.Arazi]).Select(id => vehicles.TryGetValue(id, out var v) ? N(v.GetProperty("DistanceM").GetDouble(), "0") : "")),
                N(vehicles.Values.Sum(v => v.GetProperty("UsedWh").GetDouble()), "0.#"), deckEvents.Count(k => k == "Contact"), deckEvents.Count(k => k == "Clamped"), N(Sum(decks, "FromWh")), N(Sum(decks, "ToWh")), N(Sum(pads, "ToWh")),
                supports.Length, supports.Count(c => c.GetProperty("State").GetString() == "Completed"), fleet.GetProperty("Reassignments").GetInt32(), fleet.GetProperty("Refusals").GetInt32(), fleet.GetProperty("DuplicateOwnershipCount").GetInt32(),
                talk.GetProperty("Delivered").GetInt64(), N(talk.GetProperty("LossShare").GetDouble(), "0.####"), N(Late("P50")), N(Late("P95")), N(s.GetProperty("Performance").GetProperty("StepWallP95Ms").GetDouble()), s.GetProperty("GitCommit").GetString());
        })) + "\n";
    }

    [GeneratedRegex(@"^dock (\w+)(?: ([A-Z][A-Za-z0-9_]*))?")]
    private static partial Regex DockStep();

    /// <summary>
    /// One line for each meeting of the two. The contact comes from the bodies in the world, the states from the aircraft. A meeting is right when it does what its
    /// condition asks for and nothing broke; the first line of the class says whether energy went over.
    /// </summary>
    public static string DeckTable(CampaignRun[] runs, string output)
    {
        const string head = "Run,Condition,Seed,Expects,Meeting,AskedAtS,Class,LastState,Reason,Attempts,ContactAtS,OffM,EdgeM,DownMps,SideMps,DeckTiltDeg,TurnedDeg,ClampedAfterS,ChargedS,TakenWh,GivenWh,HeatWh,Releases,Resumed,Collisions,NearMisses,HardLandings,Groundings,AircraftLeastAboveReserveWh,BoatLeastAboveReserveWh,Commit";
        var lines = new List<string> { head };
        foreach (var r in runs)
        {
            string folder = Path.Combine(output, r.Id);
            var condition = DeckTrialScenario.Conditions.First(c => c.Name == r.Deck);
            if (!File.Exists(Path.Combine(folder, "summary.json"))) { lines.Add($"{r.Id},{r.Deck},{r.Seed},{condition.Expects},,,NOT_FLOWN"); continue; }
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json")));
            var s = doc.RootElement;
            var least = LeastAboveReserve(folder);
            var contacts = s.GetProperty("Contacts").EnumerateArray().Select(c => (At: c.GetProperty("AtS").GetDouble(), Kind: c.GetProperty("Kind").GetString())).ToArray();
            var deck = s.GetProperty("Decks").EnumerateArray().First();
            var events = deck.GetProperty("Events").EnumerateArray().Select(e => (At: e.GetProperty("AtS").GetDouble(), Kind: e.GetProperty("Kind").GetString()!, E: e.Clone())).ToArray();
            double given = deck.GetProperty("FromWh").GetDouble(), taken = deck.GetProperty("ToWh").GetDouble(), heat = deck.GetProperty("HeatWh").GetDouble();
            var steps = new List<(double At, string State, string Reason, string Text)>();
            foreach (string line in File.ReadLines(Path.Combine(folder, "events.jsonl")))
            {
                if (!line.Contains("dock ", StringComparison.Ordinal)) continue;
                using var e = JsonDocument.Parse(line);
                string text = e.RootElement.GetProperty("Text").GetString()!;
                if (DockStep().Match(text) is { Success: true } m) steps.Add((e.RootElement.GetProperty("T").GetDouble(), m.Groups[1].Value, m.Groups[2].Value, text));
            }
            var begins = Enumerable.Range(0, steps.Count).Where(i => steps[i].State == "SupportRequested").ToArray();
            string tail = string.Join(',', contacts.Count(c => c.Kind == "Collision"), contacts.Count(c => c.Kind == "NearMiss"), contacts.Count(c => c.Kind == "HardLanding"), contacts.Count(c => c.Kind == "Grounding"),
                N(least.GetValueOrDefault(ConfluenceScenario.Demirag, double.NaN)), N(least.GetValueOrDefault(ConfluenceScenario.Mavera, double.NaN)), s.GetProperty("GitCommit").GetString());
            if (begins.Length == 0) lines.Add($"{r.Id},{r.Deck},{r.Seed},{condition.Expects},0,,NeverAsked,,,0,,,,,,,,,,,{N(given)},{N(heat)},0,0,{tail}");
            for (int k = 0; k < begins.Length; k++)
            {
                int to = k + 1 < begins.Length ? begins[k + 1] : steps.Count;
                var mine = steps[begins[k]..to];
                double from = mine[0].At, end = k + 1 < begins.Length ? steps[begins[k + 1]].At : double.PositiveInfinity;
                var on = events.Where(e => e.At >= from && e.At < end).ToArray();
                var touch = on.FirstOrDefault(e => e.Kind == "Contact");
                double P(string name) => touch.E.ValueKind == JsonValueKind.Object ? touch.E.GetProperty(name).GetDouble() : double.NaN;
                double clamp = on.FirstOrDefault(e => e.Kind == "Clamped") is { Kind: not null } q ? q.At - touch.At : double.NaN, charged = 0, since = double.NaN;
                foreach (var e in on)
                {
                    if (e.Kind == "ChargeBegin") since = e.At;
                    else if (e.Kind == "ChargeEnd" && double.IsFinite(since)) (charged, since) = (charged + e.At - since, double.NaN);
                }
                double? gained = null;
                foreach (var step in mine)
                    if (Regex.Match(step.Text, @"gainedWh=(-?[\d.]+)") is { Success: true } g) gained = double.Parse(g.Groups[1].Value, CultureInfo.InvariantCulture);
                bool resumed = mine.Any(q => q.State == "MissionResumed"), current = mine.Any(q => q.State == "Charging");
                var last = mine[^1];
                string why = mine.LastOrDefault(q => q.Reason.Length > 0 && q.State is "Rejected" or "Aborted" or "PositionLost" or "DeckUnstable" or "CommunicationLost" or "ContactFailed" or "EnergyInsufficient" or "ChargingInterrupted" or "EmergencyRecovery").Reason ?? "";
                string kind = last.State == "Rejected" ? "Refused" : resumed && current ? "Charged" : resumed ? "LandedOnly" : touch.Kind is not null ? "LeftOnDeck" : "BrokenOff";
                lines.Add(string.Join(',', r.Id, r.Deck, r.Seed, condition.Expects, k + 1, N(from, "0.#"), kind, last.State, why, mine.Count(q => q.State is "Descending"), N(touch.Kind is null ? null : touch.At, "0.#"), N(P("OffM"), "0.###"), N(P("EdgeM"), "0.##"), N(P("DownMps")), N(P("SideMps"), "0.###"),
                    N(P("TiltDeg")), N(P("HeadingDeg"), "0"), N(clamp), N(charged, "0"), N(gained), k == 0 ? N(given) : "", k == 0 ? N(heat) : "", on.Count(e => e.Kind == "Released"), resumed ? 1 : 0, tail));
            }
        }
        return string.Join('\n', lines) + "\n";
    }

    private static Dictionary<string, double> LeastAboveReserve(string folder)
    {
        var least = new Dictionary<string, double>();
        string path = Path.Combine(folder, "frames.jsonl");
        using Stream stream = File.Exists(path) ? File.OpenRead(path) : new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            using var f = JsonDocument.Parse(line);
            foreach (var v in f.RootElement.GetProperty("Vehicles").EnumerateArray())
                if (v.TryGetProperty("Detail", out var d) && d.ValueKind == JsonValueKind.Object && d.GetProperty("Energy") is var e && v.GetProperty("Id").GetString() is { } id)
                    least[id] = Math.Min(least.GetValueOrDefault(id, double.PositiveInfinity), e.GetProperty("RemainingWh").GetDouble() - e.GetProperty("ReserveWh").GetDouble());
        }
        return least;
    }
}
