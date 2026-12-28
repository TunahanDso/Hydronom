using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Execution;

namespace Hydronom.ResilienceLab.Analysis;

public sealed record FailureSignature(
    TestClassification Classification,
    MissionOutcomeKind MissionOutcome,
    string PrimaryErrorMarker)
{
    public bool Matches(FailureSignature other) =>
        Classification == other.Classification &&
        MissionOutcome == other.MissionOutcome &&
        string.Equals(PrimaryErrorMarker, other.PrimaryErrorMarker, StringComparison.OrdinalIgnoreCase);
}

public sealed record MinimizationReport(
    string OriginalScenarioId,
    string MinimizedScenarioId,
    string SourceCommitSha,
    int Seed,
    FailureSignature Signature,
    bool FailureReproducedOnOriginal,
    bool MinimizedReproducesSameSignature,
    int OriginalWaypointCount,
    int MinimizedWaypointCount,
    int OriginalFaultCount,
    int MinimizedFaultCount,
    double OriginalDurationSec,
    double MinimizedDurationSec,
    long? FirstDivergenceTick,
    string ExpectedBehavior,
    string ActualBehavior,
    string ReproduceCommand,
    IReadOnlyList<string> AppliedReductions,
    string RelevantLogsRedacted,
    string? BundleDirectory);

/// <summary>
/// HYD-RL-20 — Automated delta-debugging failure minimizer and reproducer bundle generator.
/// Preserves the original failing scenario intact, removes unnecessary waypoints, obstacles,
/// environmental disturbances, redundant faults, and excess simulation duration, and re-verifies
/// that the minimized scenario reproduces the exact same failure signature.
/// </summary>
public sealed class FailureMinimizer
{
    private readonly ResolvedRepoPaths _paths;

    public FailureMinimizer(ResolvedRepoPaths paths)
    {
        _paths = paths;
    }

    public async Task<MinimizationReport> MinimizeAsync(
        ScenarioDefinition original,
        int? seedOverride = null,
        string? outputBundleDir = null,
        CancellationToken ct = default)
    {
        int seed = seedOverride ?? original.Seed;
        var runner = new BaselineAndFaultRunner(_paths);
        var origEval = await runner.ExecuteScenarioAsync(original, seedOverride: seed, ct: ct);
        var origSig = ExtractSignature(origEval);

        bool isFailing = origEval.Classification is TestClassification.FAIL or TestClassification.BLOCKED_BY_RUNTIME or TestClassification.INCONCLUSIVE;
        var reductions = new List<string>();
        var current = original with { Seed = seed };
        var currentEval = origEval;

        if (isFailing)
        {
            // Step 1: Remove obstacles if present
            if (current.Mission.Obstacles.Count > 0)
            {
                var cand = current with { Mission = current.Mission with { Obstacles = Array.Empty<ObstacleSpec>() } };
                var eval = await runner.ExecuteScenarioAsync(cand, seedOverride: seed, ct: ct);
                if (ExtractSignature(eval).Matches(origSig))
                {
                    reductions.Add($"Removed {current.Mission.Obstacles.Count} unnecessary obstacle(s).");
                    current = cand;
                    currentEval = eval;
                }
            }

            // Step 2: Trim waypoints to single target waypoint if possible
            if (current.Mission.Waypoints.Count > 1)
            {
                var cand = current with { Mission = current.Mission with { Waypoints = new[] { current.Mission.Waypoints[0] } } };
                var eval = await runner.ExecuteScenarioAsync(cand, seedOverride: seed, ct: ct);
                if (ExtractSignature(eval).Matches(origSig))
                {
                    reductions.Add($"Trimmed waypoints from {current.Mission.Waypoints.Count} to 1.");
                    current = cand;
                    currentEval = eval;
                }
            }

            // Step 3: Strip unnecessary baseline environmental overrides
            bool hasEnv = Math.Abs(current.Environment.CurrentEastMps) > 1e-6 ||
                          Math.Abs(current.Environment.CurrentNorthMps) > 1e-6 ||
                          Math.Abs(current.Environment.CurrentOscillationAmpMps) > 1e-6 ||
                          Math.Abs(current.Environment.GroundSlipFactor) > 1e-6 ||
                          Math.Abs(current.Environment.HiddenMassScale - 1.0) > 1e-6 ||
                          Math.Abs(current.Environment.HiddenLinearDragScale - 1.0) > 1e-6;
            if (hasEnv)
            {
                var cand = current with
                {
                    Environment = new EnvironmentSpec { WindNorthMps = current.Environment.WindNorthMps }
                };
                var eval = await runner.ExecuteScenarioAsync(cand, seedOverride: seed, ct: ct);
                if (ExtractSignature(eval).Matches(origSig))
                {
                    reductions.Add("Removed unnecessary baseline environmental disturbance overrides.");
                    current = cand;
                    currentEval = eval;
                }
            }

            // Step 4: Split multi-fault scenario into single faults to isolate minimal failing fault
            if (current.Faults.Count > 1)
            {
                foreach (var singleFault in current.Faults)
                {
                    var cand = current with { Faults = new[] { singleFault } };
                    var eval = await runner.ExecuteScenarioAsync(cand, seedOverride: seed, ct: ct);
                    if (ExtractSignature(eval).Matches(origSig))
                    {
                        reductions.Add($"Isolated single reproducing fault '{singleFault.FaultId}' from {current.Faults.Count} faults.");
                        current = cand;
                        currentEval = eval;
                        break;
                    }
                }
            }

            // Step 5: Narrow simulation duration (try 5s, then 10s if shorter than current)
            foreach (double shorterSec in new[] { 5.0, 10.0, 20.0 })
            {
                if (shorterSec >= current.SimulationDurationSec - 1e-3) continue;
                var cand = current with { SimulationDurationSec = shorterSec };
                var eval = await runner.ExecuteScenarioAsync(cand, seedOverride: seed, ct: ct);
                if (ExtractSignature(eval).Matches(origSig))
                {
                    reductions.Add($"Reduced simulationDurationSec from {current.SimulationDurationSec:F1}s to {shorterSec:F1}s.");
                    current = cand;
                    currentEval = eval;
                    break;
                }
            }
        }

        // Final verification pass on minimized scenario
        var finalMinimized = current with { ScenarioId = $"{original.ScenarioId}_min" };
        var verifyEval = await runner.ExecuteScenarioAsync(finalMinimized, seedOverride: seed, ct: ct);
        bool matches = ExtractSignature(verifyEval).Matches(origSig);

        var timeline = FailureTimelineBuilder.Build(verifyEval);
        long? firstDivTick = timeline.Events
            .FirstOrDefault(e => e.EventType is "StateRejection" or "FirstHealthDegradation" or "DecisionChange" or "MissionTerminalState")?.Tick
            ?? (verifyEval.FaultRun?.Trace.FirstOrDefault()?.Tick ?? 0);

        string expectedBeh = $"AllowedTerminal=[{string.Join(",", original.ExpectedBehavior.AllowedTerminalStatuses)}], ExpectedHandling=[{string.Join(",", original.ExpectedBehavior.ExpectedFaultHandling)}]";
        string actualBeh = $"{verifyEval.Classification} / {verifyEval.MissionOutcome} / {verifyEval.FaultHandlingOutcome}: {verifyEval.SummaryReason}";
        string reproCmd = $"dotnet verification/resilience-lab/Hydronom.ResilienceLab/bin/Release/net8.0/hydronom-resilience.dll reproduce minimized_reproducer.json --seed {seed}";
        string logs = EvidenceArchiveWriter.RedactSensitiveText(
            (verifyEval.FaultRun ?? verifyEval.BaselineRun)?.RuntimeStderrRedacted ?? string.Empty);
        if (logs.Length > 4000) logs = logs[^4000..];

        var report = new MinimizationReport(
            OriginalScenarioId: original.ScenarioId,
            MinimizedScenarioId: finalMinimized.ScenarioId,
            SourceCommitSha: _paths.GitCommitSha,
            Seed: seed,
            Signature: origSig,
            FailureReproducedOnOriginal: isFailing,
            MinimizedReproducesSameSignature: matches,
            OriginalWaypointCount: original.Mission.Waypoints.Count,
            MinimizedWaypointCount: finalMinimized.Mission.Waypoints.Count,
            OriginalFaultCount: original.Faults.Count,
            MinimizedFaultCount: finalMinimized.Faults.Count,
            OriginalDurationSec: original.SimulationDurationSec,
            MinimizedDurationSec: finalMinimized.SimulationDurationSec,
            FirstDivergenceTick: firstDivTick,
            ExpectedBehavior: expectedBeh,
            ActualBehavior: actualBeh,
            ReproduceCommand: reproCmd,
            AppliedReductions: reductions,
            RelevantLogsRedacted: logs,
            BundleDirectory: outputBundleDir is not null ? EvidenceArchiveWriter.RedactSensitiveText(outputBundleDir) : null);

        if (!string.IsNullOrWhiteSpace(outputBundleDir))
        {
            Directory.CreateDirectory(outputBundleDir);
            File.WriteAllText(Path.Combine(outputBundleDir, "original_scenario.json"),
                JsonSerializer.Serialize(original, ResilienceJson.Pretty), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outputBundleDir, "minimized_reproducer.json"),
                JsonSerializer.Serialize(finalMinimized, ResilienceJson.Pretty), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outputBundleDir, "reproducer_report.json"),
                JsonSerializer.Serialize(report, ResilienceJson.Pretty), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outputBundleDir, "reproduce_command.ps1"),
                $"# Auto-generated HYD-RL-20 Reproducer (commit {_paths.GitCommitSha})\r\n{reproCmd}\r\n",
                new UTF8Encoding(false));
        }

        return report;
    }

    public static FailureSignature ExtractSignature(ExperimentEvaluationResult eval)
    {
        string stderr = (eval.FaultRun ?? eval.BaselineRun)?.RuntimeStderrRedacted ?? string.Empty;
        string marker;
        if (stderr.Contains("SIL-SESSION FAILED", StringComparison.OrdinalIgnoreCase))
            marker = "SIL_SESSION_EXCEPTION";
        else if (eval.Violations.Count > 0)
            marker = eval.Violations[0];
        else
            marker = eval.FaultHandlingOutcome.ToString();

        return new FailureSignature(eval.Classification, eval.MissionOutcome, marker);
    }
}
