using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Perception.World;

public enum WorldSurfaceMaterial
{
    Unknown = 0,
    Soil = 1,
    Rock = 2,
    Water = 3,
    ConcreteBridge = 4,
    ForestCanopy = 5,
    Building = 6,
    MetalHull = 7,
    FloatingDebris = 8,
    SubmergedStructure = 9,
    HumanTarget = 10,
    HighVisibilitySafetyGear = 11,
    LandslideSoil = 12
}

public enum WorldSarObjectCategory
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

/// <summary>
/// Result of a physical geometric ray-cast against world terrain, structures, bridges, vegetation, or objects.
/// Note: SimulationInternalObjectId is strictly for sensor-physics occlusion/evaluation and MUST NEVER be
/// forwarded to Runtime decision-making!
/// </summary>
public readonly record struct WorldRayHit(
    bool Hit,
    double DistanceM,
    Vec3 HitPointWorld,
    Vec3 SurfaceNormalWorld,
    WorldSurfaceMaterial Material,
    double Reflectivity01,
    string? SimulationInternalObjectId = null)
{
    public static WorldRayHit Miss => new(false, double.PositiveInfinity, Vec3.Zero, new Vec3(0, 0, 1), WorldSurfaceMaterial.Unknown, 0.0, null);
}

public readonly record struct SkyVisibilitySample(
    double SkyViewFactor01,
    double HorizonElevationMaskDeg,
    bool UnderBridge,
    bool InTunnel,
    double ForestCanopyDensity01,
    double SubmergedDepthM);

public readonly record struct LocalWeatherSample(
    double RainRateMmPerHr,
    double FogVisibilityM,
    double AmbientLightLux,
    double WindSpeedMps,
    double WaterTurbidityNtu,
    double AmbientTemperatureC);

public readonly record struct WaterColumnSample(
    bool IsInWater,
    double WaterSurfaceZ,
    double BedElevationZ,
    double WaterDepthM,
    Vec3 CurrentVelocityWorldMps);

/// <summary>
/// Simulation-side world entity queried by physical sensor models (LiDAR, Camera, Sonar).
/// Hidden SimulationTruthId is NEVER exported into PerceptionObservation!
/// </summary>
public sealed record WorldDetectableObject(
    string SimulationTruthId,
    WorldSarObjectCategory Category,
    Vec3 CenterWorld,
    Vec3 VelocityWorld,
    double BoundingRadiusM,
    double HeightM,
    WorldSurfaceMaterial Material,
    double OpticalContrast01,
    double ThermalDeltaC,
    double AcousticTargetStrengthDb,
    bool IsSubmerged);

public readonly record struct CommPathGeographyEvaluation(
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
/// P13 Section 16 (Claude P12 Integration Contract):
/// Platform- and world-implementation-independent geometry &amp; environment query interface.
/// Claude's Operation Confluence 12x12 km world implements this interface so ALL Hydronom sensor physics
/// (GNSS, LiDAR, Camera, Sonar) and terrain-aware communication models work directly without tight coupling.
/// </summary>
public interface IWorldGeometryQuery
{
    string WorldId { get; }
    double WorldSpanMetersX { get; }
    double WorldSpanMetersY { get; }

    double GetTerrainHeightM(double x, double y);
    WaterColumnSample GetWaterColumn(double x, double y);
    SkyVisibilitySample GetSkyVisibility(Vec3 positionWorld);
    LocalWeatherSample GetLocalWeather(Vec3 positionWorld, double simTimeSeconds);

    WorldRayHit RayCast(
        Vec3 originWorld,
        Vec3 unitDirectionWorld,
        double maxRangeM,
        bool includeWaterSurface = false,
        bool includeUnderwaterOnly = false);

    IReadOnlyList<WorldDetectableObject> QueryObjectsInRadius(
        Vec3 centerWorld,
        double radiusM,
        double simTimeSeconds);

    CommPathGeographyEvaluation EvaluateCommPath(
        Vec3 fromWorld,
        Vec3 toWorld,
        string medium,
        double simTimeSeconds);
}

/// <summary>
/// P13 Section 8 &amp; 16: Camera image provider contract decoupled from Claude's Rust/wgpu renderer.
/// </summary>
public sealed record CameraCaptureRequest(
    string VehicleId,
    string SensorId,
    string CameraKind,
    Vec3 CameraWorldPosition,
    Vec3 CameraForwardUnit,
    Vec3 CameraUpUnit,
    int WidthPx,
    int HeightPx,
    double HorizontalFovDeg,
    DateTimeOffset CaptureTimestampUtc);

public sealed record CameraRenderedFrame(
    string SensorId,
    DateTimeOffset CaptureTimestampUtc,
    int WidthPx,
    int HeightPx,
    string PixelFormat,
    ReadOnlyMemory<byte> PixelData,
    string DetectionLevel);

public interface ICameraImageProvider
{
    string ProviderName { get; }
    bool SupportsRenderedPixels { get; }
    ValueTask<CameraRenderedFrame?> TryCaptureFrameAsync(CameraCaptureRequest request, CancellationToken ct = default);
}
