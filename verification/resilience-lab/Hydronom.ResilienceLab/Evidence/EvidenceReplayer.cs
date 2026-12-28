using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Hydronom.ResilienceLab.Metrics;

namespace Hydronom.ResilienceLab.Evidence;

public sealed record ReplayVerificationResult(
    bool IntegrityValid,
    bool DeterministicMatch,
    string OriginalClassification,
    string? ReplayedClassification,
    double? MaxPositionDivergenceM,
    IReadOnlyList<string> Notes);

/// <summary>
/// Supports archive integrity verification, deterministic replay re-execution,
/// cross-archive comparison, and export to CSV / Intelligence Lab compatible bundles.
/// </summary>
public static class EvidenceReplayer
{
    public static async Task<ReplayVerificationResult> ReplayArchiveAsync(
        string archiveDirectory,
        ResolvedRepoPaths paths,
        bool verifyOnly = false,
        CancellationToken ct = default)
    {
        var notes = new List<string>();
        var (valid, errors, manifest) = EvidenceArchiveWriter.VerifyArchive(archiveDirectory);
        if (!valid || manifest is null)
        {
            return new ReplayVerificationResult(false, false, "UNKNOWN", null, null, errors);
        }

        notes.Add($"Archive SHA-256 manifest & {manifest.Artifacts.Count} artifact checksums verified.");
        if (verifyOnly)
        {
            return new ReplayVerificationResult(true, true, manifest.Classification.ToString(), null, 0.0, notes);
        }

        string scenarioPath = Path.Combine(archiveDirectory, "scenario.json");
        var scenario = JsonSerializer.Deserialize<ScenarioDefinition>(
            File.ReadAllText(scenarioPath, Encoding.UTF8), ResilienceJson.Pretty);
        if (scenario is null)
        {
            notes.Add("Failed to load scenario.json from archive.");
            return new ReplayVerificationResult(true, false, manifest.Classification.ToString(), null, null, notes);
        }

        var runner = new BaselineAndFaultRunner(paths);
        var replayed = await runner.ExecuteScenarioAsync(scenario, evidenceRootDir: null, seedOverride: manifest.Seed, ct: ct);

        bool classMatches = replayed.Classification == manifest.Classification &&
                            replayed.MissionOutcome == manifest.MissionOutcome;

        double maxPosDiv = 0.0;
        var origTrace = LoadTraceFromArchive(archiveDirectory);
        var replayTrace = (replayed.FaultRun ?? replayed.BaselineRun)?.Trace ?? Array.Empty<TickTraceRecord>();
        if (origTrace.Count > 0 && replayTrace.Count > 0)
        {
            var origByTick = origTrace.ToDictionary(t => t.Tick);
            foreach (var rt in replayTrace)
            {
                if (origByTick.TryGetValue(rt.Tick, out var ot))
                {
                    double d = Math.Sqrt(
                        Math.Pow(rt.PosX - ot.PosX, 2) +
                        Math.Pow(rt.PosY - ot.PosY, 2) +
                        Math.Pow(rt.PosZ - ot.PosZ, 2));
                    if (double.IsFinite(d) && d > maxPosDiv) maxPosDiv = d;
                }
            }
        }

        bool deterministic = classMatches && (manifest.ExecutionScope == ExecutionScopeKind.ProductionLiveProcessSupervision || maxPosDiv < 0.05);
        notes.Add($"Replayed classification={replayed.Classification} (original={manifest.Classification}), maxPosDiv={maxPosDiv:F5}m.");

        return new ReplayVerificationResult(
            IntegrityValid: true,
            DeterministicMatch: deterministic,
            OriginalClassification: manifest.Classification.ToString(),
            ReplayedClassification: replayed.Classification.ToString(),
            MaxPositionDivergenceM: maxPosDiv,
            Notes: notes);
    }

    public static RunComparisonReport CompareArchives(string archiveDirA, string archiveDirB)
    {
        var (okA, errA, manA) = EvidenceArchiveWriter.VerifyArchive(archiveDirA);
        var (okB, errB, manB) = EvidenceArchiveWriter.VerifyArchive(archiveDirB);
        if (!okA || manA is null) throw new InvalidOperationException($"Archive A invalid: {string.Join("; ", errA)}");
        if (!okB || manB is null) throw new InvalidOperationException($"Archive B invalid: {string.Join("; ", errB)}");

        var traceA = LoadTraceFromArchive(archiveDirA);
        var traceB = LoadTraceFromArchive(archiveDirB);

        var recA = BuildStubRecord(manA, traceA);
        var recB = BuildStubRecord(manB, traceB);
        return RunComparator.Compare(recA, recB);
    }

    public static int ExportArchives(string sourceDir, string outDir, string format = "intelligence-lab")
    {
        Directory.CreateDirectory(outDir);
        var manifests = Directory.GetFiles(sourceDir, "manifest.json", SearchOption.AllDirectories);
        var ilabItems = new List<JsonElement>();
        var csv = new StringBuilder();
        csv.AppendLine("run_id,scenario_id,vehicle_family,vehicle_profile,seed,execution_scope,classification,mission_outcome,fault_handling,git_sha,mean_detection_s,recovery_s,max_dev_m,energy_wh");

        int exported = 0;
        foreach (string mf in manifests)
        {
            string dir = Path.GetDirectoryName(mf)!;
            var (valid, _, man) = EvidenceArchiveWriter.VerifyArchive(dir);
            if (!valid || man is null) continue;

            exported++;
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{man.ExperimentRunId},{man.ScenarioId},{man.VehicleFamily},{man.VehicleProfile},{man.Seed},{man.ExecutionScope},{man.Classification},{man.MissionOutcome},{man.FaultHandlingOutcome},{man.GitCommitSha},{man.Metrics.MeanDetectionTimeSec?.ToString("F4", CultureInfo.InvariantCulture) ?? ""},{man.Metrics.RecoveryTimeSec?.ToString("F4", CultureInfo.InvariantCulture) ?? ""},{man.Metrics.MaximumDeviationFromBaselineM:F4},{man.Metrics.EnergyConsumedWh:F6}"));

            string ilabPath = Path.Combine(dir, "intelligence_lab_compat.json");
            if (File.Exists(ilabPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ilabPath, Encoding.UTF8));
                ilabItems.Add(doc.RootElement.Clone());
            }
        }

        if (format.Equals("csv", StringComparison.OrdinalIgnoreCase) || format.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(Path.Combine(outDir, "resilience_export.csv"), csv.ToString(), new UTF8Encoding(false));
        }
        if (format.Equals("intelligence-lab", StringComparison.OrdinalIgnoreCase) ||
            format.Equals("json", StringComparison.OrdinalIgnoreCase) ||
            format.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(Path.Combine(outDir, "resilience_intelligence_lab_bundle.json"),
                JsonSerializer.Serialize(ilabItems, ResilienceJson.Pretty), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outDir, "resilience_export.csv"), csv.ToString(), new UTF8Encoding(false));
        }

        return exported;
    }

    private static List<TickTraceRecord> LoadTraceFromArchive(string archiveDir)
    {
        string path = Path.Combine(archiveDir, "fault_ticks.ndjson");
        if (!File.Exists(path)) path = Path.Combine(archiveDir, "baseline_ticks.ndjson");
        var list = new List<TickTraceRecord>();
        if (!File.Exists(path)) return list;

        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var rec = JsonSerializer.Deserialize<TickTraceRecord>(line, ResilienceJson.Compact);
            if (rec is not null) list.Add(rec);
        }
        return list;
    }

    private static RunExecutionRecord BuildStubRecord(EvidenceManifestV1 m, IReadOnlyList<TickTraceRecord> trace) => new()
    {
        RunId = m.ExperimentRunId,
        ScenarioId = m.ScenarioId,
        Role = "archived",
        ExecutionScope = m.ExecutionScope,
        VehicleFamily = m.VehicleFamily,
        VehicleProfile = m.VehicleProfile,
        VehicleProfileDigest = m.VehicleProfileDigest,
        ConfigDigestSha256 = string.Empty,
        ScenarioDigestSha256 = m.ScenarioDigestSha256,
        GitCommitSha = m.GitCommitSha,
        Seed = m.Seed,
        StartedUtc = m.CreatedUtc,
        FinishedUtc = m.CreatedUtc,
        MissionOutcome = m.MissionOutcome,
        RawTerminalStatus = m.MissionOutcome.ToString(),
        MissionDurationSec = trace.LastOrDefault()?.SimTimeSec ?? 0.0,
        TotalTicks = trace.Count,
        EnergyConsumedWh = m.Metrics.EnergyConsumedWh,
        Trace = trace
    };
}
