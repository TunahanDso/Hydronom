using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class GroundAndAerialDynamicsTests
{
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

    private static RigidBody6DofParameters CreateUgvBodyParams(double massKg = 38.0) =>
        new(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(2.40, 3.80, 4.20),
            CenterOfMassBodyM: Vec3.Zero);

    private static RigidBody6DofParameters CreateUavBodyParams(double massKg = 3.2) =>
        new(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(0.048, 0.048, 0.088),
            CenterOfMassBodyM: Vec3.Zero);

    [Fact]
    public void HydF06_03_Ugv_SettlesWithoutSinking_BrakesOnFlat_AndObeysSlopeFrictionCone()
    {
        var bodyParams = CreateUgvBodyParams(38.0);
        var ugvParams = new GroundVehicleDynamicsParameters(
            DriveMode: GroundVehicleDriveMode.DifferentialDrive,
            ChassisClearanceToCoMM: 0.25);

        // 1. Flat ground: starts at clearance height with forward speed 2.0 m/s, zero drive -> brakes via rolling/drag, never sinks!
        var flatTerrain = new FlatTerrainHeightField(heightM: 0.0, frictionCoefficient: 0.80, rollingResistanceCoefficient: 0.05);
        var flatEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: new GroundVehicleDynamicsModel(flatTerrain, ugvParams),
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with
            {
                PositionWorldM = new Vec3(0.0, 0.0, 0.25),
                LinearVelocityWorldMps = new Vec3(2.0, 0.0, 0.0)
            });

        double minZ = double.PositiveInfinity;
        for (int i = 0; i < 600; i++) // 3.0 s -> analytical coasting v(3) ~= 2.0 - 0.05*9.80665*3.0 - drag ~= 0.49 m/s
        {
            var snap = flatEngine.Step();
            if (snap.Report.State.PositionWorldM.Z < minZ) minZ = snap.Report.State.PositionWorldM.Z;
        }
        double vxAt3s = flatEngine.CurrentState.LinearVelocityWorldMps.X;
        Assert.InRange(vxAt3s, 0.35, 0.58);

        for (int i = 0; i < 400; i++) // 5.0 s total -> comes smoothly to rest
        {
            var snap = flatEngine.Step();
            if (snap.Report.State.PositionWorldM.Z < minZ) minZ = snap.Report.State.PositionWorldM.Z;
        }
        var flatEnd = flatEngine.CurrentState;

        Assert.True(minZ > 0.20, $"UGV sank into flat ground: minZ={minZ:F4} m (expected > 0.20 m).");
        Assert.True(flatEnd.PositionWorldM.X > 3.0, "UGV must roll forward while decelerating.");
        Assert.True(Math.Abs(flatEnd.LinearVelocityWorldMps.X) < 0.05, $"UGV did not stop cleanly: vx={flatEnd.LinearVelocityWorldMps.X:F3} m/s.");

        // 2. Moderate slope (10 deg, tan(10)=0.176 < mu=0.75): passive vehicle holds without sinking into sloped plane!
        var gentleSlope = SlopedPlaneTerrainHeightField.FromSlopeDegreesX(10.0, frictionCoefficient: 0.75, rollingResistanceCoefficient: 0.02);
        var gSample0 = gentleSlope.Sample(0.0, 0.0);
        var gentleEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: new GroundVehicleDynamicsModel(gentleSlope, ugvParams),
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with
            {
                PositionWorldM = new Vec3(0.0, 0.0, gSample0.HeightM + 0.25 * gSample0.NormalWorld.Z)
            });

        for (int i = 0; i < 400; i++)
        {
            var s = gentleEngine.Step().Report.State;
            var terrain = gentleSlope.Sample(s.PositionWorldM.X, s.PositionWorldM.Y);
            Assert.True(s.PositionWorldM.Z >= terrain.HeightM + 0.15, $"UGV penetrated sloped terrain at step {i}.");
        }
        Assert.True(Math.Abs(gentleEngine.CurrentState.PositionWorldM.X) < 0.05,
            $"UGV slid on moderate slope where tan(10)<mu: x={gentleEngine.CurrentState.PositionWorldM.X:F4} m.");

        // 3. Steep icy slope (25 deg, tan(25)=0.466 > mu=0.20): MUST slide downhill (friction cone violated), still never sinks!
        var icySlope = SlopedPlaneTerrainHeightField.FromSlopeDegreesX(25.0, frictionCoefficient: 0.20, rollingResistanceCoefficient: 0.01);
        var icySample0 = icySlope.Sample(0.0, 0.0);
        var icyEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: new GroundVehicleDynamicsModel(icySlope, ugvParams),
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with
            {
                PositionWorldM = new Vec3(0.0, 0.0, icySample0.HeightM + 0.25 * icySample0.NormalWorld.Z)
            });

        for (int i = 0; i < 300; i++)
        {
            var s = icyEngine.Step().Report.State;
            var terrain = icySlope.Sample(s.PositionWorldM.X, s.PositionWorldM.Y);
            Assert.True(s.PositionWorldM.Z >= terrain.HeightM + 0.15, $"UGV penetrated icy slope at step {i}.");
        }
        Assert.True(icyEngine.CurrentState.PositionWorldM.X < -0.5,
            $"UGV must slide downhill when tan(25) > mu=0.20: x={icyEngine.CurrentState.PositionWorldM.X:F3} m.");
    }

    [Fact]
    public void HydF06_03_Ugv_AckermannEnforcesMinTurningRadius_AndGridTerrainBilinearInterpolationIsAccurate()
    {
        var bodyParams = CreateUgvBodyParams(38.0);
        double minTurnRadiusM = 2.0;
        var ackermannParams = new GroundVehicleDynamicsParameters(
            DriveMode: GroundVehicleDriveMode.Ackermann,
            ChassisClearanceToCoMM: 0.25,
            MinTurningRadiusM: minTurnRadiusM);
        var model = new GroundVehicleDynamicsModel(FlatTerrainHeightField.Asphalt, ackermannParams);

        // At rest (v=0), Ackermann vehicle cannot pivot in place even under large yaw torque
        var restEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, 0.25) });

        for (int i = 0; i < 100; i++)
        {
            var w = Wrench6Dof.FromBodyWrench(Vec3.Zero, new Vec3(0, 0, 50.0), restEngine.CurrentState.Orientation);
            restEngine.Step(w);
        }
        Assert.True(Math.Abs(restEngine.CurrentState.Orientation.YawDeg) < 0.5,
            $"Ackermann UGV pivoted in place at v=0: yaw={restEngine.CurrentState.Orientation.YawDeg:F2} deg.");

        // Moving forward at ~2.0 m/s under hard yaw torque -> |omega_z| bounded by |v| / R_min
        var movingEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with
            {
                PositionWorldM = new Vec3(0.0, 0.0, 0.25),
                LinearVelocityWorldMps = new Vec3(2.0, 0.0, 0.0)
            });

        double maxObservedRatio = 0.0;
        for (int i = 0; i < 400; i++)
        {
            var driveWrench = Wrench6Dof.FromBodyWrench(new Vec3(40.0, 0.0, 0.0), new Vec3(0, 0, 60.0), movingEngine.CurrentState.Orientation);
            var s = movingEngine.Step(driveWrench).Report.State;
            double vLong = Math.Abs(s.LinearVelocityBodyMps.X);
            if (vLong > 0.5)
            {
                double ratio = Math.Abs(s.AngularVelocityBodyRadPerSec.Z) / (vLong / minTurnRadiusM);
                if (ratio > maxObservedRatio) maxObservedRatio = ratio;
            }
        }
        Assert.True(Math.Abs(movingEngine.CurrentState.Orientation.YawDeg) > 15.0, "Ackermann UGV should turn when moving forward.");
        Assert.True(maxObservedRatio <= 1.20, $"Ackermann yaw rate exceeded minimum turning radius bound: ratio={maxObservedRatio:F3}");

        // Verify bilinear GridTerrainHeightField exact plane reproduction
        var heights = new double[3, 3];
        for (int ix = 0; ix < 3; ix++)
            for (int iy = 0; iy < 3; iy++)
                heights[ix, iy] = 1.0 + 0.2 * (ix * 2.0) + 0.1 * (iy * 2.0);
        var grid = new GridTerrainHeightField(0.0, 0.0, 2.0, heights);
        var mid = grid.Sample(1.5, 2.5);
        Assert.True(Math.Abs(mid.HeightM - (1.0 + 0.2 * 1.5 + 0.1 * 2.5)) < 1e-12);
        Assert.True(Math.Abs(mid.NormalWorld.Length - 1.0) < 1e-12);
    }

    [Fact]
    public void HydF06_03_Uav_MaintainsExactHoverAtT_Equals_Mg_Climbs_DriftsInWind_AndBalancesRotorYawTorque()
    {
        var bodyParams = CreateUavBodyParams(massKg: 3.2);
        var uavParams = AerialMultirotorParameters.DefaultQuadrotor;
        var model = new AerialMultirotorDynamicsModel(uavParams);

        double hoverTotalN = bodyParams.MassKg * uavParams.GravityMps2;
        double perRotorHoverN = hoverTotalN / 4.0;

        // 1. Exact hover equilibrium: T = m * g split equally across 4 CW/CCW rotors -> zero altitude drift & zero yaw drift!
        var hoverWrench = model.ComputeWrenchFromRotorThrusts(new[] { perRotorHoverN, perRotorHoverN, perRotorHoverN, perRotorHoverN }, Orientation.Zero);
        Assert.True(Math.Abs(hoverWrench.TorqueBodyNm.Z) < 1e-12, "Balanced 2 CW + 2 CCW hover must produce zero net yaw reaction torque.");

        var hoverEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, 10.0) });

        hoverEngine.StepMultiple(1000, (_, _) => hoverWrench); // 5.0 s hover
        Assert.True(Math.Abs(hoverEngine.CurrentState.PositionWorldM.Z - 10.0) < 1e-10,
            $"UAV hover altitude drifted: z={hoverEngine.CurrentState.PositionWorldM.Z:F12} m.");
        Assert.True(Math.Abs(hoverEngine.CurrentState.Orientation.YawDeg) < 1e-10,
            $"UAV hover yaw drifted: yaw={hoverEngine.CurrentState.Orientation.YawDeg:F12} deg.");

        // 2. Climb with T = 1.25 * m * g -> monotonic climb bounded by aerodynamic drag
        double perRotorClimbN = perRotorHoverN * 1.25;
        var climbWrench = model.ComputeWrenchFromRotorThrusts(new[] { perRotorClimbN, perRotorClimbN, perRotorClimbN, perRotorClimbN }, Orientation.Zero);
        var climbEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, 10.0) });
        climbEngine.StepMultiple(400, (_, _) => climbWrench); // 2.0 s
        Assert.True(climbEngine.CurrentState.PositionWorldM.Z > 13.5,
            $"UAV failed to climb at T=1.25*mg: z={climbEngine.CurrentState.PositionWorldM.Z:F2} m.");

        // 3. Differential CW vs CCW rotor thrust generates non-zero yaw reaction torque
        var yawWrench = model.ComputeWrenchFromRotorThrusts(
            new[] { perRotorHoverN + 1.5, perRotorHoverN - 1.5, perRotorHoverN - 1.5, perRotorHoverN + 1.5 }, Orientation.Zero);
        Assert.True(Math.Abs(yawWrench.TorqueBodyNm.Z) > 0.05, "Differential CW/CCW thrust must generate yaw reaction torque.");

        // 4. Wind field pushes hovering UAV horizontally in the wind direction
        var windyModel = new AerialMultirotorDynamicsModel(uavParams with { WindVelocityWorldMps = new Vec3(6.0, 0.0, 0.0) });
        var windEngine = new SimulationEngine(
            bodyParams,
            dynamicsModel: windyModel,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5)),
            initialState: RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, 10.0) });
        windEngine.StepMultiple(400, (_, _) => hoverWrench);
        Assert.True(windEngine.CurrentState.PositionWorldM.X > 1.0,
            $"UAV should drift downwind in 6 m/s crosswind: x={windEngine.CurrentState.PositionWorldM.X:F3} m.");
    }

    [Fact]
    public void HydF06_03_ShippedProfiles_CoverAllFourDomains_AndPassStrictVehicleProfileValidator()
    {
        var profilesRoot = FindProfilesRoot();
        var loader = new VehicleProfileJsonLoader();
        var profiles = loader.LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);

        Assert.Contains(profiles, p => p.ProfileId == "hydronom_surface_mk1" && p.Manifest.PlatformKind == VehiclePlatformKind.SurfaceVessel);
        Assert.Contains(profiles, p => p.ProfileId == "hydronom_uuv_main_2026" && p.Manifest.PlatformKind == VehiclePlatformKind.UnderwaterVehicle);
        var ugv = Assert.Single(profiles, p => p.ProfileId == "hydronom_ugv_arazi_ref" && p.Manifest.PlatformKind == VehiclePlatformKind.GroundVehicle);
        var uav = Assert.Single(profiles, p => p.ProfileId == "hydronom_uav_quad_ref" && p.Manifest.PlatformKind == VehiclePlatformKind.AerialVehicle);

        Assert.Equal(4, ugv.Actuation.ActiveThrusters.Count);
        Assert.True(ugv.Actuation.HasReverseAuthority);
        Assert.Equal(4, uav.Actuation.ActiveThrusters.Count);
        Assert.True(uav.Actuation.HasVerticalAuthority);
        Assert.True(uav.Actuation.ActiveThrusters.Sum(t => t.MaxForwardThrustN) > uav.Physical.Mass.MassKg * 9.80665 * 2.0,
            "UAV quadrotor reference must have >2.0 thrust-to-weight ratio.");

        foreach (var profile in profiles)
            VehicleProfileValidator.ValidateAndThrow(profile);
    }

    [Fact]
    public void HydF06_03_InvalidTerrainGroundAndAerialParameters_AreRejectedFailClosed()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FlatTerrainHeightField(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FlatTerrainHeightField(0.0, frictionCoefficient: -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SlopedPlaneTerrainHeightField.FromSlopeDegreesX(89.0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GroundVehicleDynamicsModel(parameters: new GroundVehicleDynamicsParameters(MinTurningRadiusM: 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AerialMultirotorDynamicsModel(rotors: new[] { new MultirotorRotorSpec("bad", Vec3.Zero, new Vec3(0, 0, 1), 10.0, 0.01, 0) }));
    }
}
