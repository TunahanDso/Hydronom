using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Data.IntelligenceLab;

/// <summary>
/// Offline scientific telemetry and learning-lifecycle exporter conforming to:
/// - <c>research/intelligence-lab/docs/GEMINI_TELEMETRY_v1.0.md</c> (schema_version "1.0")
/// - <c>research/intelligence-lab/schemas/TrainingSession.json</c>
/// - <c>research/intelligence-lab/schemas/LearningEnergyLedger.json</c>
/// - <c>research/intelligence-lab/schemas/LearningModelArtifact.json</c>
///
/// Includes decomposed 7-category energy accounting, full reproducibility provenance
/// (producer git SHA, dirty working tree status, binary SHA-256 hashes, profile digests),
/// and optional full raw tick-by-tick gzipped JSONL audit archival.
/// Pure .NET data contract layer: introduces ZERO Python or Studio dependency into Hydronom.Runtime.
/// </summary>
public static class IntelligenceLabTelemetryExporter
{
    public const string TelemetrySchemaVersion = "1.0";

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public sealed record ReproducibilityProvenanceV1(
        string gitCommitSha,
        bool isDirtyWorkingTree,
        string runtimeDllSha256,
        string hydRustBinarySha256,
        IReadOnlyDictionary<string, string> profileDigestsByFamily,
        IReadOnlyList<int> seeds);

    public sealed record RawTickArchiveRowV1(
        string run_id,
        int tick,
        double simTimeSec,
        string correlationId,
        int runtimePid,
        int hydRustPid,
        string controlMode,
        string consumedIntentKind,
        string consumedIntentReason,
        double desiredFx, double desiredFy, double desiredFz, double desiredTz,
        double achievedFx, double achievedFy, double achievedFz, double achievedTz,
        double posX, double posY, double posZ,
        double? estX, double? estY, double? estZ,
        double yawDeg, double? estYawDeg,
        double energyStepWh,
        string activeTwinModelHash);

    public sealed record IntelligenceLabSampleV1(
        int tick,
        double simTimeSec,
        string correlationId,
        bool motionExpected,
        double? estX,
        double? estY,
        double? estZ,
        double energyStepWh,
        string controlMode,
        double? crossTrackErrorM,
        double? heldOutRmseM,
        double horizon,
        object? prediction,
        object truth,
        object? observation,
        object estimatedState,
        string activeTwinModelHash,
        object selectedDecision,
        object motionTarget,
        object hydroLinkCommand,
        object virtualOutput,
        object subsequentState,
        string missionOutcome);

    public sealed record IntelligenceLabRunRecordV1(
        string schema_version,
        string experiment_id,
        string run_id,
        string vehicle_id,
        string family,
        string profile_id,
        string profile_digest,
        string scenario_id,
        string scenario_digest,
        int seed,
        string learning_arm,
        string adt_mode,
        string model_hash,
        string? training_session_id,
        string amortization_policy,
        string git_commit_sha,
        string runtime_version,
        string provenance,
        string split,
        string training_set,
        string evaluation_set,
        object initial_state,
        object environment,
        object sensor_profile,
        double timestep,
        double budget,
        string terminalStatus,
        bool missionCompleted,
        int totalTicks,
        double missionDurationSec,
        int waypointsCompleted,
        int waypointsTotal,
        double totalPathLengthM,
        double finalDistanceToTargetM,
        double meanCrossTrackErrorM,
        double maxCrossTrackErrorM,
        int collisionCount,
        int hold_position_ticks,
        int unnecessary_hold_ticks,
        double energy_wh,
        double learning_cost_wh,
        double recovered_wh,
        string energy_basis,
        double heldOutPosRmseM,
        double heldOutYawRmseDeg,
        int runtimePid,
        int hydRustPid,
        int decisionTruthReadCount,
        int csharpAllocatorCallCount,
        int physicalOutputCount,
        bool acceptancePassed,
        string acceptanceReason,
        IReadOnlyList<IntelligenceLabSampleV1> samples);

    public sealed record TrainingSessionRecordV1(
        string TrainingSessionId,
        string kind,
        double LearningCostWh);

    public sealed record MissionLedgerEntryV1(
        string run_id,
        string ModelHashSha256,
        IReadOnlyList<string> session_ids,
        double energy_wh,
        double? baseline_wh);

    public sealed record LearningEnergyLedgerV1(
        IReadOnlyList<TrainingSessionRecordV1> sessions,
        IReadOnlyList<MissionLedgerEntryV1> missions);

    public sealed record LearningModelArtifactV1(
        string ModelId,
        string ModelVersion,
        string VehicleId,
        string VehicleFamily,
        string ModelHashSha256,
        string ProfileHashSha256,
        IReadOnlyDictionary<string, double> Parameters,
        IReadOnlyDictionary<string, string> ParameterUnits,
        IReadOnlyDictionary<string, double> ParameterUncertainty,
        string TrainingSessionId,
        string DatasetId,
        string ParentModelHashSha256,
        double TrainingDurationSec,
        double LearningCostWh,
        string SourceCommitSha);

    public sealed record PairwiseEnergyBucketV1(
        string category,
        int pair_count,
        double baseline_energy_wh,
        double candidate_energy_wh,
        double gross_energy_saving_wh,
        double mean_energy_saving_per_pair_wh,
        int baseline_completed_count,
        int candidate_completed_count,
        int completion_gain_count);

    public sealed record FamilyEnergyAccountingV1(
        string family,
        string adt_mode,
        string comparison,
        int pair_count,
        int both_completed_pairs,
        int baseline_failed_candidate_completed_pairs,
        int baseline_completed_candidate_failed_pairs,
        int both_failed_pairs,
        double candidate_mission_energy_wh,
        double unique_training_cost_wh,
        double candidate_net_energy_wh,
        double? energy_per_successful_mission_wh,
        double? energy_per_completed_waypoint_wh,
        double mean_candidate_duration_s,
        double mean_baseline_duration_s,
        int operational_completion_gain,
        double gross_energy_saving_all_pairs_wh,
        double energy_efficiency_gain_both_completed_wh,
        int? break_even_missions_both_completed,
        string break_even_status_both_completed,
        int? break_even_missions_all_pairs,
        string break_even_status_all_pairs);

    public sealed record DecomposedEnergyAccountingV1(
        string schema_version,
        string accounting_note,
        double total_unique_training_cost_wh,
        IReadOnlyList<PairwiseEnergyBucketV1> overall_seven_categories,
        IReadOnlyList<FamilyEnergyAccountingV1> per_family_breakdown);

    public static string ComputeCanonicalSha256Hex(string canonicalText)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalText ?? string.Empty));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static DecomposedEnergyAccountingV1 ComputeDecomposedEnergyAccounting(
        IReadOnlyList<IntelligenceLabRunRecordV1> runs,
        IReadOnlyList<TrainingSessionRecordV1> sessions)
    {
        var byKey = runs
            .GroupBy(r => (r.family, r.scenario_id, r.seed, r.adt_mode, r.learning_arm))
            .ToDictionary(g => g.Key, g => g.First());

        var sessionCostById = sessions
            .GroupBy(s => s.TrainingSessionId)
            .ToDictionary(g => g.Key, g => g.First().LearningCostWh);

        var fixedVsLearnedPairs = new List<(IntelligenceLabRunRecordV1 BaseRun, IntelligenceLabRunRecordV1 CandRun)>();
        var fixedVsPassivePairs = new List<(IntelligenceLabRunRecordV1 BaseRun, IntelligenceLabRunRecordV1 CandRun)>();
        var fixedVsActivePairs = new List<(IntelligenceLabRunRecordV1 BaseRun, IntelligenceLabRunRecordV1 CandRun)>();
        var passiveVsActivePairs = new List<(IntelligenceLabRunRecordV1 BaseRun, IntelligenceLabRunRecordV1 CandRun)>();

        var contexts = runs.Select(r => (r.family, r.scenario_id, r.seed, r.adt_mode)).Distinct().OrderBy(x => x.family).ThenBy(x => x.adt_mode).ThenBy(x => x.seed).ToArray();
        foreach (var ctx in contexts)
        {
            bool hasFixed = byKey.TryGetValue((ctx.family, ctx.scenario_id, ctx.seed, ctx.adt_mode, "Fixed"), out var rFix);
            bool hasPass = byKey.TryGetValue((ctx.family, ctx.scenario_id, ctx.seed, ctx.adt_mode, "Passive"), out var rPas);
            bool hasAct = byKey.TryGetValue((ctx.family, ctx.scenario_id, ctx.seed, ctx.adt_mode, "Active"), out var rAct);

            if (hasFixed && hasPass)
            {
                fixedVsLearnedPairs.Add((rFix!, rPas!));
                fixedVsPassivePairs.Add((rFix!, rPas!));
            }
            if (hasFixed && hasAct)
            {
                fixedVsLearnedPairs.Add((rFix!, rAct!));
                fixedVsActivePairs.Add((rFix!, rAct!));
            }
            if (hasPass && hasAct)
            {
                passiveVsActivePairs.Add((rPas!, rAct!));
            }
        }

        static PairwiseEnergyBucketV1 SummarizeBucket(string name, IEnumerable<(IntelligenceLabRunRecordV1 B, IntelligenceLabRunRecordV1 C)> pairs)
        {
            var list = pairs.ToList();
            double bWh = list.Sum(p => p.B.energy_wh);
            double cWh = list.Sum(p => p.C.energy_wh);
            double saving = bWh - cWh;
            int bComp = list.Count(p => p.B.missionCompleted);
            int cComp = list.Count(p => p.C.missionCompleted);
            return new PairwiseEnergyBucketV1(
                category: name,
                pair_count: list.Count,
                baseline_energy_wh: bWh,
                candidate_energy_wh: cWh,
                gross_energy_saving_wh: saving,
                mean_energy_saving_per_pair_wh: list.Count > 0 ? saving / list.Count : 0.0,
                baseline_completed_count: bComp,
                candidate_completed_count: cComp,
                completion_gain_count: cComp - bComp);
        }

        var sevenCategories = new[]
        {
            SummarizeBucket("1_both_completed", fixedVsLearnedPairs.Where(p => p.BaseRun.missionCompleted && p.CandRun.missionCompleted)),
            SummarizeBucket("2_baseline_failed_candidate_completed", fixedVsLearnedPairs.Where(p => !p.BaseRun.missionCompleted && p.CandRun.missionCompleted)),
            SummarizeBucket("3_baseline_completed_candidate_failed", fixedVsLearnedPairs.Where(p => p.BaseRun.missionCompleted && !p.CandRun.missionCompleted)),
            SummarizeBucket("4_both_failed", fixedVsLearnedPairs.Where(p => !p.BaseRun.missionCompleted && !p.CandRun.missionCompleted)),
            SummarizeBucket("5_fixed_vs_passive", fixedVsPassivePairs),
            SummarizeBucket("6_fixed_vs_active", fixedVsActivePairs),
            SummarizeBucket("7_passive_vs_active", passiveVsActivePairs)
        };

        var familyBreakdown = new List<FamilyEnergyAccountingV1>();
        var comparisons = new (string Label, List<(IntelligenceLabRunRecordV1 BaseRun, IntelligenceLabRunRecordV1 CandRun)> Pairs)[]
        {
            ("Fixed_vs_Passive", fixedVsPassivePairs),
            ("Fixed_vs_Active", fixedVsActivePairs),
            ("Passive_vs_Active", passiveVsActivePairs)
        };

        foreach (var (compLabel, compPairs) in comparisons)
        {
            foreach (var grp in compPairs.GroupBy(p => (p.BaseRun.family, p.BaseRun.adt_mode)).OrderBy(g => g.Key.family).ThenBy(g => g.Key.adt_mode))
            {
                var list = grp.ToList();
                var bothComp = list.Where(p => p.BaseRun.missionCompleted && p.CandRun.missionCompleted).ToList();
                int bFailCComp = list.Count(p => !p.BaseRun.missionCompleted && p.CandRun.missionCompleted);
                int bCompCFail = list.Count(p => p.BaseRun.missionCompleted && !p.CandRun.missionCompleted);
                int bothFail = list.Count(p => !p.BaseRun.missionCompleted && !p.CandRun.missionCompleted);

                double candMissionWh = list.Sum(p => p.CandRun.energy_wh);
                var uniqueSessIds = list
                    .Select(p => p.CandRun.training_session_id)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                double uniqueTrainWh = uniqueSessIds.Sum(id => sessionCostById.TryGetValue(id!, out var c) ? c : 0.0);
                double netWh = candMissionWh + uniqueTrainWh;

                int candSuccCount = list.Count(p => p.CandRun.missionCompleted);
                int candWpDone = list.Sum(p => p.CandRun.waypointsCompleted);
                double grossSavingAll = list.Sum(p => p.BaseRun.energy_wh - p.CandRun.energy_wh);
                double grossSavingBoth = bothComp.Sum(p => p.BaseRun.energy_wh - p.CandRun.energy_wh);

                static (int? Missions, string Status) ComputeBreakEven(double trainWh, double totalSavingWh, int count)
                {
                    if (count <= 0)
                        return (null, "no_comparable_pairs");
                    double avgSaving = totalSavingWh / count;
                    if (avgSaving <= 1e-9)
                        return (null, "no_energy_saving_break_even_not_applicable");
                    if (trainWh <= 1e-12)
                        return (0, "zero_training_cost_immediate");
                    return ((int)Math.Ceiling(trainWh / avgSaving), "projected");
                }

                var (beBoth, beBothStatus) = ComputeBreakEven(uniqueTrainWh, grossSavingBoth, bothComp.Count);
                var (beAll, beAllStatus) = ComputeBreakEven(uniqueTrainWh, grossSavingAll, list.Count);

                familyBreakdown.Add(new FamilyEnergyAccountingV1(
                    family: grp.Key.family,
                    adt_mode: grp.Key.adt_mode,
                    comparison: compLabel,
                    pair_count: list.Count,
                    both_completed_pairs: bothComp.Count,
                    baseline_failed_candidate_completed_pairs: bFailCComp,
                    baseline_completed_candidate_failed_pairs: bCompCFail,
                    both_failed_pairs: bothFail,
                    candidate_mission_energy_wh: candMissionWh,
                    unique_training_cost_wh: uniqueTrainWh,
                    candidate_net_energy_wh: netWh,
                    energy_per_successful_mission_wh: candSuccCount > 0 ? candMissionWh / candSuccCount : null,
                    energy_per_completed_waypoint_wh: candWpDone > 0 ? candMissionWh / candWpDone : null,
                    mean_candidate_duration_s: list.Average(p => p.CandRun.missionDurationSec),
                    mean_baseline_duration_s: list.Average(p => p.BaseRun.missionDurationSec),
                    operational_completion_gain: list.Count(p => p.CandRun.missionCompleted) - list.Count(p => p.BaseRun.missionCompleted),
                    gross_energy_saving_all_pairs_wh: grossSavingAll,
                    energy_efficiency_gain_both_completed_wh: grossSavingBoth,
                    break_even_missions_both_completed: beBoth,
                    break_even_status_both_completed: beBothStatus,
                    break_even_missions_all_pairs: beAll,
                    break_even_status_all_pairs: beAllStatus));
            }
        }

        double totalUniqueTrainWh = sessionCostById.Values.Sum();
        return new DecomposedEnergyAccountingV1(
            schema_version: TelemetrySchemaVersion,
            accounting_note: "Separates pure energy efficiency (1_both_completed) from operational completion-driven energy differences (2_baseline_failed_candidate_completed). Break-even is reported as not applicable whenever energy saving <= 0.",
            total_unique_training_cost_wh: totalUniqueTrainWh,
            overall_seven_categories: sevenCategories,
            per_family_breakdown: familyBreakdown);
    }

    public static void ExportCampaignBundle(
        string outputDirectory,
        IReadOnlyList<IntelligenceLabRunRecordV1> runs,
        IReadOnlyList<TrainingSessionRecordV1> sessions,
        IReadOnlyList<LearningModelArtifactV1> modelArtifacts,
        object? summaryMetadata = null,
        ReproducibilityProvenanceV1? reproducibility = null,
        IReadOnlyList<RawTickArchiveRowV1>? fullRawTicks = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(modelArtifacts);

        Directory.CreateDirectory(outputDirectory);

        // 1. GEMINI_TELEMETRY_v1.0 campaign JSON array (compact UTF-8, unrounded full-precision values!)
        File.WriteAllText(
            Path.Combine(outputDirectory, "telemetry_runs_v1.json"),
            JsonSerializer.Serialize(runs, CompactJson),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // 2. Separate LearningEnergyLedger.json (strictly schema-compatible with Pit Pit/Irmak CLI!)
        var baselineByKey = runs
            .Where(r => string.Equals(r.learning_arm, "Fixed", StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => (r.family, r.scenario_id, r.seed, r.adt_mode))
            .ToDictionary(g => g.Key, g => g.First().energy_wh);

        var ledgerMissions = runs
            .Where(r => !string.IsNullOrWhiteSpace(r.training_session_id) && IsHex64(r.model_hash))
            .Select(r => new MissionLedgerEntryV1(
                run_id: r.run_id,
                ModelHashSha256: r.model_hash.ToLowerInvariant(),
                session_ids: new[] { r.training_session_id! },
                energy_wh: Math.Max(0.0, r.energy_wh),
                baseline_wh: baselineByKey.TryGetValue((r.family, r.scenario_id, r.seed, r.adt_mode), out var bWh)
                    ? Math.Max(0.0, bWh)
                    : null))
            .ToArray();

        if (sessions.Count > 0 && ledgerMissions.Length > 0)
        {
            var ledger = new LearningEnergyLedgerV1(sessions, ledgerMissions);
            File.WriteAllText(
                Path.Combine(outputDirectory, "LearningEnergyLedger.json"),
                JsonSerializer.Serialize(ledger, PrettyJson),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        // 3. Decomposed 7-category energy accounting (standalone JSON + embedded in campaign_summary.json)
        var decomposedEnergy = ComputeDecomposedEnergyAccounting(runs, sessions);
        File.WriteAllText(
            Path.Combine(outputDirectory, "energy_accounting_decomposed.json"),
            JsonSerializer.Serialize(decomposedEnergy, PrettyJson),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // 4. Individual LearningModelArtifact JSON files matching LearningModelArtifact.json schema
        if (modelArtifacts.Count > 0)
        {
            string artifactsDir = Path.Combine(outputDirectory, "model_artifacts");
            Directory.CreateDirectory(artifactsDir);
            foreach (var art in modelArtifacts)
            {
                string safeName = SanitizeFileName($"{art.VehicleFamily}_{art.ModelId}_{art.ModelHashSha256[..Math.Min(12, art.ModelHashSha256.Length)]}.json");
                File.WriteAllText(
                    Path.Combine(artifactsDir, safeName),
                    JsonSerializer.Serialize(art, PrettyJson),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }

        // 5. Full raw tick-by-tick gzipped JSONL audit archive (every single tick of every run!)
        string? rawTicksArchiveFile = null;
        string? rawTicksArchiveSha256 = null;
        if (fullRawTicks is { Count: > 0 })
        {
            rawTicksArchiveFile = "raw_ticks_all_runs.jsonl.gz";
            string gzPath = Path.Combine(outputDirectory, rawTicksArchiveFile);
            using (var fs = File.Create(gzPath))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            using (var sw = new StreamWriter(gz, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                foreach (var row in fullRawTicks)
                    sw.WriteLine(JsonSerializer.Serialize(row, CompactJson));
            }
            using (var rs = File.OpenRead(gzPath))
                rawTicksArchiveSha256 = Convert.ToHexString(SHA256.HashData(rs)).ToLowerInvariant();
        }

        // 6. Raw CSV summary retaining ALL runs (both passed and failed — zero omissions!)
        var csv = new StringBuilder();
        csv.AppendLine("experiment_id,run_id,family,vehicle_id,profile_id,scenario_id,seed,learning_arm,adt_mode,model_hash,training_session_id,terminal_status,mission_completed,total_ticks,duration_s,wp_done,wp_total,path_m,final_dist_m,mean_xte_m,max_xte_m,collisions,hold_pos_ticks,unnec_hold_ticks,energy_wh,learning_cost_wh,energy_basis,heldout_pos_rmse_m,heldout_yaw_rmse_deg,runtime_pid,hydrust_pid,truth_reads,csharp_alloc,phys_out,acceptance_passed,acceptance_reason");
        foreach (var r in runs)
        {
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.experiment_id},{r.run_id},{r.family},{r.vehicle_id},{r.profile_id},{r.scenario_id},{r.seed},{r.learning_arm},{r.adt_mode},{r.model_hash},{r.training_session_id ?? ""},{r.terminalStatus},{r.missionCompleted},{r.totalTicks},{r.missionDurationSec},{r.waypointsCompleted},{r.waypointsTotal},{r.totalPathLengthM},{r.finalDistanceToTargetM},{r.meanCrossTrackErrorM},{r.maxCrossTrackErrorM},{r.collisionCount},{r.hold_position_ticks},{r.unnecessary_hold_ticks},{r.energy_wh},{r.learning_cost_wh},{r.energy_basis},{r.heldOutPosRmseM},{r.heldOutYawRmseDeg},{r.runtimePid},{r.hydRustPid},{r.decisionTruthReadCount},{r.csharpAllocatorCallCount},{r.physicalOutputCount},{r.acceptancePassed},{EscapeCsv(r.acceptanceReason)}"));
        }
        File.WriteAllText(
            Path.Combine(outputDirectory, "campaign_runs.csv"),
            csv.ToString(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // 7. Failed-runs ledger + summary statistics + provenance + decomposed energy
        var failedRuns = runs.Where(r => !r.acceptancePassed || !r.missionCompleted).ToArray();
        var perFamilySummary = runs
            .GroupBy(r => (r.family, r.learning_arm, r.adt_mode))
            .OrderBy(g => g.Key.family).ThenBy(g => g.Key.adt_mode).ThenBy(g => g.Key.learning_arm)
            .Select(g => new
            {
                family = g.Key.family,
                learning_arm = g.Key.learning_arm,
                adt_mode = g.Key.adt_mode,
                run_count = g.Count(),
                completed_count = g.Count(x => x.missionCompleted),
                acceptance_passed_count = g.Count(x => x.acceptancePassed),
                mean_duration_s = g.Average(x => x.missionDurationSec),
                mean_xte_m = g.Average(x => x.meanCrossTrackErrorM),
                mean_energy_wh = g.Average(x => x.energy_wh),
                mean_learning_cost_wh = g.Average(x => x.learning_cost_wh),
                mean_heldout_pos_rmse_m = g.Where(x => double.IsFinite(x.heldOutPosRmseM)).Select(x => x.heldOutPosRmseM).DefaultIfEmpty(double.NaN).Average(),
                total_collisions = g.Sum(x => x.collisionCount)
            })
            .ToArray();

        File.WriteAllText(
            Path.Combine(outputDirectory, "campaign_summary.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = TelemetrySchemaVersion,
                generatedUtc = DateTimeOffset.UtcNow,
                total_runs = runs.Count,
                completed_runs = runs.Count(r => r.missionCompleted),
                acceptance_passed_runs = runs.Count(r => r.acceptancePassed),
                failed_or_incomplete_runs = failedRuns.Length,
                unique_training_sessions = sessions.Count,
                raw_ticks_archive = rawTicksArchiveFile is null ? null : new
                {
                    file = rawTicksArchiveFile,
                    total_tick_rows = fullRawTicks!.Count,
                    sha256 = rawTicksArchiveSha256
                },
                reproducibility,
                metadata = summaryMetadata,
                decomposed_energy_accounting = decomposedEnergy,
                per_family_arm_mode = perFamilySummary,
                failed_runs = failedRuns.Select(f => new
                {
                    f.run_id,
                    f.family,
                    f.seed,
                    f.learning_arm,
                    f.adt_mode,
                    f.terminalStatus,
                    f.missionCompleted,
                    f.waypointsCompleted,
                    f.waypointsTotal,
                    f.finalDistanceToTargetM,
                    f.energy_wh,
                    f.acceptancePassed,
                    f.acceptanceReason
                }).ToArray()
            }, PrettyJson),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static bool IsHex64(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length == 64 && s.All(c =>
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

    private static string SanitizeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
        return sb.ToString();
    }

    private static string EscapeCsv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }
}
