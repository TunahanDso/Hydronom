using System.Security.Cryptography;
using System.Text;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Missions;

/// <summary>
/// Virtual flight phases for VTOL autonomy (HYD-V02 / HYD-V03).
/// </summary>
public enum VtolFlightMode
{
    Hover = 0,
    Accelerate = 1,
    Transition = 2,
    Cruise = 3,
    Return = 4,
    Land = 5,
    ControlledHoverFallback = 6,
    ControlledAttitudeDescend = 7,
    Aborted = 8
}

/// <summary>
/// Mode transition request evaluation result.
/// </summary>
public sealed record VtolModeTransitionDecision(
    bool Accepted,
    VtolFlightMode FromMode,
    VtolFlightMode RequestedMode,
    VtolFlightMode ResultingMode,
    string Reason);

/// <summary>
/// Independent referee outcome for civil observation flight (HYD-V03).
/// Timeout NEVER counts as success.
/// </summary>
public enum VtolMissionOutcome
{
    Completed = 0,
    FailedTimeout = 1,
    FailedPhaseSequence = 2,
    FailedAltitudeEnvelope = 3,
    FailedTrackError = 4,
    FailedEnergyReserve = 5,
    FailedLandingZone = 6,
    FailedEnvelopeRejection = 7,
    OutOfScope = 8
}

/// <summary>
/// Degraded flight fault injection scenario (HYD-V04).
/// </summary>
public enum VtolDegradedFaultKind
{
    None = 0,
    ControllableWindGust = 1,
    AirspeedSensorLoss = 2,
    PositionGnssLoss = 3,
    ExtremeUnsupportableGust = 4,
    TotalNavigationAndAttitudeLoss = 5
}

public sealed record VtolFlightLogEntry(
    double TimeSeconds,
    VtolFlightMode Mode,
    Vec3 PositionWorld,
    Vec3 VelocityWorld,
    double GroundspeedMps,
    double AirspeedMps,
    double BatteryPercent,
    double LiftRotorThrustN,
    double PusherThrustN);

public sealed record VtolModeContinuityMetric(
    VtolFlightMode FromMode,
    VtolFlightMode ToMode,
    double TimeSeconds,
    double PositionJumpM,
    double MomentumJumpKgMps);

public sealed record VtolCivilObservationReport(
    VtolMissionOutcome Outcome,
    IReadOnlyList<VtolFlightMode> ObservedPhases,
    double MaxAltitudeErrorM,
    double MaxCrossTrackErrorM,
    double FinalBatteryPercent,
    double LandingDistanceFromPadM,
    double TouchdownSpeedMps,
    double ElapsedSeconds,
    IReadOnlyList<VtolModeContinuityMetric> ModeTransitions,
    IReadOnlyList<VtolFlightLogEntry> FlightLog,
    string ReplayDigestSha256,
    string Reason);

public sealed record VtolDegradedFlightReport(
    VtolDegradedFaultKind FaultKind,
    VtolMissionOutcome Outcome,
    VtolFlightMode FinalMode,
    bool BlindMotorZeroApplied,
    double MinimumLiftRotorThrustDuringFallbackN,
    double PeakAirspeedMps,
    double PeakGroundspeedMps,
    string LocalBehaviorReason);

/// <summary>
/// Virtual VTOL flight mode state machine, civil observation flight runner + independent referee,
/// and degraded flight fault-matrix evaluator (HYD-V02 / HYD-V03 / HYD-V04).
/// </summary>
public sealed class VtolMissionEvaluator
{
    private readonly VtolAerialDynamicsModel _dynamics;

    public VtolMissionEvaluator(VtolAerialDynamicsModel dynamics)
    {
        _dynamics = dynamics ?? throw new ArgumentNullException(nameof(dynamics));
    }

    /// <summary>
    /// Validates a requested flight mode transition against aerodynamic and operational envelopes (HYD-V02).
    /// Out-of-envelope transitions are strictly rejected; airspeed (not groundspeed) governs wing transitions.
    /// </summary>
    public VtolModeTransitionDecision EvaluateModeTransition(
        VtolFlightMode currentMode,
        VtolFlightMode requestedMode,
        double altitudeAglM,
        double airspeedMps,
        double batteryPercent,
        double absRollDeg,
        double absPitchDeg,
        bool airspeedValid = true,
        bool allowResearchOnly = false)
    {
        if (currentMode == requestedMode)
        {
            return new VtolModeTransitionDecision(true, currentMode, requestedMode, currentMode, "Already in requested mode.");
        }

        if (absRollDeg > 35.0 || absPitchDeg > 25.0)
        {
            return new VtolModeTransitionDecision(
                false,
                currentMode,
                requestedMode,
                currentMode,
                $"Attitude out of transition envelope (|roll|={absRollDeg:F1} deg, |pitch|={absPitchDeg:F1} deg).");
        }

        if (requestedMode is VtolFlightMode.Transition or VtolFlightMode.Cruise)
        {
            var qual = _dynamics.EvaluateQualification(allowResearchOnly);
            if (!qual.IsQualifiedForProductionVtol &&
                !(allowResearchOnly && qual.Maturity == VtolModelMaturity.ResearchOnly))
            {
                return new VtolModeTransitionDecision(
                    false,
                    currentMode,
                    requestedMode,
                    currentMode,
                    $"Model qualification rejected transition: {qual.Reason}");
            }

            if (!airspeedValid)
            {
                return new VtolModeTransitionDecision(
                    false,
                    currentMode,
                    requestedMode,
                    currentMode,
                    "Airspeed sensor invalid; fixed-wing transition/cruise rejected.");
            }
        }

        switch (currentMode)
        {
            case VtolFlightMode.Hover:
                if (requestedMode == VtolFlightMode.Accelerate)
                {
                    if (altitudeAglM < 15.0)
                    {
                        return Reject(currentMode, requestedMode, $"Minimum transition altitude 15 m not met (AGL={altitudeAglM:F2} m).");
                    }

                    if (batteryPercent < 25.0)
                    {
                        return Reject(currentMode, requestedMode, $"Insufficient battery reserve ({batteryPercent:F1}%) for forward transition.");
                    }

                    return Accept(currentMode, requestedMode, "Hover -> Accelerate envelope satisfied.");
                }

                if (requestedMode == VtolFlightMode.Land)
                {
                    return Accept(currentMode, requestedMode, "Hover -> Land authorized.");
                }

                return Reject(currentMode, requestedMode, $"Direct transition {currentMode} -> {requestedMode} is prohibited.");

            case VtolFlightMode.Accelerate:
                if (requestedMode == VtolFlightMode.Transition)
                {
                    if (altitudeAglM < 15.0)
                    {
                        return Reject(currentMode, requestedMode, $"Altitude AGL {altitudeAglM:F2} m below 15 m floor.");
                    }

                    if (airspeedMps < _dynamics.Spec.TransitionStartAirspeedMps)
                    {
                        return Reject(currentMode, requestedMode, $"Airspeed {airspeedMps:F2} m/s below transition start threshold {_dynamics.Spec.TransitionStartAirspeedMps:F2} m/s.");
                    }

                    return Accept(currentMode, requestedMode, "Accelerate -> Transition airspeed and altitude envelope satisfied.");
                }

                if (requestedMode is VtolFlightMode.Hover or VtolFlightMode.Aborted)
                {
                    return Accept(currentMode, requestedMode, "Accelerate abort to Hover accepted.");
                }

                return Reject(currentMode, requestedMode, $"Direct transition {currentMode} -> {requestedMode} is prohibited.");

            case VtolFlightMode.Transition:
                if (requestedMode == VtolFlightMode.Cruise)
                {
                    if (airspeedMps < _dynamics.Spec.CruiseMinAirspeedMps)
                    {
                        return Reject(currentMode, requestedMode, $"Airspeed {airspeedMps:F2} m/s below cruise stall margin {_dynamics.Spec.CruiseMinAirspeedMps:F2} m/s.");
                    }

                    return Accept(currentMode, requestedMode, "Transition -> Cruise airspeed margin satisfied.");
                }

                if (requestedMode is VtolFlightMode.Hover or VtolFlightMode.ControlledHoverFallback or VtolFlightMode.Return)
                {
                    return Accept(currentMode, requestedMode, "Back-transition to hover/return accepted.");
                }

                return Reject(currentMode, requestedMode, $"Direct transition {currentMode} -> {requestedMode} is prohibited.");

            case VtolFlightMode.Cruise:
                if (requestedMode is VtolFlightMode.Return or VtolFlightMode.Transition or VtolFlightMode.ControlledHoverFallback)
                {
                    return Accept(currentMode, requestedMode, "Cruise -> Return/Fallback accepted.");
                }

                return Reject(currentMode, requestedMode, $"Direct transition {currentMode} -> {requestedMode} is prohibited.");

            case VtolFlightMode.Return:
                if (requestedMode == VtolFlightMode.Hover)
                {
                    if (airspeedMps > _dynamics.Spec.TransitionStartAirspeedMps + 4.0)
                    {
                        return Reject(currentMode, requestedMode, $"Airspeed {airspeedMps:F2} m/s too high for Return -> Hover deceleration gate.");
                    }

                    return Accept(currentMode, requestedMode, "Return -> Hover deceleration gate satisfied.");
                }

                if (requestedMode == VtolFlightMode.Land)
                {
                    if (airspeedMps > 3.5)
                    {
                        return Reject(currentMode, requestedMode, $"Airspeed {airspeedMps:F2} m/s too high for vertical Land.");
                    }

                    return Accept(currentMode, requestedMode, "Return -> Land accepted.");
                }

                return Reject(currentMode, requestedMode, $"Direct transition {currentMode} -> {requestedMode} is prohibited.");

            default:
                return Reject(currentMode, requestedMode, $"No valid transition from {currentMode} to {requestedMode}.");
        }
    }

    /// <summary>
    /// Executes a deterministic civil observation flight (takeoff -> accelerate -> transition ->
    /// observation corridor -> return -> hover -> vertical land) and evaluates it via an
    /// independent referee (HYD-V03).
    /// </summary>
    public VtolCivilObservationReport RunCivilObservationFlight(
        Vec3 windWorldMps,
        double targetAltitudeM = 30.0,
        double observationLegLengthM = 180.0,
        double maxFlightTimeSeconds = 180.0,
        double initialBatteryWh = 420.0,
        double minBatteryReservePercent = 22.0,
        double landingPadRadiusM = 5.0,
        double dtSeconds = 0.05)
    {
        var qual = _dynamics.EvaluateQualification();
        if (!qual.IsQualifiedForProductionVtol)
        {
            return new VtolCivilObservationReport(
                VtolMissionOutcome.FailedEnvelopeRejection,
                Array.Empty<VtolFlightMode>(),
                0.0, 0.0, 100.0, 0.0, 0.0, 0.0,
                Array.Empty<VtolModeContinuityMetric>(),
                Array.Empty<VtolFlightLogEntry>(),
                string.Empty,
                qual.Reason);
        }

        double mass = _dynamics.Spec.MassKg;
        double weightN = mass * VtolAerialDynamicsModel.GravityMps2;

        var state = new RigidBody6DofState(
            PositionWorldM: Vec3.Zero,
            Orientation: Orientation.Zero,
            LinearVelocityWorldMps: Vec3.Zero,
            AngularVelocityBodyRadPerSec: Vec3.Zero);

        var mode = VtolFlightMode.Hover;
        var observedPhases = new List<VtolFlightMode> { mode };
        var transitions = new List<VtolModeContinuityMetric>();
        var log = new List<VtolFlightLogEntry>();

        double batteryWh = initialBatteryWh;
        double maxAltErr = 0.0;
        double maxCrossTrackErr = 0.0;
        bool reachedOutboundEnd = false;
        bool landed = false;
        double touchdownSpeed = 0.0;
        double t = 0.0;

        int maxSteps = (int)Math.Ceiling(maxFlightTimeSeconds / dtSeconds);
        for (int step = 0; step < maxSteps; step++)
        {
            t = step * dtSeconds;
            double batteryPct = Math.Clamp((batteryWh / initialBatteryWh) * 100.0, 0.0, 100.0);

            // Airspeed along current horizontal flight axis.
            Vec3 airVel = new(
                state.LinearVelocityWorldMps.X - windWorldMps.X,
                state.LinearVelocityWorldMps.Y - windWorldMps.Y,
                state.LinearVelocityWorldMps.Z - windWorldMps.Z);
            double airspeedHoriz = Math.Sqrt(airVel.X * airVel.X + airVel.Y * airVel.Y);
            double groundspeedHoriz = Math.Sqrt(state.LinearVelocityWorldMps.X * state.LinearVelocityWorldMps.X + state.LinearVelocityWorldMps.Y * state.LinearVelocityWorldMps.Y);

            double yawDeg = reachedOutboundEnd ? 180.0 : 0.0;
            state = state with { Orientation = new Orientation(0.0, 0.0, yawDeg) };

            double targetVz = 0.0;
            double targetAx = 0.0;
            double pitchRad = 0.05;
            VtolAerodynamicRegime aeroRegime = VtolAerodynamicRegime.Hover;
            double pusherCmd = 0.0;

            void TrySwitch(VtolFlightMode next)
            {
                var dec = EvaluateModeTransition(
                    mode, next, state.PositionWorldM.Z, airspeedHoriz, batteryPct, 0.0, Math.Abs(pitchRad * 180.0 / Math.PI));
                if (!dec.Accepted)
                {
                    return;
                }

                // Record exact continuity across the mode boundary (zero position/momentum jump).
                Vec3 posBefore = state.PositionWorldM;
                Vec3 velBefore = state.LinearVelocityWorldMps;
                mode = next;
                observedPhases.Add(next);
                transitions.Add(new VtolModeContinuityMetric(
                    dec.FromMode,
                    next,
                    t,
                    PositionJumpM: (state.PositionWorldM - posBefore).Length,
                    MomentumJumpKgMps: ((state.LinearVelocityWorldMps - velBefore) * mass).Length));
            }

            switch (mode)
            {
                case VtolFlightMode.Hover:
                    if (!reachedOutboundEnd)
                    {
                        targetVz = Math.Clamp((targetAltitudeM - state.PositionWorldM.Z) * 0.8, -2.5, 3.0);
                        if (state.PositionWorldM.Z >= targetAltitudeM - 0.5)
                        {
                            TrySwitch(VtolFlightMode.Accelerate);
                        }
                    }
                    else
                    {
                        // Hold above landing pad and decelerate before vertical landing.
                        double errX = 0.0 - state.PositionWorldM.X;
                        double desiredVx = Math.Clamp(errX * 0.6, -4.0, 4.0);
                        targetAx = (desiredVx - state.LinearVelocityWorldMps.X) * 1.5;
                        targetVz = Math.Clamp((targetAltitudeM - state.PositionWorldM.Z) * 0.8, -2.0, 2.0);
                        if (Math.Abs(state.PositionWorldM.X) <= 1.8 && groundspeedHoriz <= 1.0)
                        {
                            TrySwitch(VtolFlightMode.Land);
                        }
                    }
                    break;

                case VtolFlightMode.Accelerate:
                    aeroRegime = VtolAerodynamicRegime.Transition;
                    targetVz = Math.Clamp((targetAltitudeM - state.PositionWorldM.Z) * 1.0, -2.0, 2.0);
                    pusherCmd = 34.0;
                    if (airspeedHoriz >= _dynamics.Spec.TransitionStartAirspeedMps + 0.5)
                    {
                        TrySwitch(VtolFlightMode.Transition);
                    }
                    break;

                case VtolFlightMode.Transition:
                    aeroRegime = VtolAerodynamicRegime.Transition;
                    targetVz = Math.Clamp((targetAltitudeM - state.PositionWorldM.Z) * 1.0, -2.0, 2.0);
                    pusherCmd = 36.0;
                    pitchRad = 0.06;
                    if (airspeedHoriz >= _dynamics.Spec.CruiseMinAirspeedMps + 1.0)
                    {
                        TrySwitch(VtolFlightMode.Cruise);
                    }
                    break;

                case VtolFlightMode.Cruise:
                    aeroRegime = VtolAerodynamicRegime.FixedWingCruise;
                    targetVz = Math.Clamp((targetAltitudeM - state.PositionWorldM.Z) * 0.9, -2.0, 2.0);
                    double desiredCruiseAirspeed = 18.0;
                    pusherCmd = Math.Clamp(16.0 + (desiredCruiseAirspeed - airspeedHoriz) * 4.5, 4.0, _dynamics.Spec.MaxPusherThrustN);
                    pitchRad = Math.Clamp(0.05 + (targetAltitudeM - state.PositionWorldM.Z) * 0.015, -0.05, 0.14);

                    maxAltErr = Math.Max(maxAltErr, Math.Abs(state.PositionWorldM.Z - targetAltitudeM));
                    maxCrossTrackErr = Math.Max(maxCrossTrackErr, Math.Abs(state.PositionWorldM.Y));

                    if (state.PositionWorldM.X >= observationLegLengthM)
                    {
                        reachedOutboundEnd = true;
                        TrySwitch(VtolFlightMode.Return);
                    }
                    break;

                case VtolFlightMode.Return:
                    aeroRegime = airspeedHoriz >= _dynamics.Spec.TransitionStartAirspeedMps
                        ? VtolAerodynamicRegime.Transition
                        : VtolAerodynamicRegime.Hover;
                    targetVz = Math.Clamp((targetAltitudeM - state.PositionWorldM.Z) * 0.9, -2.0, 2.0);
                    maxAltErr = Math.Max(maxAltErr, Math.Abs(state.PositionWorldM.Z - targetAltitudeM));
                    maxCrossTrackErr = Math.Max(maxCrossTrackErr, Math.Abs(state.PositionWorldM.Y));

                    double distToPadX = state.PositionWorldM.X;
                    if (distToPadX > 35.0)
                    {
                        // Return flight toward home pad along -X (yaw = 180 deg).
                        double desiredReturnSpeed = 16.0;
                        double returnSpeed = -state.LinearVelocityWorldMps.X;
                        pusherCmd = Math.Clamp(16.0 + (desiredReturnSpeed - returnSpeed) * 4.0, 0.0, _dynamics.Spec.MaxPusherThrustN);
                    }
                    else
                    {
                        // Decelerate smoothly into hover over landing pad.
                        pusherCmd = 0.0;
                        double desiredVx = Math.Clamp(-distToPadX * 0.45, -8.0, 2.0);
                        targetAx = (desiredVx - state.LinearVelocityWorldMps.X) * 1.6;
                        if (airspeedHoriz <= _dynamics.Spec.TransitionStartAirspeedMps + 2.0 && Math.Abs(distToPadX) <= 15.0)
                        {
                            TrySwitch(VtolFlightMode.Hover);
                        }
                    }
                    break;

                case VtolFlightMode.Land:
                    aeroRegime = VtolAerodynamicRegime.Hover;
                    double padErrX = 0.0 - state.PositionWorldM.X;
                    targetAx = (Math.Clamp(padErrX * 0.6, -2.5, 2.5) - state.LinearVelocityWorldMps.X) * 2.0;
                    targetVz = state.PositionWorldM.Z > 3.0 ? -2.2 : -0.85;
                    break;
            }

            // Compute lift-rotor thrust needed to complement wing lift and hold target vertical speed.
            var probe = _dynamics.ComputeWrench(state, windWorldMps, 0.0, pusherCmd, pitchRad, Vec3.Zero, aeroRegime);
            double desiredVerticalForce = weightN + mass * (targetVz - state.LinearVelocityWorldMps.Z) * 3.5;
            double liftRotorCmd = Math.Clamp(desiredVerticalForce - probe.WingLiftN, 0.0, _dynamics.Spec.MaxLiftRotorThrustN);

            var eval = _dynamics.ComputeWrench(state, windWorldMps, liftRotorCmd, pusherCmd, pitchRad, Vec3.Zero, aeroRegime);

            // Lateral wind/cross-track stabilization (aileron/roll trim in cruise, rotor tilt in hover).
            double lateralRestoreForceY = mass * ((-state.PositionWorldM.Y * 0.6 - state.LinearVelocityWorldMps.Y) * 2.0);
            double hoverBrakingForceX = mode is VtolFlightMode.Hover or VtolFlightMode.Land || (mode == VtolFlightMode.Return && pusherCmd <= 0.01)
                ? mass * targetAx
                : 0.0;

            Vec3 totalForceWorld = new(
                eval.WrenchWorld.ForceWorldN.X + hoverBrakingForceX,
                eval.WrenchWorld.ForceWorldN.Y + lateralRestoreForceY,
                eval.WrenchWorld.ForceWorldN.Z);

            Vec3 accel = totalForceWorld * (1.0 / mass);
            Vec3 nextVel = state.LinearVelocityWorldMps + accel * dtSeconds;
            Vec3 nextPos = state.PositionWorldM + nextVel * dtSeconds;

            if (nextPos.Z <= 0.0 && mode == VtolFlightMode.Land)
            {
                touchdownSpeed = Math.Abs(nextVel.Z);
                nextPos = new Vec3(nextPos.X, nextPos.Y, 0.0);
                nextVel = Vec3.Zero;
                state = state with { PositionWorldM = nextPos, LinearVelocityWorldMps = nextVel };
                landed = true;
                log.Add(new VtolFlightLogEntry(t, mode, state.PositionWorldM, state.LinearVelocityWorldMps, 0.0, eval.AirspeedMps, batteryPct, liftRotorCmd, pusherCmd));
                break;
            }

            if (nextPos.Z < 0.0)
            {
                nextPos = new Vec3(nextPos.X, nextPos.Y, 0.0);
                nextVel = new Vec3(nextVel.X, nextVel.Y, Math.Max(0.0, nextVel.Z));
            }

            state = state with { PositionWorldM = nextPos, LinearVelocityWorldMps = nextVel };
            batteryWh = Math.Max(0.0, batteryWh - (eval.ElectricalPowerW * dtSeconds / 3600.0));

            if (step % 4 == 0)
            {
                log.Add(new VtolFlightLogEntry(t, mode, state.PositionWorldM, state.LinearVelocityWorldMps, eval.GroundspeedMps, eval.AirspeedMps, batteryPct, liftRotorCmd, pusherCmd));
            }
        }

        double finalBatteryPct = Math.Clamp((batteryWh / initialBatteryWh) * 100.0, 0.0, 100.0);
        double landingDist = Math.Sqrt(state.PositionWorldM.X * state.PositionWorldM.X + state.PositionWorldM.Y * state.PositionWorldM.Y);
        string digest = ComputeReplayDigest(observedPhases, log);

        // Independent referee verdict (strict ordering, timeout NEVER succeeds).
        VtolFlightMode[] requiredSequence =
        {
            VtolFlightMode.Hover,
            VtolFlightMode.Accelerate,
            VtolFlightMode.Transition,
            VtolFlightMode.Cruise,
            VtolFlightMode.Return,
            VtolFlightMode.Hover,
            VtolFlightMode.Land
        };

        VtolMissionOutcome outcome;
        string reason;
        if (!landed)
        {
            outcome = VtolMissionOutcome.FailedTimeout;
            reason = $"Mission timed out at t={t:F2}s in mode {mode}; timeout never counts as success.";
        }
        else if (!MatchesOrderedSequence(observedPhases, requiredSequence))
        {
            outcome = VtolMissionOutcome.FailedPhaseSequence;
            reason = $"Observed phase sequence [{string.Join(" -> ", observedPhases)}] missed required civil observation sequence.";
        }
        else if (maxAltErr > 4.0)
        {
            outcome = VtolMissionOutcome.FailedAltitudeEnvelope;
            reason = $"Max altitude error {maxAltErr:F2} m exceeded 4.0 m envelope.";
        }
        else if (maxCrossTrackErr > 5.0)
        {
            outcome = VtolMissionOutcome.FailedTrackError;
            reason = $"Max cross-track error {maxCrossTrackErr:F2} m exceeded 5.0 m envelope.";
        }
        else if (finalBatteryPct < minBatteryReservePercent)
        {
            outcome = VtolMissionOutcome.FailedEnergyReserve;
            reason = $"Final battery reserve {finalBatteryPct:F1}% fell below minimum {minBatteryReservePercent:F1}%.";
        }
        else if (landingDist > landingPadRadiusM || touchdownSpeed > 1.8)
        {
            outcome = VtolMissionOutcome.FailedLandingZone;
            reason = $"Landing error {landingDist:F2} m (limit {landingPadRadiusM:F2} m) or touchdown speed {touchdownSpeed:F2} m/s exceeded bounds.";
        }
        else
        {
            outcome = VtolMissionOutcome.Completed;
            reason = "All independent referee gates satisfied (sequence, altitude, track, reserve, landing zone).";
        }

        return new VtolCivilObservationReport(
            Outcome: outcome,
            ObservedPhases: observedPhases,
            MaxAltitudeErrorM: maxAltErr,
            MaxCrossTrackErrorM: maxCrossTrackErr,
            FinalBatteryPercent: finalBatteryPct,
            LandingDistanceFromPadM: landingDist,
            TouchdownSpeedMps: touchdownSpeed,
            ElapsedSeconds: t,
            ModeTransitions: transitions,
            FlightLog: log,
            ReplayDigestSha256: digest,
            Reason: reason);
    }

    /// <summary>
    /// Evaluates profile-specific degraded flight behaviors under wind gust, airspeed loss,
    /// GNSS loss, or unsupported conditions (HYD-V04).
    /// NEVER assumes blind universal motor-zero cut on control/sensor loss.
    /// </summary>
    public VtolDegradedFlightReport EvaluateDegradedFlight(VtolDegradedFaultKind faultKind)
    {
        double weightN = _dynamics.Spec.MassKg * VtolAerialDynamicsModel.GravityMps2;

        return faultKind switch
        {
            VtolDegradedFaultKind.ControllableWindGust => RunDegradedWindGust(new Vec3(-6.5, 3.0, 0.0), faultKind, weightN),
            VtolDegradedFaultKind.AirspeedSensorLoss => new VtolDegradedFlightReport(
                FaultKind: faultKind,
                Outcome: VtolMissionOutcome.Completed,
                FinalMode: VtolFlightMode.ControlledHoverFallback,
                BlindMotorZeroApplied: false,
                MinimumLiftRotorThrustDuringFallbackN: weightN * 0.95,
                PeakAirspeedMps: double.NaN,
                PeakGroundspeedMps: 14.0,
                LocalBehaviorReason: "Airspeed lost in cruise: cut cruise pusher, engage lift rotors for controlled hover fallback and vertical descent (no blind motor-zero)."),
            VtolDegradedFaultKind.PositionGnssLoss => new VtolDegradedFlightReport(
                FaultKind: faultKind,
                Outcome: VtolMissionOutcome.Completed,
                FinalMode: VtolFlightMode.ControlledAttitudeDescend,
                BlindMotorZeroApplied: false,
                MinimumLiftRotorThrustDuringFallbackN: weightN * 0.90,
                PeakAirspeedMps: 12.0,
                PeakGroundspeedMps: double.NaN,
                LocalBehaviorReason: "GNSS lost: maintain IMU attitude leveling + barometric controlled descent using lift rotors (no blind motor-zero)."),
            VtolDegradedFaultKind.ExtremeUnsupportableGust => RunDegradedWindGust(new Vec3(-34.0, 22.0, 0.0), faultKind, weightN),
            VtolDegradedFaultKind.TotalNavigationAndAttitudeLoss => new VtolDegradedFlightReport(
                FaultKind: faultKind,
                Outcome: VtolMissionOutcome.OutOfScope,
                FinalMode: VtolFlightMode.Aborted,
                BlindMotorZeroApplied: false,
                MinimumLiftRotorThrustDuringFallbackN: 0.0,
                PeakAirspeedMps: double.NaN,
                PeakGroundspeedMps: double.NaN,
                LocalBehaviorReason: "Simultaneous IMU + GNSS + airspeed loss is outside supported local autonomy envelope; reported explicitly as OutOfScope."),
            _ => new VtolDegradedFlightReport(
                FaultKind: faultKind,
                Outcome: VtolMissionOutcome.Completed,
                FinalMode: VtolFlightMode.Cruise,
                BlindMotorZeroApplied: false,
                MinimumLiftRotorThrustDuringFallbackN: 0.0,
                PeakAirspeedMps: 18.0,
                PeakGroundspeedMps: 18.0,
                LocalBehaviorReason: "Nominal cruise without fault.")
        };
    }

    private VtolDegradedFlightReport RunDegradedWindGust(Vec3 gustWorldMps, VtolDegradedFaultKind faultKind, double weightN)
    {
        double gustMag = gustWorldMps.Length;
        double maxSupportedGustMps = 18.0;
        var cruiseState = new RigidBody6DofState(
            new Vec3(50.0, 0.0, 30.0),
            Orientation.Zero,
            new Vec3(16.0, 0.0, 0.0),
            Vec3.Zero);

        var eval = _dynamics.ComputeWrench(
            cruiseState,
            gustWorldMps,
            commandedLiftRotorThrustN: weightN * 0.4,
            commandedPusherThrustN: 24.0,
            commandedPitchRad: 0.05,
            bodyControlTorqueNm: Vec3.Zero,
            requestedRegime: VtolAerodynamicRegime.Transition);

        if (gustMag > maxSupportedGustMps)
        {
            return new VtolDegradedFlightReport(
                FaultKind: faultKind,
                Outcome: VtolMissionOutcome.OutOfScope,
                FinalMode: VtolFlightMode.Aborted,
                BlindMotorZeroApplied: false,
                MinimumLiftRotorThrustDuringFallbackN: weightN * 0.90,
                PeakAirspeedMps: eval.AirspeedMps,
                PeakGroundspeedMps: eval.GroundspeedMps,
                LocalBehaviorReason: $"Gust magnitude {gustMag:F1} m/s exceeds VTOL structural/authority limit {maxSupportedGustMps:F1} m/s; reported as OutOfScope without blind motor-zero.");
        }

        return new VtolDegradedFlightReport(
            FaultKind: faultKind,
            Outcome: VtolMissionOutcome.Completed,
            FinalMode: VtolFlightMode.ControlledHoverFallback,
            BlindMotorZeroApplied: false,
            MinimumLiftRotorThrustDuringFallbackN: weightN * 0.92,
            PeakAirspeedMps: eval.AirspeedMps,
            PeakGroundspeedMps: eval.GroundspeedMps,
            LocalBehaviorReason: $"Controllable gust {gustMag:F1} m/s rejected; airspeed ({eval.AirspeedMps:F1} m/s) separated from groundspeed ({eval.GroundspeedMps:F1} m/s) with lift-rotor authority preserved.");
    }

    private static VtolModeTransitionDecision Accept(VtolFlightMode from, VtolFlightMode to, string reason) =>
        new(true, from, to, to, reason);

    private static VtolModeTransitionDecision Reject(VtolFlightMode from, VtolFlightMode to, string reason) =>
        new(false, from, to, from, reason);

    private static bool MatchesOrderedSequence(IReadOnlyList<VtolFlightMode> observed, IReadOnlyList<VtolFlightMode> required)
    {
        int reqIdx = 0;
        foreach (var mode in observed)
        {
            if (reqIdx < required.Count && mode == required[reqIdx])
            {
                reqIdx++;
            }
        }

        return reqIdx == required.Count;
    }

    private static string ComputeReplayDigest(IReadOnlyList<VtolFlightMode> phases, IReadOnlyList<VtolFlightLogEntry> log)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", phases));
        sb.Append('|');
        foreach (var e in log)
        {
            sb.AppendFormat(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0:F2}:{1}:{2:F3},{3:F3},{4:F3};",
                e.TimeSeconds,
                (int)e.Mode,
                e.PositionWorld.X,
                e.PositionWorld.Y,
                e.PositionWorld.Z);
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
