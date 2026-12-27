namespace Hydronom.Contracts;

/// <summary>
/// Platform-independent mission lifecycle state values.
/// </summary>
public enum MissionStatusV1
{
    Unknown = 0,
    Idle = 1,
    Planned = 2,
    Running = 3,
    Paused = 4,
    Completed = 5,
    Aborted = 6,
    Failed = 7,
    EmergencyStopped = 8
}

/// <summary>
/// World-frame route/waypoint/objective point expressed in SI meters.
/// </summary>
public sealed record WorldPointV1(
    string Id,
    string Kind,
    Vector3SiV1 PositionM,
    double? ToleranceM = null,
    bool Active = false,
    bool Completed = false)
{
    public bool IsValid() =>
        ContractValidation.IsNonEmptyId(Id) &&
        ContractValidation.IsNonEmptyId(Kind) &&
        PositionM is not null && PositionM.IsFinite() &&
        ContractValidation.IsValidOptionalNonNegative(ToleranceM);
}

/// <summary>
/// Versioned mission progress and world revision summary shared across Studio Ops and Web Ops.
/// </summary>
public sealed record MissionWorldSummaryV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.mission_world_summary.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string VehicleId { get; init; }
    public required DomainProvenanceV1 Provenance { get; init; }
    public required DateTimeOffset ObservedUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public required string FrameId { get; init; }
    public required string Convention { get; init; }
    public required string PositionUnit { get; init; }
    public required long TaskRevision { get; init; }
    public required long WorldRevision { get; init; }
    public string? MissionId { get; init; }
    public string? ScenarioId { get; init; }
    public required MissionStatusV1 MissionStatus { get; init; }
    public required int ActiveStepIndex { get; init; }
    public required int TotalStepCount { get; init; }
    public string? ActiveObjectiveId { get; init; }
    public double? RemainingDistanceM { get; init; }
    public required int ObstacleCount { get; init; }
    public required IReadOnlyList<WorldPointV1> RoutePoints { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsValidVehicleId(VehicleId) ||
            Provenance is null || !Provenance.IsValid() ||
            !ContractValidation.IsValidClockSeparation(Provenance.ClockDomain, ObservedUtc, RealWallClockUtc) ||
            !ContractValidation.IsValidFrameId(FrameId) ||
            !ContractValidation.IsValidWorldConvention(Convention) ||
            !string.Equals(PositionUnit, "m", StringComparison.Ordinal) ||
            TaskRevision < 0 ||
            WorldRevision < 0 ||
            !Enum.IsDefined(MissionStatus) || MissionStatus == MissionStatusV1.Unknown ||
            ActiveStepIndex < 0 ||
            TotalStepCount < 0 ||
            (TotalStepCount == 0 ? ActiveStepIndex != 0 : ActiveStepIndex > TotalStepCount) ||
            !ContractValidation.IsValidOptionalNonNegative(RemainingDistanceM) ||
            ObstacleCount < 0 ||
            RoutePoints is null)
        {
            return false;
        }

        var seenPointIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var point in RoutePoints)
        {
            if (point is null || !point.IsValid() || !seenPointIds.Add(point.Id))
            {
                return false;
            }
        }

        return true;
    }
}
