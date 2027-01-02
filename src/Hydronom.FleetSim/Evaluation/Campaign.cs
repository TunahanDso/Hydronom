using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>One mission of a campaign.</summary>
/// <param name="Until">Ends the run early. It is then no mission, only the part that the question needs.</param>
public sealed record CampaignRun(string Id, int Seed, string Twin, string Learning, FleetEvent[] Events, double? Until = null, FleetDriveQuestion? Drive = null, string? Models = null, bool Lands = false)
{
    /// <summary>More options for the simulator, for example the variant of the basin.</summary>
    public string[] Options { get; init; } = [];
    /// <summary>Condition of a landing on the boat.</summary>
    public string? Deck { get; init; }
    /// <summary>Condition of a trial of the relay chains.</summary>
    public string? Relay { get; init; }
}

/// <summary>Which drive of the boat fails, and when.</summary>
public sealed record FleetDriveQuestion(int Channel, string Kind, double Value, double AtS, double ForS);

/// <summary>
/// Flies many missions, several at a time, each in processes of its own. Finished records are kept, so a stopped campaign goes on where it was. A failed mission
/// stays in the result like any other.
/// </summary>
public static class Campaign
{
    public static readonly string[] Groups = ["nominal", "hard-environment", "comms-degraded", "sensor-faults", "energy-actuator"];
    private static readonly string[] Twins = ["Disabled", "Shadow", "PredictiveAdvisory"];

    /// <summary>Each group of faults with each seed in each mode of the twin.</summary>
    public static CampaignRun[] Missions(string scenarios, IEnumerable<int> seeds, string learning = "Fixed", string[]? twins = null, string[]? groups = null, string? models = null) =>
    [
        .. from g in groups ?? Groups
           let events = JsonSerializer.Deserialize<FleetEvent[]>(File.ReadAllText(Path.Combine(scenarios, "campaign", g + ".json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!
           from seed in seeds
           from twin in twins ?? Twins
           select new CampaignRun($"{g}-s{seed}-{(twin == "Disabled" ? "off" : twin == "Shadow" ? "shadow" : "predictive")}{(learning == "Fixed" ? "" : "-" + learning.ToLowerInvariant())}", seed, twin, learning, events, Models: models)
    ];

    /// <summary>
    /// One drive of the boat fails without a report, shortly before it meets the trawler and the patrol boat. Either side, four degrees of loss, stuck, and late;
    /// for a minute or for good; with the current and the traffic of two seeds.
    /// </summary>
    public static CampaignRun[] DriveFaults(IEnumerable<int> seeds)
    {
        const double at = 440;
        (string Name, string Kind, double Value, double Keep)[] faults = [("loss25", "ActuatorWeak", 0.75, 0), ("loss50", "ActuatorWeak", 0.5, 0), ("loss75", "ActuatorWeak", 0.25, 0), ("loss100", "ActuatorWeak", 0, 0), ("stuck", "ActuatorStuck", 0, 1), ("late", "ActuatorSlow", 1.5, 0)];
        return
        [
            .. from f in faults from side in (int[])[0, 1] from seconds in (double[])[60, 3000] from seed in seeds
               select new CampaignRun($"{f.Name}-{(side == 0 ? "port" : "starboard")}-{(seconds < 100 ? "minute" : "lasting")}-s{seed}", seed, "Disabled", "Fixed",
                   [new("drive", f.Kind, "time", at, seconds, "bh-mavera", side, f.Value, f.Keep)], 800, new(side, f.Kind, f.Value, at, seconds))
        ];
    }

    /// <summary>The first return of the aircraft, with one trouble that begins when it turns home.</summary>
    public static CampaignRun[] Landings(IEnumerable<int> seeds)
    {
        const string home = "task-active:return:bh-demirag";
        (string Name, FleetEvent[] Events)[] cases =
        [
            ("as-planned", []),
            ("wind-east-6", [new("w", "Wind", home, 0, 400, null, 6)]), ("wind-north-6", [new("w", "Wind", home, 0, 400, null, 0, 6)]), ("wind-10", [new("w", "Wind", home, 0, 400, null, 7, 7)]),
            ("satellites-poor", [new("g", "GnssDegraded", home, 0, 400, "bh-demirag", 2.5)]), ("satellites-lost", [new("g", "GnssLost", home, 30, 45, "bh-demirag")]),
            ("radio-lost", [new("r", "RfOutage", home, 0, 400, null, 1)]), ("battery-low", [new("e", "EnergyDrop", home, 0, 10, "bh-demirag", 60)]),
            ("wind-10-satellites-poor", [new("w", "Wind", home, 0, 400, null, 7, 7), new("g", "GnssDegraded", home, 0, 400, "bh-demirag", 2.5)])
        ];
        return [.. from c in cases from seed in seeds select new CampaignRun($"{c.Name}-s{seed}", seed, "Disabled", "Fixed", c.Events, 900, Lands: true)];
    }

    /// <summary>Whole missions in which one battery loses more and more. Whether the rest of the work is still possible is for the vehicles to find out.</summary>
    public static CampaignRun[] Energy(IEnumerable<int> seeds) =>
    [
        .. from c in ((string Vehicle, string When, double[] Wh)[])[("bh-derun", "phase:UnderwaterInspection", [15, 30, 45]), ("bh-mavera", "phase:SurfaceVerification", [30, 60, 90]), ("bh-demirag", "time", [60, 120])]
           from wh in c.Wh from seed in seeds
           select new CampaignRun($"{c.Vehicle[3..]}-loses-{wh}wh-s{seed}", seed, "Disabled", "Fixed", [new("e", "EnergyDrop", c.When, 200, 120, c.Vehicle, wh)])
    ];

    /// <summary>Whole missions in which one sensor fails for five minutes, or satellites for two.</summary>
    public static CampaignRun[] Sensors(IEnumerable<int> seeds)
    {
        (string Name, FleetEvent Event)[] cases =
        [
            ("lidar-lost", new("s", "SensorLost", "progress:0.3", 0, 300, "bh-mavera/lidar")), ("boat-satellites-lost", new("s", "GnssLost", "task-completed:verify", 0, 120, "bh-mavera")),
            ("diver-camera-lost", new("s", "SensorLost", "task-active:inspect", 0, 300, "bh-derun/underwater-camera")), ("diver-sensors-late", new("s", "DelayedSensor", "task-active:inspect", 0, 300, "bh-derun", 1.2)),
            ("aircraft-satellites-poor", new("s", "GnssDegraded", "time", 90, 600, "bh-demirag", 3))
        ];
        return [.. from c in cases from seed in seeds select new CampaignRun($"{c.Name}-s{seed}", seed, "Disabled", "Fixed", [c.Event])];
    }

    public static async Task<int> FlyAsync(CampaignRun[] runs, string output, int parallel, string[] passOn, TextWriter to)
    {
        Directory.CreateDirectory(output);
        var clock = Stopwatch.StartNew();
        int done = 0, failed = 0;
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (r, stop) =>
        {
            string folder = Path.Combine(output, r.Id);
            string line = "kept";
            if (!File.Exists(Path.Combine(folder, "summary.json")))
            {
                string events = Path.Combine(output, r.Id + ".events.json");
                await File.WriteAllTextAsync(events, JsonSerializer.Serialize(r.Events), stop);
                var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Campaign).Assembly.Location);
                foreach (string a in (string[])["run", "--out", folder, "--run-id", r.Id, "--experiment", "campaign", "--seed", r.Seed.ToString(CultureInfo.InvariantCulture), "--twin", r.Twin, "--learning", r.Learning, "--events", events,
                    .. r.Until is { } u ? new[] { "--stop-at", u.ToString(CultureInfo.InvariantCulture) } : [], .. r.Models is { } m ? new[] { "--models", m } : [], .. r.Options, .. passOn]) start.ArgumentList.Add(a);
                using var p = Process.Start(start)!;
                var (said, wrong) = (p.StandardOutput.ReadToEndAsync(stop), p.StandardError.ReadToEndAsync(stop));
                await p.WaitForExitAsync(stop);
                line = (await said).Trim() + (await wrong).Trim();
                if (p.ExitCode != 0) Interlocked.Increment(ref failed);
                File.Delete(events);
                if (r.Options.Length > 0 && File.Exists(Path.Combine(folder, "summary.json"))) ConfluenceCampaigns.Pack(folder);
            }
            lock (runs) to.WriteLine($"{++done}/{runs.Length} {clock.Elapsed.TotalMinutes:F1} min {r.Id} {line}");
        });
        if (runs.Any(r => r.Drive is not null)) await File.WriteAllTextAsync(Path.Combine(output, "drive-faults.csv"), DriveTable(runs, output), new UTF8Encoding(false));
        if (runs.Any(r => r.Lands)) await File.WriteAllTextAsync(Path.Combine(output, "landings.csv"), LandingTable(runs, output), new UTF8Encoding(false));
        if (runs.Any(r => r.Deck is not null)) await File.WriteAllTextAsync(Path.Combine(output, "decks.csv"), ConfluenceCampaigns.DeckTable(runs, output), new UTF8Encoding(false));
        else if (runs.Any(r => r.Relay is not null)) await File.WriteAllTextAsync(Path.Combine(output, "relays.csv"), RelayRecords.Table(runs, output), new UTF8Encoding(false));
        else if (runs.Any(r => r.Options.Length > 0)) await File.WriteAllTextAsync(Path.Combine(output, "operations.csv"), ConfluenceCampaigns.OperationTable(runs, output), new UTF8Encoding(false));
        return failed;
    }

    /// <summary>What became of each fault: when the boat noticed it, whether it blamed the right drive, how close it came to anything, and whether it still did its work.</summary>
    public static string DriveTable(CampaignRun[] runs, string output)
    {
        var rows = new string[runs.Length];
        Parallel.For(0, runs.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => rows[i] = DriveRow(runs[i], Path.Combine(output, runs[i].Id)));
        return "Run,Channel,Kind,Value,ForS,Seed,Collisions,NearMisses,ClosestBoatM,ClosestBoatAtS,NoticedAfterS,WrongDriveBlamed,ShareFound,TrustedAgainAfterS,LostSteeringS,MeanSpeedBefore,MeanSpeedDuring\n" + string.Join('\n', rows) + "\n";
    }

    /// <summary>The true state of the aircraft at each touchdown. Nothing of it was known to the vehicle.</summary>
    public static string LandingTable(CampaignRun[] runs, string output)
    {
        var rows = new string[runs.Length];
        Parallel.For(0, runs.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => rows[i] = LandingRow(runs[i], Path.Combine(output, runs[i].Id)));
        return "Run,Seed,TouchedDownAtS,FromPadCentreM,LevelSpeedMps,DownSpeedMps,GoArounds,Collisions,RemainingWh,ReserveWh\n" + string.Join('\n', rows) + "\n";
    }

    private static string LandingRow(CampaignRun r, string folder)
    {
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        if (!File.Exists(Path.Combine(folder, "summary.json"))) return $"{r.Id},NOT_FLOWN";
        using var scene = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "scene.json")));
        var pad = scene.RootElement.GetProperty("Pad");
        double px = pad.GetProperty("X").GetDouble(), py = pad.GetProperty("Y").GetDouble();
        bool flew = false;
        double level = 0, down = 0, left = 0, reserve = 0;
        string landed = "NONE,,,";
        foreach (string line in File.ReadLines(Path.Combine(folder, "frames.jsonl")))
        {
            using var f = JsonDocument.Parse(line);
            var v = f.RootElement.GetProperty("Vehicles").EnumerateArray().First(x => x.GetProperty("Id").GetString() == "bh-demirag");
            var (p, w) = (v.GetProperty("Position"), v.GetProperty("Velocity"));
            double z = p.GetProperty("Z").GetDouble();
            if (v.TryGetProperty("Detail", out var d) && d.ValueKind == JsonValueKind.Object) (left, reserve) = (d.GetProperty("Energy").GetProperty("RemainingWh").GetDouble(), d.GetProperty("Energy").GetProperty("ReserveWh").GetDouble());
            if (z > 3) flew = true;
            if (flew && z < 0.05)
            {
                landed = string.Join(',', N(f.RootElement.GetProperty("T").GetDouble()), N(Math.Sqrt(Math.Pow(p.GetProperty("X").GetDouble() - px, 2) + Math.Pow(p.GetProperty("Y").GetDouble() - py, 2))), N(level), N(down));
                break;
            }
            // The state before the ground takes the speed away.
            (level, down) = (Math.Sqrt(Math.Pow(w.GetProperty("X").GetDouble(), 2) + Math.Pow(w.GetProperty("Y").GetDouble(), 2)), -w.GetProperty("Z").GetDouble());
        }
        int again = File.ReadLines(Path.Combine(folder, "events.jsonl")).Count(l => l.Contains("goes around", StringComparison.Ordinal));
        using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json")));
        int hits = summary.RootElement.GetProperty("Contacts").EnumerateArray().Count(c => c.GetProperty("VehicleId").GetString() == "bh-demirag" && c.GetProperty("Kind").GetString() == "Collision");
        return string.Join(',', r.Id, r.Seed, landed, again, hits, N(left), N(reserve));
    }

    private static string DriveRow(CampaignRun r, string folder)
    {
        static string N(double? v) => v is { } x && double.IsFinite(x) ? x.ToString("0.##", CultureInfo.InvariantCulture) : "";
        if (!File.Exists(Path.Combine(folder, "summary.json"))) return $"{r.Id},NOT_FLOWN";
        var d = r.Drive!;
        using var scene = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "scene.json")));
        var radius = scene.RootElement.GetProperty("Boats").EnumerateArray().ToDictionary(b => b.GetProperty("Id").GetString()!, b => b.GetProperty("LengthM").GetDouble() / 2);
        double closest = double.PositiveInfinity, closestAt = 0, end = d.AtS + d.ForS, lost = 0, before = 0, during = 0, last = double.NaN;
        double? noticed = null, again = null, found = null;
        bool wrong = false;
        int beforeN = 0, duringN = 0;
        foreach (string line in File.ReadLines(Path.Combine(folder, "frames.jsonl")))
        {
            using var f = JsonDocument.Parse(line);
            double t = f.RootElement.GetProperty("T").GetDouble();
            var v = f.RootElement.GetProperty("Vehicles").EnumerateArray().First(x => x.GetProperty("Id").GetString() == "bh-mavera");
            var (p, w) = (v.GetProperty("Position"), v.GetProperty("Velocity"));
            double x = p.GetProperty("X").GetDouble(), y = p.GetProperty("Y").GetDouble(), speed = Math.Sqrt(Math.Pow(w.GetProperty("X").GetDouble(), 2) + Math.Pow(w.GetProperty("Y").GetDouble(), 2));
            if (t > d.AtS - 120 && t <= d.AtS) (before, beforeN) = (before + speed, beforeN + 1);
            if (t > d.AtS && t <= end) (during, duringN) = (during + speed, duringN + 1);
            if (t > d.AtS)
                foreach (var b in f.RootElement.GetProperty("Boats").EnumerateArray())
                {
                    double gap = Math.Sqrt(Math.Pow(b.GetProperty("X").GetDouble() - x, 2) + Math.Pow(b.GetProperty("Y").GetDouble() - y, 2)) - radius.GetValueOrDefault(b.GetProperty("Id").GetString()!);
                    if (gap < closest) (closest, closestAt) = (gap, t);
                }
            if (v.GetProperty("Detail") is { ValueKind: JsonValueKind.Object } detail && detail.TryGetProperty("Drives", out var drives) && drives.ValueKind == JsonValueKind.Object)
            {
                double[] shares = [.. drives.GetProperty("Shares").EnumerateArray().Select(q => q.GetDouble())], stuck = [.. drives.GetProperty("StuckN").EnumerateArray().Select(q => q.GetDouble())];
                bool blamed = shares[d.Channel] < 1 || stuck[d.Channel] != 0, other = shares[1 - d.Channel] < 1 || stuck[1 - d.Channel] != 0;
                if (other) wrong = true;
                if (t > d.AtS && t <= end && blamed) { noticed ??= t - d.AtS; found = shares[d.Channel]; }
                if (t > end && noticed is not null && !blamed) again ??= t - end;
                if (!drives.GetProperty("CanSteer").GetBoolean() && double.IsFinite(last)) lost += t - last;
            }
            last = t;
        }
        using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json")));
        var contacts = summary.RootElement.GetProperty("Contacts").EnumerateArray().Where(c => c.GetProperty("VehicleId").GetString() == "bh-mavera").Select(c => c.GetProperty("Kind").GetString()).ToArray();
        return string.Join(',', r.Id, d.Channel, d.Kind, N(d.Value), N(d.ForS), r.Seed, contacts.Count(c => c == "Collision"), contacts.Count(c => c == "NearMiss"), N(closest), N(closestAt), N(noticed), wrong, N(found), N(again), N(lost), N(before / Math.Max(1, beforeN)), N(during / Math.Max(1, duringN)));
    }
}
