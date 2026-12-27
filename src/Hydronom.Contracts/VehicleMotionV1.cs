namespace Hydronom.Contracts;

/// <summary>
/// 3D SI vector in versioned contracts.
/// </summary>
public sealed record Vector3SiV1(double X, double Y, double Z)
{
    public static Vector3SiV1 Zero { get; } = new(0.0, 0.0, 0.0);

    public bool IsFinite() =>
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>
/// Unit quaternion (W, X, Y, Z) representing right-handed 3D orientation.
/// </summary>
public sealed record QuaternionV1(double W, double X, double Y, double Z)
{
    public static QuaternionV1 Identity { get; } = new(1.0, 0.0, 0.0, 0.0);

    public bool IsUnit()
    {
        if (!double.IsFinite(W) || !double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Z))
        {
            return false;
        }

        double normSq = W * W + X * X + Y * Y + Z * Z;
        return double.IsFinite(normSq) && Math.Abs(normSq - 1.0) <= 1e-6;
    }
}

/// <summary>
/// Platform-independent 6-DoF vehicle motion contract expressed strictly in SI units
/// with explicit reference/body frames and right-handed axis conventions.
/// </summary>
public sealed record VehicleMotionV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.vehicle_motion.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string VehicleId { get; init; }
    public required DomainProvenanceV1 Provenance { get; init; }
    public required DateTimeOffset SampleTimestampUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public required string ReferenceFrameId { get; init; }
    public required string BodyFrameId { get; init; }
    public required string ReferenceConvention { get; init; }
    public required string BodyConvention { get; init; }
    public required string PositionUnit { get; init; }
    public required string LinearVelocityUnit { get; init; }
    public required string AngularVelocityUnit { get; init; }
    public required Vector3SiV1 PositionM { get; init; }
    public required QuaternionV1 Orientation { get; init; }
    public required Vector3SiV1 LinearVelocityMps { get; init; }
    public required Vector3SiV1 AngularVelocityRadPerSec { get; init; }
    public double? DepthMeters { get; init; }
    public double? Confidence { get; init; }

    public bool IsValid() =>
        SchemaVersion == Version &&
        string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) &&
        ContractValidation.IsValidVehicleId(VehicleId) &&
        Provenance is not null && Provenance.IsValid() &&
        ContractValidation.IsValidClockSeparation(Provenance.ClockDomain, SampleTimestampUtc, RealWallClockUtc) &&
        ContractValidation.IsValidFrameId(ReferenceFrameId) &&
        ContractValidation.IsValidFrameId(BodyFrameId) &&
        !string.Equals(ReferenceFrameId, BodyFrameId, StringComparison.Ordinal) &&
        ContractValidation.AreWorldAndBodyConventionsCompatible(ReferenceConvention, BodyConvention) &&
        string.Equals(PositionUnit, "m", StringComparison.Ordinal) &&
        string.Equals(LinearVelocityUnit, "m/s", StringComparison.Ordinal) &&
        string.Equals(AngularVelocityUnit, "rad/s", StringComparison.Ordinal) &&
        PositionM is not null && PositionM.IsFinite() &&
        Orientation is not null && Orientation.IsUnit() &&
        LinearVelocityMps is not null && LinearVelocityMps.IsFinite() &&
        AngularVelocityRadPerSec is not null && AngularVelocityRadPerSec.IsFinite() &&
        ContractValidation.IsValidOptionalNonNegative(DepthMeters) &&
        ContractValidation.IsValidOptionalUnit01(Confidence);
}
