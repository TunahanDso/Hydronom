namespace Hydronom.Contracts;

/// <summary>
/// Platform-independent operator command intent categories.
/// </summary>
public enum OperatorCommandKindV1
{
    Unknown = 0,
    EmergencyStop = 1,
    ClearEmergencyStop = 2,
    Arm = 3,
    Disarm = 4,
    StartMission = 5,
    PauseMission = 6,
    ResumeMission = 7,
    AbortMission = 8,
    SetMode = 9,
    SetTargetWaypoint = 10,
    SetManualWrench = 11
}

/// <summary>
/// Versioned operator command request contract shared between Studio Ops, Web Ops, and Gateway.
///
/// SECURITY &amp; SAFETY BOUNDARY:
/// Constructing or transmitting an <see cref="OperatorCommandV1"/> does NOT grant physical or
/// simulated actuation authority. Authentication, RBAC authorization, anti-replay, expiration checks,
/// actuation gating, and SafetyLimiter enforcement must always be executed independently by the
/// receiving authority layer.
/// </summary>
public sealed record OperatorCommandV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.operator_command.v1";
    public static readonly TimeSpan MaxCommandLifetime = TimeSpan.FromHours(24);

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string CommandId { get; init; }
    public required string CorrelationId { get; init; }
    public required string VehicleId { get; init; }
    public required string IssuerId { get; init; }
    public required string IssuerRole { get; init; }
    public required OperatorCommandKindV1 Kind { get; init; }
    public required ClockDomainV1 ClockDomain { get; init; }
    public required DateTimeOffset IssuedUtc { get; init; }
    public required DateTimeOffset ExpiresUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public long? ExpectedTaskRevision { get; init; }
    public long? ExpectedWorldRevision { get; init; }
    public string? FrameId { get; init; }
    public string? Convention { get; init; }
    public Vector3SiV1? TargetPositionM { get; init; }
    public Vector3SiV1? RequestedForceN { get; init; }
    public Vector3SiV1? RequestedTorqueNm { get; init; }
    public string? TargetMode { get; init; }
    public string? MissionId { get; init; }
    public string? Reason { get; init; }

    public TimeSpan Lifetime => ExpiresUtc - IssuedUtc;

    public bool IsExpiredAt(DateTimeOffset evaluationUtc) =>
        !ContractValidation.IsValidUtc(evaluationUtc) ||
        !ContractValidation.IsValidUtc(IssuedUtc) ||
        !ContractValidation.IsValidUtc(ExpiresUtc) ||
        evaluationUtc < IssuedUtc ||
        evaluationUtc >= ExpiresUtc;

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsNonEmptyId(CommandId) ||
            !ContractValidation.IsNonEmptyId(CorrelationId) ||
            !ContractValidation.IsValidVehicleId(VehicleId) ||
            !ContractValidation.IsNonEmptyId(IssuerId) ||
            !ContractValidation.IsNonEmptyId(IssuerRole) ||
            !Enum.IsDefined(Kind) || Kind == OperatorCommandKindV1.Unknown ||
            !ContractValidation.IsValidClockSeparation(ClockDomain, IssuedUtc, RealWallClockUtc) ||
            !ContractValidation.IsValidUtc(ExpiresUtc) ||
            ExpiresUtc <= IssuedUtc ||
            ExpiresUtc - IssuedUtc > MaxCommandLifetime ||
            (ExpectedTaskRevision.HasValue && ExpectedTaskRevision.Value < 0) ||
            (ExpectedWorldRevision.HasValue && ExpectedWorldRevision.Value < 0))
        {
            return false;
        }

        if (FrameId is not null && !ContractValidation.IsValidFrameId(FrameId))
        {
            return false;
        }

        if (Convention is not null && !ContractValidation.IsValidAnyConvention(Convention))
        {
            return false;
        }

        if (TargetPositionM is not null && !TargetPositionM.IsFinite())
        {
            return false;
        }

        if (RequestedForceN is not null && !RequestedForceN.IsFinite())
        {
            return false;
        }

        if (RequestedTorqueNm is not null && !RequestedTorqueNm.IsFinite())
        {
            return false;
        }

        return Kind switch
        {
            OperatorCommandKindV1.StartMission =>
                ContractValidation.IsNonEmptyId(MissionId),

            OperatorCommandKindV1.SetMode =>
                ContractValidation.IsNonEmptyId(TargetMode),

            OperatorCommandKindV1.SetTargetWaypoint =>
                ContractValidation.IsValidFrameId(FrameId) &&
                ContractValidation.IsValidWorldConvention(Convention) &&
                TargetPositionM is not null && TargetPositionM.IsFinite(),

            OperatorCommandKindV1.SetManualWrench =>
                ContractValidation.IsValidFrameId(FrameId) &&
                ContractValidation.IsValidBodyConvention(Convention) &&
                RequestedForceN is not null && RequestedForceN.IsFinite() &&
                RequestedTorqueNm is not null && RequestedTorqueNm.IsFinite(),

            _ => true
        };
    }
}
