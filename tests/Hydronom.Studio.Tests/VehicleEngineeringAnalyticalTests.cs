using Hydronom.Contracts;
using Hydronom.Studio.Client.VehicleEngineering;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// Independent textbook analytical control tests (P14A Section 7), physical invariance checks,
/// and strict negative validation tests. Expected values are independent analytical constants,
/// never computed by calling production math helpers.
/// </summary>
public sealed class VehicleEngineeringAnalyticalTests
{
    private static EngineeringComponent MakePart(
        string id, ComponentCategory cat, double massKg, Vector3SiV1 pos,
        Vector3SiV1? size = null, Vector3SiV1? rotDeg = null,
        InertiaApproximationKind inertiaKind = InertiaApproximationKind.PointMass,
        TrackedScalar? power = null, ThrusterComponentSpec? thruster = null,
        BatteryComponentSpec? battery = null, HullHydroSpec? hull = null,
        string massUnit = "kg") =>
        new(id, id, cat, null, null, true, false,
            new TrackedScalar(massKg, massUnit, ValueProvenance.UserInput),
            size ?? new(0.1, 0.1, 0.1), new(0, 0, 0), pos, rotDeg ?? new(0, 0, 0),
            inertiaKind, NominalPowerWatts: power, Thruster: thruster, Battery: battery, Hull: hull);

    [Fact]
    public void Control01_MassAndCenterOfGravity_10kgHullPlus2kgAt060m_Gives12kgAnd010m_AndFlipsSignOnMirror()
    {
        var projPos = VehicleProjectWorkflow.CreateBlankProject("CG Test", VehicleFamily.SurfaceVessel, 1.5, 0.8, 0.4) with
        {
            Components =
            [
                MakePart("hull", ComponentCategory.Hull, 10.0, new(0, 0, 0), new(1.5, 0.8, 0.4), inertiaKind: InertiaApproximationKind.SolidBox),
                MakePart("payload", ComponentCategory.FixedPayload, 2.0, new(0.60, 0, 0))
            ]
        };

        var repPos = EngineeringMath.Analyze(projPos, "fp1");
        Assert.Equal(10.0, repPos.MassAndInertia.EmptyHullMassKg, 12);
        Assert.Equal(2.0, repPos.MassAndInertia.EquipmentMassKg, 12);
        Assert.Equal(12.0, repPos.MassAndInertia.TotalMassKg, 12);
        Assert.Equal(0.10, repPos.MassAndInertia.CenterOfMassM.X, 12);
        Assert.Equal(0.0, repPos.MassAndInertia.CenterOfMassM.Y, 12);
        Assert.Equal(0.0, repPos.MassAndInertia.CenterOfMassM.Z, 12);

        // Move 2 kg payload to opposite side x = -0.60 m -> CG x must flip cleanly to -0.10 m
        var projNeg = projPos with
        {
            Components =
            [
                projPos.Components[0],
                projPos.Components[1] with { PositionM = new(-0.60, 0, 0) }
            ]
        };
        var repNeg = EngineeringMath.Analyze(projNeg, "fp2");
        Assert.Equal(12.0, repNeg.MassAndInertia.TotalMassKg, 12);
        Assert.Equal(-0.10, repNeg.MassAndInertia.CenterOfMassM.X, 12);
    }

    [Fact]
    public void Control02_ThrusterWrench_FLU_RightHanded_Twin20NAt030mAnd045m_ExactForcesAndYawTorques()
    {
        // Right-handed FLU (+X Forward, +Y Port/Left, +Z Up):
        // tau = r x F => tau_z = r_x * F_y - r_y * F_x.
        // Port thruster at y = +0.30 pushing +20 N along +X gives tau_z = -0.30 * 20 = -6.0 N*m (turns right/starboard).
        // Starboard thruster at y = -0.30 pushing +20 N along +X gives tau_z = -(-0.30) * 20 = +6.0 N*m (turns left/port).
        var hull = MakePart("hull", ComponentCategory.Hull, 10.0, new(0, 0, 0), new(1.2, 1.0, 0.3), inertiaKind: InertiaApproximationKind.SolidBox);
        var tPort30 = MakePart("t_port", ComponentCategory.Thruster, 0.5, new(-0.4, 0.30, 0),
            thruster: new ThrusterComponentSpec(new(1, 0, 0), 20.0, 0.0, false, "ch0", false));
        var tStbd30 = MakePart("t_stbd", ComponentCategory.Thruster, 0.5, new(-0.4, -0.30, 0),
            thruster: new ThrusterComponentSpec(new(1, 0, 0), 20.0, 0.0, false, "ch1", false));

        var twin = VehicleProjectWorkflow.CreateBlankProject("Twin 30cm") with { Components = [hull, tPort30, tStbd30] };
        var repTwin = EngineeringMath.Analyze(twin, "fp_twin");
        Assert.Equal(40.0, repTwin.Actuation.MaxForwardSurgeN, 12);
        Assert.Equal(40.0, repTwin.Actuation.AllForwardNetForceN.X, 12);
        Assert.Equal(0.0, repTwin.Actuation.AllForwardNetTorqueAtComNm.Z, 12);
        Assert.Equal(6.0, repTwin.Actuation.MaxPositiveYawNm, 12);
        Assert.Equal(-6.0, repTwin.Actuation.MaxNegativeYawNm, 12);
        Assert.False(repTwin.Actuation.SimultaneousMaxSurgeAndMaxYawAttainable);

        // Single thruster active at y = +0.30 m (CG still at y = 0 because thruster mass is 0 for pure lever check)
        var singlePort30 = VehicleProjectWorkflow.CreateBlankProject("Single Port 30") with
        {
            Components = [hull, tPort30 with { MassKg = new(0, "kg", ValueProvenance.UserInput) }]
        };
        var repSingle30 = EngineeringMath.Analyze(singlePort30, "fp_s30");
        Assert.Equal(20.0, repSingle30.Actuation.AllForwardNetForceN.X, 12);
        Assert.Equal(-6.0, repSingle30.Actuation.AllForwardNetTorqueAtComNm.Z, 12);
        Assert.Equal(6.0, Math.Abs(repSingle30.Actuation.AllForwardNetTorqueAtComNm.Z), 12);

        // Widen lever arm to y = -0.45 m -> exact +9.0 N*m
        var singleStbd45 = VehicleProjectWorkflow.CreateBlankProject("Single Stbd 45") with
        {
            Components = [hull, tStbd30 with { MassKg = new(0, "kg", ValueProvenance.UserInput), PositionM = new(-0.4, -0.45, 0) }]
        };
        var repSingle45 = EngineeringMath.Analyze(singleStbd45, "fp_s45");
        Assert.Equal(9.0, repSingle45.Actuation.AllForwardNetTorqueAtComNm.Z, 12);
    }

    [Fact]
    public void Control03_BatteryEndurance_240Wh_20PctReserve_96WConstantLoad_GivesExact2Hours_NeverDoubleDeductsReserve()
    {
        var proj = VehicleProjectWorkflow.CreateBlankProject("Battery Test") with
        {
            Components =
            [
                MakePart("hull", ComponentCategory.Hull, 8.0, new(0, 0, 0), new(1.2, 0.6, 0.3), inertiaKind: InertiaApproximationKind.SolidBox),
                MakePart("batt", ComponentCategory.Battery, 2.0, new(0, 0, 0), battery: new BatteryComponentSpec(240.0, 0.20, 14.8, 500.0)),
                MakePart("load_elec", ComponentCategory.Compute, 0.5, new(0, 0, 0), power: new TrackedScalar(96.0, "W", ValueProvenance.Measured))
            ]
        };

        var rep = EngineeringMath.Analyze(proj, "fp_batt");
        Assert.Equal(240.0, rep.Energy.NominalCapacityWh, 12);
        Assert.Equal(48.0, rep.Energy.ReserveCapacityWh, 12);
        Assert.Equal(192.0, rep.Energy.UsableCapacityWh, 12);
        Assert.Equal(96.0, rep.Energy.ElectronicsLoadW, 12);
        Assert.Equal(2.0, rep.Energy.TheoreticalConstantLoadEnduranceHours!.Value, 12);
        Assert.Null(rep.Energy.MeasuredSilEnduranceHours);
    }

    [Fact]
    public void Control03b_UnknownThrusterPowerCurve_DoesNotArbitrarilyConvertNewtonsToWatts()
    {
        var proj = VehicleProjectWorkflow.CreateBlankProject("Unknown Power Curve") with
        {
            Components =
            [
                MakePart("hull", ComponentCategory.Hull, 8.0, new(0, 0, 0), new(1.2, 0.6, 0.3), inertiaKind: InertiaApproximationKind.SolidBox),
                MakePart("batt", ComponentCategory.Battery, 2.0, new(0, 0, 0), battery: new BatteryComponentSpec(240.0, 0.20, 14.8, 500.0)),
                MakePart("t1", ComponentCategory.Thruster, 0.5, new(-0.5, 0.25, 0),
                    thruster: new ThrusterComponentSpec(new(1, 0, 0), 30.0, 15.0, true, "pwm_0", PowerCurveKnown: false))
            ]
        };
        var rep = EngineeringMath.Analyze(proj, "fp_unk");
        Assert.False(rep.Energy.AllThrusterPowerCurvesKnown);
        Assert.Null(rep.Energy.CruisePropulsionPowerW);
        Assert.Null(rep.Energy.TheoreticalConstantLoadEnduranceHours);
        Assert.Contains(rep.Findings, f => f.Code == "ENERGY_UNKNOWN_THRUSTER_POWER_CURVE");
    }

    [Fact]
    public void Control04_Hydrostatics_100kg_1000kgM3_2m2PrismaticBox_GivesExact010m3And005mDraft_AndOutOfScopeForGroundAndAir()
    {
        var proj = VehicleProjectWorkflow.CreateBlankProject("Prismatic Box", VehicleFamily.SurfaceVessel, 2.0, 1.0, 0.4) with
        {
            Components =
            [
                MakePart("hull", ComponentCategory.Hull, 100.0, new(0, 0, 0), new(2.0, 1.0, 0.4),
                    inertiaKind: InertiaApproximationKind.SolidBox,
                    hull: new HullHydroSpec(1000.0, 2.0, 0.80, null, IsPrismaticBoxApproximation: true, null, null, null, null, null))
            ]
        };

        var rep = EngineeringMath.Analyze(proj, "fp_hydro");
        Assert.Equal(HydrostaticsScopeStatus.Computed, rep.Hydrostatics.ScopeStatus);
        Assert.Equal(0.10, rep.Hydrostatics.RequiredDisplacedVolumeM3!.Value, 12);
        Assert.Equal(0.05, rep.Hydrostatics.IdealPrismaticDraftM!.Value, 12);
        Assert.Equal(0.35, rep.Hydrostatics.EstimatedFreeboardM!.Value, 12);
        Assert.Equal("InsufficientBuoyancyData", rep.Hydrostatics.StabilityStatus);

        // Mass increase must NEVER automatically grow MaxSubmergedVolumeM3 -> exceeding 0.80 m³ (800 kg) must flag sinking!
        var overloaded = proj with
        {
            Components = [proj.Components[0] with { MassKg = new(850.0, "kg", ValueProvenance.UserInput) }]
        };
        var repOver = EngineeringMath.Analyze(overloaded, "fp_over");
        Assert.Equal(0.80, repOver.Hydrostatics.MaxSubmergedVolumeM3!.Value, 12);
        Assert.Contains(repOver.Findings, f => f.Code == "HYDRO_SINKING_VOLUME_EXCEEDED" && f.Severity == DiagnosticSeverity.Error);

        // Ground & Aerial families must explicitly report OutOfScopeForFamily
        var ugv = VehicleProjectWorkflow.CreateBlankProject("UGV", VehicleFamily.GroundVehicle, 0.8, 0.6, 0.3);
        Assert.Equal(HydrostaticsScopeStatus.OutOfScopeForFamily, EngineeringMath.Analyze(ugv, "ugv").Hydrostatics.ScopeStatus);
        var uav = VehicleProjectWorkflow.CreateBlankProject("UAV", VehicleFamily.AerialVehicle, 0.8, 0.8, 0.3);
        Assert.Equal(HydrostaticsScopeStatus.OutOfScopeForFamily, EngineeringMath.Analyze(uav, "uav").Hydrostatics.ScopeStatus);
    }

    [Fact]
    public void Control05_Invariance_RotatedAsymmetricBox_Symmetry_ReferenceTranslation_ReversedThruster_AndZeroLeverArm()
    {
        // 1. Asymmetric box (m=12 kg, lx=1.2, ly=0.6, lz=0.3):
        // Unrotated: Ixx = 12*(0.36+0.09)/12 = 0.45, Iyy = 12*(1.44+0.09)/12 = 1.53, Izz = 12*(1.44+0.36)/12 = 1.80.
        var box0 = MakePart("box", ComponentCategory.Hull, 12.0, new(0, 0, 0), new(1.2, 0.6, 0.3), new(0, 0, 0), InertiaApproximationKind.SolidBox);
        var rep0 = EngineeringMath.Analyze(VehicleProjectWorkflow.CreateBlankProject("B0") with { Components = [box0] }, "b0");
        Assert.Equal(0.45, rep0.MassAndInertia.FullInertiaAtComKgM2.M00, 12);
        Assert.Equal(1.53, rep0.MassAndInertia.FullInertiaAtComKgM2.M11, 12);
        Assert.Equal(1.80, rep0.MassAndInertia.FullInertiaAtComKgM2.M22, 12);

        // Rotate 90 deg about Z -> Ixx and Iyy MUST swap cleanly!
        var box90 = box0 with { RotationDeg = new(0, 0, 90) };
        var rep90 = EngineeringMath.Analyze(VehicleProjectWorkflow.CreateBlankProject("B90") with { Components = [box90] }, "b90");
        Assert.Equal(1.53, rep90.MassAndInertia.FullInertiaAtComKgM2.M00, 10);
        Assert.Equal(0.45, rep90.MassAndInertia.FullInertiaAtComKgM2.M11, 10);
        Assert.Equal(1.80, rep90.MassAndInertia.FullInertiaAtComKgM2.M22, 10);

        // Rotate 45 deg about Z -> non-zero off-diagonal Ixy = (Ixx - Iyy)*sin(45)*cos(45) = (0.45 - 1.53)/2 = -0.54
        var box45 = box0 with { RotationDeg = new(0, 0, 45) };
        var rep45 = EngineeringMath.Analyze(VehicleProjectWorkflow.CreateBlankProject("B45") with { Components = [box45] }, "b45");
        Assert.Equal(-0.54, rep45.MassAndInertia.FullInertiaAtComKgM2.M01, 10);
        Assert.Contains(rep45.Findings, f => f.Code == "INERTIA_RUNTIME_DIAGONAL_LOSS");

        // 2. Symmetric placement + Reference translation invariance
        var pA = MakePart("pA", ComponentCategory.FixedPayload, 3.0, new(0.4, 0.25, -0.1), new(0.2, 0.2, 0.2), inertiaKind: InertiaApproximationKind.SolidBox);
        var pB = MakePart("pB", ComponentCategory.FixedPayload, 3.0, new(0.4, -0.25, -0.1), new(0.2, 0.2, 0.2), inertiaKind: InertiaApproximationKind.SolidBox);
        var sym = VehicleProjectWorkflow.CreateBlankProject("Sym") with { Components = [box0, pA, pB] };
        var repSym = EngineeringMath.Analyze(sym, "sym");
        Assert.Equal(0.0, repSym.MassAndInertia.CenterOfMassM.Y, 12);
        Assert.Equal(0.0, repSym.MassAndInertia.FullInertiaAtComKgM2.M01, 12);

        // Shift ALL components by (+3.5, -1.2, +0.8) -> CG shifts by exact vector, full 3x3 inertia tensor invariant!
        var shift = new Vector3SiV1(3.5, -1.2, 0.8);
        var shifted = sym with { Components = sym.Components.Select(c => c with { PositionM = EngineeringMath.Add(c.PositionM, shift) }).ToArray() };
        var repShift = EngineeringMath.Analyze(shifted, "shift");
        Assert.Equal(repSym.MassAndInertia.CenterOfMassM.X + 3.5, repShift.MassAndInertia.CenterOfMassM.X, 12);
        Assert.Equal(repSym.MassAndInertia.CenterOfMassM.Y - 1.2, repShift.MassAndInertia.CenterOfMassM.Y, 12);
        Assert.Equal(repSym.MassAndInertia.CenterOfMassM.Z + 0.8, repShift.MassAndInertia.CenterOfMassM.Z, 12);
        Assert.Equal(repSym.MassAndInertia.FullInertiaAtComKgM2.M00, repShift.MassAndInertia.FullInertiaAtComKgM2.M00, 10);
        Assert.Equal(repSym.MassAndInertia.FullInertiaAtComKgM2.M11, repShift.MassAndInertia.FullInertiaAtComKgM2.M11, 10);
        Assert.Equal(repSym.MassAndInertia.FullInertiaAtComKgM2.M22, repShift.MassAndInertia.FullInertiaAtComKgM2.M22, 10);
        Assert.Equal(repSym.MassAndInertia.FullInertiaAtComKgM2.M02, repShift.MassAndInertia.FullInertiaAtComKgM2.M02, 10);

        // 3. Reversed thruster flips torque sign; zero lever arm produces exact 0 torque
        var revT = MakePart("t_rev", ComponentCategory.Thruster, 0.0, new(-0.4, 0.30, 0),
            thruster: new ThrusterComponentSpec(new(-1, 0, 0), 20.0, 0.0, false, "ch0", false));
        var repRev = EngineeringMath.Analyze(VehicleProjectWorkflow.CreateBlankProject("Rev") with { Components = [box0, revT] }, "rev");
        Assert.Equal(-20.0, repRev.Actuation.AllForwardNetForceN.X, 12);
        Assert.Equal(6.0, repRev.Actuation.AllForwardNetTorqueAtComNm.Z, 12);

        var zeroArm = revT with { PositionM = new(0, 0, 0) };
        var repZero = EngineeringMath.Analyze(VehicleProjectWorkflow.CreateBlankProject("ZeroArm") with { Components = [box0, zeroArm] }, "za");
        Assert.Equal(0.0, repZero.Actuation.AllForwardNetTorqueAtComNm.X, 12);
        Assert.Equal(0.0, repZero.Actuation.AllForwardNetTorqueAtComNm.Y, 12);
        Assert.Equal(0.0, repZero.Actuation.AllForwardNetTorqueAtComNm.Z, 12);
    }

    [Fact]
    public void Control06_NegativeInputs_NaN_Infinity_NegativeMass_ZeroDirection_DuplicateId_AndBadUnit_AreRejected()
    {
        var bad = VehicleProjectWorkflow.CreateBlankProject("Invalid", VehicleFamily.SurfaceVessel, double.NaN, -1.0, double.PositiveInfinity) with
        {
            AxisConvention = "FRD",
            Components =
            [
                MakePart("dup", ComponentCategory.Hull, -5.0, new(double.NaN, 0, 0), massUnit: "lb"),
                MakePart("dup", ComponentCategory.Thruster, double.PositiveInfinity, new(0, 0, 0),
                    thruster: new ThrusterComponentSpec(new(0, 0, 0), -10.0, -2.0, true, "pwm_0", false)),
                MakePart("bad_batt", ComponentCategory.Battery, 1.0, new(0, 0, 0),
                    battery: new BatteryComponentSpec(-100.0, 1.2, 14.8, 100.0))
            ]
        };

        var rep = EngineeringMath.Analyze(bad, "bad");
        Assert.True(rep.HasBlockingErrors);
        Assert.Contains(rep.Findings, f => f.Code == "BODY_INVALID_DIMENSIONS");
        Assert.Contains(rep.Findings, f => f.Code == "FRAME_UNSUPPORTED_CONVENTION");
        Assert.Contains(rep.Findings, f => f.Code == "COMPONENT_DUPLICATE_ID");
        Assert.Contains(rep.Findings, f => f.Code == "COMPONENT_INVALID_MASS");
        Assert.Contains(rep.Findings, f => f.Code == "COMPONENT_INVALID_MASS_UNIT");
        Assert.Contains(rep.Findings, f => f.Code == "COMPONENT_INVALID_GEOMETRY");
        Assert.Contains(rep.Findings, f => f.Code == "THRUSTER_ZERO_DIRECTION");
        Assert.Contains(rep.Findings, f => f.Code == "BATTERY_INVALID_SPEC");
    }
}
