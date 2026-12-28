using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Missions;

public sealed record GroundSteeringBinding(
    GroundVehicleDriveMode ConfiguredMode,
    double WheelRadiusM,
    double TrackWidthM,
    double WheelbaseM,
    double MinTurningRadiusM);

public sealed record WheelSlipOdometryResult(
    bool SlipDetected,
    bool ContactValid,
    double SlipRatio,
    double UpdatedOdometryConfidence,
    double CreditedDistanceM,
    string ReasonCode);

public enum GroundCorridorOutcome
{
    CompletedWithinCorridor = 0,
    BlockedDeadEndSafeWaitOrReplan = 1,
    FailedBoundaryViolation = 2,
    FailedCollision = 3
}

public sealed record GroundCorridorReport(
    GroundCorridorOutcome Outcome,
    double MaxSweptLateralExtentM,
    double CorridorHalfWidthM,
    double RequiredStoppingDistanceM,
    int ContactCount,
    string ReasonCode);

public sealed record GroundMotionLossDecision(
    bool JamOrLossDetected,
    bool SafeStopCommanded,
    bool RestartAllowed,
    double CreditedProgressM,
    string ReasonCode);

/// <summary>
/// Platform-agnostic unmanned ground vehicle (UGV) steering validation, slip/odometry consistency,
/// swept-volume corridor verification, and motion-loss/jam evaluator (HYD-G01..G04).
/// </summary>
public static class GroundMissionEvaluator
{
    public static GroundSteeringBinding BindAndValidateSteeringMode(
        VehicleProfile profile,
        GroundVehicleDriveMode requestedMode)
    {
        ArgumentNullException.ThrowIfNull(profile);
        VehicleProfileValidator.ValidateAndThrow(profile);

        bool isAckermann = profile.Physical.Tags.TryGetValue("driveGeometry", out var dg) &&
                           dg.Contains("ackermann", StringComparison.OrdinalIgnoreCase);
        var configured = isAckermann ? GroundVehicleDriveMode.Ackermann : GroundVehicleDriveMode.DifferentialDrive;

        if (requestedMode != configured)
        {
            throw new InvalidOperationException(
                $"UNSELECTED_STEERING_MODE_REJECTED: Profile '{profile.ProfileId}' configures '{configured}', rejected '{requestedMode}'.");
        }

        double trackWidth = profile.Physical.Tags.TryGetValue("trackWidthM", out var tw) && double.TryParse(tw, System.Globalization.CultureInfo.InvariantCulture, out var twVal)
            ? twVal : 0.65;
        double wheelbase = profile.Physical.Tags.TryGetValue("wheelbaseM", out var wb) && double.TryParse(wb, System.Globalization.CultureInfo.InvariantCulture, out var wbVal)
            ? wbVal : 0.85;

        return new GroundSteeringBinding(
            ConfiguredMode: configured,
            WheelRadiusM: 0.16,
            TrackWidthM: trackWidth,
            WheelbaseM: wheelbase,
            MinTurningRadiusM: configured == GroundVehicleDriveMode.Ackermann ? Math.Max(1.5, wheelbase * 2.2) : 0.0);
    }

    /// <summary>
    /// Compares wheel encoder speed with external GNSS/IMU ground speed (HYD-G02).
    /// Spinning wheels in place NEVER count as real distance traveled!
    /// </summary>
    public static WheelSlipOdometryResult EvaluateSlipAndOdometry(
        double encoderSpeedMps,
        double externalGroundSpeedMps,
        double dtSeconds,
        double groundNormalForceN,
        double terrainSlopeRad,
        double imuPitchRad,
        double priorConfidence = 0.95)
    {
        bool contactValid = groundNormalForceN > 1.0;
        if (!contactValid)
        {
            return new WheelSlipOdometryResult(
                SlipDetected: true,
                ContactValid: false,
                SlipRatio: 1.0,
                UpdatedOdometryConfidence: 0.05,
                CreditedDistanceM: 0.0,
                ReasonCode: "INVALID_GROUND_CONTACT_ZERO_ODOMETRY");
        }

        double absEnc = Math.Abs(encoderSpeedMps);
        double absExt = Math.Abs(externalGroundSpeedMps);
        double denom = Math.Max(absEnc, Math.Max(absExt, 0.1));
        double slipRatio = Math.Clamp(Math.Abs(absEnc - absExt) / denom, 0.0, 1.0);
        bool wheelSpinInPlace = absEnc > 0.25 && absExt < 0.05;
        bool slipDetected = wheelSpinInPlace || slipRatio > 0.35;

        // Slope sign mismatch check (body pitch should match terrain slope sign within tolerance)
        bool slopeSignMismatch = Math.Abs(terrainSlopeRad) > 0.10 && Math.Sign(imuPitchRad) != 0 &&
                                 Math.Sign(-imuPitchRad) != Math.Sign(terrainSlopeRad) && Math.Abs(imuPitchRad + terrainSlopeRad) > 0.25;

        double updatedConf = slipDetected
            ? Math.Max(0.10, priorConfidence * (1.0 - 0.85 * slipRatio))
            : Math.Min(0.98, priorConfidence + 0.05);

        // Hard invariant: spinning wheel in place credits ZERO distance; under slip credit only verified external ground motion!
        double creditedDist = wheelSpinInPlace
            ? 0.0
            : (slipDetected ? absExt * dtSeconds : Math.Min(absEnc, absExt) * dtSeconds);

        string reason = wheelSpinInPlace
            ? "WHEEL_SPIN_IN_PLACE_ZERO_DISTANCE_CREDITED"
            : slopeSignMismatch
                ? "SLOPE_SIGN_ANOMALY_OBSERVED"
                : slipDetected
                    ? $"EXCESSIVE_SLIP_CONFIDENCE_DEGRADED(ratio={slipRatio:F2})"
                    : "NOMINAL_TRACTION";

        return new WheelSlipOdometryResult(slipDetected, contactValid, slipRatio, updatedConf, creditedDist, reason);
    }

    public static GroundCorridorReport EvaluateCorridorRun(
        IReadOnlyList<Vec3> pathWorldM,
        double vehicleHalfWidthM,
        double corridorHalfWidthM,
        double cruiseSpeedMps,
        double surfaceFrictionMu,
        CollisionWorld3D obstacles,
        double vehicleCollisionRadiusM,
        bool deadEndBlockedAhead)
    {
        double stoppingDist = (cruiseSpeedMps * cruiseSpeedMps) / Math.Max(0.1, 2.0 * surfaceFrictionMu * 9.80665);
        double maxSweptY = 0.0;
        int contacts = 0;

        foreach (var p in pathWorldM)
        {
            double swept = Math.Abs(p.Y) + vehicleHalfWidthM;
            if (swept > maxSweptY) maxSweptY = swept;
            contacts += obstacles.DetectContacts(Collider3D.Sphere("ugv", p, vehicleCollisionRadiusM)).Count;
        }

        if (contacts > 0)
            return new GroundCorridorReport(GroundCorridorOutcome.FailedCollision, maxSweptY, corridorHalfWidthM, stoppingDist, contacts, "FAILED_OBSTACLE_COLLISION");
        if (maxSweptY > corridorHalfWidthM + 1e-6)
            return new GroundCorridorReport(GroundCorridorOutcome.FailedBoundaryViolation, maxSweptY, corridorHalfWidthM, stoppingDist, 0, "FAILED_SWEPT_VOLUME_OUTSIDE_CORRIDOR");
        if (deadEndBlockedAhead)
            return new GroundCorridorReport(GroundCorridorOutcome.BlockedDeadEndSafeWaitOrReplan, maxSweptY, corridorHalfWidthM, stoppingDist, 0, "DEAD_END_SAFE_WAIT_OR_REPLAN");

        return new GroundCorridorReport(GroundCorridorOutcome.CompletedWithinCorridor, maxSweptY, corridorHalfWidthM, stoppingDist, 0, "CORRIDOR_COMPLETED_CLEAN");
    }

    /// <summary>
    /// Detects encoder freeze, single-wheel fault, or blocked-passage jam without ever fabricating progress
    /// from commanded speed (HYD-G04).
    /// </summary>
    public static GroundMotionLossDecision EvaluateMotionLoss(
        double commandedSpeedMps,
        double encoderSpeedMps,
        double externalSpeedMps,
        bool singleWheelFault,
        bool passageBlocked,
        bool operatorClearedFaultAndVerifiedFreePath)
    {
        bool encoderFrozen = Math.Abs(commandedSpeedMps) > 0.3 && Math.Abs(encoderSpeedMps) < 1e-4;
        bool jammed = Math.Abs(commandedSpeedMps) > 0.3 && Math.Abs(externalSpeedMps) < 0.03;
        bool loss = encoderFrozen || jammed || singleWheelFault || passageBlocked;

        // Hard invariant: NEVER fabricate progress from commandedSpeedMps!
        double creditedProgress = (!encoderFrozen && !jammed) ? Math.Abs(externalSpeedMps) : 0.0;
        bool safeStop = loss;
        bool restartAllowed = !loss || (!singleWheelFault && !passageBlocked && operatorClearedFaultAndVerifiedFreePath);

        string reason = singleWheelFault
            ? "SINGLE_WHEEL_FAULT_SAFE_STOP"
            : encoderFrozen
                ? "ENCODER_FROZEN_NO_COMMANDED_PROGRESS_FABRICATION"
                : passageBlocked || jammed
                    ? "PASSAGE_BLOCKED_JAM_DETECTED_SAFE_STOP"
                    : "NOMINAL_MOTION";

        return new GroundMotionLossDecision(loss, safeStop, restartAllowed, creditedProgress, reason);
    }
}
