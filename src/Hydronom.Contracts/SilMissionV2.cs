using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

/// <summary>What one mission leg asks for. Z is ENU: up is positive, depth is negative.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SilLegKindV2>))]
public enum SilLegKindV2
{
    /// <summary>Reach X, Y, Z.</summary>
    Waypoint = 0,
    /// <summary>Reach Z above or below the place where the leg starts. X and Y are ignored.</summary>
    Vertical = 1,
    /// <summary>First climb to Z. Runs as a vertical leg.</summary>
    Takeoff = 2,
    /// <summary>Last descent to Z. Runs as a vertical leg; ground contact is not part of the request.</summary>
    Land = 3
}

/// <param name="ToleranceM">Distance at which the leg counts as reached. Null means 0.75 m. The Runtime uses the value exactly (docs/autonomy/ARRIVAL_RULE.md).</param>
public sealed record SilLegV2(SilLegKindV2 Kind, double X, double Y, double Z, double HoldSeconds = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ToleranceM = null)
{
    public const double MaxHoldSeconds = 600, MaxToleranceM = 50;
    [JsonIgnore] public bool IsVertical => Kind != SilLegKindV2.Waypoint;
    public bool IsValid() => Enum.IsDefined(Kind) && double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z) &&
        double.IsFinite(HoldSeconds) && HoldSeconds is >= 0 and <= MaxHoldSeconds && ToleranceM is null or > 0 and <= MaxToleranceM;
}

/// <summary>
/// Second version of the local pipe request. It adds height, holds and vertical legs to <see cref="SilRouteV1"/>.
/// The Runtime still accepts V1 unchanged; <see cref="FromV1"/> gives the same planar mission.
/// A valid request is not a supported one: the Runtime judges each leg against the vehicle (<see cref="SilProfileReportV2"/>).
/// </summary>
/// <param name="ProfilesRoot">Folder with vehicle packages made by the user. Null means the packages shipped with the Runtime.</param>
public sealed record SilMissionV2(int Version, string ProfileId, double RadiusM, double MinZ, double MaxZ, SilLegV2[] Legs,
    SilEnvironmentV1? Environment = null, SilObstacleV1[]? Obstacles = null, int? Seed = null, string? TwinMode = null, string? ProfilesRoot = null)
{
    public const int MaxLegs = 256;
    public const double ZLimitM = 10_000;

    public bool IsValid() => Version == 2 && !string.IsNullOrWhiteSpace(ProfileId) && double.IsFinite(RadiusM) && RadiusM > 0 &&
        double.IsFinite(MinZ) && double.IsFinite(MaxZ) && MinZ <= 0 && MaxZ >= 0 && MinZ >= -ZLimitM && MaxZ <= ZLimitM &&
        Legs is { Length: > 0 and <= MaxLegs } &&
        Legs.All(l => l?.IsValid() == true && l.Z >= MinZ && l.Z <= MaxZ && (l.IsVertical || Math.Sqrt(l.X * l.X + l.Y * l.Y) <= RadiusM)) &&
        Environment?.IsValid() != false && SilRouteV1.ObstaclesValid(Obstacles) && SilRouteV1.TwinModeValid(TwinMode);

    /// <summary>True when V1 can carry the same request.</summary>
    [JsonIgnore] public bool IsPlanar => Legs.All(l => l is { Kind: SilLegKindV2.Waypoint, Z: 0, HoldSeconds: 0, ToleranceM: null });

    public static SilMissionV2 FromV1(SilRouteV1 r) => new(2, r.ProfileId, r.RadiusM, 0, 0,
        r.Points?.Select(p => new SilLegV2(SilLegKindV2.Waypoint, p.X, p.Y, p.Z)).ToArray() ?? [], r.Environment, r.Obstacles, r.Seed, r.TwinMode);

    public static implicit operator SilMissionV2(SilRouteV1 route) => FromV1(route);
}

/// <summary>Asks the Runtime to check a vehicle package instead of driving it.</summary>
public sealed record SilProfileQueryV2(int Version, string Query, string ProfileId, string? ProfilesRoot = null)
{
    public const string ProfileReport = "ProfileReport";
}

public sealed record SilLegSupportV2(SilLegKindV2 Kind, bool Supported, string Reason);

/// <summary>Verdict of the Runtime's own profile loader, validator and mission gate rules.</summary>
/// <param name="Legs">Support says that the Runtime accepts the objective, not that the vehicle completes it.</param>
public sealed record SilProfileReportV2(int Version, string ProfileId, bool Valid, string[] Errors, string[] Warnings, SilLegSupportV2[] Legs);
