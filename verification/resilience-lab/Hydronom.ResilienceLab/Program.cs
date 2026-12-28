using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Execution;

namespace Hydronom.ResilienceLab;

/// <summary>
/// HYD-RL-10 — Hydronom System Resilience Lab CLI (`hydronom-resilience`).
/// Subcommands: validate, list, run, campaign, compare, replay, export.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        string cmd = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();

        try
        {
            return cmd switch
            {
                "validate" => HandleValidate(rest),
                "list" => HandleList(rest),
                "run" => await HandleRunAsync(rest),
                "campaign" => await HandleCampaignAsync(rest),
                "compare" => HandleCompare(rest),
                "replay" => await HandleReplayAsync(rest),
                "export" => HandleExport(rest),
                _ => UnknownCommand(cmd)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERROR] {ex.Message}");
            return 1;
        }
    }

    private static int HandleValidate(string[] args)
    {
        string target = args.Length > 0 ? args[0] : DefaultScenariosDir();
        var files = CollectScenarioFiles(target);
        if (files.Count == 0)
        {
            Console.Error.WriteLine($"No scenario JSON files found at '{target}'.");
            return 2;
        }

        int validCount = 0;
        int invalidCount = 0;
        foreach (string file in files)
        {
            ScenarioDefinition? sc;
            try
            {
                sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[INVALID_CONFIGURATION] {Path.GetFileName(file)} -> JSON parse error: {ex.Message}");
                invalidCount++;
                continue;
            }

            var val = ScenarioValidator.Validate(sc);
            if (!val.IsValid)
            {
                Console.WriteLine($"[INVALID_CONFIGURATION] {Path.GetFileName(file)} -> {string.Join(" ; ", val.Errors)}");
                invalidCount++;
                continue;
            }

            var cap = CapabilityMatrix.AssessScenario(sc!);
            Console.WriteLine($"[VALID | {cap.SupportStatus,-11}] {sc!.ScenarioId,-44} family={sc.VehicleFamily,-8} mode={sc.ExecutionMode,-24} faults={sc.Faults.Count}");
            validCount++;
        }

        Console.WriteLine($"\nValidation summary: valid={validCount}, invalid={invalidCount}");
        return invalidCount == 0 ? 0 : 1;
    }

    private static int HandleList(string[] args)
    {
        string dir = DefaultScenariosDir();
        string? familyFilter = null;
        bool supportedOnly = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--family" && i + 1 < args.Length) familyFilter = args[++i];
            else if (args[i] == "--supported-only") supportedOnly = true;
            else if (!args[i].StartsWith('-')) dir = args[i];
        }

        var files = CollectScenarioFiles(dir);
        Console.WriteLine($"{"SCENARIO ID",-46} {"FAMILY",-8} {"MODE",-24} {"SUPPORT",-11} {"FAULTS"}");
        Console.WriteLine(new string('-', 115));

        int shown = 0;
        foreach (string file in files)
        {
            try
            {
                var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
                if (sc is null || string.IsNullOrWhiteSpace(sc.ScenarioId)) continue;
                if (familyFilter is not null && !sc.VehicleFamily.Equals(familyFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var cap = CapabilityMatrix.AssessScenario(sc);
                if (supportedOnly && !cap.IsSupported) continue;

                string faultsStr = sc.Faults.Count == 0
                    ? "baseline"
                    : string.Join("+", sc.Faults.Select(f => $"{f.Domain}:{f.FaultType}"));
                Console.WriteLine($"{sc.ScenarioId,-46} {sc.VehicleFamily,-8} {sc.ExecutionMode,-24} {cap.SupportStatus,-11} {faultsStr}");
                shown++;
            }
            catch { }
        }

        Console.WriteLine($"\nListed {shown} scenario(s).");
        return 0;
    }

    private static async Task<int> HandleRunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience run <scenario.json> [--seed N] [--out <dir>]");
            return 2;
        }

        string scenarioFile = args[0];
        int? seedOverride = null;
        string? outDir = null;
        string? repoRoot = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seedOverride = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
        }

        var paths = RepoLocator.Resolve(repoRoot);
        var scenario = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scenarioFile, Encoding.UTF8), ResilienceJson.Pretty)
            ?? throw new InvalidOperationException("Failed to deserialize scenario JSON.");

        var runner = new BaselineAndFaultRunner(paths);
        var result = await runner.ExecuteScenarioAsync(scenario, evidenceRootDir: outDir, seedOverride: seedOverride);

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            result.ExperimentRunId,
            result.ScenarioId,
            result.VehicleFamily,
            result.Seed,
            Classification = result.Classification.ToString(),
            MissionOutcome = result.MissionOutcome.ToString(),
            FaultHandlingOutcome = result.FaultHandlingOutcome.ToString(),
            ExecutionScope = result.ExecutionScope.ToString(),
            result.SummaryReason,
            result.MissingContractGap,
            FaultProofs = result.FaultProofs,
            result.Metrics,
            result.Violations,
            result.EvidenceDirectory
        }, ResilienceJson.Pretty));

        return result.Classification is TestClassification.PASS or TestClassification.UNSUPPORTED ? 0 : 1;
    }

    private static async Task<int> HandleCampaignAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience campaign <campaign.json> [--out <dir>] [--no-resume]");
            return 2;
        }

        string campaignFile = args[0];
        string outDir = Path.Combine(Directory.GetCurrentDirectory(), $"campaign_out_{DateTime.UtcNow:yyyyMMdd_HHmmss}");
        bool resume = true;
        string? repoRoot = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--no-resume") resume = false;
            else if (args[i] == "--resume") resume = true;
            else if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
        }

        var paths = RepoLocator.Resolve(repoRoot);
        var orchestrator = new CampaignOrchestrator(paths);
        var cp = await orchestrator.RunCampaignAsync(campaignFile, outDir, resume, msg => Console.WriteLine(msg));

        int passed = cp.CompletedRuns.Count(r => r.Classification == TestClassification.PASS);
        int unsupported = cp.CompletedRuns.Count(r => r.Classification == TestClassification.UNSUPPORTED);
        int failed = cp.CompletedRuns.Count(r => r.Classification is TestClassification.FAIL or TestClassification.BLOCKED_BY_RUNTIME or TestClassification.INVALID_CONFIGURATION or TestClassification.INCONCLUSIVE);

        Console.WriteLine($"\nCampaign '{cp.CampaignId}' complete: total={cp.CompletedRuns.Count}/{cp.TotalPlannedRuns}, PASS={passed}, UNSUPPORTED={unsupported}, FAIL/OTHER={failed}");
        Console.WriteLine($"Artifacts written to: {outDir}");
        return failed == 0 ? 0 : 1;
    }

    private static int HandleCompare(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience compare <archiveDirA> <archiveDirB>");
            return 2;
        }

        var report = EvidenceReplayer.CompareArchives(args[0], args[1]);
        Console.WriteLine(JsonSerializer.Serialize(report, ResilienceJson.Pretty));
        return 0;
    }

    private static async Task<int> HandleReplayAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience replay <archiveDir> [--verify-only]");
            return 2;
        }

        string archiveDir = args[0];
        bool verifyOnly = args.Contains("--verify-only", StringComparer.OrdinalIgnoreCase);
        var paths = RepoLocator.Resolve();
        var res = await EvidenceReplayer.ReplayArchiveAsync(archiveDir, paths, verifyOnly);
        Console.WriteLine(JsonSerializer.Serialize(res, ResilienceJson.Pretty));
        return res.IntegrityValid && res.DeterministicMatch ? 0 : 1;
    }

    private static int HandleExport(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience export <sourceDir> --out <exportDir> [--format intelligence-lab|csv|json|all]");
            return 2;
        }

        string sourceDir = args[0];
        string outDir = Path.Combine(Directory.GetCurrentDirectory(), "exported_resilience");
        string format = "intelligence-lab";

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--format" && i + 1 < args.Length) format = args[++i];
        }

        int count = EvidenceReplayer.ExportArchives(sourceDir, outDir, format);
        Console.WriteLine($"Exported {count} verified evidence archive(s) to '{outDir}' (format={format}).");
        return count > 0 ? 0 : 1;
    }

    private static string DefaultScenariosDir()
    {
        try
        {
            var paths = RepoLocator.Resolve();
            return Path.Combine(paths.ResilienceLabRoot, "scenarios");
        }
        catch
        {
            return Path.Combine(Directory.GetCurrentDirectory(), "scenarios");
        }
    }

    private static List<string> CollectScenarioFiles(string path)
    {
        if (File.Exists(path)) return new List<string> { path };
        if (!Directory.Exists(path)) return new List<string>();
        return Directory.GetFiles(path, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int UnknownCommand(string cmd)
    {
        Console.Error.WriteLine($"Unknown command '{cmd}'.");
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            Hydronom System Resilience Lab CLI (hydronom-resilience)

            Commands:
              validate <scenario-or-dir>                    Validate scenario contracts & check production support
              list [dir] [--family X] [--supported-only]    List scenarios and capability support status
              run <scenario.json> [--seed N] [--out <dir>]  Run baseline + fault experiment with sealed evidence
              campaign <campaign.json> [--out <dir>] [--resume|--no-resume]
                                                            Execute resumable multi-seed/multi-scenario campaign
              compare <archiveA> <archiveB>                 Compare two sealed evidence archives
              replay <archiveDir> [--verify-only]           Verify checksums and deterministically replay archive
              export <sourceDir> --out <dir> [--format intelligence-lab|csv|json|all]
                                                            Export archives to CSV / Intelligence Lab bundle
            """);
    }
}
