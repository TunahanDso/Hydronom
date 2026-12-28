using System.Text.Json.Serialization;

namespace Hydronom.ResilienceLab.Domain;

/// <summary>
/// HYD-RL-12 mandatory 3-stage fault injection proof.
/// A fault scenario MUST NOT be classified PASS unless all three stages are evidenced.
/// </summary>
public sealed record FaultInjectionProof(
    string FaultId,
    string Domain,
    string FaultType,
    bool FaultRequested,
    string RequestedEvidence,
    bool FaultApplied,
    string AppliedEvidence,
    bool SystemResponseObserved,
    string ResponseEvidence,
    double? RequestedAtSimSec = null,
    double? AppliedAtSimSec = null,
    double? DetectedAtSimSec = null,
    double? RecoveredAtSimSec = null)
{
    public bool AllThreeStagesProven => FaultRequested && FaultApplied && SystemResponseObserved;
}

public sealed record TickTraceRecord(
    long Tick,
    double SimTimeSec,
    int RuntimePid,
    int? HydRustPid,
    string ProfileId,
    string VehicleId,
    string ControlMode,
    long HydRustCommandCount,
    long CSharpAllocatorCallCount,
    long PhysicalOutputCount,
    long DecisionTruthReadCount,
    byte OutputDomainCode,
    bool HydRustFaultLatched,
    bool HydRustNeutralized,
    string HydRustReason,
    double DesiredFx,
    double DesiredFy,
    double DesiredFz,
    double DesiredTz,
    double AchievedFx,
    double AchievedFy,
    double AchievedFz,
    double AchievedTz,
    double PosX,
    double PosY,
    double PosZ,
    double VelX,
    double VelY,
    double VelZ,
    double YawDeg,
    double EstX,
    double EstY,
    double EstZ,
    double EstYawDeg,
    double EnergyStepWh,
    double? RemainingBatteryWh,
    double CurrentEastMps,
    double CurrentNorthMps,
    double WindNorthMps,
    bool SilProposalEvaluated,
    bool SilProposalChanged,
    bool SilProposalCanEmitLive,
    string SilProposalReason,
    string ConsumedIntentKind,
    string ConsumedIntentReason);

public sealed record HealthHistoryPoint(
    long Tick,
    double SimTimeSec,
    string ControlMode,
    bool HydRustFaultLatched,
    bool HydRustNeutralized,
    string ConsumedIntentKind,
    string ConsumedIntentReason,
    double? RemainingBatteryWh);

public sealed record RecoveryEventRecord(
    double SimTimeSec,
    long Tick,
    string EventType,
    string Severity,
    string Code,
    string Message);

public sealed record RunExecutionRecord
{
    public required string RunId { get; init; }
    public required string ScenarioId { get; init; }
    public required string Role { get; init; } // "baseline" or "fault"
    public required ExecutionScopeKind ExecutionScope { get; init; }
    public required string VehicleFamily { get; init; }
    public required string VehicleProfile { get; init; }
    public required string VehicleProfileDigest { get; init; }
    public required string ConfigDigestSha256 { get; init; }
    public required string ScenarioDigestSha256 { get; init; }
    public required string GitCommitSha { get; init; }
    public required int Seed { get; init; }
    public required DateTime StartedUtc { get; init; }
    public required DateTime FinishedUtc { get; init; }

    public int RuntimePid { get; init; }
    public int HydRustPid { get; init; }
    public int ProcessExitCode { get; init; }
    public double ShutdownDurationSec { get; init; }
    public int OrphanProcessCount { get; init; }
    public int UnexpectedTerminationCount { get; init; }

    public required MissionOutcomeKind MissionOutcome { get; init; }
    public required string RawTerminalStatus { get; init; }
    public bool MissionCompleted { get; init; }
    public int WaypointsCompleted { get; init; }
    public int WaypointsTotal { get; init; }
    public double MissionDurationSec { get; init; }
    public int TotalTicks { get; init; }
    public double TotalPathLengthM { get; init; }
    public double FinalDistanceToTargetM { get; init; }
    public double MeanCrossTrackErrorM { get; init; }
    public double MaxCrossTrackErrorM { get; init; }
    public int CollisionCount { get; init; }
    public double EnergyConsumedWh { get; init; }
    public double? RemainingBatteryWh { get; init; }
    public int UnnecessaryHoldTicks { get; init; }
    public int DeliberateRiskHoldTicks { get; init; }
    public int EcoCruiseTicks { get; init; }
    public int DecisionChangeTicks { get; init; }

    public long HydRustCommandCount { get; init; }
    public long CSharpAllocatorCallCount { get; init; }
    public long PhysicalOutputCount { get; init; }
    public long DecisionTruthReadCount { get; init; }

    public bool RealRuntimeOutputObserved { get; init; }
    public IReadOnlyList<TickTraceRecord> Trace { get; init; } = Array.Empty<TickTraceRecord>();
    public IReadOnlyList<HealthHistoryPoint> HealthHistory { get; init; } = Array.Empty<HealthHistoryPoint>();
    public IReadOnlyList<RecoveryEventRecord> FaultEvents { get; init; } = Array.Empty<RecoveryEventRecord>();
    public IReadOnlyList<RecoveryEventRecord> DetectionEvents { get; init; } = Array.Empty<RecoveryEventRecord>();
    public IReadOnlyList<RecoveryEventRecord> RecoveryEvents { get; init; } = Array.Empty<RecoveryEventRecord>();
    public string RuntimeStderrRedacted { get; init; } = string.Empty;
    public string HydRustProxyLogRedacted { get; init; } = string.Empty;
}

/// <summary>
/// HYD-RL-09 — Standardized resilience metrics with explicit units and zero critical-failure masking.
/// </summary>
public sealed record ResilienceMetricsSummary
{
    public double? MeanDetectionTimeSec { get; init; }
    public double DetectionRate { get; init; }
    public double FalseAlarmRate { get; init; }
    public double? RecoveryTimeSec { get; init; }
    public double MissionCompletionRatio { get; init; }
    public double MaximumDeviationFromBaselineM { get; init; }
    public double MaximumStateEstimationErrorM { get; init; }
    public double MaximumStateUncertaintyM { get; init; }
    public double DegradedModeDurationSec { get; init; }
    public double DataLossRatio { get; init; }
    public bool ProcessSurvival { get; init; }
    public int UnexpectedTerminationCount { get; init; }
    public int RepeatedFailureCount { get; init; }
    public int OrphanProcessCount { get; init; }
    public double EnergyConsumedWh { get; init; }
    public double? EnergyPerMeterWh { get; init; }
    public bool EnergyEfficiencyClaimValid { get; init; }
    public IReadOnlyList<string> CriticalFailures { get; init; } = Array.Empty<string>();
}

public sealed record ExperimentEvaluationResult
{
    public required string ExperimentRunId { get; init; }
    public required string ScenarioId { get; init; }
    public required string Title { get; init; }
    public required string VehicleFamily { get; init; }
    public required string VehicleProfile { get; init; }
    public required int Seed { get; init; }
    public required ExecutionScopeKind ExecutionScope { get; init; }

    public required TestClassification Classification { get; init; }
    public required MissionOutcomeKind MissionOutcome { get; init; }
    public required FaultHandlingOutcomeKind FaultHandlingOutcome { get; init; }
    public required string SummaryReason { get; init; }

    public string? MissingContractGap { get; init; }
    public RunExecutionRecord? BaselineRun { get; init; }
    public RunExecutionRecord? FaultRun { get; init; }
    public IReadOnlyList<FaultInjectionProof> FaultProofs { get; init; } = Array.Empty<FaultInjectionProof>();
    public required ResilienceMetricsSummary Metrics { get; init; }
    public IReadOnlyList<string> Violations { get; init; } = Array.Empty<string>();
    public string? EvidenceDirectory { get; init; }
}

public sealed record EvidenceFileChecksum(
    [property: JsonPropertyName("relativePath")] string RelativePath,
    [property: JsonPropertyName("sizeBytes")] long SizeBytes,
    [property: JsonPropertyName("sha256Hex")] string Sha256Hex);

public sealed record EvidenceManifestV1
{
    public const string CurrentSchemaId = "hydronom.resilience_evidence.v1";
    public const int CurrentSchemaVersion = 1;

    public required string SchemaId { get; init; }
    public required int SchemaVersion { get; init; }
    public required string ExperimentRunId { get; init; }
    public required string ScenarioId { get; init; }
    public required string ScenarioDigestSha256 { get; init; }
    public required string VehicleFamily { get; init; }
    public required string VehicleProfile { get; init; }
    public required string VehicleProfileDigest { get; init; }
    public required string GitCommitSha { get; init; }
    public required int Seed { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required ExecutionScopeKind ExecutionScope { get; init; }
    public required TestClassification Classification { get; init; }
    public required MissionOutcomeKind MissionOutcome { get; init; }
    public required FaultHandlingOutcomeKind FaultHandlingOutcome { get; init; }
    public required string SummaryReason { get; init; }
    public int? RuntimePid { get; init; }
    public int? HydRustPid { get; init; }
    public required IReadOnlyList<FaultInjectionProof> FaultProofs { get; init; }
    public required ResilienceMetricsSummary Metrics { get; init; }
    public required IReadOnlyList<EvidenceFileChecksum> Artifacts { get; init; }
    public required string ManifestDigestSha256 { get; init; }
}

public sealed record CampaignDefinition
{
    [JsonPropertyName("campaignId")]
    public string CampaignId { get; init; } = string.Empty;

    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; init; } = "1.0.0";

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("seeds")]
    public IReadOnlyList<int> Seeds { get; init; } = new[] { 1337, 2026, 4096 };

    [JsonPropertyName("scenarioFiles")]
    public IReadOnlyList<string> ScenarioFiles { get; init; } = Array.Empty<string>();
}

public sealed record CampaignCheckpoint
{
    public required string CampaignId { get; init; }
    public required string GitCommitSha { get; init; }
    public required DateTime StartedUtc { get; init; }
    public required DateTime UpdatedUtc { get; init; }
    public required int TotalPlannedRuns { get; init; }
    public required List<CampaignRunSummaryEntry> CompletedRuns { get; init; }
}

public sealed record CampaignRunSummaryEntry(
    string EntryKey,
    string ScenarioId,
    string VehicleFamily,
    int Seed,
    TestClassification Classification,
    MissionOutcomeKind MissionOutcome,
    FaultHandlingOutcomeKind FaultHandlingOutcome,
    ExecutionScopeKind ExecutionScope,
    bool AllFaultProofsProven,
    string SummaryReason,
    string? EvidenceDirectory);
