using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Execution;

namespace Hydronom.ResilienceLab;

/// <summary>
/// HYD-RL-10 &amp; HYD-RL-22 — Hydronom System Resilience Lab Continuous Verification CLI (`hydronom-resilience`).
/// Package 01 commands: validate, list, run, campaign, compare, replay, export.
/// Package 02 commands: compare-versions, reproduce, minimize, determinism, monitor, timeline, coverage, regression.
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
                "compare-versions" => await HandleCompareVersionsAsync(rest),
                "reproduce" => await HandleReproduceAsync(rest),
                "minimize" => await HandleMinimizeAsync(rest),
                "determinism" => await HandleDeterminismAsync(rest),
                "monitor" => await HandleMonitorAsync(rest),
                "timeline" => await HandleTimelineAsync(rest),
                "coverage" => HandleCoverage(rest),
                "regression" => await HandleRegressionAsync(rest),
                "_host-worker" => await HandleHostWorkerAsync(rest),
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
            Console.WriteLine($"[VALID | {cap.SupportStatus,-11}] {sc!.ScenarioId,-50} family={sc.VehicleFamily,-8} mode={sc.ExecutionMode,-24} faults={sc.Faults.Count}");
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
        Console.WriteLine($"{"SCENARIO ID",-52} {"FAMILY",-8} {"MODE",-24} {"SUPPORT",-11} {"FAULTS"}");
        Console.WriteLine(new string('-', 120));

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
                Console.WriteLine($"{sc.ScenarioId,-52} {sc.VehicleFamily,-8} {sc.ExecutionMode,-24} {cap.SupportStatus,-11} {faultsStr}");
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
            Console.Error.WriteLine("Usage: hydronom-resilience run <scenario.json> [--seed N] [--out <dir>] [--repo-root <dir>]");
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
        if (!File.Exists(paths.LinkProxyDllPath))
        {
            var labPaths = RepoLocator.Resolve();
            if (File.Exists(labPaths.LinkProxyDllPath))
                paths = paths with { LinkProxyDllPath = labPaths.LinkProxyDllPath };
        }
        var scenario = LoadScenarioFile(scenarioFile);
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
            ProfileConfigMode = result.ProfileConfigMode.ToString(),
            result.ProfileModifiedFromOriginal,
            result.AddedAuxiliarySensors,
            result.RemovedSensors,
            result.SummaryReason,
            result.MissingContractGap,
            result.FaultProofs,
            result.Metrics,
            ResourceMetrics = (result.FaultRun ?? result.BaselineRun)?.ResourceMetrics,
            result.Violations,
            result.EvidenceDirectory
        }, ResilienceJson.Pretty));

        return result.Classification is TestClassification.PASS or TestClassification.UNSUPPORTED ? 0 : 1;
    }

    private static async Task<int> HandleCampaignAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience campaign <campaign.json> [--out <dir>] [--resume|--no-resume]");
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
        if (!File.Exists(paths.LinkProxyDllPath))
        {
            var labPaths = RepoLocator.Resolve();
            if (File.Exists(labPaths.LinkProxyDllPath))
                paths = paths with { LinkProxyDllPath = labPaths.LinkProxyDllPath };
        }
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

    private static async Task<int> HandleCompareVersionsAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience compare-versions <scenario.json> --baseline-repo <dir> --candidate-repo <dir> [--seed N] [--out <dir>]");
            return 2;
        }

        string scenarioFile = args[0];
        string? baselineRepo = null;
        string? candidateRepo = null;
        int? seed = null;
        string? outDir = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--baseline-repo" && i + 1 < args.Length) baselineRepo = args[++i];
            else if (args[i] == "--candidate-repo" && i + 1 < args.Length) candidateRepo = args[++i];
            else if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seed = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
        }

        if (string.IsNullOrWhiteSpace(baselineRepo) || string.IsNullOrWhiteSpace(candidateRepo))
        {
            Console.Error.WriteLine("Both --baseline-repo and --candidate-repo are required.");
            return 2;
        }

        var sc = LoadScenarioFile(scenarioFile);
        var runner = new VersionComparisonRunner();
        var cmp = await runner.CompareAsync(sc, baselineRepo, candidateRepo, seed, outDir);

        var summaryObj = new
        {
            cmp.ScenarioId,
            cmp.VehicleFamily,
            cmp.ExecutionMode,
            cmp.Seed,
            cmp.ScenarioDigestSha256,
            cmp.BaselineCommitSha,
            cmp.CandidateCommitSha,
            cmp.BaselineRuntimeAssemblySha256,
            cmp.CandidateRuntimeAssemblySha256,
            cmp.BaselineHydRustBinarySha256,
            cmp.CandidateHydRustBinarySha256,
            cmp.BaselineVehicleProfileDigest,
            cmp.CandidateVehicleProfileDigest,
            cmp.RuntimeIsolationVerified,
            BaselineClassification = cmp.BaselineClassification.ToString(),
            CandidateClassification = cmp.CandidateClassification.ToString(),
            Verdict = cmp.Verdict.ToString(),
            cmp.VerdictReason,
            cmp.ProfileDigestChanged,
            cmp.ComparisonLimitations,
            cmp.BaselineSubRuns,
            cmp.CandidateSubRuns,
            cmp.TotalOsProcessLaunches,
            cmp.Dimensions,
            cmp.BaselineEvidence,
            cmp.CandidateEvidence
        };
        string json = JsonSerializer.Serialize(summaryObj, ResilienceJson.Pretty);
        if (!string.IsNullOrWhiteSpace(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "version_comparison.json"), json, new UTF8Encoding(false));
        }

        Console.WriteLine(json);
        return cmp.Verdict is VersionComparisonVerdict.REGRESSED or VersionComparisonVerdict.INVALID_COMPARISON ? 1 : 0;
    }

    private static async Task<int> HandleReproduceAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience reproduce <scenario.json> [--seed N] [--out <dir>] [--repo-root <dir>]");
            return 2;
        }

        string scenarioFile = args[0];
        int? seed = null;
        string? outDir = null;
        string? repoRoot = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seed = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
        }

        var paths = RepoLocator.Resolve(repoRoot);
        var sc = LoadScenarioFile(scenarioFile);
        var runner = new BaselineAndFaultRunner(paths);
        var eval = await runner.ExecuteScenarioAsync(sc, outDir, seed);
        var sig = FailureMinimizer.ExtractSignature(eval);
        var timeline = FailureTimelineBuilder.Build(eval);

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            eval.ExperimentRunId,
            eval.ScenarioId,
            paths.GitCommitSha,
            eval.Seed,
            Signature = sig,
            TimelineEventCount = timeline.Events.Count,
            eval.SummaryReason,
            eval.Violations,
            eval.EvidenceDirectory
        }, ResilienceJson.Pretty));

        return 0;
    }

    private static async Task<int> HandleMinimizeAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience minimize <scenario.json> [--seed N] [--out <dir>] [--repo-root <dir>]");
            return 2;
        }

        string scenarioFile = args[0];
        int? seed = null;
        string? outDir = null;
        string? repoRoot = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seed = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
        }

        var paths = RepoLocator.Resolve(repoRoot);
        var sc = LoadScenarioFile(scenarioFile);
        var minimizer = new FailureMinimizer(paths);
        var report = await minimizer.MinimizeAsync(sc, seed, outDir);

        Console.WriteLine(JsonSerializer.Serialize(report, ResilienceJson.Pretty));
        return report.MinimizedReproducesSameSignature ? 0 : 1;
    }

    private static async Task<int> HandleDeterminismAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience determinism <scenario.json> [--runs N] [--seed N] [--out <file>]");
            return 2;
        }

        string scenarioFile = args[0];
        int runs = 2;
        int? seed = null;
        string? outFile = null;
        string? repoRoot = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--runs" && i + 1 < args.Length && int.TryParse(args[++i], out int r)) runs = r;
            else if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seed = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outFile = args[++i];
            else if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
        }

        var paths = RepoLocator.Resolve(repoRoot);
        var sc = LoadScenarioFile(scenarioFile);
        var verifier = new DeterminismVerifier(paths);
        var report = await verifier.VerifyAsync(sc, runs, seed);

        string json = JsonSerializer.Serialize(report, ResilienceJson.Pretty);
        if (!string.IsNullOrWhiteSpace(outFile))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outFile));
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outFile, json, new UTF8Encoding(false));
        }

        Console.WriteLine(json);
        return report.IsDeterministic ? 0 : 1;
    }

    private static async Task<int> HandleMonitorAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience monitor <scenario.json> [--seed N] [--out <dir>] [--repo-root <dir>]");
            return 2;
        }

        string scenarioFile = args[0];
        int? seed = null;
        string? outDir = null;
        string? repoRoot = null;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seed = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
        }

        var paths = RepoLocator.Resolve(repoRoot);
        var sc = LoadScenarioFile(scenarioFile);
        var runner = new BaselineAndFaultRunner(paths);
        var eval = await runner.ExecuteScenarioAsync(sc, outDir, seed);

        var report = new
        {
            eval.ExperimentRunId,
            eval.ScenarioId,
            eval.VehicleFamily,
            eval.Seed,
            Classification = eval.Classification.ToString(),
            BaselineResourceMetrics = eval.BaselineRun?.ResourceMetrics,
            FaultResourceMetrics = eval.FaultRun?.ResourceMetrics,
            eval.EvidenceDirectory
        };
        string json = JsonSerializer.Serialize(report, ResilienceJson.Pretty);
        if (!string.IsNullOrWhiteSpace(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "resource_monitor.json"), json, new UTF8Encoding(false));
        }
        Console.WriteLine(json);
        return eval.Classification is TestClassification.PASS or TestClassification.UNSUPPORTED ? 0 : 1;
    }

    private static async Task<int> HandleTimelineAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hydronom-resilience timeline <archiveDir-or-scenario.json> [--seed N] [--out <file>]");
            return 2;
        }

        string target = args[0];
        int? seed = null;
        string? outFile = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && int.TryParse(args[++i], out int s)) seed = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outFile = args[++i];
        }

        string json;
        if (Directory.Exists(target) && File.Exists(Path.Combine(target, "failure_timeline.json")))
        {
            json = File.ReadAllText(Path.Combine(target, "failure_timeline.json"), Encoding.UTF8);
        }
        else if (File.Exists(target))
        {
            var paths = RepoLocator.Resolve();
            var sc = LoadScenarioFile(target);
            var runner = new BaselineAndFaultRunner(paths);
            var eval = await runner.ExecuteScenarioAsync(sc, seedOverride: seed);
            var timeline = FailureTimelineBuilder.Build(eval);
            json = JsonSerializer.Serialize(timeline, ResilienceJson.Pretty);
        }
        else
        {
            Console.Error.WriteLine($"Target archive or scenario not found: '{target}'.");
            return 2;
        }

        if (!string.IsNullOrWhiteSpace(outFile))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outFile));
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outFile, json, new UTF8Encoding(false));
        }

        Console.WriteLine(json);
        return 0;
    }

    private static int HandleCoverage(string[] args)
    {
        string scenariosDir = DefaultScenariosDir();
        string? resultsDir = null;
        string? outDir = null;
        string? targetCommitSha = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--scenarios" && i + 1 < args.Length) scenariosDir = args[++i];
            else if (args[i] == "--results" && i + 1 < args.Length) resultsDir = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--commit" && i + 1 < args.Length) targetCommitSha = args[++i];
            else if (!args[i].StartsWith('-')) scenariosDir = args[i];
        }

        var paths = RepoLocator.Resolve();
        string effectiveCommit = string.IsNullOrWhiteSpace(targetCommitSha) ? paths.GitCommitSha : targetCommitSha;
        resultsDir ??= Path.Combine(paths.ResilienceLabRoot, "docs", "pilot-results");
        var report = FaultCoverageMatrixBuilder.Build(scenariosDir, effectiveCommit, resultsDir);

        if (!string.IsNullOrWhiteSpace(outDir))
            FaultCoverageMatrixBuilder.WriteReports(outDir, report);

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            report.GeneratedUtc,
            report.TargetCommitSha,
            report.TotalDefinedRows,
            report.SupportedRows,
            report.UnsupportedRows,
            report.ExecutedRows,
            report.InjectionVerifiedRows,
            report.DetectionVerifiedRows,
            report.ResponseVerifiedRows,
            report.SafeHandlingVerifiedRows,
            report.RecoveryVerifiedRows,
            report.MissionCompletionVerifiedRows,
            report.NotApplicableEvidenceRows,
            report.InconclusiveOrConflictingRows,
            report.RegressionProtectedRows,
            report.OverallVerifiedCoverageOfAllDefinedPercent,
            report.SupportedVerifiedCoveragePercent
        }, ResilienceJson.Pretty));

        return 0;
    }

    private static async Task<int> HandleRegressionAsync(string[] args)
    {
        string? baselineRepo = null;
        string? candidateRepo = null;
        string stage = "A";
        bool requirePinnedCandidate = false;
        string outDir = Path.Combine(Directory.GetCurrentDirectory(), $"regression_out_{DateTime.UtcNow:yyyyMMdd_HHmmss}");

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--baseline-repo" && i + 1 < args.Length) baselineRepo = args[++i];
            else if (args[i] == "--candidate-repo" && i + 1 < args.Length) candidateRepo = args[++i];
            else if (args[i] == "--stage" && i + 1 < args.Length) stage = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--require-pinned-candidate") requirePinnedCandidate = true;
        }

        if (string.IsNullOrWhiteSpace(baselineRepo) || string.IsNullOrWhiteSpace(candidateRepo))
        {
            Console.Error.WriteLine("Usage: hydronom-resilience regression --baseline-repo <dir> --candidate-repo <dir> [--stage A|B|all] [--require-pinned-candidate] [--out <dir>]");
            return 2;
        }

        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        var regRunner = new RegressionCampaignRunner();

        // Always emit full inventory JSON
        Directory.CreateDirectory(outDir);
        var inventory = RegressionCampaignRunner.BuildInventory(scRoot);
        File.WriteAllText(Path.Combine(outDir, "scenario_inventory.json"),
            JsonSerializer.Serialize(inventory, ResilienceJson.Pretty), new UTF8Encoding(false));

        int exitCode = 0;
        var threeSeeds = new[] { 1337, 2026, 4096 };

        if (stage.Equals("A", StringComparison.OrdinalIgnoreCase) || stage.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            var stageAScenarios = new[]
            {
                "mavera/mavera_pilot_01_normal.json",
                "mavera/mavera_pilot_02_gps_loss.json",
                "mavera/mavera_pilot_03_delayed_sensor.json",
                "mavera/mavera_pilot_04_low_energy.json",
                "mavera/mavera_pilot_05_link_interruption.json",
                "mavera/mavera_pilot_06_cross_current.json",
                "mavera/mavera_pilot_07_shutdown_restart.json"
            }.Select(r => Path.Combine(scRoot, r)).ToArray();

            var sumA = await regRunner.RunStageAsync("stage_a_mavera_42", stageAScenarios, threeSeeds,
                baselineRepo, candidateRepo, outDir, requirePinnedCandidate, msg => Console.WriteLine(msg));
            Console.WriteLine($"[Stage A] executions={sumA.CompletedScenarioExecutions}/{sumA.PlannedScenarioExecutions} baseSub={sumA.TotalBaselineSubRuns} faultSub={sumA.TotalFaultSubRuns} osProcs={sumA.TotalOsProcessLaunches} verdicts={JsonSerializer.Serialize(sumA.VerdictCounts)}");
            if (sumA.VerdictCounts.TryGetValue("REGRESSED", out int regA) && regA > 0) exitCode = 1;
            if (sumA.VerdictCounts.TryGetValue("INVALID_COMPARISON", out int invA) && invA > 0) exitCode = 1;
        }

        if (stage.Equals("B", StringComparison.OrdinalIgnoreCase) || stage.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            var stageBScenarios = new[]
            {
                "mavera/mavera_pilot_06_cross_current.json",
                "derun/derun_underwater_current.json",
                "arazi/arazi_ground_slip.json",
                "demirag/demirag_crosswind_and_payload.json",
                "yelkin/yelkin_reduced_and_oscillating_wind.json"
            }.Select(r => Path.Combine(scRoot, r)).ToArray();

            var sumB = await regRunner.RunStageAsync("stage_b_five_family_3seed", stageBScenarios, threeSeeds,
                baselineRepo, candidateRepo, outDir, requirePinnedCandidate, msg => Console.WriteLine(msg));
            Console.WriteLine($"[Stage B] executions={sumB.CompletedScenarioExecutions}/{sumB.PlannedScenarioExecutions} baseSub={sumB.TotalBaselineSubRuns} faultSub={sumB.TotalFaultSubRuns} osProcs={sumB.TotalOsProcessLaunches} verdicts={JsonSerializer.Serialize(sumB.VerdictCounts)}");
            foreach (var f in sumB.FamilySummaries)
            {
                Console.WriteLine($"  [Family:{f.VehicleFamily}] seeds=[{string.Join(",", f.Seeds)}] exec={f.ScenarioExecutions} procs={f.OsProcessLaunches} msnComp={f.BaselineMissionCompleted}->{f.CandidateMissionCompleted} timeout={f.BaselineMissionTimeout}->{f.CandidateMissionTimeout} failClosed={f.BaselineSafeFailClosed}->{f.CandidateSafeFailClosed} recov={f.BaselineRecovered}->{f.CandidateRecovered} regressed={f.RegressedCount} verdicts={JsonSerializer.Serialize(f.VerdictCounts)}");
            }
            if (sumB.VerdictCounts.TryGetValue("REGRESSED", out int regB) && regB > 0) exitCode = 1;
            if (sumB.VerdictCounts.TryGetValue("INVALID_COMPARISON", out int invB) && invB > 0) exitCode = 1;
        }

        return exitCode;
    }

    private static async Task<int> HandleHostWorkerAsync(string[] args)
    {
        string? repoRoot = null;
        string? scenarioFile = null;
        string role = "baseline";
        string runId = "worker_run";
        bool applyFaults = false;
        string? outFile = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--repo-root" && i + 1 < args.Length) repoRoot = args[++i];
            else if (args[i] == "--scenario" && i + 1 < args.Length) scenarioFile = args[++i];
            else if (args[i] == "--role" && i + 1 < args.Length) role = args[++i];
            else if (args[i] == "--run-id" && i + 1 < args.Length) runId = args[++i];
            else if (args[i] == "--apply-faults" && i + 1 < args.Length) applyFaults = bool.TryParse(args[++i], out var b) && b;
            else if (args[i] == "--out" && i + 1 < args.Length) outFile = args[++i];
        }

        if (string.IsNullOrWhiteSpace(repoRoot) || string.IsNullOrWhiteSpace(scenarioFile) || string.IsNullOrWhiteSpace(outFile))
        {
            Console.Error.WriteLine("Missing required _host-worker arguments.");
            return 2;
        }

        var paths = RepoLocator.Resolve(repoRoot);
        if (!File.Exists(paths.LinkProxyDllPath))
        {
            var labPaths = RepoLocator.Resolve();
            if (File.Exists(labPaths.LinkProxyDllPath))
                paths = paths with { LinkProxyDllPath = labPaths.LinkProxyDllPath };
        }
        var scenario = LoadScenarioFile(scenarioFile);
        var profile = RepoLocator.LoadVehicleProfile(paths.ProfilesRoot, scenario.VehicleProfile);
        var runner = new RuntimeHostHydRustRunner(paths);
        var record = await runner.RunSingleHostAsync(scenario, profile, applyFaults, role, runId, CancellationToken.None);

        File.WriteAllText(outFile, JsonSerializer.Serialize(record, ResilienceJson.Pretty), new UTF8Encoding(false));
        return record.RuntimeIsolationVerified && record.RealRuntimeOutputObserved ? 0 : 1;
    }

    private static ScenarioDefinition LoadScenarioFile(string path) =>
        JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(path, Encoding.UTF8), ResilienceJson.Pretty)
        ?? throw new InvalidOperationException($"Failed to deserialize scenario JSON '{path}'.");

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
            Hydronom System Resilience Lab Continuous Verification CLI (hydronom-resilience)

            Package 01 Commands:
              validate <scenario-or-dir>                    Validate scenario contracts & check production support
              list [dir] [--family X] [--supported-only]    List scenarios and capability support status
              run <scenario.json> [--seed N] [--out <dir>]  Run baseline + fault experiment with sealed evidence
              campaign <campaign.json> [--out <dir>] [--resume|--no-resume]
                                                            Execute resumable multi-seed/multi-scenario campaign
              compare <archiveA> <archiveB>                 Compare two sealed evidence archives
              replay <archiveDir> [--verify-only]           Verify checksums and deterministically replay archive
              export <sourceDir> --out <dir> [--format intelligence-lab|csv|json|all]
                                                            Export archives to CSV / Intelligence Lab bundle

            Package 02 Continuous Verification Commands:
              compare-versions <scenario.json> --baseline-repo <dir> --candidate-repo <dir> [--seed N] [--out <dir>]
              reproduce <scenario.json> [--seed N] [--out <dir>] [--repo-root <dir>]
              minimize <scenario.json> [--seed N] [--out <dir>] [--repo-root <dir>]
              determinism <scenario.json> [--runs N] [--seed N] [--out <file>]
              monitor <scenario.json> [--seed N] [--out <dir>]
              timeline <archiveDir-or-scenario.json> [--seed N] [--out <file>]
              coverage [scenariosDir] [--results <dir>] [--out <dir>]
              regression --baseline-repo <dir> --candidate-repo <dir> [--stage A|B|all] [--out <dir>]
            """);
    }
}
