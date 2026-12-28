using System.Text.Json;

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

        return true;
    }

    public string ToCanonicalJson() =>
        JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        });
}
