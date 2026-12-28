using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Missions;
using Xunit;

namespace Hydronom.Simulation.Tests.Families;

public sealed class MaveraUsvFamilyTests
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
        throw new DirectoryNotFoundException();
    }

    [Fact]
    public void HydM01_MaveraHullAndThrusters_MirrorSymmetryInvertsYaw_StraightThrustHoldsTrack_AndCurrentIsWaterRelative()
    {
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true);
        var mavera = Assert.Single(profiles, p => p.ProfileId == "hydronom_usv_mavera_2026");
        Assert.Contains(profiles, p => p.ProfileId == "hydronom_surface_mk1"); // Legacy reference preserved separately!
        VehicleProfileValidator.ValidateAndThrow(mavera);

        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(mavera);
        var body = new RigidBody6DofParameters(
            mavera.Physical.Mass.MassKg,
            InertiaTensor3x3.FromDiagonal(mavera.Physical.Mass.InertiaKgM2.X, mavera.Physical.Mass.InertiaKgM2.Y, mavera.Physical.Mass.InertiaKgM2.Z));

        // 1. Mirror-symmetric differential thrust -> exact opposite yaw sign!
        var portT = mavera.Actuation.ActiveThrusters.Single(t => t.Id == "port_thruster");
        var stbdT = mavera.Actuation.ActiveThrusters.Single(t => t.Id == "starboard_thruster");
        double leverY = Math.Abs(portT.PositionM.Y);
        Assert.Equal(leverY, Math.Abs(stbdT.PositionM.Y), 9);

        var calm = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            MarineHydrodynamicsModel.FromDigitalTwin(twin, OceanEnvironmentField.CalmSeawater, hullHeightM: 0.38)
        });

        // Port thrust only vs Starboard thrust only
        var leftEng = new SimulationEngine(body, calm, new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(20)), RigidBody6DofState.Zero);
        var rightEng = new SimulationEngine(body, calm, new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(20)), RigidBody6DofState.Zero);
        leftEng.StepMultiple(50, (_, s) => Wrench6Dof.FromBodyWrench(new Vec3(15.0, 0, 0), new Vec3(0, 0, -15.0 * leverY), s.Orientation));
        rightEng.StepMultiple(50, (_, s) => Wrench6Dof.FromBodyWrench(new Vec3(15.0, 0, 0), new Vec3(0, 0, +15.0 * leverY), s.Orientation));

        Assert.True(Math.Sign(leftEng.CurrentState.Orientation.YawDeg) == -Math.Sign(rightEng.CurrentState.Orientation.YawDeg));
        Assert.True(Math.Abs(leftEng.CurrentState.Orientation.YawDeg + rightEng.CurrentState.Orientation.YawDeg) < 1e-9);

        // 2. Equal straight thrust -> zero lateral drift in calm water
        var straightEng = new SimulationEngine(body, calm, new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(20)), RigidBody6DofState.Zero);
        straightEng.StepMultiple(100, (_, s) => Wrench6Dof.FromBodyWrench(new Vec3(24.0, 0, 0), Vec3.Zero, s.Orientation));
        Assert.True(straightEng.CurrentState.PositionWorldM.X > 1.5);
        Assert.True(Math.Abs(straightEng.CurrentState.PositionWorldM.Y) < 1e-9);

        // 3. Water-relative current: zero thrust in +1.0 m/s current drifts smoothly to +1.0 m/s!
        var currentEnv = new OceanEnvironmentField(fluidDensityKgM3: 1025.0, uniformCurrentWorldMps: new Vec3(0.0, 1.0, 0.0));
        var currentDyn = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            MarineHydrodynamicsModel.FromDigitalTwin(twin, currentEnv, hullHeightM: 0.38)
        });
        var driftEng = new SimulationEngine(body, currentDyn, new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(20)), RigidBody6DofState.Zero);
        driftEng.StepMultiple(250); // 5 s
        Assert.True(driftEng.CurrentState.LinearVelocityWorldMps.Y > 0.85, "Hull must advect with water-relative current.");
    }

    [Fact]
    public void HydM02_M03_M04_DirectionalGateCrossing_SlalomContactFail_AndDegradedPolicies()
    {
        var g1 = new DirectionalGate2D("gate_1", new Vec3(5, 2, 0), new Vec3(5, -2, 0), new Vec3(1, 0, 0));
        var g2 = new DirectionalGate2D("gate_2", new Vec3(12, 2, 0), new Vec3(12, -2, 0), new Vec3(1, 0, 0));
        var gReturn = new DirectionalGate2D("gate_return", new Vec3(5, -6, 0), new Vec3(5, -2, 0), new Vec3(-1, 0, 0));

        // HYD-M02: Continuous crossing never missed even on big step; reverse & outside rejected!
        Assert.Equal(GateCrossingOutcome.ValidForwardCrossing,
            SurfaceMissionEvaluator.EvaluateSegmentGateCrossing(new Vec3(2, 0, 0), new Vec3(8, 0, 0), g1));
        Assert.Equal(GateCrossingOutcome.RejectedReverseCrossing,
            SurfaceMissionEvaluator.EvaluateSegmentGateCrossing(new Vec3(8, 0, 0), new Vec3(2, 0, 0), g1));
        Assert.Equal(GateCrossingOutcome.RejectedOutsideGatePosts,
            SurfaceMissionEvaluator.EvaluateSegmentGateCrossing(new Vec3(2, 5, 0), new Vec3(8, 5, 0), g1));

        // HYD-M03: Clean outbound + U-turn + return passes; collision run MUST FAIL!
        var world = new CollisionWorld3D();
        world.AddObstacle(Collider3D.Sphere("buoy_center", new Vec3(8.5, 1.8, 0), 0.5));
        var cleanPath = new[]
        {
            new Vec3(0, 0, 0), new Vec3(6, 0, 0), new Vec3(9, -0.5, 0), new Vec3(14, 0, 0),
            new Vec3(16, -2, 0), new Vec3(14, -4, 0), new Vec3(3, -4, 0)
        };
        var cleanReport = SurfaceMissionEvaluator.EvaluateSlalomRun(cleanPath, new[] { g1, g2, gReturn }, world, 0.78, 0.5, 4.2);
        Assert.True(cleanReport.Succeeded, cleanReport.ReasonCode);
        Assert.Equal(3, cleanReport.PassedGatesInOrder.Count);
        Assert.Equal(0, cleanReport.ContactCount);
        Assert.True(cleanReport.MinObstacleClearanceM > 0.3);

        // Contact counter-example: path hits buoy_center at (8.5, 1.8) -> MUST FAIL even if all gates passed!
        var hitPath = new[]
        {
            new Vec3(0, 0, 0), new Vec3(6, 0, 0), new Vec3(8.5, 1.8, 0), new Vec3(14, 0, 0),
            new Vec3(16, -2, 0), new Vec3(14, -4, 0), new Vec3(3, -4, 0)
        };
        var hitReport = SurfaceMissionEvaluator.EvaluateSlalomRun(hitPath, new[] { g1, g2, gReturn }, world, 0.78, 0.5, 4.5);
        Assert.False(hitReport.Succeeded);
        Assert.True(hitReport.ContactCount > 0);
        Assert.StartsWith("FAILED_COLLISION", hitReport.ReasonCode);

        // HYD-M04: GNSS loss, single-thruster loss, and combined loss block false completion!
        Assert.False(SurfaceMissionEvaluator.EvaluateDegradedCapability(gnssValid: false, true, true, true).MissionAllowedToComplete);
        Assert.False(SurfaceMissionEvaluator.EvaluateDegradedCapability(gnssValid: true, false, true, missionRequiresBothTurnDirections: true).MissionAllowedToComplete);
        Assert.Equal(SurfaceDegradedBehavior.SafeStopFaultLatched,
            SurfaceMissionEvaluator.EvaluateDegradedCapability(gnssValid: false, false, true, true).Behavior);
    }
}
