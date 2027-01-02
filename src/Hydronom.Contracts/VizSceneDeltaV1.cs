using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

public enum VizCameraModeV1
{
    Free = 0,
    Follow = 1,
    Orbit = 2,
    Cinematic = 3
}

public enum VizSceneDomainV1
{
    SurfaceSea = 0,
    Underwater = 1,
    GroundTerrain = 2,
    AerialSky = 3
}

public sealed record VizVehicleNodeV1(
    string VehicleId,
    string ProfileId,
    double X,
    double Y,
    double Z,
    double RollDeg,
    double PitchDeg,
    double YawDeg,
    double ThrusterRpmNorm,
    bool IsSimulated,
    bool IsRefereeOverlay = false);

public sealed record VizPointV1(double X, double Y, double Z);

/// <summary>Static scene object as known to the producer of the scene. HeightM, WidthM and YawDeg are display only.</summary>
/// <param name="Kind">One of <see cref="VizObjectKindV1"/>. A renderer that does not know the kind draws a buoy.</param>
/// <param name="WidthM">Opening of a gate.</param>
public sealed record VizObstacleNodeV1(string ObstacleId, double X, double Y, double Z, double RadiusM, double HeightM = 1.0,
    string Kind = VizObjectKindV1.Buoy, double WidthM = 0, double YawDeg = 0);

public static class VizObjectKindV1
{
    public const string Obstacle = "obstacle", Buoy = "buoy", NoGoZone = "no_go_zone", Gate = "gate", StartZone = "start_zone",
        FinishZone = "finish_zone", MissionObject = "mission_object";
}

public sealed record VizThrustV1(string Id, double ThrustN, bool Saturated = false, bool Failed = false);

/// <param name="Level">0 good, 1 degraded or stale, 2 failed.</param>
public sealed record VizSensorV1(string Id, int Level);

/// <summary>A measured position. The age is the scene time minus the measurement time.</summary>
public sealed record VizFixV1(VizPointV1 Position, double AgeSeconds);

/// <summary>A planar scan at the pose that the vehicle had when it was measured. A beam without a return is null.</summary>
public sealed record VizScanV1(VizPointV1 Position, double YawDeg, double FirstAngleDeg, double StepDeg, IReadOnlyList<double?> RangesM, double AgeSeconds);

public sealed record VizForecastV1(VizPointV1 Position, double? PositionStdM);

public sealed record VizEstimateV1(VizPointV1 Position, double RollDeg, double PitchDeg, double YawDeg, double PositionStdM);

/// <summary>Reported engineering quantities for optional layers. Absent members are not drawn and never inferred.</summary>
public sealed record VizOverlayV1
{
    public double? GeofenceRadiusM { get; init; }
    public double? AcceptanceRadiusM { get; init; }
    public int? ActiveWaypoint { get; init; }
    public bool RouteCompleted { get; init; }
    public VizEstimateV1? Estimate { get; init; }
    public VizPointV1? VelocityWorldMps { get; init; }
    public VizPointV1? ForceBodyN { get; init; }
    public IReadOnlyList<VizThrustV1>? Thrusters { get; init; }
    /// <summary>Digital twin state at its own simulation time, which may lie behind the scene time.</summary>
    public VizEstimateV1? Twin { get; init; }
    public IReadOnlyList<VizPointV1>? TwinPath { get; init; }
    /// <summary>Arrow length per newton. Null selects the renderer default.</summary>
    public double? ForceScaleMPerN { get; init; }
    public VizPointV1? TorqueBodyNm { get; init; }
    public VizPointV1? RequestedForceBodyN { get; init; }
    public VizPointV1? RequestedTorqueBodyNm { get; init; }
    public VizPointV1? WindWorldMps { get; init; }
    /// <summary>Wind relative to the moving vehicle, derived by the producer of the scene.</summary>
    public VizPointV1? ApparentWindWorldMps { get; init; }
    public VizPointV1? CurrentWorldMps { get; init; }
    public IReadOnlyList<VizSensorV1>? Sensors { get; init; }
    public IReadOnlyList<VizFixV1>? Fixes { get; init; }
    public IReadOnlyList<VizScanV1>? Scans { get; init; }
    /// <summary>Predicted positions in the order of their target times.</summary>
    public IReadOnlyList<VizForecastV1>? Forecast { get; init; }
    /// <summary>Reported rudder angle; positive turns the vehicle to port.</summary>
    public double? RudderDeg { get; init; }
    /// <summary>Relief kits that the vehicle still has on its rack.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Kits { get; init; }
}

/// <summary>One regular wave. The phase belongs to the world origin at time zero.</summary>
public sealed record VizWaveV1(double AmplitudeM, double WavelengthM, double DirectionRad, double PhaseRad);

/// <summary>
/// Shared versioned C# ↔ Rust visualization scene delta contract (HYD-F09-01 / HYD-Z01).
/// Strictly visual-only: never carries physical command authority or physics feedback.
/// </summary>
public sealed record VizSceneDeltaV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.viz_scene_delta.v1";

    public int SchemaVersion { get; init; } = Version;
    public string SchemaId { get; init; } = SchemaIdValue;
    public required long Epoch { get; init; }
    public required long BaseRevision { get; init; }
    public required long Sequence { get; init; }
    public required bool IsFullSnapshot { get; init; }
    public required double SimTimeSeconds { get; init; }
    public string Units { get; init; } = "SI";
    public string AxisConvention { get; init; } = "ENU";
    public VizSceneDomainV1 Domain { get; init; } = VizSceneDomainV1.SurfaceSea;
    public VizCameraModeV1 CameraMode { get; init; } = VizCameraModeV1.Follow;
    public double LocalOriginX { get; init; }
    public double LocalOriginY { get; init; }
    public double LocalOriginZ { get; init; }
    public double VisualWaveAmplitudeM { get; init; }
    public double UnderwaterFogDensity { get; init; }
    public int LidarRayCount { get; init; }
    public IReadOnlyList<VizVehicleNodeV1> Vehicles { get; init; } = Array.Empty<VizVehicleNodeV1>();

    // Optional additive members. They are omitted from the wire when absent.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<VizPointV1>? Route { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<VizObstacleNodeV1>? Obstacles { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VizOverlayV1? Overlay { get; init; }
    /// <summary>Vehicle that cameras follow. Without it that is the first one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FocusVehicleId { get; init; }
    /// <summary>Reported quantities of each vehicle by its id. Vehicles without an entry have none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, VizOverlayV1>? VehicleOverlays { get; init; }
    /// <summary>Components of the simulated sea at <see cref="SimTimeSeconds"/>. Without them the surface shows <see cref="VisualWaveAmplitudeM"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<VizWaveV1>? Waves { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? WaterVisibilityM { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            Epoch < 0 ||
            Sequence < 0 ||
            !string.Equals(Units, "SI", StringComparison.Ordinal) ||
            (!string.Equals(AxisConvention, "ENU", StringComparison.Ordinal) &&
             !string.Equals(AxisConvention, "FLU", StringComparison.Ordinal)) ||
            !double.IsFinite(SimTimeSeconds) ||
            !double.IsFinite(LocalOriginX) || !double.IsFinite(LocalOriginY) || !double.IsFinite(LocalOriginZ))
        {
            return false;
        }

        foreach (var v in Vehicles)
        {
            if (string.IsNullOrWhiteSpace(v.VehicleId) ||
                !double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
            {
                return false;
            }
        }

        return Route?.All(p => p is not null && Finite(p.X, p.Y, p.Z)) != false &&
            Obstacles?.All(o => o is not null && Finite(o.X, o.Y, o.Z) && double.IsFinite(o.RadiusM) && o.RadiusM > 0) != false;
    }

    private static bool Finite(double x, double y, double z) =>
        double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z);

    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };

    public byte[] ToCanonicalUtf8() => JsonSerializer.SerializeToUtf8Bytes(this, CanonicalOptions);

    public string ToCanonicalJson() => JsonSerializer.Serialize(this, CanonicalOptions);
}
