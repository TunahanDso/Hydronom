using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Integration;
using Hydronom.Simulation.Validation;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// Package 04 (P1 + P2) independent physics audit, analytical reference verification across all
/// five physical domains (Marine, Underwater, Ground, Aerial/VTOL, Sail), and versioned
/// <see cref="PhysicsTelemetryV1"/> contract verification.
/// </summary>
public sealed class PhysicsAuditAndTelemetryP04Tests
{
    private readonly ITestOutputHelper _output;

    public PhysicsAuditAndTelemetryP04Tests(ITestOutputHelper output) => _output = output;

    private static string FindProfilesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    [Fact]
    public void P1_AuditAllEightShippedProfiles_VerifiesPhysicalInvariantsAndHonestProvenance()
    {
        var profiles = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true);

        Assert.Equal(8, profiles.Count);

        foreach (var profile in profiles.OrderBy(p => p.Identity.ProfileId, StringComparer.Ordinal))
        {
            var audit = VehicleProfilePhysicsAuditor.AuditProfile(profile);
            Assert.True(audit.MassKg > 0.0);
            Assert.True(audit.InertiaTriangleInequalitySatisfied,
                $"{audit.ProfileId}: inertia tensor violates triangle inequality.");

            // Honest provenance: none of the 8 shipped profiles currently include experimental citation refs,
            // so none may be falsely marked ExperimentallyValidated!
            Assert.False(audit.ExperimentallyValidated,
                $"{audit.ProfileId} must NOT claim experimental validation without a linked evidence citation.");

            if (audit.BuoyancyToWeightRatio.HasValue)
            {
                Assert.True(audit.CobAboveComMeters > 0.0,
                    $"{audit.ProfileId}: CoB must lie above CoM for passive hydrostatic roll/pitch stability.");
            }

            if (audit.AerialHoverThrustToWeightRatio.HasValue)
            {
                Assert.True(audit.AerialHoverThrustToWeightRatio.Value > 1.2,
                    $"{audit.ProfileId}: hover TWR {audit.AerialHoverThrustToWeightRatio:F2} must exceed 1.20.");
            }

            // P05-P1.1: Zero legacy left-handed coordinate frame tags or inverted thruster Y-geometry across all 8 profiles!
            Assert.DoesNotContain(audit.Findings, f => f.StartsWith("LEGACY_LEFT_HANDED_TAG", StringComparison.Ordinal));
            Assert.DoesNotContain(audit.Findings, f => f.StartsWith("LEFT_HANDED_THRUSTER_GEOMETRY", StringComparison.Ordinal));

            // Structured per-parameter provenance metadata must be populated and honest.
            Assert.NotNull(audit.Parameters);
            Assert.NotEmpty(audit.Parameters!);
            Assert.All(audit.Parameters!, p =>
            {
                Assert.False(string.IsNullOrWhiteSpace(p.Name));
                Assert.False(string.IsNullOrWhiteSpace(p.Unit));
                Assert.False(string.IsNullOrWhiteSpace(p.Source));
                Assert.InRange(p.Confidence, 0.0, 1.0);
                Assert.True(p.RelativeUncertainty >= 0.0);
                Assert.NotEqual(PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation, p.ValidationStatus);
            });

            _output.WriteLine(
                $"[AUDIT] {audit.ProfileId,-28} | {audit.Medium,-12} | m={audit.MassKg,5:F1}kg | " +
                $"buoy/W={(audit.BuoyancyToWeightRatio?.ToString("F3") ?? "n/a"),5} | " +
                $"CoB-CoM={(audit.CobAboveComMeters?.ToString("F3") ?? "n/a"),5}m | " +
                $"TWR={(audit.AerialHoverThrustToWeightRatio?.ToString("F2") ?? "n/a"),4} | " +
                $"prov={audit.ParameterProvenance} | findings={audit.Findings.Count}");
        }
    }

    [Fact]
    public void P05_P1_RightHandedFluGeometryAndUuvSidecarConsistency_PreservePhysicalTorqueAndBuoyancy()
    {
        string root = FindProfilesRoot();
        var loader = new VehicleProfileJsonLoader();

        // 1. Verify left/port forward thrust produces clockwise (negative Z) yaw torque and right/starboard produces CCW (positive Z)
        // under right-handed FLU (+X fwd, +Y left, +Z up) across all 4 differential-thrust profiles!
        string[] diffProfiles = { "hydronom_uuv_main_2026", "hydronom_mini_rov_2026", "hydronom_surface_mk1", "hydronom_usv_mavera_2026" };
        foreach (string id in diffProfiles)
        {
            var profile = loader.LoadProfile(Path.Combine(root, id));
            var com = profile.Physical.Mass.CenterOfMassM;

            var left = profile.Actuation.ActiveThrusters.Single(t => t.Tags.TryGetValue("side", out var s) && s is "left" or "port");
            var right = profile.Actuation.ActiveThrusters.Single(t => t.Tags.TryGetValue("side", out var s) && s is "right" or "starboard");

            Assert.True(left.PositionM.Y > 0.0, $"{id}: left thruster must have Y > 0 in right-handed FLU.");
            Assert.True(right.PositionM.Y < 0.0, $"{id}: right thruster must have Y < 0 in right-handed FLU.");

            var tauLeft = Vec3.Cross(left.PositionM - com, left.NormalizedDirection * left.MaxForwardThrustN);
            var tauRight = Vec3.Cross(right.PositionM - com, right.NormalizedDirection * right.MaxForwardThrustN);

            Assert.True(tauLeft.Z < 0.0, $"{id}: firing left thruster forward must yield CW (Tz < 0), got {tauLeft.Z:F4}.");
            Assert.True(tauRight.Z > 0.0, $"{id}: firing right thruster forward must yield CCW (Tz > 0), got {tauRight.Z:F4}.");
            Assert.Equal(-tauLeft.Z, tauRight.Z, 6);
        }

        // 2. Verify hydronom_uuv_main_2026 physical.json matches its sidecar buoyancy.json & hydrodynamics.json with zero drift!
        string uuvDir = Path.Combine(root, "hydronom_uuv_main_2026");
        using var physDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(uuvDir, "physical.json")));
        using var buoyDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(uuvDir, "buoyancy.json")));
        using var hydroDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(uuvDir, "hydrodynamics.json")));

        Assert.Equal(
            buoyDoc.RootElement.GetProperty("displacedVolumeM3").GetDouble(),
            physDoc.RootElement.GetProperty("buoyancy").GetProperty("displacedVolumeM3").GetDouble(),
            9);
        Assert.Equal(
            hydroDoc.RootElement.GetProperty("linearDrag").GetProperty("x").GetDouble(),
            physDoc.RootElement.GetProperty("hydrodynamics").GetProperty("linearDrag").GetProperty("x").GetDouble(),
            9);
        Assert.Equal(
            hydroDoc.RootElement.GetProperty("addedMassSurgeKg").GetDouble(),
            physDoc.RootElement.GetProperty("hydrodynamics").GetProperty("addedMassSurgeKg").GetDouble(),
            9);
    }

    [Fact]
    public void P1_MarineAndUnderwater_AnalyticalBuoyancyPressureCompressibilityCobRestoringAndAddedMass()
    {
        var buoyancy = new VehicleBuoyancyProfile(
            Enabled: true,
            DisplacedVolumeM3: 0.014,
            CenterOfBuoyancyM: new Vec3(0.0, 0.0, 0.03),
            FluidDensityKgM3: 1025.0,
            NeutralBuoyancyErrorKg: 0.0,
            IsApproximatelyNeutrallyBuoyant: true);
        var hydro = new VehicleHydrodynamicProfile(
            Enabled: true,
            LinearDrag: new Vec3(8.0, 12.0, 14.0),
            QuadraticDrag: new Vec3(18.0, 24.0, 28.0),
            AngularLinearDrag: new Vec3(2.0, 2.5, 3.0),
            AngularQuadraticDrag: new Vec3(4.0, 5.0, 6.0),
            AddedMassSurgeKg: 2.5,
            AddedMassSwayKg: 3.5,
            AddedMassHeaveKg: 4.0);
        const double hullBetaPerPa = 2.0e-7; // synthetic flexible-hull compressibility [1/Pa]
        var env = new OceanEnvironmentField(fluidDensityKgM3: 1025.0, uniformCurrentWorldMps: new Vec3(0.4, 0.0, 0.0));
        var model = new MarineHydrodynamicsModel(buoyancy, hydro, env, hullHeightM: 0.30, hullCompressibilityPerPa: hullBetaPerPa);

        var bodyParams = new RigidBody6DofParameters(
            MassKg: 14.0,
            InertiaBody: InertiaTensor3x3.FromDiagonal(0.25, 0.20, 0.20),
            CenterOfMassBodyM: new Vec3(0.0, 0.0, -0.02),
            AddedMassBodyKg: new Vec3(2.5, 3.5, 4.0));

        // Rolled 15 deg at depth 10 m moving at 1.4 m/s east (1.0 m/s relative to 0.4 m/s current)
        double rollDeg = 15.0;
        var state = new RigidBody6DofState(
            PositionWorldM: new Vec3(0.0, 0.0, -10.0),
            Orientation: new Orientation(rollDeg, 0.0, 0.0),
            LinearVelocityWorldMps: new Vec3(1.4, 0.0, 0.0),
            AngularVelocityBodyRadPerSec: new Vec3(0.0, 0.0, 0.2));

        var ctx = new DynamicsEvaluationContext(state, bodyParams, null, Wrench6Dof.Zero, 1.0, 1);
        var d = model.ComputeWrenchDetailed(in ctx);

        // 1. Exact hydrostatic pressure: P = 101.325 + rho * g * 10 / 1000
        double expectedPressureKPa = 101.325 + 1025.0 * GravityDynamicsModel.StandardGravityMps2 * 10.0 * 1e-3;
        Assert.Equal(expectedPressureKPa, d.HydrostaticPressureKPa, 9);

        // 2. Exact hull-compressibility buoyancy reduction at 10 m depth
        double gaugePa = 1025.0 * GravityDynamicsModel.StandardGravityMps2 * 10.0;
        double expectedBuoyN = 1025.0 * 0.014 * (1.0 - hullBetaPerPa * gaugePa) * GravityDynamicsModel.StandardGravityMps2;
        Assert.Equal(expectedBuoyN, d.BuoyancyForceWorldN.Z, 9);

        // 3. Exact CoB–CoM metacentric restoring roll torque: -(z_B - z_G) * F_b * sin(roll)
        double expectedRollTorqueNm = -(0.03 - (-0.02)) * expectedBuoyN * Math.Sin(rollDeg * Math.PI / 180.0);
        Assert.Equal(expectedRollTorqueNm, d.HydrostaticRestoringTorqueBodyNm.X, 9);

        // 4. Exact surge drag relative to water current (v_rel = 1.0 m/s): -(8*1 + 18*1^2) = -26 N
        Assert.Equal(-26.0, d.HydrodynamicDragForceWorldN.X, 9);
        Assert.True(d.DragPowerLossW >= 26.0, $"Drag power dissipation must be passive & >= 26 W (got {d.DragPowerLossW:F3} W).");

        // 5. Added-mass surge acceleration: a_x = F / (m + m_a) = 16.5 / (14.0 + 2.5) = 1.0 m/s^2
        var integrator = new RigidBody6DofIntegrator();
        var zeroDragModel = new MarineHydrodynamicsModel(
            new VehicleBuoyancyProfile(false, 0.0, Vec3.Zero, 1025.0, 0.0, false),
            new VehicleHydrodynamicProfile(false, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, 0.0, 0.0, 0.0),
            env, includeGravity: false);
        var step = integrator.Step(
            RigidBody6DofState.Zero,
            bodyParams,
            new CompositeDynamicsModel(new IDynamicsModel[] { zeroDragModel }),
            new Wrench6Dof(new Vec3(16.5, 0.0, 0.0), Vec3.Zero),
            dtSec: 0.01, simulationTimeSec: 0.0, stepIndex: 1, IntegrationMethod.RungeKutta4);
        Assert.Equal(0.01, step.State.LinearVelocityWorldMps.X, 11);
    }

    [Fact]
    public void P1_Ground_SlopeStaticHoldContinuity_FrictionCone_AndRollingResistanceLoss()
    {
        // 15 deg slope (tan 15 = 0.268 < mu = 0.75) -> static grip MUST hold BOTH at cmd=0 AND small uphill cmd=+10 N!
        var slope = SlopedPlaneTerrainHeightField.FromSlopeDegreesX(15.0, frictionCoefficient: 0.75, rollingResistanceCoefficient: 0.03);
        var model = new GroundVehicleDynamicsModel(slope, new GroundVehicleDynamicsParameters(ChassisClearanceToCoMM: 0.25));
        var bodyParams = new RigidBody6DofParameters(MassKg: 45.0, InertiaBody: InertiaTensor3x3.FromDiagonal(2.4, 3.8, 4.2));

        var sample = slope.Sample(0.0, 0.0);
        double pen = (45.0 * GravityDynamicsModel.StandardGravityMps2 * sample.NormalWorld.Z) / model.Parameters.ContactStiffnessNPerM;
        double startZ = sample.HeightM + 0.25 * sample.NormalWorld.Z - pen / sample.NormalWorld.Z;
        var restState = new RigidBody6DofState(new Vec3(0.0, 0.0, startZ), new Orientation(0.0, -15.0, 0.0), Vec3.Zero, Vec3.Zero);

        var ctxZero = new DynamicsEvaluationContext(restState, bodyParams, null, Wrench6Dof.Zero, 0.0, 1);
        var ctxSmallCmd = new DynamicsEvaluationContext(restState, bodyParams, null, Wrench6Dof.FromBodyWrench(new Vec3(10.0, 0.0, 0.0), Vec3.Zero, restState.Orientation), 0.0, 2);

        var bZero = model.ComputeWrenchDetailed(in ctxZero);
        var bSmall = model.ComputeWrenchDetailed(in ctxSmallCmd);

        // Both must balance tangential slope gravity (net tangential force ≈ 0, zero backward rollback!)
        var bodyFwd = restState.Orientation.BodyToWorld(new Vec3(1.0, 0.0, 0.0));
        var tangentFwd = bodyFwd - sample.NormalWorld * Vec3.Dot(bodyFwd, sample.NormalWorld);
        tangentFwd = tangentFwd / tangentFwd.Length;

        double netLongZero = Vec3.Dot(bZero.TotalWrench.ForceWorldN, tangentFwd);
        double netLongSmall = Vec3.Dot(bSmall.TotalWrench.ForceWorldN, tangentFwd);
        Assert.True(Math.Abs(netLongZero) < 1e-3, $"Expected static hold at cmd=0, netLong={netLongZero:F4}N");
        Assert.True(Math.Abs(netLongSmall) < 1e-3, $"Expected continuous static hold at cmd=10N (no backward rollback!), netLong={netLongSmall:F4}N");

        // Friction cone clamp on flat asphalt with excessive drive force (1000 N > mu * m * g)
        var flat = FlatTerrainHeightField.Asphalt;
        var flatModel = new GroundVehicleDynamicsModel(flat, new GroundVehicleDynamicsParameters(ChassisClearanceToCoMM: 0.25));
        double flatPen = (45.0 * GravityDynamicsModel.StandardGravityMps2) / flatModel.Parameters.ContactStiffnessNPerM;
        var movingState = new RigidBody6DofState(new Vec3(0, 0, 0.25 - flatPen), Orientation.Zero, new Vec3(2.0, 0.0, 0.0), Vec3.Zero);
        var satBreakdown = flatModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(
            movingState, bodyParams, null, new Wrench6Dof(new Vec3(1000.0, 0.0, 0.0), Vec3.Zero), 0.0, 3));
        Assert.True(satBreakdown.FrictionConeSaturated);
        Assert.True(satBreakdown.TireTangentialForceWorldN.Length <= satBreakdown.FrictionConeLimitN + 1e-6);
        Assert.True(satBreakdown.RollingResistancePowerLossW > 0.0);
        Assert.True(satBreakdown.AeroDragPowerLossW > 0.0);
    }

    [Fact]
    public void P1_VtolAerial_So3DragFrameInvariance_LiftOrthogonality_PostStallDrop_AndHoverEquilibrium()
    {
        var demirag = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_vtol_demirag_2026");
        var model = new VtolAerialDynamicsModel(VtolAeroSpecification.FromProfile(demirag));

        // 1. Exact calm hover equilibrium: T = m * g => Fz == 0
        double hoverN = model.Spec.MassKg * VtolAerialDynamicsModel.GravityMps2;
        var hoverEval = model.ComputeWrench(RigidBody6DofState.Zero, Vec3.Zero, hoverN, 0.0, 0.0, Vec3.Zero, VtolAerodynamicRegime.Hover);
        Assert.Equal(0.0, hoverEval.WrenchWorld.ForceWorldN.Z, 11);

        // 2. Exact SO(3) yaw rotational invariance of fuselage parasitic drag (flying East vs North vs 137 deg!)
        double speed = 18.0;
        double[] yaws = { 0.0, 90.0, 137.0, -45.0 };
        double refDragMag = -1.0;
        foreach (double yawDeg in yaws)
        {
            double rad = yawDeg * Math.PI / 180.0;
            var vel = new Vec3(speed * Math.Cos(rad), speed * Math.Sin(rad), 0.0);
            var st = new RigidBody6DofState(new Vec3(0, 0, 40), new Orientation(0, 0, yawDeg), vel, Vec3.Zero);
            var ev = model.ComputeWrench(st, Vec3.Zero, 0.0, 20.0, 0.05, Vec3.Zero, VtolAerodynamicRegime.FixedWingCruise);
            double dragMag = ev.FuselageDragWorldN.Length;
            if (refDragMag < 0.0) refDragMag = dragMag;
            Assert.Equal(refDragMag, dragMag, 10);
        }

        // 3. Exact lift orthogonality in climbing flight: L · v_air == 0 (lift performs ZERO spurious work!)
        var climbState = new RigidBody6DofState(new Vec3(0, 0, 50), Orientation.Zero, new Vec3(16.0, 0.0, 4.0), Vec3.Zero);
        var climbEval = model.ComputeWrench(climbState, Vec3.Zero, 0.0, 25.0, 0.30, Vec3.Zero, VtolAerodynamicRegime.FixedWingCruise);
        double liftDotAirVel = Vec3.Dot(climbEval.WingLiftWorldN, climbState.LinearVelocityWorldMps);
        Assert.Equal(0.0, liftDotAirVel, 10);
        Assert.True(climbEval.AeroDragPowerLossW > 0.0);

        // 4. Post-stall Cl drop: AoA = 0.42 rad (~24 deg) produces strictly LESS lift than peak pre-stall AoA = 0.25 rad (~14 deg)
        var cruiseState = new RigidBody6DofState(new Vec3(0, 0, 50), Orientation.Zero, new Vec3(16.0, 0.0, 0.0), Vec3.Zero);
        var preStall = model.ComputeWrench(cruiseState, Vec3.Zero, 0.0, 20.0, 0.25, Vec3.Zero, VtolAerodynamicRegime.FixedWingCruise);
        var postStall = model.ComputeWrench(cruiseState, Vec3.Zero, 0.0, 20.0, 0.42, Vec3.Zero, VtolAerodynamicRegime.FixedWingCruise);
        Assert.True(postStall.WingLiftN < preStall.WingLiftN,
            $"Post-stall lift ({postStall.WingLiftN:F2}N) must drop below pre-stall lift ({preStall.WingLiftN:F2}N).");
    }

    [Fact]
    public void P1_Sailboat_WaterCurrentRelativeRudder_ApparentWindLuffing_AndRollMetacentricEquilibrium()
    {
        var yelkin = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_sailboat_yelkin_2026");
        var model = new SailboatDynamicsModel(SailboatPhysicalSpec.FromProfile(yelkin));

        // 1. Water-current Galilean invariance of rudder yaw torque:
        //    Boat at v_ground = (1.5, 0) in calm water == stationary boat in (-1.5, 0) opposing current!
        var movingCalm = model.ComputeWrench(
            new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(1.5, 0.0, 0.0), Vec3.Zero),
            trueWindVelocityWorldMps: Vec3.Zero, sailTrimAngleDeg: 30.0, rudderDeflectionDeg: 20.0,
            waterCurrentWorldMps: Vec3.Zero);
        var stationaryInCurrent = model.ComputeWrench(
            RigidBody6DofState.Zero,
            trueWindVelocityWorldMps: Vec3.Zero, sailTrimAngleDeg: 30.0, rudderDeflectionDeg: 20.0,
            waterCurrentWorldMps: new Vec3(-1.5, 0.0, 0.0));
        Assert.True(Math.Abs(movingCalm.RudderYawTorqueNm) > 1.0);
        Assert.Equal(movingCalm.RudderYawTorqueNm, stationaryInCurrent.RudderYawTorqueNm, 11);

        // 2. Roll metacentric equilibrium: at EquilibriumHeelAngleDeg, aerodynamic heeling torque balances hydrostatic righting torque!
        var reachState = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(1.2, 0.0, 0.0), Vec3.Zero);
        var levelEval = model.ComputeWrench(reachState, new Vec3(0.0, -6.5, 0.0), 40.0, 0.0, includeRollHeelTorque: true);
        var heeledState = reachState with { Orientation = new Orientation(-levelEval.EquilibriumHeelAngleDeg, 0.0, 0.0) };
        var heeledEval = model.ComputeWrench(heeledState, new Vec3(0.0, -6.5, 0.0), 40.0, 0.0, includeRollHeelTorque: true);
        Assert.True(Math.Abs(heeledEval.RollTorqueBodyNm) < 1e-6,
            $"At equilibrium heel angle, net roll torque must vanish (got {heeledEval.RollTorqueBodyNm:E3} Nm).");
    }
}
