using System.Text.Json.Serialization;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.VehicleEngineering;

/// <summary>Distinguishes how each engineering parameter was obtained so assumptions are never presented as verified hardware specs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ValueProvenance
{
    Unknown,
    Measured,
    ManufacturerSpec,
    UserInput,
    Calculated,
    SampleAssumption
}

/// <summary>Target vehicle domain family. SurfaceVessel is fully supported in P14A; other families expose explicit scope notices where analyses do not apply.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VehicleFamily
{
    SurfaceVessel,
    UnderwaterVehicle,
    GroundVehicle,
    AerialVehicle
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComponentCategory
{
    Hull,
    FixedPayload,
    Battery,
    Thruster,
    Esc,
    Compute,
    Imu,
    Gnss,
    Camera,
    Lidar,
    Sonar,
    Communication
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InertiaApproximationKind
{
    Missing,
    PointMass,
    SolidBox,
    ExactTensor
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ValidationState
{
    NotValidated,
    Valid,
    Invalid,
    Stale
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticCategory
{
    MissingInformation,
    PhysicallyInvalid,
    RuntimeUnsupported,
    EngineeringCaution
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MassBreakdownMode
{
    /// <summary>Total vehicle mass and CG are computed by summing enabled components (M = Sum m_i).</summary>
    ComponentSum,

    /// <summary>Imported legacy/existing profile whose single mass value already has unknown component breakdown; automatic summation is refused.</summary>
    ProfileDeclaredUnbroken
}

/// <summary>A scalar engineering quantity with explicit unit and provenance.</summary>
public sealed record TrackedScalar(double Value, string Unit, ValueProvenance Provenance, string Note = "")
{
    public bool IsFinite => double.IsFinite(Value);
}

/// <summary>Full 3x3 symmetric/general inertia tensor in kg·m² expressed in right-handed FLU body coordinates.</summary>
public readonly record struct Matrix3x3(
    double M00, double M01, double M02,
    double M10, double M11, double M12,
    double M20, double M21, double M22)
{
    public static Matrix3x3 Zero => new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    public Vector3SiV1 Diagonal => new(M00, M11, M22);

    /// <summary>Frobenius norm of the off-diagonal products of inertia (Ixy, Ixz, Iyz) lost when Runtime only stores diagonal inertia.</summary>
    public double OffDiagonalNorm => Math.Sqrt(
        M01 * M01 + M02 * M02 +
        M10 * M10 + M12 * M12 +
        M20 * M20 + M21 * M21);

    public double MaxAbsOffDiagonal => Math.Max(
        Math.Max(Math.Abs(M01), Math.Abs(M02)),
        Math.Max(Math.Abs(M10), Math.Max(Math.Abs(M12), Math.Max(Math.Abs(M20), Math.Abs(M21)))));

    public bool IsFinite =>
        double.IsFinite(M00) && double.IsFinite(M01) && double.IsFinite(M02) &&
        double.IsFinite(M10) && double.IsFinite(M11) && double.IsFinite(M12) &&
        double.IsFinite(M20) && double.IsFinite(M21) && double.IsFinite(M22);

    public static Matrix3x3 operator +(Matrix3x3 a, Matrix3x3 b) => new(
        a.M00 + b.M00, a.M01 + b.M01, a.M02 + b.M02,
        a.M10 + b.M10, a.M11 + b.M11, a.M12 + b.M12,
        a.M20 + b.M20, a.M21 + b.M21, a.M22 + b.M22);

    public static Matrix3x3 Multiply(Matrix3x3 a, Matrix3x3 b) => new(
        a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20,
        a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
        a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
        a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20,
        a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
        a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
        a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20,
        a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
        a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22);

    public Matrix3x3 Transpose() => new(
        M00, M10, M20,
        M01, M11, M21,
        M02, M12, M22);

    public Vector3SiV1 Transform(Vector3SiV1 v) => new(
        M00 * v.X + M01 * v.Y + M02 * v.Z,
        M10 * v.X + M11 * v.Y + M12 * v.Z,
        M20 * v.X + M21 * v.Y + M22 * v.Z);
}

public sealed record ThrusterComponentSpec(
    Vector3SiV1 DirectionFlu,
    double MaxForwardThrustN,
    double MaxReverseThrustN,
    bool CanReverse,
    string Channel,
    bool PowerCurveKnown,
    double? FullThrustPowerWatts = null,
    double? PropulsionEfficiency01 = null,
    double? CruiseDutyCycle01 = null,
    double ReactionTorquePerNewtonM = 0.0,
    ValueProvenance SpecProvenance = ValueProvenance.SampleAssumption);

public sealed record BatteryComponentSpec(
    double NominalCapacityWh,
    double ReserveFraction01,
    double NominalVoltageV,
    double MaxContinuousPowerW,
    ValueProvenance SpecProvenance = ValueProvenance.SampleAssumption);

public sealed record SensorComponentSpec(
    string RuntimeSensorKind,
    double FieldOfViewDeg,
    double RangeM,
    double UpdateRateHz,
    bool IsPrimary,
    bool IsRequiredForAutonomy,
    string SourceName,
    ValueProvenance SpecProvenance = ValueProvenance.SampleAssumption);

public sealed record HullHydroSpec(
    double FluidDensityKgM3,
    double? WaterplaneAreaM2,
    double? MaxSubmergedVolumeM3,
    Vector3SiV1? CenterOfBuoyancyM,
    bool IsPrismaticBoxApproximation,
    Vector3SiV1? LinearDrag,
    Vector3SiV1? QuadraticDrag,
    Vector3SiV1? AngularLinearDrag,
    Vector3SiV1? AngularQuadraticDrag,
    Vector3SiV1? AddedMassKg,
    ValueProvenance HydroProvenance = ValueProvenance.SampleAssumption);

/// <summary>One physical or electronic part placed on the vehicle in right-handed FLU coordinates.</summary>
public sealed record EngineeringComponent(
    string Id,
    string Name,
    ComponentCategory Category,
    string? CatalogItemId,
    string? CatalogSnapshotVersion,
    bool IsEnabled,
    bool IsLocked,
    TrackedScalar MassKg,
    Vector3SiV1 SizeM,
    Vector3SiV1 LocalCenterOfMassM,
    Vector3SiV1 PositionM,
    Vector3SiV1 RotationDeg,
    InertiaApproximationKind InertiaKind,
    Matrix3x3? ExplicitLocalInertiaKgM2 = null,
    TrackedScalar? NominalPowerWatts = null,
    double? SupplyVoltageV = null,
    string? BusType = null,
    string? BusAddress = null,
    string MountNote = "",
    ThrusterComponentSpec? Thruster = null,
    BatteryComponentSpec? Battery = null,
    SensorComponentSpec? Sensor = null,
    HullHydroSpec? Hull = null);

public sealed record ExplicitAssumptionRecord(
    string Key,
    string TitleTr,
    string TitleEn,
    string ValueText,
    ValueProvenance Provenance,
    bool EditableByUser = true);

public sealed record ValidationSnapshot(
    DateTimeOffset TimestampUtc,
    string DesignFingerprint,
    bool Valid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    string ValidatorSource);

/// <summary>
/// Separate versioned designer engineering document stored alongside (never overwriting) standard Runtime profile files.
/// </summary>
public sealed record VehicleEngineeringProject(
    string Schema,
    string ProjectId,
    string ProfileId,
    string VehicleId,
    string DisplayName,
    string Manufacturer,
    string Model,
    string Revision,
    string Description,
    VehicleFamily Family,
    string AxisConvention,
    string BodyReferenceNote,
    double LengthM,
    double WidthM,
    double HeightM,
    double CollisionRadiusM,
    MassBreakdownMode MassMode,
    double? DeclaredUnbrokenMassKg,
    Vector3SiV1? DeclaredUnbrokenCenterOfMassM,
    Vector3SiV1? DeclaredUnbrokenInertiaKgM2,
    IReadOnlyList<EngineeringComponent> Components,
    IReadOnlyList<ExplicitAssumptionRecord> Assumptions,
    bool HasVisualMeshOnlyGeometry,
    string VisualMeshNote,
    ValidationState RuntimeValidationState,
    string? ValidatedFingerprint,
    IReadOnlyList<ValidationSnapshot> ValidationHistory,
    double MaxForwardSpeedMps = 2.0,
    double MaxReverseSpeedMps = 0.8,
    double MaxYawRateDegps = 75.0,
    double MinBatteryPercent = 20.0,
    double MaxOperatingTimeSeconds = 1800.0)
{
    public const string CurrentSchema = "hydronom.vehicle-engineering-project.v1";
    public const string ProjectFileName = "studio-engineering.json";
    public const string DraftExtension = ".vehproj.json";
    public const string CanonicalFluNote = "FLU (+X Forward, +Y Port/Left, +Z Up), right-handed, origin at hull geometric reference.";
}

public sealed record EngineeringFinding(
    string Code,
    DiagnosticSeverity Severity,
    DiagnosticCategory Category,
    string? ComponentId,
    string ValueText,
    string Unit,
    string Basis,
    string MessageTr,
    string MessageEn,
    string RecommendationTr,
    string RecommendationEn);
