using System.Text.Json.Serialization;

namespace Hydronom.ResilienceLab.Domain;

/// <summary>
/// HYD-RL-12 &amp; HYD-RL-13 mandatory 3-stage fault injection proof with independent evidence verification.
/// Writing a config field NEVER proves FaultApplied; expected vs observed rejection reasons must align
/// when an expected reason is required, otherwise the scenario classifies as INCONCLUSIVE.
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
    double? RecoveredAtSimSec = null,
    string EvidenceSource = "Unspecified",
    bool IndependentApplicationProof = true,
    string? ExpectedReason = null,
    string? ObservedReason = null,
    bool ReasonMatched = true)
{
    public bool AllThreeStagesProven =>
        FaultRequested && FaultApplied && IndependentApplicationProof && SystemResponseObserved && ReasonMatched;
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
    string ConsumedIntentReason,
    ulong HydRustStepNs = 0UL,
    string? SilProposalExplanation = null,
    string? ObservabilityFailureReason = null,
    DateTime? WallClockUtc = null,
    bool? EstimateAvailable = null,
    string? EstimateStatus = null,
    int? EstimateAcceptedUpdateCount = null,
    bool EstFieldsExplicitJsonNull = false);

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

/// <summary>
/// HYD-RL-18 — Resource &amp; performance telemetry captured for Resilience Lab spawned OS processes only.
/// Explicitly separates simulated time from real wall-clock execution time and records sampling parameters.
/// </summary>
public sealed record ResourceMonitorSummary
{
    public string MeasurementSource { get; init; } = "System.Diagnostics.Process";
    public int SamplingIntervalMs { get; init; } = 100;
    public int SampleCount { get; init; }
    public double CpuUsagePercentMean { get; init; }
    public double CpuUsagePercentPeak { get; init; }
    public long WorkingSetBytesMean { get; init; }
    public long WorkingSetBytesPeak { get; init; }
    public long PrivateMemoryBytesMean { get; init; }
    public long PrivateMemoryBytesPeak { get; init; }
    public long PeakMemoryBytes { get; init; }
    public double ThreadCountMean { get; init; }
    public int ThreadCountPeak { get; init; }
    public int? HandleCountPeak { get; init; }
    public double StartupDurationSec { get; init; }
    public double WallRuntimeDurationSec { get; init; }
    public double SimulationDurationSec { get; init; }
    public double RealTimeFactor { get; init; }
    public double ShutdownDurationSec { get; init; }
    public double? TickLatencyP50Ms { get; init; }
    public double? TickLatencyP95Ms { get; init; }
    public double? TickLatencyP99Ms { get; init; }
    public string TickLatencySource { get; init; } = "hydRustStepNs";
    public int OrphanProcessCount { get; init; }
}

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
    public string RuntimeAssemblySha256 { get; init; } = string.Empty;
    public string HydRustBinarySha256 { get; init; } = string.Empty;
    public bool RuntimeIsolationVerified { get; init; } = true;
    public required int Seed { get; init; }
    public required DateTime StartedUtc { get; init; }
    public required DateTime FinishedUtc { get; init; }

    public ProfileConfigurationMode ProfileConfigMode { get; init; } = ProfileConfigurationMode.OriginalProfile;
    public bool ProfileModifiedFromOriginal { get; init; }
    public IReadOnlyList<string> AddedAuxiliarySensors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RemovedSensors { get; init; } = Array.Empty<string>();
    public int OsProcessLaunchCount { get; init; } = 2; // Default: Runtime + hydrust-host

    public int RuntimePid { get; init; }
    public int HydRustPid { get; init; }
    public int ProcessExitCode { get; init; }
    public double StartupDurationSec { get; init; }
    public double ShutdownDurationSec { get; init; }
    public int OrphanProcessCount { get; init; }
    public int UnexpectedTerminationCount { get; init; }

    public required MissionOutcomeKind MissionOutcome { get; init; }
    public required string RawTerminalStatus { get; init; }
    public string? TerminalReason { get; init; }
    public int? EstimateAvailableTicks { get; init; }
    public int? EstimateUnavailableTicks { get; init; }
    public int? ZeroWrenchFailClosedTicks { get; init; }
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
    public ResourceMonitorSummary? ResourceMetrics { get; init; }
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

    public ProfileConfigurationMode ProfileConfigMode { get; init; } = ProfileConfigurationMode.OriginalProfile;
    public bool ProfileModifiedFromOriginal { get; init; }
    public IReadOnlyList<string> AddedAuxiliarySensors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RemovedSensors { get; init; } = Array.Empty<string>();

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
    public string RuntimeAssemblySha256 { get; init; } = string.Empty;
    public string HydRustBinarySha256 { get; init; } = string.Empty;
    public bool RuntimeIsolationVerified { get; init; } = true;
    public required int Seed { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required ExecutionScopeKind ExecutionScope { get; init; }
    public string ExecutionMode { get; init; } = string.Empty;
    public required TestClassification Classification { get; init; }
    public required MissionOutcomeKind MissionOutcome { get; init; }
    public required FaultHandlingOutcomeKind FaultHandlingOutcome { get; init; }
    public required string SummaryReason { get; init; }
    public bool RecoveryEvidenceObserved { get; init; }
    public string RecoveryEvidenceDetail { get; init; } = string.Empty;
    public bool SafeHandlingEvidenceObserved { get; init; }
    public string SafeHandlingEvidenceDetail { get; init; } = string.Empty;
    public CoverageEvidenceState InjectionEvidenceState { get; init; } = CoverageEvidenceState.NOT_VERIFIED;
    public CoverageEvidenceState DetectionEvidenceState { get; init; } = CoverageEvidenceState.NOT_VERIFIED;
    public CoverageEvidenceState ResponseEvidenceState { get; init; } = CoverageEvidenceState.NOT_VERIFIED;
    public CoverageEvidenceState SafeHandlingEvidenceState { get; init; } = CoverageEvidenceState.NOT_VERIFIED;
    public CoverageEvidenceState RecoveryEvidenceState { get; init; } = CoverageEvidenceState.NOT_VERIFIED;
    public CoverageEvidenceState MissionCompletionEvidenceState { get; init; } = CoverageEvidenceState.NOT_VERIFIED;
    public ProfileConfigurationMode ProfileConfigMode { get; init; } = ProfileConfigurationMode.OriginalProfile;
    public bool ProfileModifiedFromOriginal { get; init; }
    public IReadOnlyList<string> AddedAuxiliarySensors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RemovedSensors { get; init; } = Array.Empty<string>();
    public int? RuntimePid { get; init; }
    public int? HydRustPid { get; init; }
    public required IReadOnlyList<FaultInjectionProof> FaultProofs { get; init; }
    public required ResilienceMetricsSummary Metrics { get; init; }
    public ResourceMonitorSummary? ResourceMetrics { get; init; }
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
    string? EvidenceDirectory,
    string SourceCommitSha = "",
    string ExecutionMode = "",
    string RunId = "",
    DateTime? TimestampUtc = null,
    CoverageEvidenceState InjectionEvidence = CoverageEvidenceState.NOT_VERIFIED,
    CoverageEvidenceState DetectionEvidence = CoverageEvidenceState.NOT_VERIFIED,
    CoverageEvidenceState ResponseEvidence = CoverageEvidenceState.NOT_VERIFIED,
    CoverageEvidenceState SafeHandlingEvidence = CoverageEvidenceState.NOT_VERIFIED,
    CoverageEvidenceState RecoveryEvidence = CoverageEvidenceState.NOT_VERIFIED,
    CoverageEvidenceState MissionCompletionEvidence = CoverageEvidenceState.NOT_VERIFIED,
    string RuntimeAssemblySha256 = "",
    string HydRustBinarySha256 = "");
