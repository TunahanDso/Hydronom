using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Execution;

public sealed record ScenarioInventoryItem(
    string ScenarioId,
    string RelativePath,
    string VehicleFamily,
    string ExecutionMode,
    ScenarioInventoryCategory Category,
    string SupportStatus,
    string Notes);

public sealed record RegressionStageSummary(
    string StageName,
    string BaselineCommitSha,
    string CandidateCommitSha,
    int PlannedScenarioExecutions,
    int CompletedScenarioExecutions,
    int TotalBaselineSubRuns,
    int TotalFaultSubRuns,
    int TotalOsProcessLaunches,
    IReadOnlyDictionary<string, int> VerdictCounts,
    IReadOnlyList<VersionComparisonResult> Comparisons);

/// <summary>
/// HYD-RL-19 — Automated Regression Campaign Runner.
/// Inventories all scenarios by honest execution category and runs Stage A (7 Mavera x 3 seeds x 2 versions = 42 executions)
/// and Stage B (5 vehicle families across applicable supported faults x 2 versions), counting baseline/fault sub-runs
/// and real OS process launches transparently.
/// </summary>
public sealed class RegressionCampaignRunner
{
    public static IReadOnlyList<ScenarioInventoryItem> BuildInventory(string scenariosRoot)
    {
        var items = new List<ScenarioInventoryItem>();
        var files = Directory.GetFiles(scenariosRoot, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
            if (sc is null) continue;
            var cap = CapabilityMatrix.AssessScenario(sc);

            ScenarioInventoryCategory cat;
            if (!cap.IsSupported)
                cat = ScenarioInventoryCategory.Unsupported;
            else if (sc.Tags.Contains("production_bug", StringComparer.OrdinalIgnoreCase))
                cat = ScenarioInventoryCategory.Blocked;
            else if (sc.ExecutionMode.Equals("subsystem_simulation", StringComparison.OrdinalIgnoreCase))
                cat = ScenarioInventoryCategory.SimulationSubsystem;
            else if (sc.Tags.Contains("inconclusive_probe", StringComparer.OrdinalIgnoreCase))
                cat = ScenarioInventoryCategory.Blocked;
            else
                cat = ScenarioInventoryCategory.ProductionSil;

            items.Add(new ScenarioInventoryItem(
                ScenarioId: sc.ScenarioId,
                RelativePath: Path.GetRelativePath(scenariosRoot, file).Replace('\\', '/'),
                VehicleFamily: sc.VehicleFamily,
                ExecutionMode: sc.ExecutionMode,
                Category: cat,
                SupportStatus: cap.SupportStatus,
                Notes: cap.Reason));
        }

        return items;
    }

    public async Task<RegressionStageSummary> RunStageAsync(
        string stageName,
        IReadOnlyList<string> scenarioPaths,
        IReadOnlyList<int> seeds,
        string baselineRepoRoot,
        string candidateRepoRoot,
        string outputDirectory,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDirectory);
        var comparator = new VersionComparisonRunner();
        var results = new List<VersionComparisonResult>();

        int planned = scenarioPaths.Count * seeds.Count * 2; // 2 software versions per (scenario, seed)
        int totalBaselineSubRuns = 0;
        int totalFaultSubRuns = 0;
        int totalOsProcs = 0;

        string baseSha = RepoLocator.Resolve(baselineRepoRoot).GitCommitSha;
        string candSha = RepoLocator.Resolve(candidateRepoRoot).GitCommitSha;

        foreach (string scPath in scenarioPaths)
        {
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(scPath, Encoding.UTF8), ResilienceJson.Pretty)
                ?? throw new InvalidOperationException($"Failed to parse {scPath}");

            foreach (int seed in seeds)
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke($"[{stageName}] {sc.ScenarioId} ({sc.VehicleFamily}, seed={seed}) ...");
                var cmp = await comparator.CompareAsync(sc, baselineRepoRoot, candidateRepoRoot, seedOverride: seed, ct: ct);
                results.Add(cmp);

                totalBaselineSubRuns += (cmp.BaselineEvaluation.BaselineRun is not null ? 1 : 0) +
                                        (cmp.CandidateEvaluation.BaselineRun is not null ? 1 : 0);
                totalFaultSubRuns += (cmp.BaselineEvaluation.FaultRun is not null ? 1 : 0) +
                                     (cmp.CandidateEvaluation.FaultRun is not null ? 1 : 0);
                totalOsProcs += cmp.TotalOsProcessLaunches;

                onProgress?.Invoke($"[{stageName}] DONE {sc.ScenarioId}::s{seed} => {cmp.Verdict} (base={cmp.BaselineClassification}, cand={cmp.CandidateClassification}, procs={cmp.TotalOsProcessLaunches})");
            }
        }

        var verdictCounts = results
            .GroupBy(r => r.Verdict.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        var summary = new RegressionStageSummary(
            StageName: stageName,
            BaselineCommitSha: baseSha,
            CandidateCommitSha: candSha,
            PlannedScenarioExecutions: planned,
            CompletedScenarioExecutions: results.Count * 2,
            TotalBaselineSubRuns: totalBaselineSubRuns,
            TotalFaultSubRuns: totalFaultSubRuns,
            TotalOsProcessLaunches: totalOsProcs,
            VerdictCounts: verdictCounts,
            Comparisons: results);

        WriteStageReports(outputDirectory, summary);
        return summary;
    }

    private static void WriteStageReports(string outputDir, RegressionStageSummary summary)
    {
        var compact = new
        {
            summary.StageName,
            summary.BaselineCommitSha,
            summary.CandidateCommitSha,
            summary.PlannedScenarioExecutions,
            summary.CompletedScenarioExecutions,
            summary.TotalBaselineSubRuns,
            summary.TotalFaultSubRuns,
            summary.TotalOsProcessLaunches,
            summary.VerdictCounts,
            comparisons = summary.Comparisons.Select(c => new
            {
                c.ScenarioId,
                c.VehicleFamily,
                c.Seed,
                BaselineClassification = c.BaselineClassification.ToString(),
                CandidateClassification = c.CandidateClassification.ToString(),
                Verdict = c.Verdict.ToString(),
                c.VerdictReason,
                c.ProfileDigestChanged,
                c.ComparisonLimitations,
                c.BaselineSubRuns,
                c.CandidateSubRuns,
                c.TotalOsProcessLaunches,
                c.Dimensions
            }).ToArray()
        };

        File.WriteAllText(Path.Combine(outputDir, $"{summary.StageName}_summary.json"),
            JsonSerializer.Serialize(compact, ResilienceJson.Pretty), new UTF8Encoding(false));

        var csv = new StringBuilder();
        csv.AppendLine("scenario_id,family,seed,baseline_sha,candidate_sha,baseline_class,candidate_class,verdict,base_mission,cand_mission,pos_dev_m,energy_delta_wh,base_orphans,cand_orphans,os_processes,reason");
        foreach (var c in summary.Comparisons)
        {
            string reasonEsc = c.VerdictReason.Contains(',') || c.VerdictReason.Contains('"')
                ? $"\"{c.VerdictReason.Replace("\"", "\"\"")}\""
                : c.VerdictReason;
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{c.ScenarioId},{c.VehicleFamily},{c.Seed},{c.BaselineCommitSha[..Math.Min(8, c.BaselineCommitSha.Length)]},{c.CandidateCommitSha[..Math.Min(8, c.CandidateCommitSha.Length)]},{c.BaselineClassification},{c.CandidateClassification},{c.Verdict},{c.Dimensions.BaselineMissionOutcome},{c.Dimensions.CandidateMissionOutcome},{c.Dimensions.PositionDeviationBetweenVersionsM:F4},{c.Dimensions.EnergyDeltaWh:F6},{c.Dimensions.BaselineOrphanCount},{c.Dimensions.CandidateOrphanCount},{c.TotalOsProcessLaunches},{reasonEsc}"));
        }
        File.WriteAllText(Path.Combine(outputDir, $"{summary.StageName}_comparisons.csv"), csv.ToString(), new UTF8Encoding(false));
    }
}
