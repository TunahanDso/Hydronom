namespace Hydronom.Contracts;

/// <summary>
/// Operating authority mode of the Active Digital Twin runtime (HYD-ADT-01).
/// Default is <see cref="Shadow"/> (strictly zero decision or actuation impact).
/// Neither Shadow, PredictiveAdvisory, nor ReplayReadOnly ever holds direct actuator/PWM/HydroLink write authority.
/// </summary>
public enum TwinModeV1
{
    Disabled = 0,
    Shadow = 1,
    PredictiveAdvisory = 2,
    ReplayReadOnly = 3
}

/// <summary>
/// Result status of ingesting an operational observation into a Live Digital Twin session.
/// </summary>
public enum TwinIngestionStatusV1
{
    Accepted = 0,
    RejectedTruthSource = 1,
    RejectedStaleEpoch = 2,
    RejectedProfileMismatch = 3,
    RejectedModelHashMismatch = 4,
    RejectedStaleTimestamp = 5,
    RejectedInvalidValues = 6,
    RejectedFrameMismatch = 7,
    DroppedQueueFull = 8,
    WorkerFaultIsolated = 9,
    Disabled = 10
}

/// <summary>
/// Versioned immutable snapshot of a vehicle's Active Digital Twin state (HYD-ADT-01).
/// Strictly separates accepted estimate, measured actuation feedback, and twin predictions.
/// </summary>
public sealed record TwinSnapshotV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.twin_snapshot.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string SessionId { get; init; }
    public required string VehicleId { get; init; }
    public required long Epoch { get; init; }
    public required long Sequence { get; init; }
    public required DateTime TimestampUtc { get; init; }
    public required double SimulationTimeSeconds { get; init; }
    public required string FrameId { get; init; }
    public required string AxisConvention { get; init; }
    public required string UnitSystem { get; init; }
    public required string ProfileId { get; init; }
    public required string ProfileHashSha256 { get; init; }
    public required string ModelHashSha256 { get; init; }
    public required DataSourceDomainV1 SourceDomain { get; init; }
    public required TwinModeV1 Mode { get; init; }
    public required double FreshnessAgeSeconds { get; init; }
    public required bool IsFresh { get; init; }
    public required double PositionUncertaintyStdM { get; init; }
    public required double VelocityUncertaintyStdMps { get; init; }
    public required double PosX { get; init; }
    public required double PosY { get; init; }
    public required double PosZ { get; init; }
    public required double VelX { get; init; }
    public required double VelY { get; init; }
    public required double VelZ { get; init; }
    public required double RollDeg { get; init; }
    public required double PitchDeg { get; init; }
    public required double YawDeg { get; init; }
    public required double CommandedForceX { get; init; }
    public required double CommandedForceY { get; init; }
    public required double CommandedForceZ { get; init; }
    public required double MeasuredForceX { get; init; }
    public required double MeasuredForceY { get; init; }
    public required double MeasuredForceZ { get; init; }
    public required bool HasMeasuredFeedback { get; init; }
    public required bool CanEmitLiveCommand { get; init; }
    public required string SnapshotDigestSha256 { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsNonEmptyId(SessionId) ||
            !ContractValidation.IsNonEmptyId(VehicleId) ||
            Epoch < 0 ||
            Sequence < 0 ||
            !ContractValidation.IsNonEmptyId(FrameId) ||
            !ContractValidation.IsNonEmptyId(ProfileId) ||
            !ContractValidation.IsNonEmptyId(ProfileHashSha256) ||
            !ContractValidation.IsNonEmptyId(ModelHashSha256) ||
            !string.Equals(UnitSystem, "SI", StringComparison.Ordinal))
        {
            return false;
        }

        // Architectural invariant: SimulationTruth is NEVER permitted as twin input;
        // twin snapshots NEVER carry live actuation command authority.
        if (SourceDomain is DataSourceDomainV1.Unknown or DataSourceDomainV1.SimulationTruth)
        {
            return false;
        }

        if (CanEmitLiveCommand)
        {
            return false;
        }

        return double.IsFinite(SimulationTimeSeconds) &&
               double.IsFinite(FreshnessAgeSeconds) && FreshnessAgeSeconds >= 0.0 &&
               double.IsFinite(PositionUncertaintyStdM) && PositionUncertaintyStdM >= 0.0 &&
               double.IsFinite(VelocityUncertaintyStdMps) && VelocityUncertaintyStdMps >= 0.0 &&
               double.IsFinite(PosX) && double.IsFinite(PosY) && double.IsFinite(PosZ) &&
               double.IsFinite(VelX) && double.IsFinite(VelY) && double.IsFinite(VelZ);
    }
}

/// <summary>
/// Structured audit trail entry for Digital Twin session events, rejections, overflows, and faults.
/// </summary>
public sealed record TwinAuditEntryV1(
    DateTime TimestampUtc,
    string VehicleId,
    long Epoch,
    long Sequence,
    TwinIngestionStatusV1 Status,
    string Reason);
