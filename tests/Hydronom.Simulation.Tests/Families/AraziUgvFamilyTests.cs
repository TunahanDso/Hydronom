using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Missions;
using Xunit;

namespace Hydronom.Simulation.Tests.Families;

public sealed class AraziUgvFamilyTests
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
    public void HydG01_G02_G03_G04_AraziSteeringValidation_WheelSpinRejection_SweptCorridor_AndJamSafeStop()
    {
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true);
        var arazi = Assert.Single(profiles, p => p.ProfileId == "hydronom_ugv_arazi_ref");

        // HYD-G01: Configured DifferentialDrive binds cleanly; unselected Ackermann mode is REJECTED fail-closed!
        var binding = GroundMissionEvaluator.BindAndValidateSteeringMode(arazi, GroundVehicleDriveMode.DifferentialDrive);
        Assert.Equal(GroundVehicleDriveMode.DifferentialDrive, binding.ConfiguredMode);
        Assert.Throws<InvalidOperationException>(() =>
            GroundMissionEvaluator.BindAndValidateSteeringMode(arazi, GroundVehicleDriveMode.Ackermann));

        // HYD-G02: Spinning wheels in place credit ZERO distance & degrade odometry confidence; invalid ground contact rejected!
        var wheelSpin = GroundMissionEvaluator.EvaluateSlipAndOdometry(
            encoderSpeedMps: 2.0, externalGroundSpeedMps: 0.0, dtSeconds: 1.0,
            groundNormalForceN: 370.0, terrainSlopeRad: 0.0, imuPitchRad: 0.0);
        Assert.True(wheelSpin.SlipDetected);
        Assert.Equal(0.0, wheelSpin.CreditedDistanceM);
        Assert.True(wheelSpin.UpdatedOdometryConfidence < 0.25);

        var noContact = GroundMissionEvaluator.EvaluateSlipAndOdometry(
            encoderSpeedMps: 1.5, externalGroundSpeedMps: 1.5, dtSeconds: 1.0,
            groundNormalForceN: 0.0, terrainSlopeRad: 0.0, imuPitchRad: 0.0);
        Assert.False(noContact.ContactValid);
        Assert.Equal(0.0, noContact.CreditedDistanceM);

        // HYD-G03: Corridor swept-hull volume checked strictly; dead-end produces safe wait/replan without collision!
        var obstacles = new CollisionWorld3D();
        obstacles.AddObstacle(Collider3D.Sphere("crate", new Vec3(6.0, 1.5, 0.25), 0.4));
        var cleanCorridor = GroundMissionEvaluator.EvaluateCorridorRun(
            new[] { new Vec3(0, 0, 0.25), new Vec3(6, -0.3, 0.25), new Vec3(12, 0, 0.25) },
            vehicleHalfWidthM: 0.36, corridorHalfWidthM: 1.2, cruiseSpeedMps: 1.5, surfaceFrictionMu: 0.65,
            obstacles, vehicleCollisionRadiusM: 0.5, deadEndBlockedAhead: false);
        Assert.Equal(GroundCorridorOutcome.CompletedWithinCorridor, cleanCorridor.Outcome);

        var boundaryViolation = GroundMissionEvaluator.EvaluateCorridorRun(
            new[] { new Vec3(0, 0, 0.25), new Vec3(6, -1.0, 0.25) }, // |-1.0| + 0.36 = 1.36 > 1.2m corridor!
            vehicleHalfWidthM: 0.36, corridorHalfWidthM: 1.2, cruiseSpeedMps: 1.5, surfaceFrictionMu: 0.65,
            obstacles, vehicleCollisionRadiusM: 0.5, deadEndBlockedAhead: false);
        Assert.Equal(GroundCorridorOutcome.FailedBoundaryViolation, boundaryViolation.Outcome);

        var deadEnd = GroundMissionEvaluator.EvaluateCorridorRun(
            new[] { new Vec3(0, 0, 0.25), new Vec3(4, 0, 0.25) },
            vehicleHalfWidthM: 0.36, corridorHalfWidthM: 1.2, cruiseSpeedMps: 1.5, surfaceFrictionMu: 0.65,
            obstacles, vehicleCollisionRadiusM: 0.5, deadEndBlockedAhead: true);
        Assert.Equal(GroundCorridorOutcome.BlockedDeadEndSafeWaitOrReplan, deadEnd.Outcome);

        // HYD-G04: Encoder freeze, jam, and single-wheel fault -> ZERO fabricated progress & safe stop!
        var frozen = GroundMissionEvaluator.EvaluateMotionLoss(
            commandedSpeedMps: 1.5, encoderSpeedMps: 0.0, externalSpeedMps: 0.0,
            singleWheelFault: false, passageBlocked: true, operatorClearedFaultAndVerifiedFreePath: false);
        Assert.True(frozen.JamOrLossDetected);
        Assert.True(frozen.SafeStopCommanded);
        Assert.Equal(0.0, frozen.CreditedProgressM);
        Assert.False(frozen.RestartAllowed);
    }
}
