using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Missions;
using Xunit;

namespace Hydronom.Simulation.Tests.Families;

public sealed class DerunUuvFamilyTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 9, 10, 0, 0, DateTimeKind.Utc);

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
    public void HydD01_DerunBuoyancySigns_AndAnalyticalRestoringTorqueUnderTilt()
    {
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true);
        var uuv = Assert.Single(profiles, p => p.ProfileId == "hydronom_uuv_main_2026");
        VehicleProfileValidator.ValidateAndThrow(uuv);

        const double massKg = 13.5;
        const double rho = 997.0;
        const double g = GravityDynamicsModel.StandardGravityMps2;
        double neutralVol = massKg / rho;

        var body = new RigidBody6DofParameters(massKg, InertiaTensor3x3.FromDiagonal(0.203, 0.146, 0.146), new Vec3(0, 0, -0.03));
        var env = new OceanEnvironmentField(fluidDensityKgM3: rho);
        var hydro = uuv.Physical.Hydrodynamics;

        double MeasureVerticalAccel(double volumeM3)
        {
            var buoy = new VehicleBuoyancyProfile(true, volumeM3, new Vec3(0, 0, 0.02), rho, 0, false);
            var model = new MarineHydrodynamicsModel(buoy, hydro, env, hullHeightM: 0.30, includeGravity: true);
            var w = model.ComputeWrench(new DynamicsEvaluationContext(
                RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0, 0, -3.0) },
                body, null, Wrench6Dof.Zero, 0.0, 0));
            return w.ForceWorldN.Z / massKg;
        }

        // 1. Neutral, positive, and negative buoyancy acceleration signs
        Assert.True(Math.Abs(MeasureVerticalAccel(neutralVol)) < 1e-12);
        Assert.True(MeasureVerticalAccel(neutralVol * 1.05) > 0.3, "Positive buoyancy must accelerate upward (+Z).");
        Assert.True(MeasureVerticalAccel(neutralVol * 0.95) < -0.3, "Negative buoyancy must accelerate downward (-Z).");

        // 2. Analytical restoring torque under 20 deg roll tilt: tau_x = -(z_CoB - z_CoM) * F_b * sin(roll)
        var buoyNeutral = new VehicleBuoyancyProfile(true, neutralVol, new Vec3(0, 0, 0.02), rho, 0, true);
        var modelTilt = new MarineHydrodynamicsModel(buoyNeutral, hydro, env, hullHeightM: 0.30, includeGravity: true);
        var tiltedOri = new Orientation(20.0, 0.0, 0.0);
        var tiltedWrench = modelTilt.ComputeWrench(new DynamicsEvaluationContext(
            RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0, 0, -3.0), Orientation = tiltedOri },
            body, null, Wrench6Dof.Zero, 0.0, 0));

        double dz = 0.02 - (-0.03); // 0.05 m CoB above CoM
        double fBuoy = rho * neutralVol * g;
        double expectedRollTorque = -dz * fBuoy * Math.Sin(20.0 * Math.PI / 180.0);
        Assert.True(Math.Abs(tiltedWrench.TorqueBodyNm.X - expectedRollTorque) < 1e-9,
            $"Restoring torque mismatch: got {tiltedWrench.TorqueBodyNm.X:F6} vs analytical {expectedRollTorque:F6} Nm.");
    }

    [Fact]
    public void HydD02_D03_D04_UnderwaterObservability_DiveScan_AndNoBlindSurfacingUnderCeiling()
    {
        // HYD-D02: Pressure + IMU alone NEVER fixes global XY, and EKF horizontal variance grows monotonically during DVL loss!
        var ekf = new EkfStateEstimator();
        ekf.InitializeState(new Vec3(0, 0, -2.0), Vec3.Zero, Vec3.Zero, EpochUtc);
        double varBefore = ekf.CurrentCovariance.PositionVarianceM2.X;
        for (int i = 0; i < 20; i++)
        {
            ekf.Predict(0.1);
            ekf.UpdateDepth(2.0);
            ekf.UpdateImuAttitude(0.0, 0.0, 0.0);
        }
        double varAfter = ekf.CurrentCovariance.PositionVarianceM2.X;

        var obs = UnderwaterMissionEvaluator.AssessObservability(
            pressureDepthValid: true,
            imuValid: true,
            horizontalSource: UnderwaterHorizontalSourceKind.None,
            depthMeters: 2.0,
            previousHorizontalVarianceM2: varBefore,
            currentHorizontalVarianceM2: varAfter);

        Assert.False(obs.GlobalHorizontalPositionFixed);
        Assert.True(obs.DepthAndHeadingObservable);
        Assert.True(obs.HorizontalUncertaintyGrowing);
        Assert.Equal(-2.0, obs.EnuZFromDepthM, 9);

        // HYD-D03: Global route without horizontal support MUST be rejected; local depth-hold scan succeeds within bounds!
        var rejectedGlobal = UnderwaterMissionEvaluator.EvaluateDiveAndScan(
            requiresGlobalHorizontalRoute: true,
            availableHorizontalSource: UnderwaterHorizontalSourceKind.None,
            depthTraceM: Array.Empty<double>(),
            headingErrorDegTrace: Array.Empty<double>(),
            targetDepthM: 2.0,
            dtSeconds: 0.1,
            scanCoverageFraction: 0.0);
        Assert.False(rejectedGlobal.Succeeded);
        Assert.True(rejectedGlobal.RouteRejectedDueToMissingHorizontalSupport);

        var depthTrace = Enumerable.Range(0, 40).Select(i => 2.0 * (1.0 - Math.Exp(-i * 0.15))).ToArray();
        var headTrace = Enumerable.Range(0, 40).Select(i => 3.0 * Math.Exp(-i * 0.1)).ToArray();
        var localScan = UnderwaterMissionEvaluator.EvaluateDiveAndScan(
            requiresGlobalHorizontalRoute: false,
            availableHorizontalSource: UnderwaterHorizontalSourceKind.None,
            depthTraceM: depthTrace,
            headingErrorDegTrace: headTrace,
            targetDepthM: 2.0,
            dtSeconds: 0.1,
            scanCoverageFraction: 0.94);
        Assert.True(localScan.Succeeded, localScan.ReasonCode);

        // HYD-D04: Overhead ceiling blocks universal blind surfacing; old remote targets NEVER revive!
        var underCeilingLeak = UnderwaterMissionEvaluator.EvaluateDegradedFallback(
            commsLost: true, depthSensorFault: false, leakDetected: true, thrusterLost: false,
            overheadObstacleBlocksSurfacing: true, activeSessionEpoch: 5, remoteTargetEpoch: 3);
        Assert.False(underCeilingLeak.AllowedToSurface);
        Assert.Equal(UnderwaterDegradedAction.HoldDepthAvoidOverheadCeiling, underCeilingLeak.Action);
        Assert.False(underCeilingLeak.OldRemoteTargetsRevived);

        var staleTargetReconnect = UnderwaterMissionEvaluator.EvaluateDegradedFallback(
            commsLost: false, depthSensorFault: false, leakDetected: false, thrusterLost: false,
            overheadObstacleBlocksSurfacing: false, activeSessionEpoch: 5, remoteTargetEpoch: 4);
        Assert.Equal(UnderwaterDegradedAction.AbortAndZeroRemoteTargets, staleTargetReconnect.Action);
        Assert.False(staleTargetReconnect.OldRemoteTargetsRevived);
    }
}
