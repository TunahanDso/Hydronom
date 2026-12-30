using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

/// <summary>
/// P13 Section 8: Explicit separation of visual/perception detection maturity levels.
/// Geometric detections MUST NEVER be reported as TrainedModelInference or ImageProcessing.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PerceptionDetectionLevelV1
{
    GeometryBasedDetection = 0,
    SyntheticObservation = 1,
    RenderedImage = 2,
    ImageProcessing = 3,
    TrainedModelInference = 4,
    PhysicalCamera = 5
}

/// <summary>
/// P13 Sections 4, 5, 9: Explicit modeling fidelity tag distinguishing physical-geometric models,
/// phenomenological error models, approximate acoustic models, and ideal reference tests.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PerceptionModelFidelityV1
{
    IdealReferenceOnly = 0,
    GeometricStatisticalApproximation = 1,
    PhenomenologicalModel = 2,
    PhysicalGeometricModel = 3,
    PhysicalHardwareSensor = 4
}

/// <summary>
/// P13 Section 12: Operation Confluence search-and-rescue and environmental object classes.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SarTargetClassV1
{
    Unknown = 0,
    Human = 1,
    DistressSignal = 2,
    Lifebuoy = 3,
    FloatingDebris = 4,
    CivilBoat = 5,
    SubmergedObject = 6,
    DamagedBridge = 7,
    BlockedRoad = 8,
    LandslideZone = 9,
    SafeShore = 10,
    TraversableTerrain = 11
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CameraKindV1
{
    Rgb = 0,
    Stereo = 1,
    Depth = 2,
    Thermal = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TrackLifecycleStateV1
{
    Tentative = 0,
    Confirmed = 1,
    Coasting = 2,
    Lost = 3,
    Reacquired = 4
}

/// <summary>
/// P13 Section 7: Studio-consumable 3D point cloud sample (LiDAR or Multi-Beam Sonar).
/// </summary>
public readonly record struct PointCloudPointV1(
    float X,
    float Y,
    float Z,
    float Intensity01,
    byte SurfaceClassId);

/// <summary>
/// P13 Section 7: Versioned 3D point cloud frame contract for Studio visualization and Runtime perception.
/// </summary>
public sealed record PointCloudFrameV1(
    string SchemaVersion,
    string VehicleId,
    string SensorId,
    string CoordinateFrame,
    DateTimeOffset CaptureTimestampUtc,
    double OriginX,
    double OriginY,
    double OriginZ,
    PerceptionModelFidelityV1 ModelFidelity,
    HardwareTelemetryProvenanceV1 Provenance,
    IReadOnlyList<PointCloudPointV1> Points)
{
    public const string CurrentSchemaVersion = "hydronom.point_cloud_frame.v1";

    public bool IsValid() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(VehicleId) &&
        !string.IsNullOrWhiteSpace(SensorId) &&
        !string.IsNullOrWhiteSpace(CoordinateFrame) &&
        CaptureTimestampUtc != default &&
        double.IsFinite(OriginX) && double.IsFinite(OriginY) && double.IsFinite(OriginZ) &&
        Points is not null;
}

/// <summary>
/// P13 Section 8: Camera intrinsic &amp; lens distortion parameters (pinhole + Brown-Conrady k1, k2).
/// </summary>
public sealed record CameraIntrinsicsV1(
    int WidthPx,
    int HeightPx,
    double HorizontalFovDeg,
    double VerticalFovDeg,
    double FocalLengthPx,
    double PrincipalPointX,
    double PrincipalPointY,
    double RadialDistortionK1 = 0.0,
    double RadialDistortionK2 = 0.0);

/// <summary>
/// P13 Section 8: Camera mount extrinsics relative to vehicle base_link (FLU body frame).
/// </summary>
public sealed record CameraExtrinsicsV1(
    string MountFrameId,
    double OffsetX,
    double OffsetY,
    double OffsetZ,
    double RollDeg,
    double PitchDeg,
    double YawDeg);

/// <summary>
/// P13 Section 8: Versioned camera image provider frame contract (decoupled from Rust wgpu renderer).
/// </summary>
public sealed record CameraImageDescriptorV1(
    string SchemaVersion,
    string VehicleId,
    string SensorId,
    CameraKindV1 CameraKind,
    PerceptionDetectionLevelV1 DetectionLevel,
    DateTimeOffset CaptureTimestampUtc,
    double LatencyMs,
    CameraIntrinsicsV1 Intrinsics,
    CameraExtrinsicsV1 Extrinsics,
    string PixelFormat,
    int PayloadByteLength,
    string? FrameReferenceUri = null)
{
    public const string CurrentSchemaVersion = "hydronom.camera_image_descriptor.v1";
}

/// <summary>
/// P13 Section 10: Platform-independent common perception observation contract across all vehicles &amp; sensors.
/// Strictly NEVER carries hidden simulation truth entity IDs into Runtime decision-making.
/// </summary>
public sealed record PerceptionObservationV1(
    string SchemaVersion,
    string ObservationId,
    string SourceVehicleId,
    string SensorId,
    string SensorType,
    DateTimeOffset CaptureTimestampUtc,
    DateTimeOffset ReceivedTimestampUtc,
    string CoordinateFrame,
    double PositionEstimateX,
    double PositionEstimateY,
    double PositionEstimateZ,
    double? VelocityEstimateX,
    double? VelocityEstimateY,
    double? VelocityEstimateZ,
    double PositionUncertaintyM,
    double? VelocityUncertaintyMps,
    double Confidence01,
    SarTargetClassV1 Classification,
    HardwareTelemetryProvenanceV1 Provenance,
    PerceptionDetectionLevelV1 DetectionLevel,
    PerceptionModelFidelityV1 ModelFidelity,
    bool IsValid,
    DateTimeOffset ExpirationUtc)
{
    public const string CurrentSchemaVersion = "hydronom.perception_observation.v1";

    public bool HasValidContract() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(ObservationId) &&
        !string.IsNullOrWhiteSpace(SourceVehicleId) &&
        !string.IsNullOrWhiteSpace(SensorId) &&
        !string.IsNullOrWhiteSpace(SensorType) &&
        !string.IsNullOrWhiteSpace(CoordinateFrame) &&
        CaptureTimestampUtc != default &&
        ReceivedTimestampUtc >= CaptureTimestampUtc &&
        ExpirationUtc > CaptureTimestampUtc &&
        double.IsFinite(PositionEstimateX) && double.IsFinite(PositionEstimateY) && double.IsFinite(PositionEstimateZ) &&
        double.IsFinite(PositionUncertaintyM) && PositionUncertaintyM >= 0.0 &&
        double.IsFinite(Confidence01) && Confidence01 >= 0.0 && Confidence01 <= 1.0 &&
        Provenance != HardwareTelemetryProvenanceV1.Unknown;
}

/// <summary>
/// P13 Section 11: Multi-sensor / multi-vehicle fused object track consumable by P11 cooperation &amp; P12 ops.
/// </summary>
public sealed record TrackedObjectV1(
    string SchemaVersion,
    string TrackId,
    string CoordinateFrame,
    SarTargetClassV1 Classification,
    double PositionX,
    double PositionY,
    double PositionZ,
    double VelocityX,
    double VelocityY,
    double VelocityZ,
    double PositionUncertaintyM,
    double Confidence01,
    TrackLifecycleStateV1 TrackState,
    int DistinctSourceVehicleCount,
    int DistinctSourceSensorCount,
    int TotalAcceptedObservations,
    int ConflictCount,
    DateTimeOffset FirstObservedUtc,
    DateTimeOffset LastObservedUtc,
    IReadOnlyList<string> ContributingVehicles)
{
    public const string CurrentSchemaVersion = "hydronom.tracked_object.v1";
}

/// <summary>
/// P13 Section 13: Terrain &amp; environmental communication path evaluation result.
/// </summary>
public sealed record CommGeographyQueryResultV1(
    string Medium,
    bool LineOfSightClear,
    string ObstructionReason,
    double DistanceM,
    double ExtraPathLossDb,
    double QualityFactor01,
    double ExtraPropagationDelayS,
    double CanopyPenetrationM,
    bool UnderBridge,
    bool SubmergedBlocked);

/// <summary>
/// P13.2 Section 8 (Claude P12 Integration Contract):
/// Versioned localization health, uncertainty, and per-axis observability telemetry DTO.
/// </summary>
public sealed record LocalizationHealthV1(
    string SchemaVersion,
    string VehicleId,
    string EstimatorName,
    DateTimeOffset TimestampUtc,
    string HealthMode,
    bool EstimateAvailable,
    double Confidence01,
    double GnssOutageDurationSeconds,
    bool IsReacquiringGnss,
    double HorizontalPositionStdM,
    double VerticalPositionStdM,
    double VelocityStdNormMps,
    double YawStdDeg,
    IReadOnlyList<string> UnobservableAxes,
    IReadOnlyList<string> ActiveAidingSensors,
    IReadOnlyList<string> FaultedOrRejectedSensors,
    string DiagnosticsSummary)
{
    public const string CurrentSchemaVersion = "hydronom.localization_health.v1";

    public bool IsValid() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(VehicleId) &&
        !string.IsNullOrWhiteSpace(EstimatorName) &&
        TimestampUtc != default &&
        double.IsFinite(Confidence01) && Confidence01 is >= 0.0 and <= 1.0 &&
        double.IsFinite(GnssOutageDurationSeconds) && GnssOutageDurationSeconds >= 0.0 &&
        double.IsFinite(HorizontalPositionStdM) && HorizontalPositionStdM >= 0.0 &&
        double.IsFinite(VerticalPositionStdM) && VerticalPositionStdM >= 0.0 &&
        double.IsFinite(VelocityStdNormMps) && VelocityStdNormMps >= 0.0 &&
        double.IsFinite(YawStdDeg) && YawStdDeg >= 0.0 &&
        UnobservableAxes is not null &&
        ActiveAidingSensors is not null &&
        FaultedOrRejectedSensors is not null;
}

/// <summary>
/// P13.2 Section 8 (Claude P12 Integration Contract):
/// Snapshot of local physical sensor-environment conditions queried at a vehicle position.
/// </summary>
public sealed record SensorEnvironmentQueryV1(
    string SchemaVersion,
    string WorldId,
    double PositionX,
    double PositionY,
    double PositionZ,
    double SimTimeSeconds,
    double TerrainElevationM,
    bool IsInWater,
    double WaterDepthM,
    double SkyViewFactor01,
    double HorizonElevationMaskDeg,
    bool UnderBridge,
    bool InTunnel,
    double ForestCanopyDensity01,
    double RainRateMmPerHr,
    double FogVisibilityM,
    double AmbientLightLux,
    double WaterTurbidityNtu)
{
    public const string CurrentSchemaVersion = "hydronom.sensor_environment_query.v1";

    public bool IsValid() =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(WorldId) &&
        double.IsFinite(PositionX) && double.IsFinite(PositionY) && double.IsFinite(PositionZ) &&
        double.IsFinite(SimTimeSeconds) && SimTimeSeconds >= 0.0 &&
        double.IsFinite(SkyViewFactor01) && SkyViewFactor01 is >= 0.0 and <= 1.0 &&
        double.IsFinite(ForestCanopyDensity01) && ForestCanopyDensity01 is >= 0.0 and <= 1.0 &&
        double.IsFinite(FogVisibilityM) && FogVisibilityM > 0.0;
}
