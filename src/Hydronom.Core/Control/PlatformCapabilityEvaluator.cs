using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;

namespace Hydronom.Core.Control
{
    /// <summary>
    /// Single capability verdict separating static <see cref="VehicleProfile"/> capability from
    /// live sensor observability/health (HYD-INT-07).
    /// </summary>
    public sealed record PlatformCapabilityStatus(
        string Name,
        bool ProfileSupported,
        bool? LiveObservable,
        string Reason)
    {
        /// <summary>True when statically supported by the profile and (if live state is supplied) currently observable.</summary>
        public bool IsAvailableNow => ProfileSupported && LiveObservable != false;
    }

    /// <summary>
    /// Authoritative platform-independent capability report usable by Runtime (<see cref="MissionObservabilityGate"/>),
    /// Studio (<c>SilProfileReportV2</c>), and acceptance tests without duplicating sensor/actuator heuristics.
    /// </summary>
    public sealed record PlatformCapabilityReport(
        string ProfileId,
        string VehicleId,
        VehiclePlatformKind PlatformKind,
        SimMediumKind Medium,
        PlatformCapabilityStatus HorizontalPositionObservable,
        PlatformCapabilityStatus VerticalPositionObservable,
        PlatformCapabilityStatus AttitudeObservable,
        PlatformCapabilityStatus HeadingObservable,
        PlatformCapabilityStatus ControlledForwardMotion,
        PlatformCapabilityStatus ControlledVerticalMotion,
        PlatformCapabilityStatus ControlledHeadingChange,
        PlatformCapabilityStatus StationKeeping,
        PlatformCapabilityStatus WindPropulsion,
        PlatformCapabilityStatus GroundLocomotion,
        PlatformCapabilityStatus AerialLift,
        PlatformCapabilityStatus ThreeDimensionalNavigation,
        double MaxPositiveSurgeN,
        double MaxPositiveHeaveN,
        double MaxYawAuthorityNm,
        IReadOnlyList<string> Notes)
    {
        /// <summary>Whether the profile carries an enabled wind sensor. A sail plan needs it.</summary>
        public PlatformCapabilityStatus? WindObservable { get; init; }
        /// <summary>Id of that sensor.</summary>
        public string? WindSensorId { get; init; }
        /// <summary>Half angle of the zone around the wind that the sail cannot drive in. Null when the profile does not state it.</summary>
        public double? SailNoGoHalfAngleDeg { get; init; }

        public IReadOnlyList<PlatformCapabilityStatus> AllCapabilities => new[]
        {
            HorizontalPositionObservable,
            VerticalPositionObservable,
            AttitudeObservable,
            HeadingObservable,
            ControlledForwardMotion,
            ControlledVerticalMotion,
            ControlledHeadingChange,
            StationKeeping,
            WindPropulsion,
            GroundLocomotion,
            AerialLift,
            ThreeDimensionalNavigation
        };
    }

    /// <summary>
    /// Central, platform-independent mission capability evaluator (HYD-INT-07).
    /// Never infers yaw or forward authority solely from tags or vehicle names — evaluates actual
    /// thruster geometry, reaction-torque coefficients, control surfaces, and sensor suite.
    /// </summary>
    public static class PlatformCapabilityEvaluator
    {
        // A profile never changes, so its report is made once. The mission gate asks for it in every decision.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VehicleProfile, PlatformCapabilityReport> Reports = new();

        public static PlatformCapabilityReport EvaluateStatic(VehicleProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            return Reports.GetValue(profile, static p => Evaluate(p, liveState: null, evaluationUtc: null));
        }

        public static PlatformCapabilityReport Evaluate(
            VehicleProfile profile,
            FusedState? liveState,
            DateTime? evaluationUtc,
            double maxObservationAgeMs = 2_000.0)
        {
            ArgumentNullException.ThrowIfNull(profile);

            var cap = VehicleCapabilityProfileFactory.FromVehicleProfile(profile);
            var act = profile.Actuation;
            var sens = profile.Sensors;
            var medium = profile.Simulation.Medium;

            double maxPosHeaveN = 0.0;
            bool hasVerticalThruster = false;
            bool hasReversibleVerticalThruster = false;
            foreach (var t in act.ActiveThrusters)
            {
                double mag = t.DirectionMagnitude;
                if (mag <= 1e-6) continue;
                double nz = t.Direction.Z / mag;
                if (Math.Abs(nz) > 1e-3 && t.MaxForwardThrustN > 0.0)
                {
                    hasVerticalThruster = true;
                    if (nz > 0.0) maxPosHeaveN += t.MaxForwardThrustN * nz;
                    if (t.CanReverse && t.MaxReverseThrustN > 0.0) hasReversibleVerticalThruster = true;
                }
            }

            bool hasWindSailPropulsion = act.Enabled && act.HasSailAuthority && act.HasRudderAuthority;
            bool hasMotorSurge = act.Enabled && cap.PositiveSurgeAuthority > 1e-6;
            bool hasYawMoment = act.Enabled && (cap.CanGenerateYawMoment || act.HasRudderAuthority);
            double maxYawNm = Math.Max(cap.PositiveYawAuthority, cap.NegativeYawAuthority);
            bool hasAerialLift = medium == SimMediumKind.Air && act.Enabled && maxPosHeaveN > 1e-3;
            bool hasGroundLocomotion = medium == SimMediumKind.Ground && act.Enabled && (hasMotorSurge || cap.NegativeSurgeAuthority > 1e-6);

            // Bottom track alone gives no position. With a GNSS fix at the surface as its start it gives one under water.
            bool bottomTrack = sens.Enabled && sens.HasGps && sens.HasDvl && sens.HasImu;
            bool profileHorizObs = sens.Enabled && sens.HasGps;
            bool profileVertObs = sens.Enabled && sens.HasDepthSensor;
            bool profileImuObs = sens.Enabled && sens.HasImu;

            bool? LiveCheck(FusionComponentEvidence? comp, bool allowHeld = false)
            {
                if (liveState is null || evaluationUtc is null) return null;
                if (!liveState.Value.IsValid || liveState.Value.TemporalEvidence is not { } te) return false;
                if (comp is not { } c) return false;
                if (c.Mode == FusionComponentMode.Unavailable) return false;
                if (c.Mode == FusionComponentMode.Held && !allowHeld) return false;
                if (c.Observation is not { } obs) return false;
                double ageMs = (evaluationUtc.Value - obs.CaptureUtc).TotalMilliseconds;
                return double.IsFinite(ageMs) && ageMs >= -50.0 && ageMs <= maxObservationAgeMs;
            }

            var teLive = liveState?.TemporalEvidence;
            bool? liveHoriz = LiveCheck(teLive?.HorizontalPosition);
            bool? liveVert = LiveCheck(teLive?.VerticalPosition);
            bool? liveYaw = LiveCheck(teLive?.Yaw);
            bool? liveRoll = LiveCheck(teLive?.Roll);
            bool? livePitch = LiveCheck(teLive?.Pitch);
            bool? liveAtt = liveRoll.HasValue && livePitch.HasValue ? (liveRoll.Value && livePitch.Value) : null;

            var horizObs = new PlatformCapabilityStatus(
                "HorizontalPositionObservable",
                profileHorizObs,
                liveHoriz,
                profileHorizObs
                    ? (liveHoriz == false ? "LIVE_HORIZONTAL_OBSERVATION_UNAVAILABLE_OR_STALE" : bottomTrack ? "GNSS_AT_SURFACE_AND_BOTTOM_TRACK" : "GNSS_ENABLED")
                    : (medium == SimMediumKind.Underwater
                        ? "NO_HORIZONTAL_POSITION_SENSOR:UNDERWATER_GPS_LESS_NO_DVL"
                        : "NO_HORIZONTAL_POSITION_SENSOR"));

            var vertObs = new PlatformCapabilityStatus(
                "VerticalPositionObservable",
                profileVertObs,
                liveVert,
                profileVertObs
                    ? (liveVert == false ? "LIVE_VERTICAL_OBSERVATION_UNAVAILABLE_OR_STALE" : "DEPTH_OR_BARO_ALTITUDE_ENABLED")
                    : "NO_VERTICAL_POSITION_SENSOR");

            var attObs = new PlatformCapabilityStatus(
                "AttitudeObservable",
                profileImuObs,
                liveAtt,
                profileImuObs
                    ? (liveAtt == false ? "LIVE_ATTITUDE_UNAVAILABLE_OR_STALE" : "IMU_ROLL_PITCH_ENABLED")
                    : "NO_IMU_SENSOR");

            var headObs = new PlatformCapabilityStatus(
                "HeadingObservable",
                profileImuObs,
                liveYaw,
                profileImuObs
                    ? (liveYaw == false ? "LIVE_HEADING_UNAVAILABLE_OR_STALE" : "IMU_YAW_ENABLED")
                    : "NO_IMU_SENSOR");

            var fwdMotion = new PlatformCapabilityStatus(
                "ControlledForwardMotion",
                hasMotorSurge || hasWindSailPropulsion,
                null,
                hasMotorSurge
                    ? $"MOTOR_SURGE_AUTHORITY:{cap.PositiveSurgeAuthority:F1}N"
                    : hasWindSailPropulsion
                        ? "WIND_DEPENDENT_SAIL_PROPULSION_NO_MOTOR"
                        : "NO_DIRECT_SURGE_THRUST_OR_TILT_OUTER_LOOP");

            bool verticalControlled = act.Enabled && hasVerticalThruster &&
                (medium == SimMediumKind.Air ? maxPosHeaveN > 1e-3 : (hasReversibleVerticalThruster || maxPosHeaveN > 1e-3));
            var vertMotion = new PlatformCapabilityStatus(
                "ControlledVerticalMotion",
                verticalControlled,
                null,
                verticalControlled
                    ? (medium == SimMediumKind.Air
                        ? $"AERIAL_UPWARD_LIFT_WITH_GRAVITY_DESCENT:{maxPosHeaveN:F1}N"
                        : $"VERTICAL_THRUSTER_HEAVE:{maxPosHeaveN:F1}N")
                    : "NO_VERTICAL_THRUST_AUTHORITY");

            var headChange = new PlatformCapabilityStatus(
                "ControlledHeadingChange",
                hasYawMoment,
                null,
                cap.CanGenerateYawMoment
                    ? $"THRUSTER_YAW_MOMENT:{maxYawNm:F2}Nm"
                    : act.HasRudderAuthority
                        ? "RUDDER_HYDRODYNAMIC_YAW_REQUIRES_STEERAGE_SPEED"
                        : "NO_YAW_MOMENT_AUTHORITY:CHECK_THRUSTER_GEOMETRY_OR_REACTION_TORQUE");

            bool canStationKeep = profileHorizObs && hasMotorSurge && hasYawMoment && !hasWindSailPropulsion;
            var stationKeep = new PlatformCapabilityStatus(
                "StationKeeping",
                canStationKeep,
                liveHoriz.HasValue && liveYaw.HasValue ? (liveHoriz.Value && liveYaw.Value) : null,
                canStationKeep
                    ? (medium == SimMediumKind.Air ? "AERIAL_HOVER_STATION_KEEPING" : "MOTORIZED_POSITION_HOLD")
                    : hasWindSailPropulsion
                        ? "PURE_SAILBOAT_CANNOT_HOLD_FIXED_STATION_WITHOUT_THRUSTER"
                        : !profileHorizObs
                            ? "NO_HORIZONTAL_POSITION_OBSERVABILITY"
                            : "MISSING_SURGE_OR_YAW_AUTHORITY");

            var windProp = new PlatformCapabilityStatus(
                "WindPropulsion",
                hasWindSailPropulsion,
                null,
                hasWindSailPropulsion ? "SAIL_AND_RUDDER_WIND_PROPULSION" : "NOT_WIND_PROPELLED");

            var groundLoc = new PlatformCapabilityStatus(
                "GroundLocomotion",
                hasGroundLocomotion,
                null,
                hasGroundLocomotion ? "GROUND_TRACTION_AND_LATERAL_TIRE_GRIP" : "NOT_GROUND_VEHICLE");

            var aerialLift = new PlatformCapabilityStatus(
                "AerialLift",
                hasAerialLift,
                null,
                hasAerialLift ? $"UPWARD_ROTOR_LIFT:{maxPosHeaveN:F1}N" : "NOT_AERIAL_LIFT_VEHICLE");

            bool nav3D = profileHorizObs && profileVertObs && profileImuObs &&
                (hasMotorSurge || hasWindSailPropulsion) && verticalControlled && hasYawMoment;
            bool? live3D = liveHoriz.HasValue && liveVert.HasValue && liveYaw.HasValue
                ? (liveHoriz.Value && liveVert.Value && liveYaw.Value)
                : null;
            var nav3DStatus = new PlatformCapabilityStatus(
                "ThreeDimensionalNavigation",
                nav3D,
                live3D,
                nav3D
                    ? (live3D == false ? "LIVE_3D_OBSERVABILITY_INCOMPLETE" : "FULL_XYZ_OBSERVABLE_AND_ACTUATED")
                    : BuildNav3DMissingReason(profileHorizObs, profileVertObs, profileImuObs, hasMotorSurge || hasWindSailPropulsion, verticalControlled, hasYawMoment));

            var windSensor = sens.Enabled
                ? sens.Sensors.FirstOrDefault(s => s.IsEnabled && s.Tags.TryGetValue("role", out var role) &&
                    role.Contains("anemometer", StringComparison.OrdinalIgnoreCase))
                : null;

            var notes = new List<string>();
            if (medium == SimMediumKind.Air && hasAerialLift)
                notes.Add("MULTIROTOR_HOVER_AND_VERTICAL_FLIGHT_ONLY:FIXED_WING_TRANSITION_STALL_UNMODELED");
            if (hasWindSailPropulsion)
                notes.Add("PURE_WIND_SAILBOAT:NO_MOTOR_THRUST_REQUIRES_WIND_AND_STEERAGE_SPEED");
            if (medium == SimMediumKind.Underwater && !profileHorizObs)
                notes.Add("UNDERWATER_NO_GNSS_OR_DVL:DEPTH_AND_HEADING_ONLY_UNTIL_HORIZONTAL_LOCALIZATION_ADDED");

            return new PlatformCapabilityReport(
                ProfileId: profile.Identity.ProfileId,
                VehicleId: profile.Identity.VehicleId,
                PlatformKind: profile.Identity.PlatformKind,
                Medium: medium,
                HorizontalPositionObservable: horizObs,
                VerticalPositionObservable: vertObs,
                AttitudeObservable: attObs,
                HeadingObservable: headObs,
                ControlledForwardMotion: fwdMotion,
                ControlledVerticalMotion: vertMotion,
                ControlledHeadingChange: headChange,
                StationKeeping: stationKeep,
                WindPropulsion: windProp,
                GroundLocomotion: groundLoc,
                AerialLift: aerialLift,
                ThreeDimensionalNavigation: nav3DStatus,
                MaxPositiveSurgeN: cap.PositiveSurgeAuthority,
                MaxPositiveHeaveN: maxPosHeaveN,
                MaxYawAuthorityNm: maxYawNm,
                Notes: notes)
            {
                WindObservable = new PlatformCapabilityStatus("WindObservable", windSensor is not null, null,
                    windSensor is not null ? "WIND_SENSOR_ENABLED" : "NO_WIND_SENSOR"),
                WindSensorId = windSensor?.Id,
                SailNoGoHalfAngleDeg = hasWindSailPropulsion && profile.Physical.Tags.TryGetValue("noGoHalfAngleDeg", out var noGo) &&
                    double.TryParse(noGo, NumberStyles.Float, CultureInfo.InvariantCulture, out var noGoDeg) && noGoDeg is > 0.0 and < 90.0
                    ? noGoDeg : null
            };
        }

        private static string BuildNav3DMissingReason(
            bool horizObs, bool vertObs, bool imuObs, bool fwd, bool vert, bool yaw)
        {
            var missing = new List<string>();
            if (!horizObs) missing.Add("HorizontalPositionObservable");
            if (!vertObs) missing.Add("VerticalPositionObservable");
            if (!imuObs) missing.Add("HeadingObservable");
            if (!fwd) missing.Add("ControlledForwardMotion");
            if (!vert) missing.Add("ControlledVerticalMotion");
            if (!yaw) missing.Add("ControlledHeadingChange");
            return "MISSING:" + string.Join("+", missing);
        }
    }
}
