using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

/// <summary>
/// P13.3 Section 8: Structured rejection / degradation reason taxonomy for perception &amp; cooperative localization.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PerceptionFailureReasonV1
{
    None = 0,
    DuplicateObservation = 1,
    CircularDependency = 2,
    StaleObservation = 3,
    CoordinateFrameMismatch = 4,
    ClockSkewOrFutureTimestamp = 5,
    TargetVehicleMismatch = 6,
    MahalanobisOutlierRejected = 7,
    SensorHealthFault = 8,
    OccludedLineOfSight = 9,
    EnvironmentalDegradationFog = 10,
    EnvironmentalDegradationRain = 11,
    EnvironmentalDegradationGlare = 12,
    EnvironmentalDegradationLowLight = 13,
    EnvironmentalDegradationTurbidityOrShadow = 14,
    GnssDenied = 15,
    DvlBottomLockLost = 16,
    WheelSlipOrPatinaj = 17,
    CommLinkUnavailable = 18,
    InvalidNumericalData = 19,
    CorrelatedSourceDiscounted = 20
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisionTargetClassV1
{
    UnknownObject = 0,
    Human = 1,
    HumanInWater = 2,
    LifeJacket = 3,
    SmallBoat = 4,
    Vehicle = 5,
    Debris = 6,
    TreeOrDriftwood = 7,
    Rock = 8,
    BridgePier = 9,
    ShorelineBoundary = 10,
    Buoy = 11,
    FloatingObstacle = 12
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisionSourceProvenanceV1
{
    GeometricDetection = 0,
    SyntheticImage = 1,
    RealImage = 2,
    PhysicalCamera = 3
}

/// <summary>
/// P13.3 Section 8: Evidence bundle attached to each vision / multimodal detection.
/// </summary>
public sealed record DetectionEvidenceV1(
    string SchemaVersion,
    string ObservationId,
    string SensorId,
    string VehicleId,
    DateTimeOffset CaptureTimestampUtc,
    int BboxX,
    int BboxY,
    int BboxWidth,
    int BboxHeight,
    double Confidence01,
    double EstimatedX,
    double EstimatedY,
    double EstimatedZ,
    double PositionVarianceX,
    double PositionVarianceY,
    double PositionVarianceZ,
    VisionTargetClassV1 Classification,
    VisionSourceProvenanceV1 SourceProvenance,
    PerceptionDetectionLevelV1 DetectionLevel,
    double ProcessingLatencyMs,
    IReadOnlyList<string> EnvironmentalEffects)
{
    public const string CurrentSchemaVersion = "hydronom.detection_evidence.v1";

    public bool IsValid() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(ObservationId) &&
        !string.IsNullOrWhiteSpace(SensorId) &&
        !string.IsNullOrWhiteSpace(VehicleId) &&
        CaptureTimestampUtc != default &&
        BboxWidth >= 0 && BboxHeight >= 0 &&
        double.IsFinite(Confidence01) && Confidence01 is >= 0.0 and <= 1.0 &&
        double.IsFinite(EstimatedX) && double.IsFinite(EstimatedY) && double.IsFinite(EstimatedZ) &&
        double.IsFinite(PositionVarianceX) && PositionVarianceX >= 0.0 &&
        double.IsFinite(PositionVarianceY) && PositionVarianceY >= 0.0 &&
        double.IsFinite(PositionVarianceZ) && PositionVarianceZ >= 0.0 &&
        double.IsFinite(ProcessingLatencyMs) && ProcessingLatencyMs >= 0.0;
}

/// <summary>
/// P13.3 Section 5 &amp; 8: Relative pose measurement from an observing vehicle to a target vehicle.
/// </summary>
public sealed record RelativeVehiclePoseV1(
    string CoordinateFrame,
    double DeltaX,
    double DeltaY,
    double DeltaZ,
    double? RelativeYawDeg,
    double PositionStdXM,
    double PositionStdYM,
    double PositionStdZM,
    double? YawStdDeg)
{
    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(CoordinateFrame) &&
        double.IsFinite(DeltaX) && double.IsFinite(DeltaY) && double.IsFinite(DeltaZ) &&
        double.IsFinite(PositionStdXM) && PositionStdXM > 0.0 &&
        double.IsFinite(PositionStdYM) && PositionStdYM > 0.0 &&
        double.IsFinite(PositionStdZM) && PositionStdZM > 0.0;
}

/// <summary>
/// P13.3 Section 5 &amp; 8: Inter-vehicle cooperative localization observation packet with full
/// provenance lineage (DependencyVehicleChain) to prevent circular rumour loops and double counting.
/// </summary>
public sealed record CooperativeLocalizationObservationV1(
    string SchemaVersion,
    string ObservationId,
    string ObservingVehicleId,
    string TargetVehicleId,
    string SensorId,
    string Modality,
    DateTimeOffset CaptureTimestampUtc,
    DateTimeOffset SentTimestampUtc,
    string CoordinateFrame,
    double ObserverWorldX,
    double ObserverWorldY,
    double ObserverWorldZ,
    double ObserverPositionStdM,
    RelativeVehiclePoseV1 RelativePose,
    double EstimatedTargetWorldX,
    double EstimatedTargetWorldY,
    double EstimatedTargetWorldZ,
    double CombinedTargetStdXM,
    double CombinedTargetStdYM,
    double CombinedTargetStdZM,
    double Confidence01,
    IReadOnlyList<string> DependencyVehicleChain,
    string? SharedLandmarkId = null)
{
    public const string CurrentSchemaVersion = "hydronom.cooperative_localization_observation.v1";

    public bool IsValid() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(ObservationId) &&
        !string.IsNullOrWhiteSpace(ObservingVehicleId) &&
        !string.IsNullOrWhiteSpace(TargetVehicleId) &&
        !string.Equals(ObservingVehicleId, TargetVehicleId, StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(SensorId) &&
        !string.IsNullOrWhiteSpace(CoordinateFrame) &&
        CaptureTimestampUtc != default &&
        SentTimestampUtc >= CaptureTimestampUtc &&
        RelativePose is not null && RelativePose.IsValid() &&
        double.IsFinite(ObserverPositionStdM) && ObserverPositionStdM > 0.0 &&
        double.IsFinite(CombinedTargetStdXM) && CombinedTargetStdXM > 0.0 &&
        double.IsFinite(CombinedTargetStdYM) && CombinedTargetStdYM > 0.0 &&
        double.IsFinite(CombinedTargetStdZM) && CombinedTargetStdZM > 0.0 &&
        double.IsFinite(Confidence01) && Confidence01 is >= 0.0 and <= 1.0 &&
        DependencyVehicleChain is not null;
}

/// <summary>
/// P13.3 Section 5 &amp; 8: Auditable event emitted whenever a cooperative localization update is
/// accepted (via Covariance Intersection / Kalman update) or rejected, including before/after error delta.
/// </summary>
public sealed record LocalizationCorrectionEventV1(
    string SchemaVersion,
    string EventId,
    string TargetVehicleId,
    string AssistingVehicleId,
    string ObservationId,
    DateTimeOffset AppliedTimestampUtc,
    bool Accepted,
    PerceptionFailureReasonV1 FailureReason,
    string DiagnosticsDetail,
    string FusionMethod,
    double? CovarianceIntersectionOmega,
    double PositionStdBeforeM,
    double PositionStdAfterM,
    double PositionCorrectionMagnitudeM,
    double? MeasuredErrorBeforeM = null,
    double? MeasuredErrorAfterM = null)
{
    public const string CurrentSchemaVersion = "hydronom.localization_correction_event.v1";

    public double? ErrorReductionMeters =>
        MeasuredErrorBeforeM.HasValue && MeasuredErrorAfterM.HasValue
            ? MeasuredErrorBeforeM.Value - MeasuredErrorAfterM.Value
            : null;
}

/// <summary>
/// P13.3 Section 6 &amp; 8: Fleet-shared object track consumable by P11 cooperation, P12 mission logic, and Studio.
/// </summary>
public sealed record SharedPerceptionTrackV1(
    string SchemaVersion,
    string TrackId,
    string CoordinateFrame,
    SarTargetClassV1 Classification,
    string MotionState, // Static, Moving, Unknown
    double PositionX,
    double PositionY,
    double PositionZ,
    double VelocityX,
    double VelocityY,
    double VelocityZ,
    double PositionUncertaintyM,
    double Confidence01,
    TrackLifecycleStateV1 TrackState,
    string PrimaryOriginVehicleId,
    IReadOnlyList<string> ContributingVehicles,
    IReadOnlyList<string> ContributingSensors,
    int TotalAcceptedObservations,
    int SuppressedEchoCount,
    int ConflictCount,
    DateTimeOffset FirstObservedUtc,
    DateTimeOffset LastObservedUtc)
{
    public const string CurrentSchemaVersion = "hydronom.shared_perception_track.v1";
}

/// <summary>
/// P13.3 Section 3 &amp; 8: Snapshot of sensor visibility &amp; environmental impairments at a vehicle pose.
/// </summary>
public sealed record SensorVisibilitySnapshotV1(
    string SchemaVersion,
    string VehicleId,
    string SensorId,
    string SensorFamily,
    DateTimeOffset TimestampUtc,
    double EffectiveMaxRangeM,
    double NominalMaxRangeM,
    double VisibilityFactor01,
    double LensContamination01,
    double GlarePenalty01,
    double MotionBlurPixels,
    IReadOnlyList<PerceptionFailureReasonV1> ActiveImpairments)
{
    public const string CurrentSchemaVersion = "hydronom.sensor_visibility_snapshot.v1";
}

/// <summary>
/// P13.3 Section 8: Unified environmental perception &amp; cooperative localization health summary
/// designed to answer all 10 Studio operator questions without coupling to Studio XAML.
/// </summary>
public sealed record EnvironmentalPerceptionHealthV1(
    string SchemaVersion,
    string VehicleId,
    DateTimeOffset TimestampUtc,
    LocalizationHealthV1 LocalizationHealth,
    IReadOnlyList<SharedPerceptionTrackV1> VisibleTracks,
    IReadOnlyList<SensorVisibilitySnapshotV1> SensorVisibilities,
    IReadOnlyList<LocalizationCorrectionEventV1> RecentCorrectionEvents,
    IReadOnlyList<PerceptionFailureReasonV1> ActiveEnvironmentalDegradations)
{
    public const string CurrentSchemaVersion = "hydronom.environmental_perception_health.v1";

    public bool IsValid() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(VehicleId) &&
        LocalizationHealth is not null && LocalizationHealth.IsValid() &&
        VisibleTracks is not null &&
        SensorVisibilities is not null &&
        RecentCorrectionEvents is not null &&
        ActiveEnvironmentalDegradations is not null;
}

/// <summary>
/// Read-only Studio / Web Ops operator summary projection answering all 10 Section 8 questions directly.
/// </summary>
public sealed record StudioPerceptionOperatorBriefV1(
    string VehicleId,
    int VisibleTrackCount,
    IReadOnlyList<string> WhatVehicleSees,
    IReadOnlyList<string> ObservingSensors,
    double MaxTrackConfidence01,
    IReadOnlyList<string> InformationSourceVehicles,
    double HorizontalAccuracyStdM,
    int RejectedObservationCount,
    IReadOnlyList<string> RejectionReasons,
    IReadOnlyList<string> SensorEnvironmentalImpairments,
    IReadOnlyList<string> AssistingVehicles,
    double? TotalCooperativeErrorReductionM)
{
    public static StudioPerceptionOperatorBriefV1 Project(EnvironmentalPerceptionHealthV1 health)
    {
        ArgumentNullException.ThrowIfNull(health);
        var rejected = health.RecentCorrectionEvents.Where(e => !e.Accepted).ToArray();
        var accepted = health.RecentCorrectionEvents.Where(e => e.Accepted).ToArray();
        var reductions = accepted.Where(e => e.ErrorReductionMeters.HasValue).Select(e => e.ErrorReductionMeters!.Value).ToArray();

        return new StudioPerceptionOperatorBriefV1(
            VehicleId: health.VehicleId,
            VisibleTrackCount: health.VisibleTracks.Count,
            WhatVehicleSees: health.VisibleTracks.Select(t => $"{t.TrackId}:{t.Classification}({t.MotionState})").ToArray(),
            ObservingSensors: health.VisibleTracks.SelectMany(t => t.ContributingSensors).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            MaxTrackConfidence01: health.VisibleTracks.Count > 0 ? health.VisibleTracks.Max(t => t.Confidence01) : 0.0,
            InformationSourceVehicles: health.VisibleTracks.SelectMany(t => t.ContributingVehicles).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            HorizontalAccuracyStdM: health.LocalizationHealth.HorizontalPositionStdM,
            RejectedObservationCount: rejected.Length,
            RejectionReasons: rejected.Select(r => $"{r.ObservationId}:{r.FailureReason}").ToArray(),
            SensorEnvironmentalImpairments: health.SensorVisibilities
                .SelectMany(s => s.ActiveImpairments.Select(i => $"{s.SensorId}:{i}"))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            AssistingVehicles: accepted.Select(a => $"{a.AssistingVehicleId}->{a.TargetVehicleId}").Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            TotalCooperativeErrorReductionM: reductions.Length > 0 ? reductions.Sum() : null);
    }
}
