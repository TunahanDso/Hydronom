using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Execution;

public sealed record DefectProbeReport(
    string DefectId,
    string SourceCommitSha,
    string ScenarioId,
    DefectProbeStatus Status,
    TestClassification ObservedClassification,
    MissionOutcomeKind ObservedMissionOutcome,
    string ExpectedFixedBehavior,
    string ObservedBehavior,
    int? FirstDivergenceTick,
    string Summary);

/// <summary>
/// HYD-RL-14 — Separates historical defect reproducers from post-fix regression contracts.
/// Never treats "defect still broken" as a permanent PASS requirement; instead explicitly reports
/// whether the target commit still reproduces the historical bug (<see cref="DefectProbeStatus.DEFECT_REPRODUCED"/>)
/// or satisfies the post-fix contract (<see cref="DefectProbeStatus.DEFECT_FIXED"/>).
/// </summary>
public static class DefectProbeRunner
{
    public static async Task<DefectProbeReport> ProbeBug01GpsLossNanCrashAsync(
        ResolvedRepoPaths paths,
        ScenarioDefinition bug01Scenario,
        int seed = 1337,
        CancellationToken ct = default)
    {
        var runner = new BaselineAndFaultRunner(paths);
        var res = await runner.ExecuteScenarioAsync(bug01Scenario, seedOverride: seed, ct: ct);

        bool nanCrashReproduced =
            res.Classification == TestClassification.BLOCKED_BY_RUNTIME &&
            res.FaultRun is not null &&
            (res.FaultRun.RuntimeStderrRedacted.Contains("SIL-SESSION FAILED", StringComparison.OrdinalIgnoreCase) ||
             res.FaultRun.RuntimeStderrRedacted.Contains("JsonSerializer", StringComparison.OrdinalIgnoreCase) ||
             res.FaultRun.RuntimeStderrRedacted.Contains("infinity", StringComparison.OrdinalIgnoreCase));

        bool explicitNullAndAvailability =
            res.FaultRun is { Trace.Count: > 0 } &&
            res.FaultRun.Trace.All(t =>
                t.EstFieldsExplicitJsonNull &&
                t.EstimateAvailable == false &&
                !string.IsNullOrWhiteSpace(t.EstimateStatus) &&
                t.EstimateAcceptedUpdateCount == 0);

        bool fixedCleanly =
            res.FaultRun is { RealRuntimeOutputObserved: true, ProcessExitCode: 0 } &&
            explicitNullAndAvailability &&
            res.FaultRun.Trace.Any(t => t.ControlMode is "ESTIMATE_UNAVAILABLE" or "OBSERVABILITY_BLOCKED") &&
            res.FaultRun.Trace.All(t => Math.Abs(t.AchievedFx) < 1e-6 && Math.Abs(t.AchievedTz) < 1e-6);

        var status = nanCrashReproduced
            ? DefectProbeStatus.DEFECT_REPRODUCED
            : (fixedCleanly ? DefectProbeStatus.DEFECT_FIXED : DefectProbeStatus.INCONCLUSIVE);

        return new DefectProbeReport(
            DefectId: "BUG-01",
            SourceCommitSha: paths.GitCommitSha,
            ScenarioId: bug01Scenario.ScenarioId,
            Status: status,
            ObservedClassification: res.Classification,
            ObservedMissionOutcome: res.MissionOutcome,
            ExpectedFixedBehavior: "SIL session serializes unavailable estimate fields as explicit JSON null with estimateAvailable=false & estimateStatus metadata (never double.NaN or fabricated 0.0), stays fail-closed with 0.0 N/Nm wrench, and exits cleanly with code 0.",
            ObservedBehavior: $"{res.SummaryReason} | nullAndAvailMeta={explicitNullAndAvailability}, terminalReason={res.FaultRun?.TerminalReason ?? "n/a"}, estUnavailTicks={res.FaultRun?.EstimateUnavailableTicks?.ToString() ?? "n/a"}, zeroWrenchTicks={res.FaultRun?.ZeroWrenchFailClosedTicks?.ToString() ?? "n/a"}",
            FirstDivergenceTick: 0,
            Summary: $"BUG-01 on {paths.GitCommitSha[..Math.Min(8, paths.GitCommitSha.Length)]}: {status} (class={res.Classification}, exit={res.FaultRun?.ProcessExitCode}, nullMeta={explicitNullAndAvailability}, terminalReason={res.FaultRun?.TerminalReason ?? "n/a"}).");
    }

    public static async Task<DefectProbeReport> ProbeBug02YelkinObservabilityAsync(
        ResolvedRepoPaths paths,
        ScenarioDefinition yelkinScenario,
        int seed = 1337,
        CancellationToken ct = default)
    {
        var runner = new BaselineAndFaultRunner(paths);
        var res = await runner.ExecuteScenarioAsync(yelkinScenario, seedOverride: seed, ct: ct);

        bool tick1Blocked =
            res.BaselineRun?.Trace.Any(t => t.Tick <= 2 && t.ControlMode == "OBSERVABILITY_BLOCKED") == true &&
            res.BaselineRun.MissionOutcome == MissionOutcomeKind.MissionAborted;

        bool fixedCleanly =
            res.Classification == TestClassification.PASS &&
            res.BaselineRun?.MissionOutcome == MissionOutcomeKind.MissionCompleted &&
            res.FaultRun?.MissionOutcome == MissionOutcomeKind.MissionCompleted;

        var status = tick1Blocked
            ? DefectProbeStatus.DEFECT_REPRODUCED
            : (fixedCleanly ? DefectProbeStatus.DEFECT_FIXED : DefectProbeStatus.INCONCLUSIVE);

        return new DefectProbeReport(
            DefectId: "BUG-02",
            SourceCommitSha: paths.GitCommitSha,
            ScenarioId: yelkinScenario.ScenarioId,
            Status: status,
            ObservedClassification: res.Classification,
            ObservedMissionOutcome: res.MissionOutcome,
            ExpectedFixedBehavior: "Thrusterless Yelkin sailboat authorizes sail/rudder GlobalWaypoint navigation under GNSS+IMU+wind and completes mission with measurable reduced-wind delta.",
            ObservedBehavior: res.SummaryReason,
            FirstDivergenceTick: tick1Blocked ? 1 : null,
            Summary: $"BUG-02 on {paths.GitCommitSha[..Math.Min(8, paths.GitCommitSha.Length)]}: {status} (class={res.Classification}, mission={res.MissionOutcome}).");
    }
}
