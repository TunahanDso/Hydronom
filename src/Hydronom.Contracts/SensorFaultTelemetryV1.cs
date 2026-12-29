using System;
using System.Collections.Generic;

namespace Hydronom.Contracts;

/// <summary>
/// Versioned contract (v1) describing a single requested vs actually applied sensor fault event
/// during pre-fault, active-fault, or post-fault recovery phases in deterministic simulation.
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
    string Details);

/// <summary>
/// Per-rule lifecycle audit distinguishing requested activation, actual applied effect,
/// and post-fault return to normal sensor delivery.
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
    bool RecoveredToNormal);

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
    IReadOnlyList<SensorFaultEventRecordV1> Events)
{
    public const string CurrentSchemaVersion = "hydronom.sensor_fault_telemetry.v1";
}
