using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Control;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.State.Models;
using Hydronom.Core.Vehicles;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// Verifies the centralized platform-independent capability evaluator (<see cref="PlatformCapabilityEvaluator"/>)
/// across all 8 shipped vehicle profiles (HYD-INT-07), strictly separating static profile capability from
/// live sensor observability and refusing to fake yaw/forward/3D authority when missing from physical geometry.
/// </summary>
public sealed class PlatformCapabilityEvaluatorTests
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
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln repository root.");
    }

    [Fact]
    public void EvaluateStatic_AllEightShippedProfiles_ProducesHonestPhysicalCapabilities()
    {
        var profiles = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true)
            .ToDictionary(p => p.Identity.ProfileId, StringComparer.OrdinalIgnoreCase);

        Assert.True(profiles.Count >= 8, $"Expected at least 8 shipped profiles, got {profiles.Count}.");

        // 1. MAVERA USV — surface vessel with GPS, IMU, differential surge/yaw, no vertical
        var mavera = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_usv_mavera_2026"]);
        Assert.Equal(12, mavera.AllCapabilities.Count);
        Assert.True(mavera.HorizontalPositionObservable.ProfileSupported);
        Assert.False(mavera.VerticalPositionObservable.ProfileSupported);
        Assert.True(mavera.HeadingObservable.ProfileSupported);
        Assert.True(mavera.ControlledForwardMotion.ProfileSupported);
        Assert.True(mavera.ControlledHeadingChange.ProfileSupported);
        Assert.False(mavera.ControlledVerticalMotion.ProfileSupported);
        Assert.True(mavera.StationKeeping.ProfileSupported);
        Assert.False(mavera.ThreeDimensionalNavigation.ProfileSupported);

        // 2. DERUN UUV — underwater GPS-less/DVL-less: vertical + heading + forward supported, horizontal NOT observable!
        var derun = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_uuv_main_2026"]);
        Assert.False(derun.HorizontalPositionObservable.ProfileSupported);
        Assert.Contains("UNDERWATER_GPS_LESS", derun.HorizontalPositionObservable.Reason, StringComparison.Ordinal);
        Assert.True(derun.VerticalPositionObservable.ProfileSupported);
        Assert.True(derun.HeadingObservable.ProfileSupported);
        Assert.True(derun.ControlledVerticalMotion.ProfileSupported);
        Assert.True(derun.ControlledHeadingChange.ProfileSupported);
        Assert.False(derun.ThreeDimensionalNavigation.ProfileSupported);
        Assert.Contains("HorizontalPositionObservable", derun.ThreeDimensionalNavigation.Reason, StringComparison.Ordinal);

        // 3. MINI ROV — underwater GPS-less/DVL-less with 4 thrusters (2 canted + 2 vertical)
        var miniRov = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_mini_rov_2026"]);
        Assert.False(miniRov.HorizontalPositionObservable.ProfileSupported);
        Assert.True(miniRov.VerticalPositionObservable.ProfileSupported);
        Assert.True(miniRov.ControlledForwardMotion.ProfileSupported);
        Assert.True(miniRov.ControlledVerticalMotion.ProfileSupported);
        Assert.True(miniRov.ControlledHeadingChange.ProfileSupported);
        Assert.False(miniRov.ThreeDimensionalNavigation.ProfileSupported);

        // 4. ARAZİ UGV — ground locomotion, GPS + IMU, horizontal + yaw + station keeping
        var arazi = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_ugv_arazi_ref"]);
        Assert.True(arazi.GroundLocomotion.ProfileSupported);
        Assert.True(arazi.HorizontalPositionObservable.ProfileSupported);
        Assert.True(arazi.ControlledForwardMotion.ProfileSupported);
        Assert.True(arazi.ControlledHeadingChange.ProfileSupported);
        Assert.True(arazi.StationKeeping.ProfileSupported);
        Assert.False(arazi.AerialLift.ProfileSupported);

        // 5. DEMİRAĞ VTOL — aerial lift (152 N), pusher surge (42 N), GPS + baro + IMU; fixed-wing transition explicitly noted as unmodeled
        var demirag = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_vtol_demirag_2026"]);
        Assert.True(demirag.AerialLift.ProfileSupported);
        Assert.True(demirag.MaxPositiveHeaveN > 150.0);
        Assert.True(demirag.ControlledVerticalMotion.ProfileSupported);
        Assert.True(demirag.ControlledForwardMotion.ProfileSupported);
        Assert.True(demirag.HorizontalPositionObservable.ProfileSupported);
        Assert.True(demirag.VerticalPositionObservable.ProfileSupported);
        Assert.Contains(demirag.Notes, n => n.Contains("FIXED_WING_TRANSITION_STALL_UNMODELED", StringComparison.Ordinal));

        // 6. YELKİN SAILBOAT — pure wind propulsion (0 thrusters!), wind+rudder forward/yaw, cannot station-keep without wind/motor
        var yelkin = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_sailboat_yelkin_2026"]);
        Assert.True(yelkin.WindPropulsion.ProfileSupported);
        Assert.True(yelkin.ControlledForwardMotion.ProfileSupported);
        Assert.Contains("WIND_DEPENDENT", yelkin.ControlledForwardMotion.Reason, StringComparison.Ordinal);
        Assert.True(yelkin.ControlledHeadingChange.ProfileSupported);
        Assert.False(yelkin.StationKeeping.ProfileSupported);
        Assert.False(yelkin.AerialLift.ProfileSupported);
        Assert.Equal(0.0, yelkin.MaxPositiveSurgeN, 9);

        // 7. QUADROTOR REF — 4 vertical rotors lack reactionTorquePerNewtonM AND direct surge/tilt outer loop:
        //    MUST NOT fake ControlledHeadingChange=true or ControlledForwardMotion=true!
        var quad = PlatformCapabilityEvaluator.EvaluateStatic(profiles["hydronom_uav_quad_ref"]);
        Assert.True(quad.AerialLift.ProfileSupported);
        Assert.True(quad.ControlledVerticalMotion.ProfileSupported);
        Assert.True(quad.HorizontalPositionObservable.ProfileSupported);
        Assert.True(quad.VerticalPositionObservable.ProfileSupported);
        Assert.False(quad.ControlledHeadingChange.ProfileSupported);
        Assert.Contains("NO_YAW_MOMENT_AUTHORITY", quad.ControlledHeadingChange.Reason, StringComparison.Ordinal);
        Assert.False(quad.ControlledForwardMotion.ProfileSupported);
        Assert.False(quad.ThreeDimensionalNavigation.ProfileSupported);
    }

    [Fact]
    public void EvaluateLive_SeparatesStaticProfileCapabilityFromLiveSensorObservability()
    {
        var profiles = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true);
        var yelkin = profiles.Single(p => p.Identity.ProfileId == "hydronom_sailboat_yelkin_2026");

        var now = new DateTime(2026, 1, 1, 0, 0, 5, DateTimeKind.Utc);
        var imu = new FusionObservation("imu-1", "sail_imu", "sim", SensorDataKind.Imu, now, null);
        var staleGps = new FusionObservation("gps-old", "sail_gps", "sim", SensorDataKind.Gps, now.AddSeconds(-5), null);

        var staleEvidence = new FusionTemporalEvidence(
            FusionInputDomain.ProceduralSimulation, now, now.AddSeconds(-5), now,
            HorizontalPosition: new FusionComponentEvidence(FusionComponentMode.Held, staleGps),
            VerticalPosition: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            Yaw: new FusionComponentEvidence(FusionComponentMode.Measured, imu),
            Roll: new FusionComponentEvidence(FusionComponentMode.Measured, imu),
            Pitch: new FusionComponentEvidence(FusionComponentMode.Measured, imu),
            HorizontalVelocity: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            VerticalVelocity: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            AngularVelocity: new FusionComponentEvidence(FusionComponentMode.Measured, imu));

        var liveState = new FusedState(
            yelkin.Identity.VehicleId, now, VehiclePose.Zero, VehicleTwist.Zero, VehicleAttitude.Zero,
            FusionQuality.FromInputs(0.80, 0.0, 1, 0, "imu_fresh_gps_held"), "map", new[] { "imu-1" }, "t1")
        {
            TemporalEvidence = staleEvidence
        };

        var report = PlatformCapabilityEvaluator.Evaluate(yelkin, liveState, now);

        // Static capability is true (profile HAS GPS), but live observability is FALSE (GPS held/stale)!
        Assert.True(report.HorizontalPositionObservable.ProfileSupported);
        Assert.Equal(false, report.HorizontalPositionObservable.LiveObservable);
        Assert.False(report.HorizontalPositionObservable.IsAvailableNow);

        // Heading is both statically supported and live-observable!
        Assert.True(report.HeadingObservable.ProfileSupported);
        Assert.Equal(true, report.HeadingObservable.LiveObservable);
        Assert.True(report.HeadingObservable.IsAvailableNow);
    }
}
