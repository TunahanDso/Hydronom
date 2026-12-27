using Hydronom.Core.Fusion.Models;
using Hydronom.Runtime.Diagnostics.Snapshots;

namespace Hydronom.Runtime.Telemetry;

/// <summary>
/// Runtime içindeki sensor/fusion/state bilgisini Gateway ve Ops tüketimine hazır
/// sade ve kayıpsız telemetry özetine dönüştürür.
/// </summary>
public sealed class TelemetryBridge
{
    public const int CurrentSummarySchemaVersion = 2;

    public RuntimeTelemetrySummary Project(RuntimeDiagnosticsSnapshot snapshot)
    {
        var safe = snapshot.Sanitized();
        var capabilities = safe.SensorCapabilities.Sanitized();
        var sensors = safe.SensorHealth.Sensors;

        bool? anySimulated = null;
        bool? allSimulated = null;
        bool? anyReplay = null;
        if (sensors is { Count: > 0 })
        {
            anySimulated = sensors.Any(s => s.Simulated);
            allSimulated = sensors.All(s => s.Simulated);
            anyReplay = sensors.Any(s => s.Replay);
        }

        DateTime? stateTimestampUtc =
            safe.StateTelemetry.StateTimestampUtc != default &&
            safe.StateTelemetry.StateTimestampUtc.Kind == DateTimeKind.Utc
                ? safe.StateTelemetry.StateTimestampUtc
                : null;

        RuntimeTelemetryTemporalEvidence? temporalEvidence =
            safe.StateTelemetry.TemporalEvidence is { } evidence
                ? RuntimeTelemetryTemporalEvidence.From(evidence)
                : null;

        return new RuntimeTelemetrySummary(
            RuntimeId: safe.RuntimeId,
            TimestampUtc: safe.TimestampUtc,
            OverallHealth: safe.OverallHealth,
            HasCriticalIssue: safe.HasCriticalIssue,
            HasWarnings: safe.HasWarnings,
            SensorCount: safe.SensorHealth.SensorCount,
            HealthySensorCount: safe.SensorHealth.HealthyCount,
            CapabilityCount: capabilities.CapabilityCount,
            AvailableCapabilityCount: capabilities.AvailableCount,
            DegradedCapabilityCount: capabilities.DegradedCount,
            MissingCapabilityCount: capabilities.MissingCount,
            HasGlobalPositionCapability: capabilities.HasGlobalPosition,
            HasLocalPositionCapability: capabilities.HasLocalPosition,
            HasAttitudeCapability: capabilities.HasAttitude,
            HasDepthCapability: capabilities.HasDepth,
            HasObstacleDetectionCapability: capabilities.HasObstacleDetection,
            CapabilitySummary: capabilities.Summary,
            FusionEngineName: safe.FusionDiagnostics.FusionEngineName,
            FusionProducedCandidate: safe.FusionDiagnostics.ProducedCandidate,
            FusionConfidence: safe.FusionDiagnostics.Confidence,
            VehicleId: safe.StateTelemetry.VehicleId,
            HasState: safe.StateTelemetry.HasState,
            StateX: safe.StateTelemetry.Pose.X,
            StateY: safe.StateTelemetry.Pose.Y,
            StateZ: safe.StateTelemetry.Pose.Z,
            StateYawDeg: safe.StateTelemetry.Pose.YawDeg,
            StateConfidence: safe.StateTelemetry.Confidence,
            LastStateDecision: safe.StateTelemetry.LastDecision.ToString(),
            LastStateAccepted: safe.StateTelemetry.LastUpdateAccepted,
            AcceptedStateUpdateCount: safe.StateTelemetry.AcceptedUpdateCount,
            RejectedStateUpdateCount: safe.StateTelemetry.RejectedUpdateCount,
            Summary: safe.Summary
        )
        {
            SchemaVersion = CurrentSummarySchemaVersion,
            AnySensorSimulated = anySimulated,
            AllSensorsSimulated = allSimulated,
            AnySensorReplay = anyReplay,
            StateTimestampUtc = stateTimestampUtc,
            TemporalEvidence = temporalEvidence
        }.Sanitized();
    }
}

/// <summary>
/// Tek bir ölçüm kaynağının kimlik ve orijinal yakalama zamanı (kayıpsız projeksiyon).
/// </summary>
public readonly record struct RuntimeTelemetryObservation(
    string SampleId,
    string SensorId,
    string SourceId,
    string DataKind,
    DateTime CaptureUtc,
    string? TruthTraceId
)
{
    public static RuntimeTelemetryObservation From(FusionObservation observation) => new(
        SampleId: observation.SampleId,
        SensorId: observation.SensorId,
        SourceId: observation.SourceId,
        DataKind: observation.DataKind.ToString(),
        CaptureUtc: observation.CaptureUtc,
        TruthTraceId: string.IsNullOrWhiteSpace(observation.TruthTraceId) ? null : observation.TruthTraceId.Trim()
    );
}

/// <summary>
/// Füzyon bileşeninin modu ve dayandığı orijinal/önceki ölçüm kimlikleri.
/// </summary>
public readonly record struct RuntimeTelemetryComponentEvidence(
    string Mode,
    RuntimeTelemetryObservation? Observation,
    RuntimeTelemetryObservation? PreviousObservation
)
{
    public static RuntimeTelemetryComponentEvidence From(FusionComponentEvidence component) => new(
        Mode: component.Mode.ToString(),
        Observation: component.Observation is { } obs ? RuntimeTelemetryObservation.From(obs) : null,
        PreviousObservation: component.PreviousObservation is { } prev ? RuntimeTelemetryObservation.From(prev) : null
    );
}

/// <summary>
/// FusionTemporalEvidence'in 8 bileşeniyle birlikte kayıpsız harici telemetri projeksiyonu.
/// </summary>
public readonly record struct RuntimeTelemetryTemporalEvidence(
    string Domain,
    DateTime EvaluatedUtc,
    DateTime CohortStartUtc,
    DateTime CohortEndUtc,
    DateTime OldestObservationUtc,
    RuntimeTelemetryComponentEvidence HorizontalPosition,
    RuntimeTelemetryComponentEvidence VerticalPosition,
    RuntimeTelemetryComponentEvidence Yaw,
    RuntimeTelemetryComponentEvidence Roll,
    RuntimeTelemetryComponentEvidence Pitch,
    RuntimeTelemetryComponentEvidence HorizontalVelocity,
    RuntimeTelemetryComponentEvidence VerticalVelocity,
    RuntimeTelemetryComponentEvidence AngularVelocity
)
{
    public static RuntimeTelemetryTemporalEvidence From(FusionTemporalEvidence evidence) => new(
        Domain: evidence.Domain.ToString(),
        EvaluatedUtc: evidence.EvaluatedUtc,
        CohortStartUtc: evidence.CohortStartUtc,
        CohortEndUtc: evidence.CohortEndUtc,
        OldestObservationUtc: evidence.OldestObservationUtc,
        HorizontalPosition: RuntimeTelemetryComponentEvidence.From(evidence.HorizontalPosition),
        VerticalPosition: RuntimeTelemetryComponentEvidence.From(evidence.VerticalPosition),
        Yaw: RuntimeTelemetryComponentEvidence.From(evidence.Yaw),
        Roll: RuntimeTelemetryComponentEvidence.From(evidence.Roll),
        Pitch: RuntimeTelemetryComponentEvidence.From(evidence.Pitch),
        HorizontalVelocity: RuntimeTelemetryComponentEvidence.From(evidence.HorizontalVelocity),
        VerticalVelocity: RuntimeTelemetryComponentEvidence.From(evidence.VerticalVelocity),
        AngularVelocity: RuntimeTelemetryComponentEvidence.From(evidence.AngularVelocity)
    );
}

/// <summary>
/// Gateway/Ops tarafına taşınabilecek sade runtime telemetry özeti.
/// Bu DTO bilinçli olarak düz ve JSON dostu tutulmuştur; SchemaVersion >= 2 ile
/// sensör simülasyon/replay provenance ve tam FusionTemporalEvidence bilgisini taşır.
/// </summary>
public readonly record struct RuntimeTelemetrySummary(
    string RuntimeId,
    DateTime TimestampUtc,
    string OverallHealth,
    bool HasCriticalIssue,
    bool HasWarnings,
    int SensorCount,
    int HealthySensorCount,
    int CapabilityCount,
    int AvailableCapabilityCount,
    int DegradedCapabilityCount,
    int MissingCapabilityCount,
    bool HasGlobalPositionCapability,
    bool HasLocalPositionCapability,
    bool HasAttitudeCapability,
    bool HasDepthCapability,
    bool HasObstacleDetectionCapability,
    string CapabilitySummary,
    string FusionEngineName,
    bool FusionProducedCandidate,
    double FusionConfidence,
    string VehicleId,
    bool HasState,
    double StateX,
    double StateY,
    double StateZ,
    double StateYawDeg,
    double StateConfidence,
    string LastStateDecision,
    bool LastStateAccepted,
    int AcceptedStateUpdateCount,
    int RejectedStateUpdateCount,
    string Summary
)
{
    public int SchemaVersion { get; init; }
    public string? ActiveProfileId { get; init; }
    public bool? AnySensorSimulated { get; init; }
    public bool? AllSensorsSimulated { get; init; }
    public bool? AnySensorReplay { get; init; }
    public DateTime? StateTimestampUtc { get; init; }
    public RuntimeTelemetryTemporalEvidence? TemporalEvidence { get; init; }

    public RuntimeTelemetrySummary Sanitized()
    {
        return new RuntimeTelemetrySummary(
            RuntimeId: string.IsNullOrWhiteSpace(RuntimeId) ? "hydronom_runtime" : RuntimeId.Trim(),
            TimestampUtc: TimestampUtc == default ? DateTime.UtcNow : TimestampUtc,
            OverallHealth: string.IsNullOrWhiteSpace(OverallHealth) ? "Unknown" : OverallHealth.Trim(),
            HasCriticalIssue: HasCriticalIssue,
            HasWarnings: HasWarnings,
            SensorCount: SensorCount < 0 ? 0 : SensorCount,
            HealthySensorCount: HealthySensorCount < 0 ? 0 : HealthySensorCount,
            CapabilityCount: CapabilityCount < 0 ? 0 : CapabilityCount,
            AvailableCapabilityCount: AvailableCapabilityCount < 0 ? 0 : AvailableCapabilityCount,
            DegradedCapabilityCount: DegradedCapabilityCount < 0 ? 0 : DegradedCapabilityCount,
            MissingCapabilityCount: MissingCapabilityCount < 0 ? 0 : MissingCapabilityCount,
            HasGlobalPositionCapability: HasGlobalPositionCapability,
            HasLocalPositionCapability: HasLocalPositionCapability,
            HasAttitudeCapability: HasAttitudeCapability,
            HasDepthCapability: HasDepthCapability,
            HasObstacleDetectionCapability: HasObstacleDetectionCapability,
            CapabilitySummary: string.IsNullOrWhiteSpace(CapabilitySummary)
                ? "No runtime sensor capability summary."
                : CapabilitySummary.Trim(),
            FusionEngineName: string.IsNullOrWhiteSpace(FusionEngineName) ? "unknown_fusion" : FusionEngineName.Trim(),
            FusionProducedCandidate: FusionProducedCandidate,
            FusionConfidence: Clamp01(FusionConfidence),
            VehicleId: string.IsNullOrWhiteSpace(VehicleId) ? "UNKNOWN" : VehicleId.Trim(),
            HasState: HasState,
            StateX: Safe(StateX),
            StateY: Safe(StateY),
            StateZ: Safe(StateZ),
            StateYawDeg: Safe(StateYawDeg),
            StateConfidence: Clamp01(StateConfidence),
            LastStateDecision: string.IsNullOrWhiteSpace(LastStateDecision) ? "Unknown" : LastStateDecision.Trim(),
            LastStateAccepted: LastStateAccepted,
            AcceptedStateUpdateCount: AcceptedStateUpdateCount < 0 ? 0 : AcceptedStateUpdateCount,
            RejectedStateUpdateCount: RejectedStateUpdateCount < 0 ? 0 : RejectedStateUpdateCount,
            Summary: string.IsNullOrWhiteSpace(Summary) ? "Runtime telemetry summary." : Summary.Trim()
        )
        {
            SchemaVersion = SchemaVersion <= 0 ? 1 : SchemaVersion,
            ActiveProfileId = string.IsNullOrWhiteSpace(ActiveProfileId) ? null : ActiveProfileId.Trim(),
            AnySensorSimulated = AnySensorSimulated,
            AllSensorsSimulated = AllSensorsSimulated,
            AnySensorReplay = AnySensorReplay,
            StateTimestampUtc = StateTimestampUtc,
            TemporalEvidence = TemporalEvidence
        };
    }

    private static double Safe(double value)
    {
        return double.IsFinite(value) ? value : 0.0;
    }

    private static double Clamp01(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        if (value < 0.0)
        {
            return 0.0;
        }

        if (value > 1.0)
        {
            return 1.0;
        }

        return value;
    }
}