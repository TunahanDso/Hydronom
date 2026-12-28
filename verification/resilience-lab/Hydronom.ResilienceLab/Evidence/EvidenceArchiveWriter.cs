using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hydronom.Contracts;
using Hydronom.Data.Archive;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Evidence;

/// <summary>
/// HYD-RL-11 — Produces verifiable, SHA-256 sealed evidence archives for every experiment run.
/// - Redacts local machine username, user profile paths, and potential credential tokens.
/// - Writes Resilience Lab evidence artifacts (manifest, scenario, traces, events, metrics, terminal state, checksums).
/// - Also exports a compatible <c>Hydronom.Data</c> archive summary and Intelligence Lab v1.0 compatible JSON record.
/// </summary>
public static class EvidenceArchiveWriter
{
    private static readonly Regex TokenPattern = new(
        @"(gh[opsu]_[A-Za-z0-9_]{10,}|github_pat_[A-Za-z0-9_]{10,}|Bearer\s+[A-Za-z0-9._\-]{10,}|token=[A-Za-z0-9._\-]{8,})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string RedactSensitiveText(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        string text = input;
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            text = text.Replace(userProfile, "<USERPROFILE>", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(userProfile.Replace('\\', '/'), "<USERPROFILE>", StringComparison.OrdinalIgnoreCase);
        }

        string userName = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 3)
        {
            text = text.Replace($"\\{userName}\\", "\\<USER>\\", StringComparison.OrdinalIgnoreCase);
            text = text.Replace($"/{userName}/", "/<USER>/", StringComparison.OrdinalIgnoreCase);
        }

        string machine = Environment.MachineName;
        if (!string.IsNullOrWhiteSpace(machine) && machine.Length >= 3)
        {
            text = text.Replace(machine, "<HOST>", StringComparison.OrdinalIgnoreCase);
        }

        text = TokenPattern.Replace(text, "<REDACTED_TOKEN>");
        return text;
    }

    public static string WriteArchive(
        string outputDirectory,
        ScenarioDefinition scenario,
        ExperimentEvaluationResult result)
    {
        Directory.CreateDirectory(outputDirectory);
        var checksums = new List<EvidenceFileChecksum>();

        void WriteTextArtifact(string relName, string content)
        {
            string full = Path.Combine(outputDirectory, relName);
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            string clean = RedactSensitiveText(content);
            byte[] bytes = new UTF8Encoding(false).GetBytes(clean);
            File.WriteAllBytes(full, bytes);
            checksums.Add(new EvidenceFileChecksum(
                RelativePath: relName.Replace('\\', '/'),
                SizeBytes: bytes.Length,
                Sha256Hex: Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()));
        }

        // 1. Scenario configuration
        WriteTextArtifact("scenario.json", JsonSerializer.Serialize(scenario, ResilienceJson.Pretty));

        // 2. Baseline & Fault tick traces (NDJSON)
        if (result.BaselineRun is { } bRun)
        {
            var sb = new StringBuilder();
            foreach (var t in bRun.Trace)
                sb.AppendLine(JsonSerializer.Serialize(t, ResilienceJson.Compact));
            WriteTextArtifact("baseline_ticks.ndjson", sb.ToString());
            WriteTextArtifact("baseline_runtime.log", bRun.RuntimeStderrRedacted);
            WriteTextArtifact("baseline_health.json", JsonSerializer.Serialize(bRun.HealthHistory, ResilienceJson.Pretty));
        }

        var primaryRun = result.FaultRun ?? result.BaselineRun;
        if (result.FaultRun is { } fRun)
        {
            var sb = new StringBuilder();
            foreach (var t in fRun.Trace)
                sb.AppendLine(JsonSerializer.Serialize(t, ResilienceJson.Compact));
            WriteTextArtifact("fault_ticks.ndjson", sb.ToString());
            WriteTextArtifact("runtime.log", fRun.RuntimeStderrRedacted);
            WriteTextArtifact("hydrust_link.log", fRun.HydRustProxyLogRedacted);
            WriteTextArtifact("health_history.json", JsonSerializer.Serialize(fRun.HealthHistory, ResilienceJson.Pretty));
        }
        else if (result.BaselineRun is { } bOnly)
        {
            WriteTextArtifact("runtime.log", bOnly.RuntimeStderrRedacted);
            WriteTextArtifact("hydrust_link.log", bOnly.HydRustProxyLogRedacted);
        }

        // 3. Events (fault, detection, recovery)
        WriteTextArtifact("fault_events.json", JsonSerializer.Serialize(primaryRun?.FaultEvents ?? Array.Empty<RecoveryEventRecord>(), ResilienceJson.Pretty));
        WriteTextArtifact("detection_events.json", JsonSerializer.Serialize(primaryRun?.DetectionEvents ?? Array.Empty<RecoveryEventRecord>(), ResilienceJson.Pretty));
        WriteTextArtifact("recovery_events.json", JsonSerializer.Serialize(primaryRun?.RecoveryEvents ?? Array.Empty<RecoveryEventRecord>(), ResilienceJson.Pretty));
        WriteTextArtifact("fault_proofs.json", JsonSerializer.Serialize(result.FaultProofs, ResilienceJson.Pretty));

        // 3b. HYD-RL-16 Studio Engineering Inspector compatible Failure Timeline
        var timeline = FailureTimelineBuilder.Build(result);
        WriteTextArtifact("failure_timeline.json", JsonSerializer.Serialize(timeline, ResilienceJson.Pretty));

        // 4. Metric summaries & terminal state
        WriteTextArtifact("metrics_summary.json", JsonSerializer.Serialize(result.Metrics, ResilienceJson.Pretty));
        var terminalState = new
        {
            experimentRunId = result.ExperimentRunId,
            scenarioId = result.ScenarioId,
            classification = result.Classification.ToString(),
            missionOutcome = result.MissionOutcome.ToString(),
            faultHandlingOutcome = result.FaultHandlingOutcome.ToString(),
            executionScope = result.ExecutionScope.ToString(),
            profileConfigMode = result.ProfileConfigMode.ToString(),
            profileModifiedFromOriginal = result.ProfileModifiedFromOriginal,
            addedAuxiliarySensors = result.AddedAuxiliarySensors,
            removedSensors = result.RemovedSensors,
            summaryReason = result.SummaryReason,
            missingContractGap = result.MissingContractGap,
            violations = result.Violations,
            baselineTerminalStatus = result.BaselineRun?.RawTerminalStatus,
            faultTerminalStatus = result.FaultRun?.RawTerminalStatus,
            runtimePid = primaryRun?.RuntimePid,
            hydRustPid = primaryRun?.HydRustPid,
            orphanProcessCount = primaryRun?.OrphanProcessCount ?? 0,
            shutdownDurationSec = primaryRun?.ShutdownDurationSec ?? 0.0
        };
        WriteTextArtifact("terminal_state.json", JsonSerializer.Serialize(terminalState, ResilienceJson.Pretty));

        // 5. Hydronom.Data & Intelligence Lab compatible export summary
        var ilabCompatible = new
        {
            schema_version = "1.0",
            source_module = "verification/resilience-lab",
            experiment_id = result.ScenarioId,
            run_id = result.ExperimentRunId,
            vehicle_family = result.VehicleFamily,
            profile_id = result.VehicleProfile,
            profile_digest = primaryRun?.VehicleProfileDigest ?? "unknown",
            scenario_digest = scenario.ComputeCanonicalDigest(),
            git_commit_sha = primaryRun?.GitCommitSha ?? "unknown",
            seed = result.Seed,
            execution_scope = result.ExecutionScope.ToString(),
            classification = result.Classification.ToString(),
            terminalStatus = primaryRun?.RawTerminalStatus ?? "NotExecuted",
            missionCompleted = primaryRun?.MissionCompleted ?? false,
            faultHandlingOutcome = result.FaultHandlingOutcome.ToString(),
            totalTicks = primaryRun?.TotalTicks ?? 0,
            missionDurationSec = primaryRun?.MissionDurationSec ?? 0.0,
            waypointsCompleted = primaryRun?.WaypointsCompleted ?? 0,
            waypointsTotal = primaryRun?.WaypointsTotal ?? 0,
            totalPathLengthM = primaryRun?.TotalPathLengthM ?? 0.0,
            meanCrossTrackErrorM = primaryRun?.MeanCrossTrackErrorM ?? 0.0,
            maxCrossTrackErrorM = primaryRun?.MaxCrossTrackErrorM ?? 0.0,
            collisionCount = primaryRun?.CollisionCount ?? 0,
            energy_wh = primaryRun?.EnergyConsumedWh ?? 0.0,
            runtimePid = primaryRun?.RuntimePid ?? 0,
            hydRustPid = primaryRun?.HydRustPid ?? 0,
            decisionTruthReadCount = primaryRun?.DecisionTruthReadCount ?? 0,
            csharpAllocatorCallCount = primaryRun?.CSharpAllocatorCallCount ?? 0,
            physicalOutputCount = primaryRun?.PhysicalOutputCount ?? 0,
            allThreeFaultProofStagesProven = result.FaultProofs.All(p => p.AllThreeStagesProven)
        };
        WriteTextArtifact("intelligence_lab_compat.json", JsonSerializer.Serialize(ilabCompatible, ResilienceJson.Pretty));

        // 6. Hydronom.Data RunArchiveManifestV1 compatible sidecar (for interoperability with Hydronom.Data)
        if (primaryRun is not null && primaryRun.Trace.Count > 0)
        {
            string dataArchiveDir = Path.Combine(outputDirectory, "hydronom_data_archive");
            var meta = new RunArchiveMetadata(
                RunId: result.ExperimentRunId,
                VehicleId: primaryRun.Trace[0].VehicleId,
                ProfileId: result.VehicleProfile,
                ProfileDigest: string.IsNullOrWhiteSpace(primaryRun.VehicleProfileDigest) ? "unknown" : primaryRun.VehicleProfileDigest,
                ScenarioId: result.ScenarioId,
                ScenarioDigest: scenario.ComputeCanonicalDigest(),
                GitCommitSha: string.IsNullOrWhiteSpace(primaryRun.GitCommitSha) ? "unknown" : primaryRun.GitCommitSha,
                SoftwareVersion: "hydronom-resilience-lab-v1.0",
                RandomSeed: (ulong)Math.Max(0, result.Seed),
                ClockDomain: ClockDomainV1.Simulation,
                CreatedUtc: primaryRun.StartedUtc,
                Tags: new Dictionary<string, string>
                {
                    ["classification"] = result.Classification.ToString(),
                    ["executionScope"] = result.ExecutionScope.ToString(),
                    ["faultHandling"] = result.FaultHandlingOutcome.ToString()
                });
            using var writer = new HydronomRunArchiveWriter(dataArchiveDir, meta, overwriteExisting: true);
            long seq = 0;
            foreach (var ev in primaryRun.FaultEvents.Concat(primaryRun.DetectionEvents).Concat(primaryRun.RecoveryEvents))
            {
                seq++;
                writer.AppendEvent(new RunArchiveEventRecord(
                    Sequence: seq,
                    TimestampUtc: primaryRun.StartedUtc.AddSeconds(ev.SimTimeSec),
                    Category: ev.EventType,
                    Severity: ev.Severity,
                    Code: ev.Code,
                    Message: RedactSensitiveText(ev.Message)));
            }
            writer.Seal();

            string dataManifestPath = Path.Combine(dataArchiveDir, RunArchiveManifestV1.ManifestFileName);
            if (File.Exists(dataManifestPath))
            {
                byte[] dmBytes = File.ReadAllBytes(dataManifestPath);
                checksums.Add(new EvidenceFileChecksum(
                    RelativePath: $"hydronom_data_archive/{RunArchiveManifestV1.ManifestFileName}",
                    SizeBytes: dmBytes.Length,
                    Sha256Hex: Convert.ToHexString(SHA256.HashData(dmBytes)).ToLowerInvariant()));
            }
        }

        // 7. Artifact checksums file (SHA256SUMS.txt)
        var sumSb = new StringBuilder();
        foreach (var c in checksums)
            sumSb.AppendLine($"{c.Sha256Hex}  {c.RelativePath}");
        WriteTextArtifact("SHA256SUMS.txt", sumSb.ToString());

        // 8. Sealed manifest.json (with independent evidence states & binary hashes)
        var independentEv = FaultCoverageMatrixBuilder.EvaluateIndependentEvidence(scenario, result);
        var unsignedManifest = new EvidenceManifestV1
        {
            SchemaId = EvidenceManifestV1.CurrentSchemaId,
            SchemaVersion = EvidenceManifestV1.CurrentSchemaVersion,
            ExperimentRunId = result.ExperimentRunId,
            ScenarioId = result.ScenarioId,
            ScenarioDigestSha256 = scenario.ComputeCanonicalDigest(),
            VehicleFamily = result.VehicleFamily,
            VehicleProfile = result.VehicleProfile,
            VehicleProfileDigest = primaryRun?.VehicleProfileDigest ?? "unknown",
            GitCommitSha = primaryRun?.GitCommitSha ?? "unknown",
            RuntimeAssemblySha256 = primaryRun?.RuntimeAssemblySha256 ?? string.Empty,
            HydRustBinarySha256 = primaryRun?.HydRustBinarySha256 ?? string.Empty,
            RuntimeIsolationVerified = primaryRun?.RuntimeIsolationVerified ?? true,
            Seed = result.Seed,
            CreatedUtc = DateTime.UtcNow,
            ExecutionScope = result.ExecutionScope,
            ExecutionMode = scenario.ExecutionMode,
            Classification = result.Classification,
            MissionOutcome = result.MissionOutcome,
            FaultHandlingOutcome = result.FaultHandlingOutcome,
            SummaryReason = RedactSensitiveText(result.SummaryReason),
            RecoveryEvidenceObserved = independentEv.RecoveryEvidenceObserved,
            RecoveryEvidenceDetail = independentEv.RecoveryEvidenceDetail,
            SafeHandlingEvidenceObserved = independentEv.SafeHandlingEvidenceObserved,
            SafeHandlingEvidenceDetail = independentEv.SafeHandlingEvidenceDetail,
            InjectionEvidenceState = independentEv.InjectionEvidence,
            DetectionEvidenceState = independentEv.DetectionEvidence,
            ResponseEvidenceState = independentEv.ResponseEvidence,
            SafeHandlingEvidenceState = independentEv.SafeHandlingEvidence,
            RecoveryEvidenceState = independentEv.RecoveryEvidence,
            MissionCompletionEvidenceState = independentEv.MissionCompletionEvidence,
            ProfileConfigMode = result.ProfileConfigMode,
            ProfileModifiedFromOriginal = result.ProfileModifiedFromOriginal,
            AddedAuxiliarySensors = result.AddedAuxiliarySensors,
            RemovedSensors = result.RemovedSensors,
            RuntimePid = primaryRun?.RuntimePid,
            HydRustPid = primaryRun?.HydRustPid,
            FaultProofs = result.FaultProofs,
            Metrics = result.Metrics,
            ResourceMetrics = primaryRun?.ResourceMetrics,
            Artifacts = checksums,
            ManifestDigestSha256 = string.Empty
        };

        string canonicalManifest = JsonSerializer.Serialize(unsignedManifest, ResilienceJson.Canonical);
        string manifestDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalManifest))).ToLowerInvariant();
        var signedManifest = unsignedManifest with { ManifestDigestSha256 = manifestDigest };

        File.WriteAllText(
            Path.Combine(outputDirectory, "manifest.json"),
            JsonSerializer.Serialize(signedManifest, ResilienceJson.Pretty),
            new UTF8Encoding(false));

        return outputDirectory;
    }

    public static (bool Valid, IReadOnlyList<string> Errors, EvidenceManifestV1? Manifest) VerifyArchive(string archiveDir)
    {
        var errors = new List<string>();
        string manifestPath = Path.Combine(archiveDir, "manifest.json");
        if (!File.Exists(manifestPath))
            return (false, new[] { "manifest.json not found." }, null);

        EvidenceManifestV1? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<EvidenceManifestV1>(File.ReadAllText(manifestPath, Encoding.UTF8), ResilienceJson.Pretty);
        }
        catch (Exception ex)
        {
            return (false, new[] { $"Failed to parse manifest.json: {ex.Message}" }, null);
        }

        if (manifest is null)
            return (false, new[] { "manifest.json deserialized to null." }, null);

        var unsigned = manifest with { ManifestDigestSha256 = string.Empty };
        string expectedDigest = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(unsigned, ResilienceJson.Canonical)))).ToLowerInvariant();

        if (!string.Equals(expectedDigest, manifest.ManifestDigestSha256, StringComparison.OrdinalIgnoreCase))
            errors.Add($"Manifest digest mismatch: expected {expectedDigest}, got {manifest.ManifestDigestSha256}.");

        foreach (var art in manifest.Artifacts)
        {
            string full = Path.Combine(archiveDir, art.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                errors.Add($"Missing artifact file: {art.RelativePath}");
                continue;
            }
            byte[] bytes = File.ReadAllBytes(full);
            string actualHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(actualHash, art.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                errors.Add($"Checksum mismatch for {art.RelativePath}: expected {art.Sha256Hex}, got {actualHash}.");
        }

        return (errors.Count == 0, errors, manifest);
    }
}
