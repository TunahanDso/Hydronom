namespace Hydronom.Contracts;

/// <summary>
/// Explicit machine-readable command acknowledgement outcome.
/// </summary>
public enum CommandAckStatusV1
{
    Unknown = 0,
    Accepted = 1,
    Completed = 2,
    Rejected = 3,
    RejectedExpired = 4,
    RejectedUnauthorized = 5,
    RejectedSafetyConstraint = 6,
    RejectedRevisionMismatch = 7,
    RejectedInvalidContract = 8
}

/// <summary>
/// Versioned command acknowledgement contract carrying correlation identity, accept/reject
/// decision semantics, reason code, and explicit actuation-authority status.
/// </summary>
public sealed record CommandAckV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.command_ack.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string AckId { get; init; }
    public required string CommandId { get; init; }
    public required string CorrelationId { get; init; }
    public required string VehicleId { get; init; }
    public required CommandAckStatusV1 Status { get; init; }
    public required bool Accepted { get; init; }
    public required string ReasonCode { get; init; }
    public string? Detail { get; init; }
    public required ClockDomainV1 ClockDomain { get; init; }
    public required DateTimeOffset EvaluatedUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public long? AppliedTaskRevision { get; init; }
    public long? AppliedWorldRevision { get; init; }
    public required bool ActuationAuthorityGranted { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsNonEmptyId(AckId) ||
            !ContractValidation.IsNonEmptyId(CommandId) ||
            !ContractValidation.IsNonEmptyId(CorrelationId) ||
            !ContractValidation.IsValidVehicleId(VehicleId) ||
            !Enum.IsDefined(Status) || Status == CommandAckStatusV1.Unknown ||
            !ContractValidation.IsNonEmptyId(ReasonCode) ||
            !ContractValidation.IsValidClockSeparation(ClockDomain, EvaluatedUtc, RealWallClockUtc) ||
            (AppliedTaskRevision.HasValue && AppliedTaskRevision.Value < 0) ||
            (AppliedWorldRevision.HasValue && AppliedWorldRevision.Value < 0))
        {
            return false;
        }

        bool statusIndicatesAccepted = Status is CommandAckStatusV1.Accepted or CommandAckStatusV1.Completed;
        if (Accepted != statusIndicatesAccepted)
        {
            return false;
        }

        if (!Accepted && ActuationAuthorityGranted)
        {
            return false;
        }

        return true;
    }

    public bool MatchesCommand(OperatorCommandV1 command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return string.Equals(CommandId, command.CommandId, StringComparison.Ordinal) &&
               string.Equals(CorrelationId, command.CorrelationId, StringComparison.Ordinal) &&
               string.Equals(VehicleId, command.VehicleId, StringComparison.Ordinal) &&
               ClockDomain == command.ClockDomain;
    }
}
