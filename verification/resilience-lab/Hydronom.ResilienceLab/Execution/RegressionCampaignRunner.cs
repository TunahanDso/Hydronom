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

public sealed record FamilyRegressionSummary(
    string VehicleFamily,
    int SeedCount,
    int ScenarioExecutions,
    int BaselineSubRuns,
    int FaultSubRuns,
    int OsProcessLaunches,
    IReadOnlyDictionary<string, int> VerdictCounts,
    IReadOnlyList<int> Seeds,
    int BaselineMissionCompleted = 0,
    int CandidateMissionCompleted = 0,
    int BaselineMissionTimeout = 0,
    int CandidateMissionTimeout = 0,
    int BaselineSafeFailClosed = 0,
    int CandidateSafeFailClosed = 0,
    int BaselineRecovered = 0,
    int CandidateRecovered = 0,
    int RegressedCount = 0);

public sealed record RegressionStageSummary(
    string StageName,
    DateTime GeneratedUtc,
    string BaselineCommitSha,
    string CandidateCommitSha,
    bool CandidateCommitPinnedDetached,
    string CandidateHeadRefDescription,
    string BaselineRuntimeAssemblySha256,
    string CandidateRuntimeAssemblySha256,
    string BaselineHydRustBinarySha256,
    string CandidateHydRustBinarySha256,
    int PlannedScenarioExecutions,
    int CompletedScenarioExecutions,
    int TotalBaselineSubRuns,
    int TotalFaultSubRuns,
    int TotalOsProcessLaunches,
    IReadOnlyDictionary<string, int> VerdictCounts,
    IReadOnlyList<FamilyRegressionSummary> FamilySummaries,
    IReadOnlyList<VersionComparisonResult> Comparisons);

/// <summary>
/// HYD-RL-19 — Automated Regression Campaign Runner.
/// Inventories all scenarios by honest execution category and runs Stage A (7 Mavera x 3 seeds x 2 versions = 42 executions)
/// and Stage B (5 vehicle families x 3 seeds [1337, 2026, 4096] x 2 versions = 30 executions), reporting per-family summaries,
/// baseline/fault sub-runs, real OS process launches, binary SHA-256 digests, and pinned candidate commit provenance.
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
        bool requirePinnedCandidate = false,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDirectory);
        var basePaths = RepoLocator.Resolve(baselineRepoRoot);
        var candPaths = RepoLocator.Resolve(candidateRepoRoot);

        if (requirePinnedCandidate && !candPaths.IsDetachedHead)
        {
            throw new InvalidOperationException(
                $"Candidate repository '{candPaths.GitCommitSha}' is checked out on a moving branch ref ('{candPaths.HeadRefDescription}'). " +
                "Pin the candidate worktree to a detached commit SHA before running a regression campaign.");
        }

        var comparator = new VersionComparisonRunner();
        var results = new List<VersionComparisonResult>();

        int planned = scenarioPaths.Count * seeds.Count * 2;
        int totalBaselineSubRuns = 0;
        int totalFaultSubRuns = 0;
        int totalOsProcs = 0;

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

                totalBaselineSubRuns += (cmp.BaselineEvaluation?.BaselineRun is not null ? 1 : 0) +
                                        (cmp.CandidateEvaluation?.BaselineRun is not null ? 1 : 0);
                totalFaultSubRuns += (cmp.BaselineEvaluation?.FaultRun is not null ? 1 : 0) +
                                     (cmp.CandidateEvaluation?.FaultRun is not null ? 1 : 0);
                totalOsProcs += cmp.TotalOsProcessLaunches;

                onProgress?.Invoke($"[{stageName}] DONE {sc.ScenarioId}::s{seed} => {cmp.Verdict} " +
                                   $"(base={cmp.BaselineClassification}, cand={cmp.CandidateClassification}, " +
                                   $"iso={cmp.RuntimeIsolationVerified}, procs={cmp.TotalOsProcessLaunches})");
            }
        }

        var verdictCounts = results
            .GroupBy(r => r.Verdict.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        var familySummaries = results
            .GroupBy(r => r.VehicleFamily)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FamilyRegressionSummary(
                VehicleFamily: g.Key,
                SeedCount: g.Select(x => x.Seed).Distinct().Count(),
                ScenarioExecutions: g.Count() * 2,
                BaselineSubRuns: g.Sum(x => (x.BaselineEvaluation?.BaselineRun is not null ? 1 : 0) + (x.CandidateEvaluation?.BaselineRun is not null ? 1 : 0)),
                FaultSubRuns: g.Sum(x => (x.BaselineEvaluation?.FaultRun is not null ? 1 : 0) + (x.CandidateEvaluation?.FaultRun is not null ? 1 : 0)),
                OsProcessLaunches: g.Sum(x => x.TotalOsProcessLaunches),
                VerdictCounts: g.GroupBy(x => x.Verdict.ToString()).ToDictionary(vg => vg.Key, vg => vg.Count()),
                Seeds: g.Select(x => x.Seed).Distinct().OrderBy(s => s).ToArray(),
                BaselineMissionCompleted: g.Count(x => x.Dimensions.BaselineMissionOutcome == "MissionCompleted"),
                CandidateMissionCompleted: g.Count(x => x.Dimensions.CandidateMissionOutcome == "MissionCompleted"),
                BaselineMissionTimeout: g.Count(x => x.Dimensions.BaselineMissionOutcome == "MissionTimeout"),
                CandidateMissionTimeout: g.Count(x => x.Dimensions.CandidateMissionOutcome == "MissionTimeout"),
                BaselineSafeFailClosed: g.Count(x => x.Dimensions.BaselineFaultResponse == "SafeFailClosed"),
                CandidateSafeFailClosed: g.Count(x => x.Dimensions.CandidateFaultResponse == "SafeFailClosed"),
                BaselineRecovered: g.Count(x => x.Dimensions.BaselineFaultResponse == "Recovered"),
                CandidateRecovered: g.Count(x => x.Dimensions.CandidateFaultResponse == "Recovered"),
                RegressedCount: g.Count(x => x.Verdict == VersionComparisonVerdict.REGRESSED)))
            .ToArray();

        var summary = new RegressionStageSummary(
            StageName: stageName,
            GeneratedUtc: DateTime.UtcNow,
            BaselineCommitSha: basePaths.GitCommitSha,
            CandidateCommitSha: candPaths.GitCommitSha,
            CandidateCommitPinnedDetached: candPaths.IsDetachedHead,
            CandidateHeadRefDescription: candPaths.HeadRefDescription,
            BaselineRuntimeAssemblySha256: basePaths.RuntimeDllSha256,
            CandidateRuntimeAssemblySha256: candPaths.RuntimeDllSha256,
            BaselineHydRustBinarySha256: basePaths.HydRustExeSha256,
            CandidateHydRustBinarySha256: candPaths.HydRustExeSha256,
            PlannedScenarioExecutions: planned,
            CompletedScenarioExecutions: results.Count * 2,
            TotalBaselineSubRuns: totalBaselineSubRuns,
            TotalFaultSubRuns: totalFaultSubRuns,
            TotalOsProcessLaunches: totalOsProcs,
            VerdictCounts: verdictCounts,
            FamilySummaries: familySummaries,
            Comparisons: results);

        WriteStageReports(outputDirectory, summary);
        return summary;
    }

    private static void WriteStageReports(string outputDir, RegressionStageSummary summary)
    {
        var compact = new
        {
            summary.StageName,
            summary.GeneratedUtc,
            summary.BaselineCommitSha,
            summary.CandidateCommitSha,
            summary.CandidateCommitPinnedDetached,
            summary.CandidateHeadRefDescription,
            summary.BaselineRuntimeAssemblySha256,
            summary.CandidateRuntimeAssemblySha256,
            summary.BaselineHydRustBinarySha256,
            summary.CandidateHydRustBinarySha256,
            summary.PlannedScenarioExecutions,
            summary.CompletedScenarioExecutions,
            summary.TotalBaselineSubRuns,
            summary.TotalFaultSubRuns,
            summary.TotalOsProcessLaunches,
            summary.VerdictCounts,
            summary.FamilySummaries,
            comparisons = summary.Comparisons.Select(c => new
            {
                c.ScenarioId,
                c.VehicleFamily,
                c.ExecutionMode,
                c.Seed,
                c.TimestampUtc,
                c.ScenarioDigestSha256,
                c.BaselineRuntimeAssemblySha256,
                c.CandidateRuntimeAssemblySha256,
                c.BaselineHydRustBinarySha256,
                c.CandidateHydRustBinarySha256,
                c.BaselineVehicleProfileDigest,
                c.CandidateVehicleProfileDigest,
                c.RuntimeIsolationVerified,
                BaselineClassification = c.BaselineClassification.ToString(),
                CandidateClassification = c.CandidateClassification.ToString(),
                Verdict = c.Verdict.ToString(),
                c.VerdictReason,
                c.ProfileDigestChanged,
                c.ComparisonLimitations,
                c.BaselineSubRuns,
                c.CandidateSubRuns,
                c.TotalOsProcessLaunches,
                c.Dimensions,
                c.BaselineEvidence,
                c.CandidateEvidence
            }).ToArray()
        };

        File.WriteAllText(Path.Combine(outputDir, $"{summary.StageName}_summary.json"),
            JsonSerializer.Serialize(compact, ResilienceJson.Pretty), new UTF8Encoding(false));

        var csv = new StringBuilder();
        csv.AppendLine("scenario_id,family,execution_mode,seed,baseline_sha,candidate_sha,baseline_class,candidate_class,verdict,isolation_verified,base_runtime_sha12,cand_runtime_sha12,base_hydrust_sha12,cand_hydrust_sha12,cand_inj_ev,cand_det_ev,cand_resp_ev,cand_safe_ev,cand_rec_ev,cand_msn_ev,base_mission,cand_mission,pos_dev_m,energy_delta_wh,base_orphans,cand_orphans,os_processes,reason");
        foreach (var c in summary.Comparisons)
        {
            string reasonEsc = c.VerdictReason.Contains(',') || c.VerdictReason.Contains('"')
                ? $"\"{c.VerdictReason.Replace("\"", "\"\"")}\""
                : c.VerdictReason;
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{c.ScenarioId},{c.VehicleFamily},{c.ExecutionMode},{c.Seed},{Short(c.BaselineCommitSha, 8)},{Short(c.CandidateCommitSha, 8)},{c.BaselineClassification},{c.CandidateClassification},{c.Verdict},{c.RuntimeIsolationVerified},{Short(c.BaselineRuntimeAssemblySha256, 12)},{Short(c.CandidateRuntimeAssemblySha256, 12)},{Short(c.BaselineHydRustBinarySha256, 12)},{Short(c.CandidateHydRustBinarySha256, 12)},{c.CandidateEvidence.InjectionEvidence},{c.CandidateEvidence.DetectionEvidence},{c.CandidateEvidence.ResponseEvidence},{c.CandidateEvidence.SafeHandlingEvidence},{c.CandidateEvidence.RecoveryEvidence},{c.CandidateEvidence.MissionCompletionEvidence},{c.Dimensions.BaselineMissionOutcome},{c.Dimensions.CandidateMissionOutcome},{c.Dimensions.PositionDeviationBetweenVersionsM:F4},{c.Dimensions.EnergyDeltaWh:F6},{c.Dimensions.BaselineOrphanCount},{c.Dimensions.CandidateOrphanCount},{c.TotalOsProcessLaunches},{reasonEsc}"));
        }
        File.WriteAllText(Path.Combine(outputDir, $"{summary.StageName}_comparisons.csv"), csv.ToString(), new UTF8Encoding(false));
    }

    private static string Short(string s, int n) => string.IsNullOrEmpty(s) ? "" : s[..Math.Min(n, s.Length)];
}
