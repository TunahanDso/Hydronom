using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// HYD-RL-10 — Resume-capable automated campaign runner supporting multi-vehicle, multi-fault,
/// multi-seed execution with checkpoint persistence, independent per-dimension evidence states,
/// full commit/binary provenance, and structured CSV/JSON reporting.
/// </summary>
public sealed class CampaignOrchestrator
{
    private readonly ResolvedRepoPaths _paths;

    public CampaignOrchestrator(ResolvedRepoPaths paths)
    {
        _paths = paths;
    }

    public async Task<CampaignCheckpoint> RunCampaignAsync(
        string campaignFilePath,
        string outputDirectory,
        bool resume = true,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        string fullCampaignPath = Path.GetFullPath(campaignFilePath);
        string campaignDir = Path.GetDirectoryName(fullCampaignPath)!;
        var campaign = JsonSerializer.Deserialize<CampaignDefinition>(
            File.ReadAllText(fullCampaignPath, Encoding.UTF8), ResilienceJson.Pretty)
            ?? throw new InvalidOperationException($"Failed to parse campaign file '{fullCampaignPath}'.");

        Directory.CreateDirectory(outputDirectory);
        string checkpointPath = Path.Combine(outputDirectory, "checkpoint.json");
        string runsRoot = Path.Combine(outputDirectory, "runs");
        Directory.CreateDirectory(runsRoot);

        int totalPlanned = campaign.ScenarioFiles.Count * campaign.Seeds.Count;
        CampaignCheckpoint checkpoint;
        if (resume && File.Exists(checkpointPath))
        {
            checkpoint = JsonSerializer.Deserialize<CampaignCheckpoint>(
                File.ReadAllText(checkpointPath, Encoding.UTF8), ResilienceJson.Pretty)
                ?? NewCheckpoint(campaign.CampaignId, _paths.GitCommitSha, totalPlanned);
        }
        else
        {
            checkpoint = NewCheckpoint(campaign.CampaignId, _paths.GitCommitSha, totalPlanned);
        }

        var doneKeys = new HashSet<string>(checkpoint.CompletedRuns.Select(r => r.EntryKey), StringComparer.OrdinalIgnoreCase);
        var runner = new BaselineAndFaultRunner(_paths);

        foreach (string relScenario in campaign.ScenarioFiles)
        {
            string scenarioPath = Path.IsPathRooted(relScenario)
                ? relScenario
                : Path.GetFullPath(Path.Combine(campaignDir, relScenario));
            var scenario = JsonSerializer.Deserialize<ScenarioDefinition>(
                File.ReadAllText(scenarioPath, Encoding.UTF8), ResilienceJson.Pretty)
                ?? throw new InvalidOperationException($"Failed to parse scenario '{scenarioPath}'.");

            foreach (int seed in campaign.Seeds)
            {
                ct.ThrowIfCancellationRequested();
                string entryKey = $"{scenario.ScenarioId}::seed={seed}";
                if (doneKeys.Contains(entryKey))
                {
                    onProgress?.Invoke($"[SKIP-RESUME] {entryKey}");
                    continue;
                }

                onProgress?.Invoke($"[RUN] {scenario.ScenarioId} ({scenario.VehicleFamily}, seed={seed}) ...");
                var eval = await runner.ExecuteScenarioAsync(scenario, evidenceRootDir: runsRoot, seedOverride: seed, ct: ct);
                var indEv = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(scenario, eval);
                var primary = eval.FaultRun ?? eval.BaselineRun;

                var entry = new CampaignRunSummaryEntry(
                    EntryKey: entryKey,
                    ScenarioId: eval.ScenarioId,
                    VehicleFamily: eval.VehicleFamily,
                    Seed: eval.Seed,
                    Classification: eval.Classification,
                    MissionOutcome: eval.MissionOutcome,
                    FaultHandlingOutcome: eval.FaultHandlingOutcome,
                    ExecutionScope: eval.ExecutionScope,
                    AllFaultProofsProven: eval.FaultProofs.Count == 0 || eval.FaultProofs.All(p => p.AllThreeStagesProven),
                    SummaryReason: eval.SummaryReason,
                    EvidenceDirectory: eval.EvidenceDirectory is not null
                        ? Path.GetRelativePath(outputDirectory, eval.EvidenceDirectory).Replace('\\', '/')
                        : null,
                    SourceCommitSha: primary?.GitCommitSha ?? _paths.GitCommitSha,
                    ExecutionMode: scenario.ExecutionMode,
                    RunId: eval.ExperimentRunId,
                    TimestampUtc: primary?.FinishedUtc ?? DateTime.UtcNow,
                    InjectionEvidence: indEv.InjectionEvidence,
                    DetectionEvidence: indEv.DetectionEvidence,
                    ResponseEvidence: indEv.ResponseEvidence,
                    SafeHandlingEvidence: indEv.SafeHandlingEvidence,
                    RecoveryEvidence: indEv.RecoveryEvidence,
                    MissionCompletionEvidence: indEv.MissionCompletionEvidence,
                    RuntimeAssemblySha256: primary?.RuntimeAssemblySha256 ?? _paths.RuntimeDllSha256,
                    HydRustBinarySha256: primary?.HydRustBinarySha256 ?? _paths.HydRustExeSha256);

                checkpoint.CompletedRuns.Add(entry);
                doneKeys.Add(entryKey);
                checkpoint = checkpoint with { UpdatedUtc = DateTime.UtcNow };
                SaveCheckpointAndSummary(outputDirectory, checkpointPath, checkpoint);

                onProgress?.Invoke($"[DONE] {entryKey} => {eval.Classification} | mission={eval.MissionOutcome} | handling={eval.FaultHandlingOutcome} | inj={indEv.InjectionEvidence} det={indEv.DetectionEvidence} resp={indEv.ResponseEvidence} safe={indEv.SafeHandlingEvidence} rec={indEv.RecoveryEvidence} msn={indEv.MissionCompletionEvidence}");
            }
        }

        SaveCheckpointAndSummary(outputDirectory, checkpointPath, checkpoint);
        return checkpoint;
    }

    private static CampaignCheckpoint NewCheckpoint(string campaignId, string gitSha, int totalPlanned) => new()
    {
        CampaignId = campaignId,
        GitCommitSha = gitSha,
        StartedUtc = DateTime.UtcNow,
        UpdatedUtc = DateTime.UtcNow,
        TotalPlannedRuns = totalPlanned,
        CompletedRuns = new List<CampaignRunSummaryEntry>()
    };

    private static void SaveCheckpointAndSummary(string outputDir, string checkpointPath, CampaignCheckpoint checkpoint)
    {
        File.WriteAllText(checkpointPath, JsonSerializer.Serialize(checkpoint, ResilienceJson.Pretty), new UTF8Encoding(false));

        var counts = checkpoint.CompletedRuns
            .GroupBy(r => r.Classification.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        var summary = new
        {
            campaignId = checkpoint.CampaignId,
            gitCommitSha = checkpoint.GitCommitSha,
            startedUtc = checkpoint.StartedUtc,
            updatedUtc = checkpoint.UpdatedUtc,
            totalPlannedRuns = checkpoint.TotalPlannedRuns,
            completedRuns = checkpoint.CompletedRuns.Count,
            classificationCounts = counts,
            runs = checkpoint.CompletedRuns
        };
        File.WriteAllText(Path.Combine(outputDir, "campaign_summary.json"),
            JsonSerializer.Serialize(summary, ResilienceJson.Pretty), new UTF8Encoding(false));

        var csv = new StringBuilder();
        csv.AppendLine("scenario_id,vehicle_family,seed,classification,mission_outcome,fault_handling,execution_scope,three_stage_proof,injection_evidence,detection_evidence,response_evidence,safe_handling_evidence,recovery_evidence,mission_completion_evidence,source_commit_sha,execution_mode,run_id,timestamp_utc,runtime_assembly_sha256,hydrust_binary_sha256,summary_reason");
        foreach (var r in checkpoint.CompletedRuns)
        {
            string reasonEsc = r.SummaryReason.Contains(',') || r.SummaryReason.Contains('"')
                ? $"\"{r.SummaryReason.Replace("\"", "\"\"")}\""
                : r.SummaryReason;
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.ScenarioId},{r.VehicleFamily},{r.Seed},{r.Classification},{r.MissionOutcome},{r.FaultHandlingOutcome},{r.ExecutionScope},{r.AllFaultProofsProven},{r.InjectionEvidence},{r.DetectionEvidence},{r.ResponseEvidence},{r.SafeHandlingEvidence},{r.RecoveryEvidence},{r.MissionCompletionEvidence},{r.SourceCommitSha},{r.ExecutionMode},{r.RunId},{r.TimestampUtc?.ToString("O") ?? ""},{r.RuntimeAssemblySha256},{r.HydRustBinarySha256},{reasonEsc}"));
        }
        File.WriteAllText(Path.Combine(outputDir, "campaign_runs.csv"), csv.ToString(), new UTF8Encoding(false));
    }
}
