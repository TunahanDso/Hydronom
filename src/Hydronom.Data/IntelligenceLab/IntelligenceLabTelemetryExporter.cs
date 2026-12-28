using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
/// Pure .NET data contract layer: introduces ZERO Python or Studio dependency into Hydronom.Runtime.
/// Truth trajectories are recorded strictly for offline scientific evaluation — NEVER exposed to autonomy decision inputs.
/// </summary>
public static class IntelligenceLabTelemetryExporter
{
    public const string TelemetrySchemaVersion = "1.0";

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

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

    public static string ComputeCanonicalSha256Hex(string canonicalText)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalText ?? string.Empty));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static void ExportCampaignBundle(
        string outputDirectory,
        IReadOnlyList<IntelligenceLabRunRecordV1> runs,
        IReadOnlyList<TrainingSessionRecordV1> sessions,
        IReadOnlyList<LearningModelArtifactV1> modelArtifacts,
        object? summaryMetadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(modelArtifacts);

        Directory.CreateDirectory(outputDirectory);

        // 1. GEMINI_TELEMETRY_v1.0 campaign JSON array (unrounded full-precision values!)
        File.WriteAllText(
            Path.Combine(outputDirectory, "telemetry_runs_v1.json"),
            JsonSerializer.Serialize(runs, PrettyJson),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // 2. Separate LearningEnergyLedger.json (strictly schema-compatible, zero double-counting of shared sessions!)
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

        // 3. Individual LearningModelArtifact JSON files matching LearningModelArtifact.json schema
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

        // 4. Raw CSV summary retaining ALL runs (both passed and failed — zero omissions!)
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

        // 5. Failed-runs ledger + summary statistics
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
                metadata = summaryMetadata,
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
