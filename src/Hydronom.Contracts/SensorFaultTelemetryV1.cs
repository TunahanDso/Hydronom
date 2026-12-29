using System;
using System.Collections.Generic;

namespace Hydronom.Contracts;

/// <summary>
/// Explicit, non-overlapping semantic outcome classifications for sensor fault injection.
/// Distinguishes adapter-provable outcomes from downstream estimator and mission recovery observations.
/// </summary>
public enum SensorFaultOutcomeKindV1
{
    NormalSampleDelivered = 0,
    FaultRequested = 1,
    FaultApplied = 2,
    MeasurementSuppressed = 3,
    MeasurementDelayed = 4,
    MeasurementDiscarded = 5,
    SensorDataRestored = 6
}

/// <summary>
/// Read-only observation contract separating adapter-provable <see cref="SensorDataRestored"/>
/// from downstream <see cref="EstimatorRecoveryObserved"/> and <see cref="MissionRecoveryObserved"/>.
/// A sensor fault adapter MUST NEVER assert estimator or mission recovery on its own.
/// </summary>
public sealed record DownstreamRecoveryObservationV1(
    string FaultId,
    bool SensorDataRestored,
    double? SensorDataRestoredSimTimeSec,
    bool EstimatorRecoveryObserved,
    double? EstimatorRecoverySimTimeSec,
    string? EstimatorEvidence,
    bool MissionRecoveryObserved,
    double? MissionRecoverySimTimeSec,
    string? MissionEvidence);

/// <summary>
/// Versioned contract (v1) describing a single requested vs actually applied sensor fault event
/// during pre-fault, active-fault, post-fault drain/discard, or post-fault recovery phases in deterministic simulation.
/// </summary>
public sealed record SensorFaultEventRecordV1(
    double SimTimeSec,
    string FaultId,
    string SensorId,
    string DataKind,
    string Phase,
    string RequestedFaultType,
    bool RequestedActive,
    bool Applied,
    string AppliedFaultType,
    bool SampleDelivered,
    DateTime? OriginalCaptureUtc,
    DateTime DeliveryUtc,
    double? EffectiveAgeMs,
    string Details,
    SensorFaultOutcomeKindV1 Outcome = SensorFaultOutcomeKindV1.NormalSampleDelivered,
    string? DiscardReason = null);

/// <summary>
/// Per-rule lifecycle audit distinguishing requested activation, actual applied effect,
/// suppressed/delayed/discarded sample counts, discard reasons, and adapter-provable sensor restoration.
/// </summary>
public sealed record SensorFaultRuleLifecycleV1(
    string FaultId,
    string TargetSensor,
    string MatchedSensorId,
    string RequestedFaultType,
    double StartSimTimeSec,
    double EndSimTimeSec,
    int PreFaultNormalReadCount,
    int RequestedReadCount,
    int AppliedReadCount,
    int PostFaultNormalReadCount,
    double? FirstRequestedSimTimeSec,
    double? FirstAppliedSimTimeSec,
    double? LastAppliedSimTimeSec,
    double? RecoveredSimTimeSec,
    bool RecoveredToNormal,
    int SuppressedReadCount = 0,
    int DelayedReadCount = 0,
    int DiscardedReadCount = 0,
    int DrainedPostFaultReadCount = 0,
    IReadOnlyList<string>? DiscardReasons = null,
    bool SensorDataRestored = false,
    double? SensorDataRestoredSimTimeSec = null,
    string? LatencyQueueExitPolicy = null);

/// <summary>
/// Versioned telemetry snapshot of deterministic simulation sensor fault injection state and audit trail.
/// </summary>
public sealed record SensorFaultTelemetrySnapshotV1(
    string SchemaVersion,
    double SimTimeSec,
    int Seed,
    string SensorSource,
    int RuleCount,
    IReadOnlyList<string> RequestedFaultIds,
    IReadOnlyList<string> AppliedFaultIds,
    IReadOnlyList<SensorFaultRuleLifecycleV1> Rules,
    IReadOnlyList<SensorFaultEventRecordV1> Events,
    IReadOnlyList<DownstreamRecoveryObservationV1>? DownstreamRecovery = null)
{
    public const string CurrentSchemaVersion = "hydronom.sim_sensor_faults.v1";
}
