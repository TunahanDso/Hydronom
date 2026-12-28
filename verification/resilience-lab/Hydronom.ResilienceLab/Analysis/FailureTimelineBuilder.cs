using System.Text.Json.Serialization;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Analysis;

/// <summary>
/// HYD-RL-16 — Studio Engineering Inspector compatible failure timeline event.
/// Missing events are NEVER fabricated with placeholder values.
/// </summary>
public sealed record FailureTimelineEvent(
    [property: JsonPropertyName("tick")] long? Tick,
    [property: JsonPropertyName("simulationTimestampSec")] double? SimulationTimestampSec,
    [property: JsonPropertyName("wallClockUtc")] DateTime? WallClockUtc,
    [property: JsonPropertyName("component")] string Component,
    [property: JsonPropertyName("eventType")] string EventType,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("correlationId")] string CorrelationId,
    [property: JsonPropertyName("evidenceSource")] string EvidenceSource);

public sealed record FailureTimelineV1
{
    public const string CurrentSchemaId = "hydronom.resilience_timeline.v1";
    public const string CurrentSchemaVersion = "1.0.0";

    [JsonPropertyName("schemaId")]
    public string SchemaId { get; init; } = CurrentSchemaId;

    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonPropertyName("experimentRunId")]
    public required string ExperimentRunId { get; init; }

    [JsonPropertyName("scenarioId")]
    public required string ScenarioId { get; init; }

    [JsonPropertyName("vehicleFamily")]
    public required string VehicleFamily { get; init; }

    [JsonPropertyName("vehicleProfile")]
    public required string VehicleProfile { get; init; }

    [JsonPropertyName("seed")]
    public required int Seed { get; init; }

    [JsonPropertyName("gitCommitSha")]
    public required string GitCommitSha { get; init; }

    [JsonPropertyName("classification")]
    public required string Classification { get; init; }

    [JsonPropertyName("missionOutcome")]
    public required string MissionOutcome { get; init; }

    [JsonPropertyName("faultHandlingOutcome")]
    public required string FaultHandlingOutcome { get; init; }

    [JsonPropertyName("events")]
    public required IReadOnlyList<FailureTimelineEvent> Events { get; init; }
}

/// <summary>
/// Extracts a causally ordered failure/recovery event timeline strictly from real observed
/// evidence (fault proofs, trace deltas vs baseline, detection events, recovery events, terminal state).
/// Never fabricates missing events.
/// </summary>
public static class FailureTimelineBuilder
{
    public static FailureTimelineV1 Build(ExperimentEvaluationResult eval)
    {
        var events = new List<FailureTimelineEvent>();
        var primary = eval.FaultRun ?? eval.BaselineRun;
        var baseline = eval.BaselineRun;
        string corrBase = eval.ExperimentRunId;

        // 1. Fault requested & applied from verified proofs
        foreach (var proof in eval.FaultProofs)
        {
            string corr = $"{corrBase}:{proof.FaultId}";
            if (proof.FaultRequested)
            {
                events.Add(new FailureTimelineEvent(
                    Tick: proof.RequestedAtSimSec.HasValue ? TryFindTickAtTime(primary, proof.RequestedAtSimSec.Value) : null,
                    SimulationTimestampSec: proof.RequestedAtSimSec,
                    WallClockUtc: null,
                    Component: $"{proof.Domain}/{proof.FaultType}",
                    EventType: "FaultRequested",
                    Reason: proof.RequestedEvidence,
                    CorrelationId: corr,
                    EvidenceSource: "ScenarioContract"));
            }

            if (proof.FaultApplied && proof.IndependentApplicationProof)
            {
                events.Add(new FailureTimelineEvent(
                    Tick: proof.AppliedAtSimSec.HasValue ? TryFindTickAtTime(primary, proof.AppliedAtSimSec.Value) : null,
                    SimulationTimestampSec: proof.AppliedAtSimSec,
                    WallClockUtc: null,
                    Component: $"{proof.Domain}/{proof.FaultType}",
                    EventType: "FaultApplied",
                    Reason: proof.AppliedEvidence,
                    CorrelationId: corr,
                    EvidenceSource: proof.EvidenceSource));
            }
        }

        if (primary is not null && primary.Trace.Count > 0)
        {
            var baseByTick = baseline?.Trace.ToDictionary(t => t.Tick);

            // 2. First affected observation (estimate delta vs baseline or NaN estimate after tick 0)
            TickTraceRecord? firstObs = null;
            string firstObsReason = string.Empty;
            foreach (var t in primary.Trace)
            {
                if (t.Tick > 0 && (!double.IsFinite(t.EstX) || !double.IsFinite(t.EstY)))
                {
                    firstObs = t;
                    firstObsReason = "Authoritative estimated pose unavailable (non-finite estX/estY).";
                    break;
                }
                if (t.SilProposalExplanation is { } exp && exp.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase))
                {
                    firstObs = t;
                    firstObsReason = exp;
                    break;
                }
                if (baseByTick is not null && baseByTick.TryGetValue(t.Tick, out var bt) &&
                    double.IsFinite(t.EstX) && double.IsFinite(bt.EstX))
                {
                    double estDelta = Math.Sqrt(Math.Pow(t.EstX - bt.EstX, 2) + Math.Pow(t.EstY - bt.EstY, 2) + Math.Pow(t.EstZ - bt.EstZ, 2));
                    if (estDelta > 0.05)
                    {
                        firstObs = t;
                        firstObsReason = $"Estimated position diverged from baseline by {estDelta:F3}m.";
                        break;
                    }
                }
            }
            if (firstObs is not null)
            {
                events.Add(new FailureTimelineEvent(
                    firstObs.Tick, firstObs.SimTimeSec, firstObs.WallClockUtc,
                    "StateEstimation", "FirstAffectedObservation", firstObsReason,
                    $"{corrBase}:obs:{firstObs.Tick}", "TraceTelemetry"));
            }

            // 3. First health degradation (past tick 0 warmup)
            var firstDeg = primary.Trace.FirstOrDefault(t =>
                t.HydRustFaultLatched || t.HydRustNeutralized ||
                t.ControlMode == "OBSERVABILITY_BLOCKED" ||
                (t.Tick > 0 && t.ControlMode == "ESTIMATE_UNAVAILABLE") ||
                t.ConsumedIntentReason is "SIL_ECO_CRUISE_SPEED" or "SIL_ENERGY_RESERVE");
            if (firstDeg is not null)
            {
                events.Add(new FailureTimelineEvent(
                    firstDeg.Tick, firstDeg.SimTimeSec, firstDeg.WallClockUtc,
                    firstDeg.HydRustFaultLatched || firstDeg.HydRustNeutralized ? "HydRustHost" : "RuntimeHealth",
                    "FirstHealthDegradation",
                    $"mode={firstDeg.ControlMode}, hrFault={firstDeg.HydRustFaultLatched}, hrNeutralized={firstDeg.HydRustNeutralized}, intent={firstDeg.ConsumedIntentReason}",
                    $"{corrBase}:health:{firstDeg.Tick}", "HealthHistory"));
            }

            // 4. State rejection (ObservabilityGate / StateAuthority / Stale rejection)
            var stateRej = primary.Trace.FirstOrDefault(t =>
                t.ControlMode == "OBSERVABILITY_BLOCKED" ||
                !string.IsNullOrWhiteSpace(t.ObservabilityFailureReason) ||
                (t.Tick > 0 && t.ControlMode == "ESTIMATE_UNAVAILABLE") ||
                (t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false));
            if (stateRej is not null)
            {
                events.Add(new FailureTimelineEvent(
                    stateRej.Tick, stateRej.SimTimeSec, stateRej.WallClockUtc,
                    "MissionObservabilityGate/StateAuthority", "StateRejection",
                    stateRej.ObservabilityFailureReason ?? stateRej.SilProposalExplanation ?? stateRej.ControlMode,
                    $"{corrBase}:reject:{stateRej.Tick}", "RuntimeDecisionGate"));
            }

            // 5. Decision change vs baseline
            if (baseByTick is not null)
            {
                var decChg = primary.Trace.FirstOrDefault(t =>
                    baseByTick.TryGetValue(t.Tick, out var bt) &&
                    (!string.Equals(t.ConsumedIntentKind, bt.ConsumedIntentKind, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(t.ConsumedIntentReason, bt.ConsumedIntentReason, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(t.ControlMode, bt.ControlMode, StringComparison.OrdinalIgnoreCase)));
                if (decChg is not null)
                {
                    var bt = baseByTick[decChg.Tick];
                    events.Add(new FailureTimelineEvent(
                        decChg.Tick, decChg.SimTimeSec, decChg.WallClockUtc,
                        "DecisionEngine", "DecisionChange",
                        $"mode {bt.ControlMode}->{decChg.ControlMode}, intent {bt.ConsumedIntentKind}({bt.ConsumedIntentReason})->{decChg.ConsumedIntentKind}({decChg.ConsumedIntentReason})",
                        $"{corrBase}:dec:{decChg.Tick}", "BaselineVsFaultTrace"));
                }

                // 6. Motion target change (desiredFx/Fy/Fz/Tz delta vs baseline)
                var mtChg = primary.Trace.FirstOrDefault(t =>
                    baseByTick.TryGetValue(t.Tick, out var bt) &&
                    (Math.Abs(t.DesiredFx - bt.DesiredFx) > 0.25 || Math.Abs(t.DesiredTz - bt.DesiredTz) > 0.05));
                if (mtChg is not null)
                {
                    var bt = baseByTick[mtChg.Tick];
                    events.Add(new FailureTimelineEvent(
                        mtChg.Tick, mtChg.SimTimeSec, mtChg.WallClockUtc,
                        "ControlAndSafetyLimiter", "MotionTargetChange",
                        $"desiredFx {bt.DesiredFx:F2}->{mtChg.DesiredFx:F2}N, desiredTz {bt.DesiredTz:F2}->{mtChg.DesiredTz:F2}Nm",
                        $"{corrBase}:mt:{mtChg.Tick}", "BaselineVsFaultTrace"));
                }

                // 7. Virtual output change (achievedFx/Tz delta vs baseline)
                var voChg = primary.Trace.FirstOrDefault(t =>
                    baseByTick.TryGetValue(t.Tick, out var bt) &&
                    (Math.Abs(t.AchievedFx - bt.AchievedFx) > 0.25 || Math.Abs(t.AchievedTz - bt.AchievedTz) > 0.05));
                if (voChg is not null)
                {
                    var bt = baseByTick[voChg.Tick];
                    events.Add(new FailureTimelineEvent(
                        voChg.Tick, voChg.SimTimeSec, voChg.WallClockUtc,
                        "HydRustVirtualActuator", "VirtualOutputChange",
                        $"achievedFx {bt.AchievedFx:F2}->{voChg.AchievedFx:F2}N, achievedTz {bt.AchievedTz:F2}->{voChg.AchievedTz:F2}Nm",
                        $"{corrBase}:vout:{voChg.Tick}", "BaselineVsFaultTrace"));
                }
            }

            // 8. Recovery start / complete (only if genuine recovery events or proof recovery timestamp exist!)
            if (primary.RecoveryEvents.Count > 0)
            {
                var r0 = primary.RecoveryEvents[0];
                events.Add(new FailureTimelineEvent(
                    r0.Tick, r0.SimTimeSec, null,
                    "RecoverySupervisor", "RecoveryStart", $"{r0.Code}: {r0.Message}",
                    $"{corrBase}:recstart:{r0.Tick}", "RecoveryEvents"));
            }

            var recProof = eval.FaultProofs.FirstOrDefault(p => p.RecoveredAtSimSec.HasValue);
            if (recProof is not null)
            {
                events.Add(new FailureTimelineEvent(
                    TryFindTickAtTime(primary, recProof.RecoveredAtSimSec!.Value),
                    recProof.RecoveredAtSimSec,
                    null,
                    "MissionAutonomy", "RecoveryComplete",
                    $"Recovered under fault '{recProof.FaultId}' at t={recProof.RecoveredAtSimSec:F2}s.",
                    $"{corrBase}:reccomplete:{recProof.FaultId}", "FaultProof"));
            }

            // 9. Mission terminal state
            var last = primary.Trace[^1];
            events.Add(new FailureTimelineEvent(
                last.Tick, last.SimTimeSec, last.WallClockUtc ?? primary.FinishedUtc,
                "MissionSupervisor", "MissionTerminalState",
                $"terminal={primary.RawTerminalStatus}, wp={primary.WaypointsCompleted}/{primary.WaypointsTotal}, path={primary.TotalPathLengthM:F2}m, E={primary.EnergyConsumedWh:F4}Wh",
                $"{corrBase}:terminal", "MissionSummary"));
        }
        else
        {
            events.Add(new FailureTimelineEvent(
                null, null, primary?.FinishedUtc,
                "ResilienceRunner", "MissionTerminalState",
                $"classification={eval.Classification}, mission={eval.MissionOutcome}, reason={eval.SummaryReason}",
                $"{corrBase}:terminal", "RunnerEvaluation"));
        }

        // Order monotonically by simulation timestamp (preserving insertion order on ties)
        var ordered = events
            .Select((e, idx) => (e, idx))
            .OrderBy(x => x.e.SimulationTimestampSec ?? double.MaxValue)
            .ThenBy(x => x.e.Tick ?? long.MaxValue)
            .ThenBy(x => x.idx)
            .Select(x => x.e)
            .ToArray();

        return new FailureTimelineV1
        {
            ExperimentRunId = eval.ExperimentRunId,
            ScenarioId = eval.ScenarioId,
            VehicleFamily = eval.VehicleFamily,
            VehicleProfile = eval.VehicleProfile,
            Seed = eval.Seed,
            GitCommitSha = primary?.GitCommitSha ?? "unknown",
            Classification = eval.Classification.ToString(),
            MissionOutcome = eval.MissionOutcome.ToString(),
            FaultHandlingOutcome = eval.FaultHandlingOutcome.ToString(),
            Events = ordered
        };
    }

    private static long? TryFindTickAtTime(RunExecutionRecord? run, double simSec)
    {
        if (run is null || run.Trace.Count == 0) return null;
        var nearest = run.Trace.OrderBy(t => Math.Abs(t.SimTimeSec - simSec)).First();
        return nearest.Tick;
    }
}
