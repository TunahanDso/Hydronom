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

/// <summary>Static circular obstacle as known to the producer of the scene. HeightM is display only.</summary>
public sealed record VizObstacleNodeV1(string ObstacleId, double X, double Y, double Z, double RadiusM, double HeightM = 1.0);

public sealed record VizThrustV1(string Id, double ThrustN);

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
}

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
