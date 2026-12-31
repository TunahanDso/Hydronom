using System.Text.Json.Serialization;
using Hydronom.Contracts;

namespace Hydronom.Discovery;

public enum TransportKind
{
    Usb,
    Uart,
    I2c,
    Spi,
    Can,
    Ethernet,
    HydroLink,
    Pwm,
    Analog,
    Virtual
}

public enum IdentityStatus
{
    Identified,
    Unidentified,
    AmbiguousTwin,
    IdentityMismatch,
    AddressConflict,
    DeclaredChannelOnly,
    MissingExpected,
    TypeIdentified
}

public enum InventoryEvidenceState
{
    IdentifiedDevice,
    DeclaredChannelOnly,
    ObservedPhysicalEffect,
    UnknownNoResponse,
    AddressConflict,
    SwappedIdentity,
    RecordedDescription,
    MissingExpected,
    TypeIdentified,
    RespondingUnidentified
}

public enum DataOrigin
{
    SimulatedVirtual,
    SyntheticCalibration,
    RecordedDescription
}

public enum SamplingRateSource
{
    Unmeasured,
    ProtocolReported,
    CatalogNominal
}

public enum CalibrationKind
{
    ImuBias,
    AccelerometerOffset,
    MagnetometerCalibration,
    PressureOffset,
    SensorTimeOffset,
    CoordinateAlignment,
    NoiseEstimation,
    DriftEstimation
}

public enum CalibrationRecordState
{
    Candidate,
    Validated,
    Rejected,
    Active,
    Expired,
    RolledBack
}

public sealed record DiscoveryEvidence(
    string Source,
    string Detail,
    bool WriteAttempted,
    bool PhysicalHardwareAccessed);

public sealed record HardwareInventoryRecord
{
    public required string InventoryKey { get; init; }
    public string? DeviceIdentity { get; init; }
    public string? DeviceType { get; init; }
    public string? Vendor { get; init; }
    public string? Product { get; init; }
    public string? HardwareRevision { get; init; }
    public string? FirmwareRevision { get; init; }
    public required TransportKind Transport { get; init; }
    public string? EndpointLocator { get; init; }
    public IReadOnlyList<string> SupportedCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MeasurementUnits { get; init; } = Array.Empty<string>();
    public double? SamplingRateHz { get; init; }
    public SamplingRateSource SamplingRateSource { get; init; } = SamplingRateSource.Unmeasured;
    public double? CatalogNominalRateHz { get; init; }
    public double? SensorQuality { get; init; }
    public DataOrigin Origin { get; init; } = DataOrigin.SimulatedVirtual;
    public string? CalibrationStatus { get; init; }
    public double? Confidence { get; init; }
    public required DiscoveryEvidence DiscoveryEvidence { get; init; }
    public EvidenceProvenanceKind Provenance { get; init; } = EvidenceProvenanceKind.Unknown;
    public required IdentityStatus IdentityStatus { get; init; }
    public required InventoryEvidenceState EvidenceState { get; init; }
    public string? MountId { get; init; }
    public string? BusAddress { get; init; }
    public string DiagnosticNote { get; init; } = string.Empty;
}

public sealed record Vector3(double X, double Y, double Z)
{
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3 operator *(Vector3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public Vector3 Normalized()
    {
        double n = Length;
        return n < 1e-12 ? new Vector3(0, 0, 0) : new Vector3(X / n, Y / n, Z / n);
    }

    public static double Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vector3 Cross(Vector3 a, Vector3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}

public sealed record ScalarSample(double TimeSeconds, double Value, double? BodySpeedMps, double? BodyAngularRateRadS);

public sealed record VectorSample(double TimeSeconds, Vector3 Value, double? BodySpeedMps, double? BodyAngularRateRadS);

public sealed record TimedEvent(string StreamId, double TimeSeconds);

public sealed record CalibrationUncertainty(
    IReadOnlyDictionary<string, double?> ParameterStd,
    double? ResidualRms,
    int DegreesOfFreedom);

public sealed record CalibrationRecord
{
    public required string RecordId { get; init; }
    public required string DeviceIdentity { get; init; }
    public required string InventoryKey { get; init; }
    public required CalibrationKind Kind { get; init; }
    public required CalibrationRecordState State { get; init; }
    public required int Version { get; init; }
    public IReadOnlyDictionary<string, double?> Parameters { get; init; } =
        new Dictionary<string, double?>(StringComparer.Ordinal);
    public double? QualityMetric { get; init; }
    public bool DataSufficient { get; init; }
    public bool Identifiable { get; init; }
    public CalibrationUncertainty? Uncertainty { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset? ValidUntilUtc { get; init; }
    public int? Seed { get; init; }
    public string ConfigurationJson { get; init; } = "{}";
    public string Reason { get; init; } = string.Empty;
    public string? PreviousRecordId { get; init; }
    public DataOrigin Origin { get; init; } = DataOrigin.SyntheticCalibration;
    public bool BoundToLocatorOnly { get; init; }
    public bool RequiresOperatorReconfirm { get; init; }
    public string? TrainingFingerprint { get; init; }
    public string? HoldoutFingerprint { get; init; }
}

public sealed record DiscoverySessionState
{
    public int Seed { get; init; }
    public string Scenario { get; init; } = "default";
    public DateTimeOffset DiscoveredUtc { get; init; }
    public IReadOnlyList<HardwareInventoryRecord> Inventory { get; init; } = Array.Empty<HardwareInventoryRecord>();
    public IReadOnlyList<string> MissingExpectedSensors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<CalibrationRecord> CalibrationHistory { get; init; } = Array.Empty<CalibrationRecord>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<PersistedCalibrationBundle> CalibrationBundles { get; init; } = Array.Empty<PersistedCalibrationBundle>();
}

public sealed record PersistedCalibrationBundle(
    string RecordId,
    CalibrationRequest Training,
    CalibrationRequest? Holdout);

[JsonSerializable(typeof(DiscoverySessionState))]
[JsonSerializable(typeof(HardwareInventoryRecord))]
[JsonSerializable(typeof(CalibrationRecord))]
internal partial class DiscoveryJsonContext : JsonSerializerContext;
