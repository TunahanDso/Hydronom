using System.Globalization;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.VehicleEngineering;

public sealed record MassInertiaAnalysis(
    bool IsValid,
    MassBreakdownMode BreakdownMode,
    double EmptyHullMassKg,
    double EquipmentMassKg,
    double TotalMassKg,
    Vector3SiV1 CenterOfMassM,
    Matrix3x3 FullInertiaAtComKgM2,
    Vector3SiV1 RuntimeDiagonalInertiaKgM2,
    double OffDiagonalInertiaLossNorm,
    string InertiaApproximationLabel,
    bool HasMissingComponentMassOrGeometry,
    bool SatisfiesTriangleInequality);

public sealed record ThrusterWrenchContribution(
    string ThrusterId,
    string Name,
    Vector3SiV1 PositionM,
    Vector3SiV1 LeverArmFromComM,
    Vector3SiV1 UnitDirectionFlu,
    Vector3SiV1 MaxForwardForceN,
    Vector3SiV1 MaxForwardTorqueAtComNm,
    Vector3SiV1 MaxForwardTorqueAtOriginNm,
    Vector3SiV1 MaxReverseForceN,
    Vector3SiV1 MaxReverseTorqueAtComNm,
    bool CanReverse);

public sealed record SingleThrusterLossScenario(
    string FailedThrusterId,
    string FailedThrusterName,
    double ResidualForwardSurgeN,
    double ResidualPositiveYawNm,
    double ResidualNegativeYawNm,
    int ResidualWrenchRank,
    bool RetainsBidirectionalYaw);

public sealed record ActuationWrenchAnalysis(
    int EnabledThrusterCount,
    int WrenchMatrixRank6Dof,
    int PlanarSurfaceRank3Dof,
    double MaxForwardSurgeN,
    double MaxReverseSurgeN,
    double MaxPortSwayN,
    double MaxStarboardSwayN,
    double MaxUpHeaveN,
    double MaxDownHeaveN,
    double MaxPositiveYawNm,
    double MaxNegativeYawNm,
    double MaxPositivePitchNm,
    double MaxNegativePitchNm,
    double MaxPositiveRollNm,
    double MaxNegativeRollNm,
    Vector3SiV1 AllForwardNetForceN,
    Vector3SiV1 AllForwardNetTorqueAtComNm,
    bool SimultaneousMaxSurgeAndMaxYawAttainable,
    double MaxOriginVsComYawTorqueDiffNm,
    IReadOnlyList<ThrusterWrenchContribution> Contributions,
    IReadOnlyList<SingleThrusterLossScenario> SingleFailureCases);

public sealed record EnergyPhaseEstimate(
    string PhaseName,
    double ElectronicsPowerW,
    double? PropulsionPowerW,
    double? TotalPowerW,
    double? TheoreticalEnduranceHours);

public sealed record EnergyBudgetAnalysis(
    bool HasBattery,
    double NominalCapacityWh,
    double ReserveCapacityWh,
    double UsableCapacityWh,
    double EffectiveReserveFraction01,
    double ElectronicsLoadW,
    bool AllThrusterPowerCurvesKnown,
    double? CruisePropulsionPowerW,
    double? TotalCruiseLoadW,
    double? TheoreticalConstantLoadEnduranceHours,
    double? MeasuredSilEnduranceHours,
    IReadOnlyList<EnergyPhaseEstimate> Phases);

public enum HydrostaticsScopeStatus
{
    Computed,
    InsufficientData,
    OutOfScopeForFamily
}

public sealed record HydrostaticsAnalysis(
    HydrostaticsScopeStatus ScopeStatus,
    string ScopeNoteTr,
    string ScopeNoteEn,
    double? FluidDensityKgM3,
    double? RequiredDisplacedVolumeM3,
    double? MaxSubmergedVolumeM3,
    double? ReserveBuoyancyKg,
    bool IsPrismaticBoxApproximation,
    double? WaterplaneAreaM2,
    double? IdealPrismaticDraftM,
    double? EstimatedFreeboardM,
    double? VerticalBuoyancyArmM,
    string StabilityStatus);

public sealed record SensorSummaryRow(
    string ComponentId,
    string Name,
    string RuntimeKind,
    Vector3SiV1 PositionM,
    Vector3SiV1 RotationDeg,
    double FieldOfViewDeg,
    double RangeM,
    double UpdateRateHz,
    bool RequiredForAutonomy,
    string BusSummary,
    string OcclusionNote);

public sealed record SensorAndInterfaceAnalysis(
    IReadOnlyList<SensorSummaryRow> Sensors,
    bool HasImu,
    bool HasGnss,
    bool HasDepthSensor,
    bool HasBatteryMonitor,
    int DuplicateBusAddressCount,
    int VoltageMismatchCount);

public sealed record VehicleEngineeringReport(
    string DesignFingerprint,
    MassInertiaAnalysis MassAndInertia,
    ActuationWrenchAnalysis Actuation,
    EnergyBudgetAnalysis Energy,
    HydrostaticsAnalysis Hydrostatics,
    SensorAndInterfaceAnalysis SensorsAndInterfaces,
    IReadOnlyList<EngineeringFinding> Findings)
{
    public bool HasBlockingErrors => Findings.Any(f => f.Severity == DiagnosticSeverity.Error);
    public int ErrorCount => Findings.Count(f => f.Severity == DiagnosticSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == DiagnosticSeverity.Warning);
}

/// <summary>
/// Pure, UI-independent SI engineering analysis engine.
/// Coordinate convention verified directly from Hydronom.Core (SiUnits.CanonicalBodyConvention):
/// right-handed FLU (+X Forward, +Y Port/Left, +Z Up), torque tau = (r - c) x F.
/// </summary>
public static class EngineeringMath
{
    public const double GravityMps2 = 9.80665;

    public static VehicleEngineeringReport Analyze(VehicleEngineeringProject project, string designFingerprint, double? measuredSilEnduranceHours = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var findings = new List<EngineeringFinding>();

        ValidateInputs(project, findings);
        var mass = ComputeMassAndInertia(project, findings);
        var actuation = ComputeActuationWrench(project, mass.CenterOfMassM, findings);
        var energy = ComputeEnergyBudget(project, measuredSilEnduranceHours, findings);
        var hydro = ComputeHydrostatics(project, mass, findings);
        var sensors = ComputeSensorsAndInterfaces(project, findings);

        return new VehicleEngineeringReport(
            designFingerprint,
            mass,
            actuation,
            energy,
            hydro,
            sensors,
            findings);
    }

    // ---- Linear Algebra & Right-Handed FLU Helpers -----------------------------------------------------------
    public static Vector3SiV1 Cross(Vector3SiV1 a, Vector3SiV1 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);

    public static Vector3SiV1 Subtract(Vector3SiV1 a, Vector3SiV1 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3SiV1 Add(Vector3SiV1 a, Vector3SiV1 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3SiV1 Scale(Vector3SiV1 v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    public static double Length(Vector3SiV1 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    /// <summary>ZYX Euler rotation matrix (roll X, pitch Y, yaw Z in degrees) from local component frame to FLU body frame.</summary>
    public static Matrix3x3 RotationMatrixFromEulerDeg(Vector3SiV1 rotationDeg)
    {
        double rx = rotationDeg.X * Math.PI / 180.0;
        double ry = rotationDeg.Y * Math.PI / 180.0;
        double rz = rotationDeg.Z * Math.PI / 180.0;
        double cx = Math.Cos(rx), sx = Math.Sin(rx);
        double cy = Math.Cos(ry), sy = Math.Sin(ry);
        double cz = Math.Cos(rz), sz = Math.Sin(rz);

        return new Matrix3x3(
            cz * cy, cz * sy * sx - sz * cx, cz * sy * cx + sz * sx,
            sz * cy, sz * sy * sx + cz * cx, sz * sy * cx - cz * sx,
            -sy, cy * sx, cy * cx);
    }

    public static Matrix3x3 SolidBoxInertia(double massKg, Vector3SiV1 sizeM)
    {
        double lx = sizeM.X, ly = sizeM.Y, lz = sizeM.Z;
        return new Matrix3x3(
            massKg * (ly * ly + lz * lz) / 12.0, 0, 0,
            0, massKg * (lx * lx + lz * lz) / 12.0, 0,
            0, 0, massKg * (lx * lx + ly * ly) / 12.0);
    }

    public static Matrix3x3 ParallelAxisShift(double massKg, Vector3SiV1 offsetM)
    {
        double dx = offsetM.X, dy = offsetM.Y, dz = offsetM.Z;
        double d2 = dx * dx + dy * dy + dz * dz;
        return new Matrix3x3(
            massKg * (d2 - dx * dx), -massKg * dx * dy, -massKg * dx * dz,
            -massKg * dy * dx, massKg * (d2 - dy * dy), -massKg * dy * dz,
            -massKg * dz * dx, -massKg * dz * dy, massKg * (d2 - dz * dz));
    }

    // ---- 1. Strict Input Validation --------------------------------------------------------------------------
    private static void ValidateInputs(VehicleEngineeringProject project, List<EngineeringFinding> findings)
    {
        if (string.IsNullOrWhiteSpace(project.ProfileId))
            AddFinding(findings, "IDENTITY_MISSING_PROFILE_ID", DiagnosticSeverity.Error, DiagnosticCategory.MissingInformation, null, "", "", "Schema",
                "Profil kimliği boş olamaz.", "Profile ID is required.",
                "Geçerli bir profil kimliği girin (ör. my_usv_v1).", "Enter a valid profile ID (e.g. my_usv_v1).");

        if (!double.IsFinite(project.LengthM) || project.LengthM <= 0 ||
            !double.IsFinite(project.WidthM) || project.WidthM <= 0 ||
            !double.IsFinite(project.HeightM) || project.HeightM <= 0)
        {
            AddFinding(findings, "BODY_INVALID_DIMENSIONS", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, null,
                $"{Fmt(project.LengthM)}×{Fmt(project.WidthM)}×{Fmt(project.HeightM)}", "m", "Geometry",
                "Araç boy, en ve yüksekliği sonlu ve pozitif olmalıdır.", "Vehicle length, width, and height must be finite and positive.",
                "Tüm gövde boyutlarına pozitif metre değeri girin.", "Enter positive finite meter values for all hull dimensions.");
        }

        if (!string.Equals(project.AxisConvention, "FLU", StringComparison.OrdinalIgnoreCase))
        {
            AddFinding(findings, "FRAME_UNSUPPORTED_CONVENTION", DiagnosticSeverity.Error, DiagnosticCategory.RuntimeUnsupported, null,
                project.AxisConvention, "", "Hydronom.Core FLU",
                $"Desteklenmeyen eksen sözleşmesi: '{project.AxisConvention}'.", $"Unsupported body axis convention '{project.AxisConvention}'.",
                "Hydronom gövde ekseni FLU (+X İleri, +Y Sol, +Z Yukarı) olmalıdır.", "Use canonical FLU (+X Forward, +Y Left, +Z Up).");
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in project.Components)
        {
            if (string.IsNullOrWhiteSpace(comp.Id))
            {
                AddFinding(findings, "COMPONENT_EMPTY_ID", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, null, "", "", "Uniqueness",
                    $"'{comp.Name}' bileşeninin kimliği boş.", $"Component '{comp.Name}' has an empty ID.",
                    "Her bileşene benzersiz bir kimlik atayın.", "Assign a unique identifier to every component.");
            }
            else if (!seenIds.Add(comp.Id.Trim()))
            {
                AddFinding(findings, "COMPONENT_DUPLICATE_ID", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id, comp.Id, "", "Uniqueness",
                    $"Yinelenen bileşen kimliği: '{comp.Id}'.", $"Duplicate component ID '{comp.Id}'.",
                    "Çakışan bileşenlerden birinin kimliğini değiştirin.", "Rename one of the duplicate component IDs.");
            }

            if (!comp.MassKg.IsFinite || comp.MassKg.Value < 0)
            {
                AddFinding(findings, "COMPONENT_INVALID_MASS", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    Fmt(comp.MassKg.Value), comp.MassKg.Unit, comp.MassKg.Provenance.ToString(),
                    $"'{comp.Name}' için geçersiz veya negatif kütle ({Fmt(comp.MassKg.Value)} {comp.MassKg.Unit}).",
                    $"Invalid or negative mass on '{comp.Name}' ({Fmt(comp.MassKg.Value)} {comp.MassKg.Unit}).",
                    "Sonlu ve sıfır/pozitif bir kg kütlesi girin.", "Enter a finite non-negative mass in kg.");
            }

            if (!string.Equals(comp.MassKg.Unit, "kg", StringComparison.OrdinalIgnoreCase))
            {
                AddFinding(findings, "COMPONENT_INVALID_MASS_UNIT", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    comp.MassKg.Unit, "kg", "SI Units",
                    $"'{comp.Name}' kütle birimi SI 'kg' değil: '{comp.MassKg.Unit}'.",
                    $"Mass unit on '{comp.Name}' must be SI 'kg', found '{comp.MassKg.Unit}'.",
                    "Kütle değerini kilogram (kg) cinsine çevirin.", "Convert mass to kilograms (kg).");
            }

            if (!comp.PositionM.IsFinite() || !comp.LocalCenterOfMassM.IsFinite() || !comp.RotationDeg.IsFinite() ||
                !comp.SizeM.IsFinite() || comp.SizeM.X < 0 || comp.SizeM.Y < 0 || comp.SizeM.Z < 0)
            {
                AddFinding(findings, "COMPONENT_INVALID_GEOMETRY", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    "NaN/Inf/Neg", "m", "Geometry",
                    $"'{comp.Name}' konum, yönelim veya boyut değerleri geçersiz.",
                    $"Component '{comp.Name}' has non-finite position/rotation or negative dimensions.",
                    "Sonlu konum, dönüş ve sıfır/pozitif boyut değerleri girin.", "Enter finite coordinates and non-negative dimensions.");
            }

            if (comp.NominalPowerWatts is { } pw && (!pw.IsFinite || pw.Value < 0 || !string.Equals(pw.Unit, "W", StringComparison.OrdinalIgnoreCase)))
            {
                AddFinding(findings, "COMPONENT_INVALID_POWER", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    Fmt(pw.Value), pw.Unit, "SI Units",
                    $"'{comp.Name}' güç tüketimi geçersiz ({Fmt(pw.Value)} {pw.Unit}).",
                    $"Invalid power draw on '{comp.Name}' ({Fmt(pw.Value)} {pw.Unit}).",
                    "Sonlu, negatif olmayan Watt (W) değeri girin.", "Enter a finite non-negative power value in W.");
            }
        }
    }

    // ---- 2. Mass, Center of Gravity & 3x3 Inertia Tensor -----------------------------------------------------
    public static MassInertiaAnalysis ComputeMassAndInertia(VehicleEngineeringProject project, List<EngineeringFinding> findings)
    {
        if (project.MassMode == MassBreakdownMode.ProfileDeclaredUnbroken)
        {
            double declaredMass = project.DeclaredUnbrokenMassKg ?? 0;
            var declaredCom = project.DeclaredUnbrokenCenterOfMassM ?? new Vector3SiV1(0, 0, 0);
            var declaredI = project.DeclaredUnbrokenInertiaKgM2 ?? new Vector3SiV1(0, 0, 0);
            bool validDeclared = double.IsFinite(declaredMass) && declaredMass > 0 && declaredCom.IsFinite() &&
                declaredI.IsFinite() && declaredI.X > 0 && declaredI.Y > 0 && declaredI.Z > 0;
            var tensor = new Matrix3x3(declaredI.X, 0, 0, 0, declaredI.Y, 0, 0, 0, declaredI.Z);
            AddFinding(findings, "MASS_PROFILE_UNBROKEN_NO_AUTOSUM", DiagnosticSeverity.Info, DiagnosticCategory.EngineeringCaution, null,
                Fmt(declaredMass), "kg", "Imported Profile",
                "İçe aktarılan profilin bileşen kütle dağılımı belirsiz olduğundan otomatik kütle toplama kapalı tutuldu.",
                "Imported profile mass breakdown is unknown; automatic component mass summation was intentionally not performed.",
                "Bileşen bazlı kütle hesabı için gövde ve bileşen kütlelerini tanımlayıp ComponentSum kipine geçin.",
                "Define empty hull and component masses and switch to ComponentSum mode to compute CG/inertia from parts.");
            return new MassInertiaAnalysis(validDeclared, MassBreakdownMode.ProfileDeclaredUnbroken, 0, 0, declaredMass, declaredCom, tensor, declaredI, 0, "ProfileDeclaredDiagonal", true, CheckTriangle(declaredI));
        }

        var enabled = project.Components.Where(c => c.IsEnabled).ToArray();
        if (enabled.Length == 0)
        {
            AddFinding(findings, "MASS_NO_COMPONENTS", DiagnosticSeverity.Error, DiagnosticCategory.MissingInformation, null, "0", "kg", "M = Σm_i",
                "Araçta etkin kütleli bileşen yok.", "No enabled components with mass exist.",
                "En azından gövde, batarya, itici ve temel sensörleri ekleyin.", "Add at least a hull, battery, thrusters, and core sensors.");
            return new MassInertiaAnalysis(false, MassBreakdownMode.ComponentSum, 0, 0, 0, new(0, 0, 0), Matrix3x3.Zero, new(0, 0, 0), 0, "Missing", true, false);
        }

        double emptyHullMass = 0, equipmentMass = 0, totalMass = 0;
        double mx = 0, my = 0, mz = 0;
        bool hasMissing = false;
        var approxKinds = new HashSet<InertiaApproximationKind>();
        var componentCenters = new List<(EngineeringComponent Comp, Vector3SiV1 ComBody, Matrix3x3 Rot)>(enabled.Length);

        foreach (var comp in enabled)
        {
            if (!comp.MassKg.IsFinite || comp.MassKg.Value < 0)
            {
                hasMissing = true;
                continue;
            }
            if (comp.MassKg.Provenance == ValueProvenance.Unknown)
                hasMissing = true;

            var rot = RotationMatrixFromEulerDeg(comp.RotationDeg);
            var comBody = Add(comp.PositionM, rot.Transform(comp.LocalCenterOfMassM));
            double m = comp.MassKg.Value;

            if (comp.Category == ComponentCategory.Hull) emptyHullMass += m;
            else equipmentMass += m;
            totalMass += m;
            mx += m * comBody.X;
            my += m * comBody.Y;
            mz += m * comBody.Z;
            componentCenters.Add((comp, comBody, rot));
        }

        if (totalMass <= 0 || !double.IsFinite(totalMass))
        {
            AddFinding(findings, "MASS_ZERO_TOTAL", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, null, Fmt(totalMass), "kg", "M = Σm_i",
                "Toplam araç kütlesi sıfır veya geçersiz.", "Total assembled mass is zero or invalid.",
                "Gövde ve bileşenlere pozitif kütle değerleri girin.", "Provide positive mass values for the hull and components.");
            return new MassInertiaAnalysis(false, MassBreakdownMode.ComponentSum, emptyHullMass, equipmentMass, totalMass, new(0, 0, 0), Matrix3x3.Zero, new(0, 0, 0), 0, "Missing", true, false);
        }

        var com = new Vector3SiV1(mx / totalMass, my / totalMass, mz / totalMass);
        var totalI = Matrix3x3.Zero;

        foreach (var (comp, comBody, rot) in componentCenters)
        {
            double m = comp.MassKg.Value;
            approxKinds.Add(comp.InertiaKind);
            Matrix3x3 localI;
            switch (comp.InertiaKind)
            {
                case InertiaApproximationKind.ExactTensor when comp.ExplicitLocalInertiaKgM2 is { IsFinite: true } explicitI:
                    localI = explicitI;
                    break;
                case InertiaApproximationKind.SolidBox when comp.SizeM.X > 0 && comp.SizeM.Y > 0 && comp.SizeM.Z > 0:
                    localI = SolidBoxInertia(m, comp.SizeM);
                    break;
                case InertiaApproximationKind.PointMass:
                    localI = Matrix3x3.Zero;
                    break;
                default:
                    hasMissing = true;
                    AddFinding(findings, "INERTIA_MISSING_COMPONENT_GEOMETRY", DiagnosticSeverity.Warning, DiagnosticCategory.MissingInformation, comp.Id,
                        comp.InertiaKind.ToString(), "kg·m²", "Local Inertia",
                        $"'{comp.Name}' için yerel atalet geometrisi eksik; noktasal kütle gibi paralel eksen katkısı alındı.",
                        $"Component '{comp.Name}' is missing local inertia geometry; only point-mass parallel-axis term was included.",
                        "Bileşen boyutlarını (L×W×H) veya ölçülü yerel atalet tensörünü girin.",
                        "Provide component box dimensions (L×W×H) or a measured local inertia tensor.");
                    localI = Matrix3x3.Zero;
                    break;
            }

            // Rotate local inertia into body FLU frame: R * I_local * R^T
            var rotI = Matrix3x3.Multiply(Matrix3x3.Multiply(rot, localI), rot.Transpose());
            var shift = ParallelAxisShift(m, Subtract(comBody, com));
            totalI = totalI + rotI + shift;
        }

        var diag = totalI.Diagonal;
        bool triangleOk = CheckTriangle(diag);
        double offDiagNorm = totalI.OffDiagonalNorm;

        if (emptyHullMass <= 0)
        {
            AddFinding(findings, "HULL_MISSING", DiagnosticSeverity.Warning, DiagnosticCategory.MissingInformation, null, "0", "kg", "Empty Hull vs Equipped Mass",
                "Boş gövde bileşeni tanımlı değil; boş gövde kütlesi ile donatılmış toplam kütle ayrılamıyor.",
                "No Hull component is defined; empty hull mass cannot be separated from equipped mass.",
                "Katalogdan bir Gövde (Hull) bileşeni ekleyin.", "Add a Hull component from the catalog.");
        }

        if (offDiagNorm > 1e-4)
        {
            AddFinding(findings, "INERTIA_RUNTIME_DIAGONAL_LOSS", DiagnosticSeverity.Warning, DiagnosticCategory.RuntimeUnsupported, null,
                Fmt(offDiagNorm), "kg·m²", "VehicleMassProperties.InertiaKgM2",
                $"Tam 3×3 atalet tensöründe köşegen dışı çarpımlar mevcut (||I_off|| = {Fmt(offDiagNorm)} kg·m²); Hydronom Runtime yalnızca köşegen (Ixx, Iyy, Izz) alanlarını okur.",
                $"Full 3×3 inertia tensor has non-zero products of inertia (||I_off|| = {Fmt(offDiagNorm)} kg·m²); Hydronom Runtime only ingests diagonal (Ixx, Iyy, Izz).",
                "Asimetrik yerleşimi dengeleyin veya Runtime dışa aktarımında köşegen yaklaşımı farkını göz önünde bulundurun.",
                "Balance asymmetric component placement or account for diagonal-only export to Runtime.");
        }

        if (Math.Abs(com.X) > project.LengthM * 0.5 || Math.Abs(com.Y) > project.WidthM * 0.5 || Math.Abs(com.Z) > project.HeightM * 0.5)
        {
            AddFinding(findings, "COM_OUTSIDE_ENVELOPE", DiagnosticSeverity.Warning, DiagnosticCategory.EngineeringCaution, null,
                $"({Fmt(com.X)}, {Fmt(com.Y)}, {Fmt(com.Z)})", "m", "Hull Box",
                "Hesaplanan ağırlık merkezi gövde sınır kutusunun dışında.",
                "Computed center of mass lies outside the declared hull bounding box.",
                "Ağır bileşenleri (batarya, gövde, faydalı yük) gövde içine çekin.", "Move heavy components (battery, hull, payload) inside the hull envelope.");
        }

        if (!triangleOk || diag.X <= 0 || diag.Y <= 0 || diag.Z <= 0)
        {
            AddFinding(findings, "INERTIA_DEGENERATE", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, null,
                $"({Fmt(diag.X)}, {Fmt(diag.Y)}, {Fmt(diag.Z)})", "kg·m²", "Rigid Body Inertia",
                "Hesaplanan asal/köşegen atalet momentleri pozitif değil veya fiziksel üçgen eşitsizliğini sağlamıyor.",
                "Computed diagonal moments of inertia are non-positive or violate physical triangle inequality.",
                "Bileşen boyutlarını (SolidBox) ve üç boyutlu dağılımını kontrol edin.", "Check component box dimensions and 3D spatial distribution.");
        }

        string label = approxKinds.Count == 1 ? approxKinds.First().ToString()
            : approxKinds.Count == 0 ? "Missing"
            : $"Mixed({string.Join("+", approxKinds.OrderBy(k => k))})";

        return new MassInertiaAnalysis(
            IsValid: totalMass > 0 && diag.X > 0 && diag.Y > 0 && diag.Z > 0 && triangleOk,
            BreakdownMode: MassBreakdownMode.ComponentSum,
            EmptyHullMassKg: emptyHullMass,
            EquipmentMassKg: equipmentMass,
            TotalMassKg: totalMass,
            CenterOfMassM: com,
            FullInertiaAtComKgM2: totalI,
            RuntimeDiagonalInertiaKgM2: diag,
            OffDiagonalInertiaLossNorm: offDiagNorm,
            InertiaApproximationLabel: label,
            HasMissingComponentMassOrGeometry: hasMissing,
            SatisfiesTriangleInequality: triangleOk);
    }

    // ---- 3. Thruster Wrench, Matrix Rank & Single-Failure Authority -----------------------------------------
    public static ActuationWrenchAnalysis ComputeActuationWrench(VehicleEngineeringProject project, Vector3SiV1 com, List<EngineeringFinding> findings)
    {
        var thrusters = project.Components.Where(c => c.IsEnabled && c.Category == ComponentCategory.Thruster && c.Thruster != null).ToArray();
        if (thrusters.Length == 0)
        {
            AddFinding(findings, "ACTUATION_NO_THRUSTERS", DiagnosticSeverity.Error, DiagnosticCategory.MissingInformation, null, "0", "count", "Actuation",
                "Etkin itici/motor yok.", "No enabled thrusters are configured.",
                "En az iki diferansiyel itici (veya platforma uygun itki düzeni) ekleyin.", "Add thrusters appropriate for the vehicle layout.");
            return new ActuationWrenchAnalysis(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, new(0, 0, 0), new(0, 0, 0), true, 0, [], []);
        }

        var contributions = new List<ThrusterWrenchContribution>(thrusters.Length);
        var cols6 = new List<double[]>(thrusters.Length);
        var cols3Planar = new List<double[]>(thrusters.Length);
        var seenChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        double maxFwdSurge = 0, maxRevSurge = 0, maxPortSway = 0, maxStbdSway = 0, maxUpHeave = 0, maxDownHeave = 0;
        double maxPosYaw = 0, maxNegYaw = 0, maxPosPitch = 0, maxNegPitch = 0, maxPosRoll = 0, maxNegRoll = 0;
        double netFx = 0, netFy = 0, netFz = 0, netTx = 0, netTy = 0, netTz = 0;
        double maxOriginDiff = 0;
        bool surgeYawConflict = false;

        foreach (var comp in thrusters)
        {
            var spec = comp.Thruster!;
            if (!spec.DirectionFlu.IsFinite() || Length(spec.DirectionFlu) < 1e-9)
            {
                AddFinding(findings, "THRUSTER_ZERO_DIRECTION", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    "0", "unit", "Direction",
                    $"'{comp.Name}' itici yön vektörü sıfır veya geçersiz.", $"Thruster '{comp.Name}' has a zero or non-finite direction vector.",
                    "Birim yön vektörü girin (ör. ileri için [1, 0, 0]).", "Provide a non-zero direction vector (e.g. [1, 0, 0] for forward).");
                continue;
            }
            if (!double.IsFinite(spec.MaxForwardThrustN) || spec.MaxForwardThrustN <= 0 ||
                !double.IsFinite(spec.MaxReverseThrustN) || spec.MaxReverseThrustN < 0)
            {
                AddFinding(findings, "THRUSTER_INVALID_LIMIT", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    $"{Fmt(spec.MaxForwardThrustN)}/{Fmt(spec.MaxReverseThrustN)}", "N", "Thrust Limits",
                    $"'{comp.Name}' ileri/geri itki sınırları geçersiz.", $"Thruster '{comp.Name}' has invalid forward/reverse thrust limits.",
                    "Pozitif ileri itki ve sıfır/pozitif geri itki girin.", "Provide positive forward thrust and non-negative reverse thrust.");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(spec.Channel) && !seenChannels.Add(spec.Channel.Trim()))
            {
                AddFinding(findings, "THRUSTER_DUPLICATE_CHANNEL", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    spec.Channel, "", "Actuation Mapping",
                    $"'{comp.Name}' kanalı ('{spec.Channel}') başka bir iticiyle çakışıyor.",
                    $"Thruster '{comp.Name}' channel '{spec.Channel}' duplicates another thruster.",
                    "Her iticiye benzersiz bir kanal kimliği verin (ör. pwm_port, pwm_stbd).", "Assign a unique channel identifier to each thruster.");
            }

            double dirLen = Length(spec.DirectionFlu);
            var u = Scale(spec.DirectionFlu, 1.0 / dirLen);
            var armCom = Subtract(comp.PositionM, com);
            var tauUnitCom = Add(Cross(armCom, u), Scale(u, spec.ReactionTorquePerNewtonM));
            var tauUnitOrigin = Add(Cross(comp.PositionM, u), Scale(u, spec.ReactionTorquePerNewtonM));

            double fMax = spec.MaxForwardThrustN;
            double fMin = spec.CanReverse ? -spec.MaxReverseThrustN : 0.0;

            var fwdF = Scale(u, fMax);
            var fwdTCom = Scale(tauUnitCom, fMax);
            var fwdTOrigin = Scale(tauUnitOrigin, fMax);
            var revF = Scale(u, fMin);
            var revTCom = Scale(tauUnitCom, fMin);

            maxOriginDiff = Math.Max(maxOriginDiff, Math.Abs(fwdTCom.Z - fwdTOrigin.Z));

            netFx += fwdF.X; netFy += fwdF.Y; netFz += fwdF.Z;
            netTx += fwdTCom.X; netTy += fwdTCom.Y; netTz += fwdTCom.Z;

            static void Acc(double coeff, double lo, double hi, ref double pos, ref double neg)
            {
                double a = coeff * hi, b = coeff * lo;
                pos += Math.Max(0.0, Math.Max(a, b));
                neg += Math.Min(0.0, Math.Min(a, b));
            }

            Acc(u.X, fMin, fMax, ref maxFwdSurge, ref maxRevSurge);
            Acc(u.Y, fMin, fMax, ref maxPortSway, ref maxStbdSway);
            Acc(u.Z, fMin, fMax, ref maxUpHeave, ref maxDownHeave);
            Acc(tauUnitCom.X, fMin, fMax, ref maxPosRoll, ref maxNegRoll);
            Acc(tauUnitCom.Y, fMin, fMax, ref maxPosPitch, ref maxNegPitch);
            Acc(tauUnitCom.Z, fMin, fMax, ref maxPosYaw, ref maxNegYaw);

            // If this thruster helps forward surge at fMax, does maximizing positive yaw require fMin (or vice versa)?
            double cmdForSurge = u.X >= 0 ? fMax : fMin;
            double cmdForPosYaw = tauUnitCom.Z >= 0 ? fMax : fMin;
            if (Math.Abs(u.X) > 1e-6 && Math.Abs(tauUnitCom.Z) > 1e-6 && Math.Abs(cmdForSurge - cmdForPosYaw) > 1e-6)
                surgeYawConflict = true;

            contributions.Add(new ThrusterWrenchContribution(
                comp.Id, comp.Name, comp.PositionM, armCom, u, fwdF, fwdTCom, fwdTOrigin, revF, revTCom, spec.CanReverse));

            cols6.Add([u.X, u.Y, u.Z, tauUnitCom.X, tauUnitCom.Y, tauUnitCom.Z]);
            cols3Planar.Add([u.X, u.Y, tauUnitCom.Z]);
        }

        int rank6 = ComputeMatrixRank(cols6, 6);
        int rank3 = ComputeMatrixRank(cols3Planar, 3);

        // Single-thruster failure evaluation
        var failures = new List<SingleThrusterLossScenario>(contributions.Count);
        for (int skip = 0; skip < contributions.Count; skip++)
        {
            double remSurge = 0, remPosYaw = 0, remNegYaw = 0;
            var remCols = new List<double[]>(Math.Max(0, cols6.Count - 1));
            for (int i = 0; i < contributions.Count; i++)
            {
                if (i == skip) continue;
                remCols.Add(cols6[i]);
                var c = contributions[i];
                double fHi = Length(c.MaxForwardForceN);
                double fLo = c.CanReverse ? -Length(c.MaxReverseForceN) : 0.0;
                double ux = c.UnitDirectionFlu.X;
                double tz = cols6[i][5];
                remSurge += Math.Max(0.0, Math.Max(ux * fHi, ux * fLo));
                remPosYaw += Math.Max(0.0, Math.Max(tz * fHi, tz * fLo));
                remNegYaw += Math.Min(0.0, Math.Min(tz * fHi, tz * fLo));
            }
            failures.Add(new SingleThrusterLossScenario(
                contributions[skip].ThrusterId,
                contributions[skip].Name,
                remSurge,
                remPosYaw,
                remNegYaw,
                ComputeMatrixRank(remCols, 6),
                remPosYaw > 1e-4 && remNegYaw < -1e-4));
        }

        if (maxPosYaw < 1e-4 || maxNegYaw > -1e-4)
        {
            AddFinding(findings, "ACTUATION_NO_BIDIRECTIONAL_YAW", DiagnosticSeverity.Warning, DiagnosticCategory.EngineeringCaution, null,
                $"+{Fmt(maxPosYaw)} / {Fmt(maxNegYaw)}", "N·m", "τ = (r − c) × F",
                "İki yönlü sapma (yaw) momenti yetkisi eksik; araç her iki yöne kontrollü dönemeyebilir.",
                "Bidirectional yaw torque authority is missing; the vehicle may not turn reliably in both directions.",
                "İticileri merkez hattının iki yanına (y = ±kol) yerleştirin veya ters itkiyi açın.",
                "Place thrusters symmetrically on port/starboard (±Y) or enable reversible thrust.");
        }

        if (surgeYawConflict)
        {
            AddFinding(findings, "ACTUATION_COUPLED_ENVELOPE", DiagnosticSeverity.Info, DiagnosticCategory.EngineeringCaution, null,
                $"Fx≤{Fmt(maxFwdSurge)} N, τz≤{Fmt(maxPosYaw)} N·m", "N / N·m", "Bounded Attainability",
                "Azami ileri itki ile azami sapma momenti aynı manevrada eşzamanlı ulaşılamaz (sınırlı itici zarfı).",
                "Peak forward surge and peak yaw torque are not simultaneously attainable in one maneuver (coupled actuator envelope).",
                "Manevra bütçesini ayırın; eksen maksimumlarını bağımsız üst sınırlar olarak okuyun.",
                "Treat per-axis maxima as separate bounds rather than a single simultaneous maneuver.");
        }

        if (maxOriginDiff > 0.05)
        {
            AddFinding(findings, "ACTUATION_RUNTIME_ORIGIN_TORQUE_GAP", DiagnosticSeverity.Warning, DiagnosticCategory.RuntimeUnsupported, null,
                Fmt(maxOriginDiff), "N·m", "ActuatorManager.Allocation.cs:129",
                $"Ağırlık merkezi gövde orijininden kayık olduğu için gerçek τ=(r−c)×F ile Runtime'ın orijin bazlı r×F hesabı arasında {Fmt(maxOriginDiff)} N·m fark oluşuyor.",
                $"CG offset causes a {Fmt(maxOriginDiff)} N·m difference between true τ=(r−c)×F and Runtime's body-origin r×F torque calculation.",
                "Ağırlık merkezini gövde orijinine yakın tutun veya Runtime ActuatorManager'da CG ofseti desteğini önerin.",
                "Keep CG near the body origin or track CG-referenced torque support as a Runtime enhancement.");
        }

        return new ActuationWrenchAnalysis(
            contributions.Count, rank6, rank3,
            maxFwdSurge, maxRevSurge, maxPortSway, maxStbdSway, maxUpHeave, maxDownHeave,
            maxPosYaw, maxNegYaw, maxPosPitch, maxNegPitch, maxPosRoll, maxNegRoll,
            new(netFx, netFy, netFz), new(netTx, netTy, netTz),
            !surgeYawConflict, maxOriginDiff, contributions, failures);
    }

    // ---- 4. Battery & Energy Endurance -----------------------------------------------------------------------
    public static EnergyBudgetAnalysis ComputeEnergyBudget(VehicleEngineeringProject project, double? measuredSilEnduranceHours, List<EngineeringFinding> findings)
    {
        var batteries = project.Components.Where(c => c.IsEnabled && c.Category == ComponentCategory.Battery && c.Battery != null).ToArray();
        double nominalWh = 0, reserveWh = 0;
        foreach (var b in batteries)
        {
            var spec = b.Battery!;
            if (!double.IsFinite(spec.NominalCapacityWh) || spec.NominalCapacityWh <= 0 ||
                !double.IsFinite(spec.ReserveFraction01) || spec.ReserveFraction01 < 0 || spec.ReserveFraction01 >= 1.0)
            {
                AddFinding(findings, "BATTERY_INVALID_SPEC", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, b.Id,
                    $"{Fmt(spec.NominalCapacityWh)} Wh / {Fmt(spec.ReserveFraction01 * 100)}%", "Wh / %", "Battery Spec",
                    $"'{b.Name}' batarya kapasitesi veya rezerv oranı geçersiz.", $"Battery '{b.Name}' has invalid capacity or reserve fraction.",
                    "Pozitif Wh kapasitesi ve %0–%99 arası rezerv oranı girin.", "Provide positive Wh capacity and reserve fraction in [0, 1).");
                continue;
            }
            nominalWh += spec.NominalCapacityWh;
            reserveWh += spec.NominalCapacityWh * spec.ReserveFraction01;
        }

        if (batteries.Length == 0)
        {
            AddFinding(findings, "BATTERY_MISSING", DiagnosticSeverity.Warning, DiagnosticCategory.MissingInformation, null, "0", "Wh", "Energy Budget",
                "Batarya bileşeni tanımlanmamış; teorik görev süresi hesaplanamıyor.",
                "No battery component is defined; theoretical endurance cannot be computed.",
                "Katalogdan bir batarya paketi ekleyin.", "Add a battery component from the catalog.");
        }

        // Reserve deducted ONCE from nominal capacity: Usable = Nominal - Reserve.
        double usableWh = Math.Max(0.0, nominalWh - reserveWh);
        double effReserve = nominalWh > 0 ? reserveWh / nominalWh : 0.0;

        double electronicsW = project.Components
            .Where(c => c.IsEnabled && c.Category != ComponentCategory.Thruster && c.NominalPowerWatts is { IsFinite: true, Value: > 0 })
            .Sum(c => c.NominalPowerWatts!.Value);

        var thrusters = project.Components.Where(c => c.IsEnabled && c.Category == ComponentCategory.Thruster && c.Thruster != null).ToArray();
        bool allCurvesKnown = true;
        double cruisePropW = 0, turnPropW = 0;

        foreach (var t in thrusters)
        {
            var spec = t.Thruster!;
            if (!spec.PowerCurveKnown || spec.FullThrustPowerWatts is not > 0 || !double.IsFinite(spec.FullThrustPowerWatts.Value))
            {
                allCurvesKnown = false;
                AddFinding(findings, "ENERGY_UNKNOWN_THRUSTER_POWER_CURVE", DiagnosticSeverity.Info, DiagnosticCategory.MissingInformation, t.Id,
                    Fmt(spec.MaxForwardThrustN), "N", "No arbitrary N→W conversion",
                    $"'{t.Name}' için güç eğrisi tanımlı değil; itki (N) keyfî olarak Watt'a çevrilmedi.",
                    $"Power curve for '{t.Name}' is unknown; thrust (N) was intentionally not converted arbitrarily to Watts.",
                    "Motor üretici verisi veya ölçümünden tam itki güç tüketimini (W) girin.",
                    "Enter measured or manufacturer full-thrust electrical power (W) for accurate propulsion endurance.");
                continue;
            }
            double eff = spec.PropulsionEfficiency01 is > 0.05 and <= 1.0 ? spec.PropulsionEfficiency01.Value : 1.0;
            double duty = spec.CruiseDutyCycle01 is >= 0 and <= 1.0 ? spec.CruiseDutyCycle01.Value : 0.35;
            double pFullElectrical = spec.FullThrustPowerWatts.Value / eff;
            cruisePropW += pFullElectrical * duty;
            turnPropW += pFullElectrical * Math.Min(1.0, duty * 1.35);
        }

        double? totalCruiseW = thrusters.Length == 0
            ? (electronicsW > 0 ? electronicsW : null)
            : (allCurvesKnown ? electronicsW + cruisePropW : null);

        double? theoHours = usableWh > 0 && totalCruiseW is > 0 ? usableWh / totalCruiseW.Value : null;

        var phases = new List<EnergyPhaseEstimate>
        {
            new("Idle / Hold (Electronics Only)", electronicsW, 0, electronicsW > 0 ? electronicsW : null,
                usableWh > 0 && electronicsW > 0 ? usableWh / electronicsW : null),
            new("Cruise (Theoretical Constant Load)", electronicsW, allCurvesKnown ? cruisePropW : null, totalCruiseW, theoHours),
            new("Maneuver / Turn (Theoretical)", electronicsW, allCurvesKnown ? turnPropW : null,
                allCurvesKnown ? electronicsW + turnPropW : null,
                usableWh > 0 && allCurvesKnown && electronicsW + turnPropW > 0 ? usableWh / (electronicsW + turnPropW) : null)
        };

        return new EnergyBudgetAnalysis(
            batteries.Length > 0, nominalWh, reserveWh, usableWh, effReserve,
            electronicsW, allCurvesKnown, allCurvesKnown ? cruisePropW : null, totalCruiseW,
            theoHours, measuredSilEnduranceHours, phases);
    }

    // ---- 5. Hydrostatics (Domain-Scoped & Explicit Prismatic Guard) ------------------------------------------
    public static HydrostaticsAnalysis ComputeHydrostatics(VehicleEngineeringProject project, MassInertiaAnalysis mass, List<EngineeringFinding> findings)
    {
        if (project.Family is VehicleFamily.GroundVehicle or VehicleFamily.AerialVehicle)
        {
            return new HydrostaticsAnalysis(
                HydrostaticsScopeStatus.OutOfScopeForFamily,
                $"Hidrostatik deplasman ve su çekimi hesabı '{project.Family}' araç ailesi için kapsam dışıdır.",
                $"Hydrostatic displacement and draft calculations are out of scope for '{project.Family}'.",
                null, null, null, null, false, null, null, null, null, "OutOfScopeForFamily");
        }

        var hull = project.Components.FirstOrDefault(c => c.IsEnabled && c.Category == ComponentCategory.Hull && c.Hull != null)?.Hull;
        if (hull is null || !double.IsFinite(hull.FluidDensityKgM3) || hull.FluidDensityKgM3 <= 0 || !mass.IsValid)
        {
            AddFinding(findings, "HYDRO_INSUFFICIENT_DATA", DiagnosticSeverity.Info, DiagnosticCategory.MissingInformation, null, "", "m³", "Hydrostatics",
                "Yeterli gövde geometrisi veya akışkan yoğunluğu olmadığından hidrostatik ve stabilite sonucu üretilmedi.",
                "Insufficient hull geometry or fluid density; hydrostatic draft and stability were not fabricated.",
                "Gövde bileşeninde akışkan yoğunluğu ve su hattı alanını tanımlayın.", "Define fluid density and waterplane geometry on the Hull component.");
            return new HydrostaticsAnalysis(
                HydrostaticsScopeStatus.InsufficientData,
                "Yeterli geometri/yoğunluk verisi yok; hidrostatik hesaplanmadı.",
                "Insufficient geometry or density data; hydrostatics not computed.",
                hull?.FluidDensityKgM3, null, hull?.MaxSubmergedVolumeM3, null, false, hull?.WaterplaneAreaM2, null, null, null, "InsufficientBuoyancyData");
        }

        double reqVol = mass.TotalMassKg / hull.FluidDensityKgM3;
        double? reserveBuoyancyKg = hull.MaxSubmergedVolumeM3 is > 0 ? hull.MaxSubmergedVolumeM3.Value * hull.FluidDensityKgM3 - mass.TotalMassKg : null;

        if (hull.MaxSubmergedVolumeM3 is > 0 && reqVol > hull.MaxSubmergedVolumeM3.Value)
        {
            AddFinding(findings, "HYDRO_SINKING_VOLUME_EXCEEDED", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, null,
                $"{Fmt(reqVol)} > {Fmt(hull.MaxSubmergedVolumeM3.Value)}", "m³", "V_req = M / ρ (external hull volume fixed)",
                $"Gereken deplasman ({Fmt(reqVol)} m³) sabit gövde hacmini ({Fmt(hull.MaxSubmergedVolumeM3.Value)} m³) aşıyor; araç batar.",
                $"Required displacement ({Fmt(reqVol)} m³) exceeds fixed hull volume ({Fmt(hull.MaxSubmergedVolumeM3.Value)} m³); vessel will sink.",
                "Toplam kütleyi azaltın veya fiziksel olarak daha büyük hacimli bir gövde seçin.",
                "Reduce total mass or select a physically larger hull volume.");
        }

        double? idealDraft = null, freeboard = null;
        string noteTr = "Yalnız deplasman hacmi hesaplandı; karmaşık gövde için prizmatik su çekimi genellenmedi.";
        string noteEn = "Displacement volume computed; prismatic draft not generalized to non-prismatic hull.";

        if (hull.IsPrismaticBoxApproximation && hull.WaterplaneAreaM2 is > 0 && double.IsFinite(hull.WaterplaneAreaM2.Value))
        {
            idealDraft = reqVol / hull.WaterplaneAreaM2.Value;
            freeboard = project.HeightM - idealDraft.Value;
            noteTr = "Prizmatik sabit su hattı alanı yaklaşımı (T = V / A_wp); karmaşık eğrisel gövdelere genellenmez.";
            noteEn = "Prismatic constant-waterplane approximation (T = V / A_wp); do not generalize to curved hulls.";

            if (freeboard < 0)
            {
                AddFinding(findings, "HYDRO_DRAFT_EXCEEDS_HEIGHT", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, null,
                    $"{Fmt(idealDraft.Value)} > {Fmt(project.HeightM)}", "m", "Prismatic Draft",
                    $"Yaklaşık su çekimi ({Fmt(idealDraft.Value)} m) gövde yüksekliğini ({Fmt(project.HeightM)} m) aşıyor.",
                    $"Ideal prismatic draft ({Fmt(idealDraft.Value)} m) exceeds hull height ({Fmt(project.HeightM)} m).",
                    "Kütleyi azaltın veya su hattı alanı/yüksekliği uygun bir gövde tasarlayın.",
                    "Reduce mass or redesign hull waterplane area / freeboard.");
            }
        }

        double? verticalArm = hull.CenterOfBuoyancyM is { } cb && cb.IsFinite() ? cb.Z - mass.CenterOfMassM.Z : null;
        string stability = verticalArm is null
            ? "InsufficientBuoyancyData"
            : "VerticalBuoyancyArmOnly_NoFullGM";

        return new HydrostaticsAnalysis(
            HydrostaticsScopeStatus.Computed, noteTr, noteEn,
            hull.FluidDensityKgM3, reqVol, hull.MaxSubmergedVolumeM3, reserveBuoyancyKg,
            hull.IsPrismaticBoxApproximation, hull.WaterplaneAreaM2, idealDraft, freeboard, verticalArm, stability);
    }

    // ---- 6. Sensors, Bus & Electrical Interface Checks -------------------------------------------------------
    public static SensorAndInterfaceAnalysis ComputeSensorsAndInterfaces(VehicleEngineeringProject project, List<EngineeringFinding> findings)
    {
        var enabled = project.Components.Where(c => c.IsEnabled).ToArray();
        var sensorRows = new List<SensorSummaryRow>();
        bool hasImu = false, hasGnss = false, hasDepth = false, hasBatteryMonitor = false;

        foreach (var comp in enabled.Where(c => c.Sensor != null))
        {
            var s = comp.Sensor!;
            if (comp.Category == ComponentCategory.Imu || s.RuntimeSensorKind.Equals("Imu", StringComparison.OrdinalIgnoreCase)) hasImu = true;
            if (comp.Category == ComponentCategory.Gnss || s.RuntimeSensorKind is "Gps" or "Gnss" or "RtkGps") hasGnss = true;
            if (s.RuntimeSensorKind is "DepthSensor" or "PressureSensor") hasDepth = true;
            if (s.RuntimeSensorKind.Equals("BatteryMonitor", StringComparison.OrdinalIgnoreCase)) hasBatteryMonitor = true;

            if (!double.IsFinite(s.UpdateRateHz) || s.UpdateRateHz <= 0)
            {
                AddFinding(findings, "SENSOR_INVALID_RATE", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, comp.Id,
                    Fmt(s.UpdateRateHz), "Hz", "Sensor Spec",
                    $"'{comp.Name}' sensör güncelleme hızı pozitif olmalı.", $"Sensor '{comp.Name}' update rate must be positive.",
                    "Pozitif bir Hz değeri girin (ör. IMU 100 Hz, GNSS 10 Hz).", "Provide a positive update rate in Hz.");
            }

            sensorRows.Add(new SensorSummaryRow(
                comp.Id, comp.Name, s.RuntimeSensorKind, comp.PositionM, comp.RotationDeg,
                s.FieldOfViewDeg, s.RangeM, s.UpdateRateHz, s.IsRequiredForAutonomy,
                string.IsNullOrWhiteSpace(comp.BusType) ? "Unspecified" : $"{comp.BusType}:{comp.BusAddress ?? "-"}",
                "Geometric occlusion % not computed (no ray-mesh occlusion query in P14A)."));
        }

        if (!hasImu)
        {
            AddFinding(findings, "SENSOR_MISSING_IMU", DiagnosticSeverity.Warning, DiagnosticCategory.MissingInformation, null, "0", "IMU", "Autonomy Navigation",
                "Araçta etkin IMU sensörü bulunmuyor.", "No enabled IMU sensor is present.",
                "Katalogdan bir IMU sensörü ekleyin.", "Add an IMU sensor from the catalog.");
        }
        if (project.Family == VehicleFamily.SurfaceVessel && !hasGnss)
        {
            AddFinding(findings, "SENSOR_MISSING_GNSS", DiagnosticSeverity.Warning, DiagnosticCategory.MissingInformation, null, "0", "GNSS", "Surface Navigation",
                "Su üstü aracı için etkin GNSS sensörü bulunmuyor.", "No enabled GNSS sensor is present for surface vessel navigation.",
                "Katalogdan bir GNSS alıcısı ekleyin.", "Add a GNSS receiver from the catalog.");
        }

        // Duplicate bus addresses (only when explicitly declared)
        int dupBus = 0;
        var seenBus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in enabled)
        {
            if (string.IsNullOrWhiteSpace(c.BusType) || string.IsNullOrWhiteSpace(c.BusAddress)) continue;
            string key = $"{c.BusType.Trim()}::{c.BusAddress.Trim()}";
            if (!seenBus.Add(key))
            {
                dupBus++;
                AddFinding(findings, "INTERFACE_DUPLICATE_BUS_ADDRESS", DiagnosticSeverity.Error, DiagnosticCategory.PhysicallyInvalid, c.Id,
                    key, "", "Bus Compatibility",
                    $"'{c.Name}' bileşeninin veri yolu adresi ('{key}') başka bir bileşenle çakışıyor.",
                    $"Component '{c.Name}' bus address '{key}' collides with another component.",
                    "Çakışan bileşene benzersiz bir bus adresi / port verin.", "Assign a unique bus address or port.");
            }
        }

        // Voltage mismatch check against main battery (only when battery and consumer voltage are both explicitly declared, ignoring regulated 5V/12V logic rails unless consumer exceeds battery max)
        int voltageMismatches = 0;
        var maxBattV = enabled.Where(c => c.Category == ComponentCategory.Battery && c.Battery != null).Select(c => c.Battery!.NominalVoltageV).DefaultIfEmpty(0).Max();
        if (maxBattV > 0)
        {
            foreach (var c in enabled.Where(c => c.Category == ComponentCategory.Thruster && c.SupplyVoltageV is > 0))
            {
                if (Math.Abs(c.SupplyVoltageV!.Value - maxBattV) > maxBattV * 0.35)
                {
                    voltageMismatches++;
                    AddFinding(findings, "POWER_VOLTAGE_MISMATCH", DiagnosticSeverity.Warning, DiagnosticCategory.EngineeringCaution, c.Id,
                        $"{Fmt(c.SupplyVoltageV.Value)}V vs {Fmt(maxBattV)}V", "V", "Power Compatibility",
                        $"'{c.Name}' besleme gerilimi ({Fmt(c.SupplyVoltageV.Value)} V) ana batarya gerilimiyle ({Fmt(maxBattV)} V) uyumsuz görünüyor.",
                        $"Component '{c.Name}' supply voltage ({Fmt(c.SupplyVoltageV.Value)} V) differs significantly from main battery ({Fmt(maxBattV)} V).",
                        "Uygun gerilimli batarya, regülatör veya itici seçin.", "Match thruster voltage to the battery pack or add a regulator.");
                }
            }
        }

        return new SensorAndInterfaceAnalysis(sensorRows, hasImu, hasGnss, hasDepth, hasBatteryMonitor, dupBus, voltageMismatches);
    }

    // ---- Matrix Rank & Helpers -------------------------------------------------------------------------------
    private static int ComputeMatrixRank(IReadOnlyList<double[]> columns, int rows)
    {
        if (columns.Count == 0 || rows == 0) return 0;
        int cols = columns.Count;
        var m = new double[rows, cols];
        double maxAbs = 0;
        for (int c = 0; c < cols; c++)
            for (int r = 0; r < rows; r++)
            {
                m[r, c] = columns[c][r];
                maxAbs = Math.Max(maxAbs, Math.Abs(m[r, c]));
            }
        if (maxAbs < 1e-12) return 0;
        double tol = 1e-6 * maxAbs;

        int rank = 0;
        for (int col = 0; col < cols && rank < rows; col++)
        {
            int pivot = rank;
            for (int r = rank + 1; r < rows; r++)
                if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            if (Math.Abs(m[pivot, col]) <= tol) continue;

            for (int c = col; c < cols; c++) (m[rank, c], m[pivot, c]) = (m[pivot, c], m[rank, c]);
            double div = m[rank, col];
            for (int r = rank + 1; r < rows; r++)
            {
                double f = m[r, col] / div;
                for (int c = col; c < cols; c++) m[r, c] -= f * m[rank, c];
            }
            rank++;
        }
        return rank;
    }

    private static bool CheckTriangle(Vector3SiV1 d)
    {
        if (!d.IsFinite() || d.X <= 0 || d.Y <= 0 || d.Z <= 0) return false;
        double[] s = [d.X, d.Y, d.Z];
        Array.Sort(s);
        return s[2] <= (s[0] + s[1]) * 1.0001;
    }

    private static void AddFinding(
        List<EngineeringFinding> list, string code, DiagnosticSeverity severity, DiagnosticCategory category,
        string? componentId, string valueText, string unit, string basis,
        string msgTr, string msgEn, string recTr, string recEn) =>
        list.Add(new EngineeringFinding(code, severity, category, componentId, valueText, unit, basis, msgTr, msgEn, recTr, recEn));

    private static string Fmt(double v) => double.IsFinite(v) ? v.ToString("0.####", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
}
