using System;
using System.Collections.Generic;
using Hydronom.Core.Vehicles;

namespace Hydronom.Simulation.Commissioning;

public sealed record CandidateExperimentDefinition(
    string ExperimentId,
    string Objective,
    string TaskName,
    double TargetX,
    double TargetY,
    double TargetZ,
    double DurationSeconds,
    double EstimatedEnergyWh,
    double UncertaintyRiskScore,
    string TargetParameterGroup,
    bool Eligible,
    string EligibilityReason,
    bool PassiveLogsCheckedFirst);

/// <summary>
/// HYD-AC-12: Vehicle-family-aware candidate experiment library across all 5 families
/// (Mavera USV, Derun UUV, ARAZİ UGV, Demirağ VTOL, Yelkin Sailboat).
/// Distinguishes eligible vs ineligible experiments honestly using VehicleProfile capabilities,
/// sensors, and regime constraints (never runs motor thrust experiments on a motorless sailboat,
/// never runs GNSS waypoint experiments on a GPS-less underwater UUV, never runs out-of-regime VTOL).
/// </summary>
public sealed class FamilyExperimentLibrary
{
    public IReadOnlyList<CandidateExperimentDefinition> BuildCandidates(
        VehicleProfile profile,
        bool passiveLogsAlreadySufficient = false,
        double ambientWindMps = 0.0,
        bool vtolInHoverOrCruiseEnvelope = true)
    {
        ArgumentNullException.ThrowIfNull(profile);

        bool hasThruster = profile.Actuation.HasAnyActiveThruster;
        bool hasSail = profile.Actuation.HasSailAuthority;
        bool hasRudder = profile.Actuation.HasRudderAuthority;
        bool hasGps = profile.Sensors.Enabled && profile.Sensors.HasGps;
        bool hasDepth = profile.Sensors.Enabled && profile.Sensors.HasDepthSensor;
        bool hasImu = profile.Sensors.Enabled && profile.Sensors.HasImu;
        bool isAerial = profile.Identity.PlatformKind == VehiclePlatformKind.AerialVehicle;
        bool isUnderwater = profile.Identity.PlatformKind == VehiclePlatformKind.UnderwaterVehicle;
        bool isGround = profile.Identity.PlatformKind == VehiclePlatformKind.GroundVehicle;

        var list = new List<CandidateExperimentDefinition>();

        // 1. Differential Yaw / Heading Step Identification
        bool yawEligible = !passiveLogsAlreadySufficient && hasImu && (hasThruster || (hasRudder && Math.Abs(ambientWindMps) >= 1.0)) && (!isAerial || vtolInHoverOrCruiseEnvelope);
        string yawReason = passiveLogsAlreadySufficient ? "PASSIVE_LOGS_SUFFICIENT"
            : (!hasImu ? "MISSING_IMU"
                : (!hasThruster && (!hasRudder || Math.Abs(ambientWindMps) < 1.0) ? "INSUFFICIENT_YAW_OR_WIND_AUTHORITY"
                    : (isAerial && !vtolInHoverOrCruiseEnvelope ? "VTOL_OUTSIDE_FLIGHT_REGIME" : "ELIGIBLE")));
        list.Add(new CandidateExperimentDefinition(
            "exp_yaw_heading_step", "Identify yaw inertia and rudder/differential torque balance",
            "HeadingHold", 0.0, 30.0, isUnderwater ? -1.0 : 0.0,
            DurationSeconds: 2.0, EstimatedEnergyWh: hasThruster ? 0.08 : 0.01, UncertaintyRiskScore: 0.15,
            TargetParameterGroup: "yaw_dynamics", Eligible: yawEligible, EligibilityReason: yawReason, PassiveLogsCheckedFirst: true));

        // 2. Longitudinal Surge / Cruise Step Identification (requires motor thrust + GNSS)
        bool surgeEligible = !passiveLogsAlreadySufficient && hasThruster && hasGps && (!isAerial || vtolInHoverOrCruiseEnvelope);
        string surgeReason = passiveLogsAlreadySufficient ? "PASSIVE_LOGS_SUFFICIENT"
            : (!hasThruster ? "MOTORLESS_VEHICLE_NO_SURGE_THRUSTER"
                : (!hasGps ? "NO_GNSS_POSITION_REFERENCE"
                    : (isAerial && !vtolInHoverOrCruiseEnvelope ? "VTOL_OUTSIDE_FLIGHT_REGIME" : "ELIGIBLE")));
        list.Add(new CandidateExperimentDefinition(
            "exp_surge_drag_step", "Identify surge drag and thrust-to-mass ratio",
            "GoToPoint", 20.0, 0.0, 0.0,
            DurationSeconds: 2.5, EstimatedEnergyWh: 0.12, UncertaintyRiskScore: 0.20,
            TargetParameterGroup: "surge_dynamics", Eligible: surgeEligible, EligibilityReason: surgeReason, PassiveLogsCheckedFirst: true));

        // 3. Underwater Depth / Heave Step Identification (UUV only with depth sensor)
        bool depthEligible = !passiveLogsAlreadySufficient && isUnderwater && hasDepth && hasThruster;
        string depthReason = passiveLogsAlreadySufficient ? "PASSIVE_LOGS_SUFFICIENT"
            : (!isUnderwater ? "NOT_UNDERWATER_PLATFORM" : (!hasDepth ? "MISSING_DEPTH_SENSOR" : "ELIGIBLE"));
        list.Add(new CandidateExperimentDefinition(
            "exp_uuv_depth_heave_step", "Identify heave damping, vertical delay, and buoyancy offset",
            "DepthHold", 0.0, 0.0, -2.5,
            DurationSeconds: 3.0, EstimatedEnergyWh: 0.10, UncertaintyRiskScore: 0.25,
            TargetParameterGroup: "heave_buoyancy", Eligible: depthEligible, EligibilityReason: depthReason, PassiveLogsCheckedFirst: true));

        // 4. Sailboat Wind-Polar & Rudder Tack Identification (Sailboat only with wind)
        bool sailEligible = !passiveLogsAlreadySufficient && hasSail && hasRudder && Math.Abs(ambientWindMps) >= 1.0;
        string sailReason = passiveLogsAlreadySufficient ? "PASSIVE_LOGS_SUFFICIENT"
            : (!hasSail ? "NO_SAIL_AUTHORITY" : (Math.Abs(ambientWindMps) < 1.0 ? "INSUFFICIENT_AMBIENT_WIND" : "ELIGIBLE"));
        list.Add(new CandidateExperimentDefinition(
            "exp_sail_wind_polar_step", "Identify apparent wind angle response and keel/rudder yaw authority",
            "HeadingHold", 20.0, 20.0, 0.0,
            DurationSeconds: 2.5, EstimatedEnergyWh: 0.01, UncertaintyRiskScore: 0.12,
            TargetParameterGroup: "sail_aerodynamics", Eligible: sailEligible, EligibilityReason: sailReason, PassiveLogsCheckedFirst: true));

        // 5. Ground Wheel-Slip & Skid-Steer Calibration (UGV only)
        bool ugvEligible = !passiveLogsAlreadySufficient && isGround && hasThruster && hasGps;
        string ugvReason = passiveLogsAlreadySufficient ? "PASSIVE_LOGS_SUFFICIENT"
            : (!isGround ? "NOT_GROUND_VEHICLE" : (!hasGps ? "MISSING_INDEPENDENT_GNSS_FOR_SLIP" : "ELIGIBLE"));
        list.Add(new CandidateExperimentDefinition(
            "exp_ugv_skid_slip_check", "Compare wheel odometry against independent GNSS for slip ratio",
            "GoToPoint", 15.0, 0.0, 0.0,
            DurationSeconds: 2.0, EstimatedEnergyWh: 0.09, UncertaintyRiskScore: 0.10,
            TargetParameterGroup: "ground_slip", Eligible: ugvEligible, EligibilityReason: ugvReason, PassiveLogsCheckedFirst: true));

        // 6. VTOL Hover-to-Cruise Regime Probe (Aerial VTOL only inside approved regime)
        bool vtolEligible = !passiveLogsAlreadySufficient && isAerial && hasThruster && vtolInHoverOrCruiseEnvelope;
        string vtolReason = passiveLogsAlreadySufficient ? "PASSIVE_LOGS_SUFFICIENT"
            : (!isAerial ? "NOT_AERIAL_VTOL" : (!vtolInHoverOrCruiseEnvelope ? "OUTSIDE_APPROVED_FLIGHT_REGIME" : "ELIGIBLE"));
        list.Add(new CandidateExperimentDefinition(
            "exp_vtol_cruise_regime_probe", "Verify quad-plane pusher/lift regime response inside SIL flight envelope",
            "GoToPoint", 20.0, 15.0, 3.0,
            DurationSeconds: 2.0, EstimatedEnergyWh: 0.18, UncertaintyRiskScore: 0.30,
            TargetParameterGroup: "vtol_regime", Eligible: vtolEligible, EligibilityReason: vtolReason, PassiveLogsCheckedFirst: true));

        return list;
    }
}
