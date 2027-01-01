using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.FleetSim;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length == 0 || args[0] is not ("run" or "serve" or "evaluate" or "compare" or "scene" or "trace" or "campaign" or "causes" or "land"))
{
    Console.Error.WriteLine("""
        Hydronom.FleetSim run   [options]   runs one operation as fast as the computer allows
        Hydronom.FleetSim serve [options]   runs it for a viewer: commands on the input, scene and frames as JSON lines on the output
        Hydronom.FleetSim evaluate <folder> [--scenario <file>] [--out <file>]   judges the records in a folder again; writes evaluation.csv beside them
        Hydronom.FleetSim compare <folder> --out <folder>   pairs missions with and without the vehicles helping each other: runs.csv, pairs.csv, comparison.json
        Hydronom.FleetSim causes <folder>   follows each person of the rescue records in a folder and writes causes.csv: which link of the chain did not hold
        Hydronom.FleetSim scene [--scenario <file>]   prints the map and starts nothing
        Hydronom.FleetSim land [--seed 1] [--out <file>]   prints the whole land of a basin for a viewer
        Hydronom.FleetSim campaign missions --out <folder> [--seeds 1,2,3] [--twins Disabled,Shadow] [--groups nominal] [--learning <mode>] [--models <folder>] [--parallel 4]
        Hydronom.FleetSim campaign drive-faults --out <folder> [--seeds 3,5]   one drive of the boat fails in each way; writes drive-faults.csv
        Hydronom.FleetSim campaign landings --out <folder> [--seeds 1,2,3,4,5]   the aircraft lands in wind, without satellites, radio or energy; writes landings.csv
        Hydronom.FleetSim campaign confluence --out <folder> [--seeds 1,2,3] [--variants normal,storm,torrent] [--groups A,B,C,D]   the rescue in the basin; writes operations.csv
        Hydronom.FleetSim campaign mixed-faults|basin-sensors|basin-energy --out <folder> [--seeds 1,2,3]   the rescue with five to seven more faults, one failed sensor, or one weak battery; writes operations.csv
        Hydronom.FleetSim campaign decks --out <folder> [--seeds 1,2,3,4] [--conditions calm,wind-9]   the aircraft takes energy from the boat; writes decks.csv
        Hydronom.FleetSim campaign relays --out <folder> [--seeds 1,2,3,4] [--conditions mast] [--groups B,C]   somebody has to pass a word on; writes relays.csv
        Hydronom.FleetSim campaign energy|sensors --out <folder> [--seeds 3,5]   whole missions with one battery loss, or with one failed sensor
        Hydronom.FleetSim trace <record> --vehicle <id> --at <s> --seconds <s>   the chain from the sensors to the drives
          --order <tour|nearest>  marks are visited by the cost of the whole tour (default), or always the nearest first
          --scenario <file>    default Scenarios/operation_blue_horizon_v1.json; evaluate takes the map that each record names
          --seed <n>           default 1
          --twin <mode>        Disabled, Shadow or PredictiveAdvisory
          --learning <mode>    Fixed, Passive or Active
          --models <folder>    learned models of an earlier run (learning-<vehicle>.json), used with --learning Active
          --independent        fixed zone assignments, no shared marks or task optimization
          --advanced           enable P11 for the full fleet (incompatible with --authorize-next)
          --settings <file>    extra Runtime keys per vehicle: { "vehicle-id": { "Key": "Value" } }
          --events <file>      extra world events, a JSON array
          --skip-events <ids>  comma separated, * for all
          --authorize-next     a vehicle under water gets its next inspection ahead and may begin it without contact; off by default
          --out <folder>       record folder
          --record-hz <n>      frames per simulated second, default 2
          --stop-at <s>        ends the run early; it then counts as stopped, not as a mission
          --run-id, --experiment, --runtime <Hydronom.Runtime>, --hydrust <hydrust-host>, --profiles <folder>, --no-messages, --speed <x> (serve)
          --publish <port>     offers what the vehicles report to a Gateway on this computer; HYDRONOM_FLEET_PUBLISH gives the default
        """);
    return 2;
}
string? Opt(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
double Num(string name, double fallback) => Opt(name) is { } v ? double.Parse(v, CultureInfo.InvariantCulture) : fallback;
string home = AppContext.BaseDirectory;

string Find(string? given, string name, params string[] places)
{
    if (given is not null) return File.Exists(given) ? Path.GetFullPath(given) : throw new FileNotFoundException($"{name} not found", given);
    foreach (string p in places) if (File.Exists(Path.Combine(home, p))) return Path.GetFullPath(Path.Combine(home, p));
    throw new FileNotFoundException($"{name} not found. Name it with an option.");
}

try
{
    var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    if (args[0] == "evaluate")
    {
        if (args.Length < 2 || !Directory.Exists(args[1])) throw new DirectoryNotFoundException("evaluate needs a folder with records");
        return RecordedRuns.Evaluate(Path.GetFullPath(args[1]), Path.Combine(home, "Scenarios"), Opt("--scenario"), Opt("--out"));
    }
    if (args[0] == "compare")
    {
        if (args.Length < 2 || !Directory.Exists(args[1])) throw new DirectoryNotFoundException("compare needs a folder with records");
        return AssistanceComparison.Compare(Path.GetFullPath(args[1]), Path.GetFullPath(Opt("--out") ?? throw new ArgumentException("compare needs --out <folder>")));
    }
    if (args[0] == "land")
    {
        string land = JsonSerializer.Serialize(FleetLand.Of((int)Num("--seed", 1)));
        if (Opt("--out") is { } file) File.WriteAllText(file, land); else Console.WriteLine(land);
        return 0;
    }
    if (args[0] == "causes")
    {
        if (args.Length < 2 || !Directory.Exists(args[1])) throw new DirectoryNotFoundException("causes needs a folder with records");
        return ReliefCauses.Write(Path.GetFullPath(args[1]), Console.Out);
    }
    if (args[0] == "trace")
    {
        if (args.Length < 2 || !File.Exists(Path.Combine(args[1], "frames.jsonl"))) throw new FileNotFoundException("trace needs the folder of one record");
        return CausalChain.Print(args[1], Opt("--vehicle") ?? "bh-mavera", Num("--at", 0), Num("--seconds", 2), Console.Out);
    }
    if (args[0] == "campaign")
    {
        string plan = args.Length > 1 ? args[1] : "", goal = Path.GetFullPath(Opt("--out") ?? throw new ArgumentException("campaign needs --out <folder>"));
        int[] seeds = [.. (Opt("--seeds") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x, CultureInfo.InvariantCulture))];
        string[]? Names(string option) => Opt(option)?.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var runs = plan switch
        {
            "missions" => Campaign.Missions(Path.Combine(home, "Scenarios"), seeds.Length > 0 ? seeds : [1, 2, 3, 4, 5], Opt("--learning") ?? "Fixed", Names("--twins"), Names("--groups"), Opt("--models")),
            "drive-faults" => Campaign.DriveFaults(seeds.Length > 0 ? seeds : [3, 5]),
            "landings" => Campaign.Landings(seeds.Length > 0 ? seeds : [1, 2, 3, 4, 5]),
            "energy" => Campaign.Energy(seeds.Length > 0 ? seeds : [3, 5]),
            "sensors" => Campaign.Sensors(seeds.Length > 0 ? seeds : [3, 5]),
            "confluence" => ConfluenceCampaigns.Operations(seeds.Length > 0 ? seeds : [1, 2, 3], Names("--variants"), Names("--groups")),
            "mixed-faults" => ConfluenceCampaigns.Mixed(seeds.Length > 0 ? seeds : [1, 2, 3, 4, 5], Names("--variants")),
            "basin-sensors" => ConfluenceCampaigns.Sensors(seeds.Length > 0 ? seeds : [1, 2, 3, 4]),
            "basin-energy" => ConfluenceCampaigns.Scarce(seeds.Length > 0 ? seeds : [1, 2, 3, 4]),
            "decks" => ConfluenceCampaigns.Decks(seeds.Length > 0 ? seeds : [1, 2, 3, 4], Names("--conditions")),
            "relays" => ConfluenceCampaigns.Relays(seeds.Length > 0 ? seeds : [1, 2, 3, 4], Names("--conditions"), Names("--groups")),
            _ => throw new ArgumentException("campaign needs a plan: missions, drive-faults, landings, energy, sensors, confluence, mixed-faults, basin-sensors, basin-energy, decks or relays")
        };
        string[] passOn = [.. ((string[])["--runtime", "--hydrust", "--profiles", "--record-hz", "--scenario", "--order"]).Where(o => Opt(o) is not null).SelectMany(o => new[] { o, Opt(o)! })];
        int bad = await Campaign.FlyAsync(runs, goal, (int)Num("--parallel", 4), passOn, Console.Out);
        if (plan is not ("drive-faults" or "landings" or "confluence" or "mixed-faults" or "basin-sensors" or "basin-energy" or "decks" or "relays")) RecordedRuns.Evaluate(goal, Path.Combine(home, "Scenarios"), Opt("--scenario"), null);
        return bad > 0 ? 1 : 0;
    }
    bool Order() => (Opt("--order") ?? "tour") switch { "tour" => false, "nearest" => true, var o => throw new ArgumentException($"--order is tour or nearest, not {o}") };
    int seed = (int)Num("--seed", 1);
    string twin = Opt("--twin") ?? "Shadow", learning = Opt("--learning") ?? "Fixed";
    if (learning is not ("Fixed" or "Passive" or "Active")) throw new ArgumentException($"Unknown learning mode {learning}");
    if (twin is not ("Disabled" or "Shadow" or "PredictiveAdvisory")) throw new ArgumentException($"Unknown twin mode {twin}");
    string runId = Opt("--run-id") ?? $"bh-{twin.ToLowerInvariant()}-s{seed}-{DateTime.UtcNow:yyyyMMddHHmmss}";
    const string repo = "../../../../../";
    var settings = Opt("--settings") is { } s ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(s), json)! : [];
    if (args.Contains("--advanced") && args.Contains("--independent")) throw new ArgumentException("Incompatible fleet modes");
    if (args.Contains("--advanced") || args.Contains("--independent"))
    {
        var mapPath = Opt("--scenario") ?? Path.Combine(home, "Scenarios", "operation_blue_horizon_v1.json");
        foreach (var vehicle in Hydronom.Simulation.Fleet.FleetScenario.Load(mapPath).Vehicles)
        {
            if (!settings.TryGetValue(vehicle.Id, out var keys)) settings[vehicle.Id] = keys = [];
            keys[args.Contains("--advanced") ? "Fleet:Advanced" : "Fleet:Independent"] = "true";
        }
    }
    if (Opt("--models") is { } models)
    {
        if (learning != "Active") throw new ArgumentException("--models needs --learning Active");
        LearnedModels.AddTo(settings, models);
    }
    string? ground = Opt("--scenario");
    if (Opt("--variant") is { } variant || (Opt("--deck-trial") ?? Opt("--relay-trial")) is { } && (variant = "") is { })
    {
        // The basin comes from its seed. What was made is kept with the record, so the run can be repeated and judged without this program.
        var made = Opt("--deck-trial") is { } trial ? Hydronom.Simulation.Fleet.DeckTrialScenario.Build((int)Num("--basin", seed), trial)
            : Opt("--relay-trial") is { } chain ? Hydronom.Simulation.Fleet.RelayTrialScenario.Build((int)Num("--basin", seed), chain) : Hydronom.Simulation.Fleet.ConfluenceScenario.Build((int)Num("--basin", seed), variant);
        string folder = Path.GetFullPath(Opt("--out") ?? Path.Combine(Path.GetTempPath(), "hydronom-fleet", runId));
        Directory.CreateDirectory(folder);
        File.WriteAllText(ground = Path.Combine(folder, "scenario.json"), JsonSerializer.Serialize(made, new JsonSerializerOptions { WriteIndented = true }));
    }
    var options = new RunOptions(ground ?? Path.Combine(home, "Scenarios", "operation_blue_horizon_v1.json"), seed, twin, learning, Path.GetFullPath(Opt("--out") ?? Path.Combine(Path.GetTempPath(), "hydronom-fleet", runId)),
        Num("--record-hz", 2), Opt("--stop-at") is null ? null : Num("--stop-at", 0),
        Find(Opt("--runtime"), "Hydronom.Runtime", "../sil/Hydronom.Runtime.exe", "runtime/Hydronom.Runtime.exe", "runtime/Hydronom.Runtime", "runtime/Hydronom.Runtime.dll", repo + "src/Hydronom.Runtime/bin/Release/net8.0/Hydronom.Runtime.dll", repo + "src/Hydronom.Runtime/bin/Debug/net8.0/Hydronom.Runtime.dll"),
        Find(Opt("--hydrust"), "hydrust-host", "../sil/hydrust-host.exe", "hydrust/hydrust-host.exe", "hydrust/hydrust-host", repo + "hydrust/target/release/hydrust-host.exe", repo + "hydrust/target/release/hydrust-host", repo + "hydrust/target/debug/hydrust-host.exe", repo + "hydrust/target/debug/hydrust-host"),
        Path.GetFullPath(Opt("--profiles") ?? Path.Combine(home, "Profiles")), runId, Opt("--experiment") ?? "adhoc",
        settings,
        Opt("--events") is { } e ? JsonSerializer.Deserialize<FleetEvent[]>(File.ReadAllText(e), json)! : [], (Opt("--skip-events") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), !args.Contains("--no-messages"), args.Contains("--authorize-next"), Order())
    { Relief = Enum.Parse<Hydronom.GroundStation.Operations.ReliefMode>(Opt("--relief") ?? "Energy", true) };
    string? port = Opt("--publish") ?? Environment.GetEnvironmentVariable("HYDRONOM_FLEET_PUBLISH");
    using var publisher = string.IsNullOrEmpty(port) ? null : new FleetPublisher(int.Parse(port, CultureInfo.InvariantCulture));
    if (args[0] == "scene")
    {
        // The map alone, for a look before the start. No vehicle process begins and nothing is recorded.
        string folder = Directory.CreateTempSubdirectory("hydronom-scene-").FullName;
        try
        {
            await using var run = new FleetRun(options with { OutFolder = folder });
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine(JsonSerializer.Serialize(new FleetStreamLineV1("scene") { Scene = run.Scene(), Frame = run.Frame(true, false) }));
        }
        finally { Directory.Delete(folder, true); }
        return 0;
    }
    return args[0] == "serve" ? await ServeAsync(options, Num("--speed", 1), publisher) : await RunAsync(options, publisher);
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static async Task<int> RunAsync(RunOptions options, FleetPublisher? publisher)
{
    await using var run = new FleetRun(options);
    try
    {
        await run.StartAsync();
        while (!run.Finished)
        {
            await run.StepAsync();
            publisher?.Offer(run, run.Finished);
        }
    }
    catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or JsonException) { run.Fail(e); }
    Console.WriteLine(JsonSerializer.Serialize(new { options.RunId, run.ResultClass, run.Failure, SimSeconds = Math.Round(run.Time, 1), run.Folder }));
    return run.ResultClass == "RuntimeFailure" ? 1 : 0;
}

static async Task<int> ServeAsync(RunOptions options, double speed, FleetPublisher? publisher)
{
    var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 1 << 16) { AutoFlush = false };
    var commands = System.Threading.Channels.Channel.CreateUnbounded<string>();
    _ = Task.Run(async () =>
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        while (await input.ReadLineAsync() is { } line) await commands.Writer.WriteAsync(line.Trim());
        await commands.Writer.WriteAsync("stop"); // The viewer is gone, so nobody could stop the run any more.
    });
    async Task Say(FleetStreamLineV1 line)
    {
        await output.WriteLineAsync(JsonSerializer.Serialize(line));
        await output.FlushAsync();
    }
    await using var run = new FleetRun(options);
    string state = "ready";
    int steps = 0;
    try
    {
        await run.StartAsync();
        await Say(new("scene") { Scene = run.Scene(), Folder = run.Folder });
        await Say(new("frame") { Frame = run.Frame(true), State = state, Speed = speed });
        var clock = Stopwatch.StartNew();
        double origin = run.Time;
        long lastFrame = 0;
        while (true)
        {
            while (commands.Reader.TryRead(out string? c) || (state is "ready" or "paused" or "finished" && steps == 0 && await commands.Reader.WaitToReadAsync() && commands.Reader.TryRead(out c)))
            {
                string[] word = c.Split(' ', 2);
                switch (word[0])
                {
                    case "start" or "resume" when state != "finished": state = "running"; break;
                    case "pause" when state == "running": state = "paused"; break;
                    case "step" when state is "paused" or "ready": (state, steps) = ("paused", word.Length > 1 ? Math.Clamp(int.Parse(word[1], CultureInfo.InvariantCulture), 1, 1200) : 1); break;
                    case "speed": speed = Math.Clamp(double.Parse(word[1], CultureInfo.InvariantCulture), 0.1, 64); break;
                    case "stop": return 0;
                }
                clock.Restart();
                origin = run.Time;
                await Say(new("state") { State = state, Speed = speed });
                if (state == "running" || steps > 0) break;
            }
            if (run.Finished)
            {
                state = "finished";
                await Say(new("frame") { Frame = run.Frame(true), State = state, Speed = speed, Folder = run.Folder });
                continue;
            }
            await run.StepAsync();
            publisher?.Offer(run, run.Finished);
            bool single = steps > 0 && --steps == 0;
            long now = Stopwatch.GetTimestamp();
            // At most 30 pictures a second leave here, however fast the simulation runs.
            if (single || run.Finished || Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds >= 1 / 30.0)
            {
                lastFrame = now;
                await Say(new("frame") { Frame = run.Frame(true), State = state, Speed = speed });
            }
            if (state == "running" && (run.Time - origin) / speed - clock.Elapsed.TotalSeconds is > 0.002 and var wait) await Task.Delay(TimeSpan.FromSeconds(Math.Min(wait, 0.25)));
            else if (clock.Elapsed.TotalSeconds > 2) { clock.Restart(); origin = run.Time; } // What was lost is not made up for in a rush.
        }
    }
    catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or JsonException)
    {
        run.Fail(e);
        await Say(new("error") { Error = e.Message, State = "failed" });
        return 1;
    }
}
