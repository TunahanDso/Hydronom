using System.Text.Json;

namespace Hydronom.AutonomyBenchmark;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        try
        {
            return args[0] switch
            {
                "list-scenarios" => ListScenarios(args),
                "probe" => Probe(args),
                "run" => await RunAsync(args),
                "evaluate-jsonl" => EvaluateJsonl(args),
                _ => Fail($"Unknown command '{args[0]}'.")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
HYDRA Advanced Autonomy Benchmark
  hydra-autonomy-benchmark list-scenarios [--scenarios DIR]
  hydra-autonomy-benchmark probe --checkout DIR
  hydra-autonomy-benchmark run --campaign pilot|multiseed|PATH [--checkout DIR] [--runtime-dll PATH] [--hydrust PATH] [--profiles DIR] [--out DIR] [--keep-raw]
  hydra-autonomy-benchmark evaluate-jsonl --scenario FILE --profile ID --jsonl FILE --profiles DIR

The runner starts the production Hydronom.Runtime.dll --sil-session process and the checkout's hydrust-host.
Unsupported interfaces are recorded and not faked. Unmeasured metrics are written as empty CSV fields / JSON null.
""");
    }

    private static int ListScenarios(string[] args)
    {
        var scenarios = ScenarioCatalog.LoadDirectory(Opt(args, "--scenarios") ?? DefaultScenarios());
        foreach (var s in scenarios)
            Console.WriteLine($"{s.Family,2} {s.ScenarioId} {s.FamilyName}");
        Console.WriteLine($"count={scenarios.Count}");
        return 0;
    }

    private static int Probe(string[] args)
    {
        string checkout = Path.GetFullPath(Opt(args, "--checkout") ?? SilSessionRunner.FindDefaultCheckout());
        var surface = InterfaceProbe.Probe(checkout, SilSessionRunner.ReadCommit(checkout));
        var vehicles = ProfileCatalog.Load(Opt(args, "--profiles") ?? Path.Combine(checkout, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        var scenarios = ScenarioCatalog.LoadDirectory(Opt(args, "--scenarios") ?? DefaultScenarios());
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            surface.CheckoutRoot,
            surface.CommitSha,
            surface.Supported,
            surface.Missing,
            vehicles = vehicles.Select(v => new { v.ProfileId, v.FamilyName, caps = v.Capabilities.OrderBy(x => x).ToArray(), v.CollisionRadiusM }),
            applicability = scenarios.Select(s => new
            {
                s.ScenarioId,
                supported = InterfaceProbe.Assess(s, surface).Supported,
                missing = InterfaceProbe.Assess(s, surface).Missing,
                profiles = Applicability.Select(s, vehicles).Select(v => v.ProfileId).ToArray()
            })
        }, ScenarioCatalog.JsonOptions));
        return 0;
    }

    private static async Task<int> RunAsync(string[] args)
    {
        string campaignArg = Opt(args, "--campaign") ?? "pilot";
        string campaignPath = campaignArg.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? campaignArg
            : Path.Combine(DefaultCampaigns(), campaignArg + ".json");
        var campaign = JsonSerializer.Deserialize<CampaignSpec>(File.ReadAllText(campaignPath), ScenarioCatalog.JsonOptions)
            ?? throw new InvalidOperationException("Campaign file is empty.");

        var target = SilSessionRunner.ResolveTarget(Opt(args, "--checkout"), Opt(args, "--runtime-dll"), Opt(args, "--hydrust"), Opt(args, "--profiles"));
        var surface = InterfaceProbe.Probe(target.CheckoutRoot, target.CommitSha);
        var vehicles = ProfileCatalog.Load(target.ProfilesRoot);
        var scenarios = ScenarioCatalog.LoadDirectory(Opt(args, "--scenarios") ?? DefaultScenarios());
        if (campaign.ScenarioIds.Count > 0)
            scenarios = scenarios.Where(s => campaign.ScenarioIds.Contains(s.ScenarioId)).ToList();
        if (campaign.ProfileIds.Count > 0)
            vehicles = vehicles.Where(v => campaign.ProfileIds.Contains(v.ProfileId)).ToList();

        string outDir = Path.GetFullPath(Opt(args, "--out") ?? Path.Combine("results", campaign.CampaignId));
        bool keepRaw = args.Contains("--keep-raw");
        Directory.CreateDirectory(outDir);

        var runs = new List<RunRecord>();
        int planned = 0;
        foreach (var scenario in scenarios)
        {
            var assess = InterfaceProbe.Assess(scenario, surface);
            var applicable = Applicability.Select(scenario, vehicles);
            if (!assess.Supported)
            {
                foreach (var vehicle in applicable.DefaultIfEmpty(vehicles[0]))
                {
                    runs.Add(UnsupportedRecord(scenario, vehicle, target, campaign.Seeds.FirstOrDefault(1337), assess.Missing));
                }
                continue;
            }
            if (applicable.Count == 0)
            {
                runs.Add(new RunRecord
                {
                    RunId = $"{scenario.ScenarioId}__none__na",
                    ScenarioId = scenario.ScenarioId,
                    Family = scenario.Family,
                    Status = "not_applicable",
                    CommitSha = target.CommitSha,
                    CheckoutRoot = target.CheckoutRoot,
                    UnsupportedReason = "No loaded vehicle profile has the capabilities required by this scenario."
                });
                continue;
            }

            foreach (var vehicle in applicable)
            {
                foreach (int seed in campaign.Seeds)
                {
                    if (planned >= campaign.MaxRuns)
                        break;
                    planned++;
                    Console.Error.WriteLine($"RUN {scenario.ScenarioId} {vehicle.ProfileId} seed={seed}");
                    runs.Add(await ExecuteOne(scenario, vehicle, target, seed, outDir, keepRaw));
                }
            }
        }

        var manifest = new
        {
            campaign = campaign.CampaignId,
            generatedUtc = DateTime.UtcNow.ToString("o"),
            target.CommitSha,
            target.CheckoutRoot,
            target.RuntimeDll,
            target.HydRustHost,
            target.ProfilesRoot,
            seeds = campaign.Seeds,
            runCount = runs.Count,
            executed = runs.Count(r => r.Status is "passed" or "failed" or "error" or "timeout"),
            unsupported = runs.Count(r => r.Status == "unsupported"),
            independentPass = runs.Count(r => r.Evaluation?.IndependentSuccess == true),
            disagreements = runs.Count(r => r.Evaluation?.Disagreement == true)
        };
        ReportWriter.Write(outDir, runs, manifest);
        Console.WriteLine(JsonSerializer.Serialize(manifest, ScenarioCatalog.JsonOptions));
        return runs.Any(r => r.Status is "error" or "timeout") ? 1 : 0;
    }

    private static async Task<RunRecord> ExecuteOne(
        ScenarioDefinition scenario,
        VehicleCapability vehicle,
        TargetBuild target,
        int seed,
        string outDir,
        bool keepRaw)
    {
        var config = SilSessionRunner.BuildConfig(scenario, vehicle, target, seed);
        string runId = $"{scenario.ScenarioId}__{vehicle.ProfileId}__s{seed}";
        string work = Path.Combine(Path.GetTempPath(), "hydra-bench", runId);
        var record = new RunRecord
        {
            RunId = runId,
            ScenarioId = scenario.ScenarioId,
            Family = scenario.Family,
            ProfileId = vehicle.ProfileId,
            VehicleFamily = vehicle.FamilyName,
            Seed = seed,
            CommitSha = target.CommitSha,
            CheckoutRoot = target.CheckoutRoot,
            ConfigDigest = SilSessionRunner.Digest(config),
            Configuration = new Dictionary<string, object?>
            {
                ["seed"] = seed,
                ["profileId"] = vehicle.ProfileId,
                ["maxSimSeconds"] = scenario.Mission.MaxSimSeconds,
                ["hydrust"] = target.HydRustHost,
                ["runtimeDll"] = target.RuntimeDll,
                ["decisionStateMode"] = "EstimatedOnly",
                ["enforceMissionObservability"] = scenario.Faults?.EnforceObservability ?? true
            }
        };

        try
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(30, scenario.Mission.MaxSimSeconds * 2 + 20));
            var (exit, stdout, stderr, wall) = await SilSessionRunner.RunAsync(target, config, work, timeout);
            record.ExitCode = exit;
            record.WallSeconds = wall;
            if (keepRaw)
            {
                Directory.CreateDirectory(Path.Combine(outDir, "raw"));
                await File.WriteAllTextAsync(Path.Combine(outDir, "raw", runId + ".jsonl"), stdout);
            }

            if (exit != 0)
            {
                record.Status = exit < 0 ? "timeout" : "error";
                record.FailureExample = Trim(stderr, 1200);
                return record;
            }

            var (ticks, summary) = TelemetryParser.ParseJsonl(stdout);
            record.Production = summary;
            bool hydRustPresent = (summary?.HydRustPid is > 0) || ticks.Any(t => t.HydRustPid is > 0);
            if (!hydRustPresent)
            {
                record.Status = "error";
                record.FailureExample = "hydrust-host PID was missing; the production HydRust process was not used.";
                return record;
            }

            record.Evaluation = IndependentEvaluator.Evaluate(scenario, vehicle, ticks, summary);
            record.Status = record.Evaluation.IndependentSuccess ? "passed" : "failed";
            if (!record.Evaluation.IndependentSuccess)
            {
                var last = ticks.LastOrDefault();
                record.FailureExample = $"{record.Evaluation.IndependentReason} lastTruth=({last?.PosX:F3},{last?.PosY:F3},{last?.PosZ:F3}) speed={MetricsCalculator.Speed(last ?? new TickSample()):F3} production={summary?.TerminalStatus}/{summary?.TerminalReason}";
            }
            return record;
        }
        catch (Exception ex)
        {
            record.Status = "error";
            record.FailureExample = ex.Message;
            return record;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { /* temp cleanup */ }
        }
    }

    private static RunRecord UnsupportedRecord(ScenarioDefinition scenario, VehicleCapability vehicle, TargetBuild target, int seed, string? missing)
    {
        return new RunRecord
        {
            RunId = $"{scenario.ScenarioId}__{vehicle.ProfileId}__unsupported",
            ScenarioId = scenario.ScenarioId,
            Family = scenario.Family,
            ProfileId = vehicle.ProfileId,
            VehicleFamily = vehicle.FamilyName,
            Seed = seed,
            CommitSha = target.CommitSha,
            CheckoutRoot = target.CheckoutRoot,
            Status = "unsupported",
            UnsupportedReason = missing,
            MissingInterface = missing ?? scenario.UnsupportedOnBase?.MissingInterface
        };
    }

    private static int EvaluateJsonl(string[] args)
    {
        var scenario = ScenarioCatalog.LoadFile(Req(args, "--scenario"));
        var vehicles = ProfileCatalog.Load(Req(args, "--profiles"));
        string profileId = Req(args, "--profile");
        var vehicle = vehicles.First(v => v.ProfileId == profileId);
        var (ticks, summary) = TelemetryParser.ParseJsonl(File.ReadAllText(Req(args, "--jsonl")));
        var eval = IndependentEvaluator.Evaluate(scenario, vehicle, ticks, summary);
        Console.WriteLine(JsonSerializer.Serialize(eval, ScenarioCatalog.JsonOptions));
        return eval.IndependentSuccess ? 0 : 1;
    }

    private static string DefaultScenarios()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "scenarios");
        if (Directory.Exists(local)) return local;
        return Path.Combine(SilSessionRunner.FindDefaultCheckout(), "verification", "autonomy-benchmark", "scenarios");
    }

    private static string DefaultCampaigns()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "campaigns");
        if (Directory.Exists(local)) return local;
        return Path.Combine(SilSessionRunner.FindDefaultCheckout(), "verification", "autonomy-benchmark", "campaigns");
    }

    private static string? Opt(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string Req(string[] args, string name) =>
        Opt(args, name) ?? throw new InvalidOperationException($"Missing {name}");

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    private static string Trim(string text, int max) =>
        text.Length <= max ? text : text[..max];
}
