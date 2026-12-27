using System;
using Hydronom.Core.Domain;
using Hydronom.Core.State;

namespace Hydronom.Runtime.StateRuntime;

public enum ControlStateSourcePolicy
{
    SimulationTruthControl = 0,
    SimulationClosedLoopEstimated = 1
}

public enum HorizontalPositionAvailability
{
    Available = 0,
    Degraded = 1,
    Unavailable = 2
}

public sealed record NoisySensorObservation(
    DateTime TimestampUtc,
    Vec3? GpsPositionWorldM,
    double? ImuYawRad,
    double? ImuYawRateRadPerSec,
    double? DepthZMeters,
    bool GpsValid,
    bool ImuValid,
    bool DepthValid);

public sealed record EstimationStepOutput(
    VehicleState EstimatedState,
    double Confidence,
    HorizontalPositionAvailability HorizontalAvailability,
    bool OutlierRejected,
    string ReasonCode);

public sealed record ClosedLoopControlStepResult(
    long StepIndex,
    DateTime TimestampUtc,
    ControlStateSourcePolicy Policy,
    bool ActuationAllowed,
    string GateReasonCode,
    Vec3 CommandedForceBody,
    Vec3 CommandedTorqueBody,
    VehicleState ControllerInputState,
    bool ControllerReachedGoal,
    bool RefereeTruthReachedGoal,
    double EstimationPositionErrorM,
    long DecisionTruthReadCount,
    bool OutlierRejected);

/// <summary>
/// HYD-F05-01 / HYD-S02: Deterministic alpha-beta/complementary state estimator consuming ONLY noisy
/// sensor observations (GPS + IMU + Depth) with innovation outlier gating and explicit GPS-loss staleness.
/// Has zero reference to physical simulation truth.
/// </summary>
public sealed class NoisyGpsImuDepthEstimator
{
    private readonly TimeSpan _maxGpsStaleAge;
    private readonly double _maxGpsInnovationJumpM;
    private readonly double _posGainAlpha;
    private readonly double _velGainBeta;

    private Vec3 _estPos;
    private Vec3 _estVel;
    private double _estYawRad;
    private double _estYawRateRadPerSec;
    private DateTime? _lastValidGpsUtc;
    private DateTime? _lastUpdateUtc;
    private bool _initialized;

    public long OutlierRejectCount { get; private set; }

    public NoisyGpsImuDepthEstimator(
        TimeSpan? maxGpsStaleAge = null,
        double maxGpsInnovationJumpM = 5.0,
        double posGainAlpha = 0.45,
        double velGainBeta = 0.15)
    {
        _maxGpsStaleAge = maxGpsStaleAge ?? TimeSpan.FromMilliseconds(500);
        _maxGpsInnovationJumpM = maxGpsInnovationJumpM;
        _posGainAlpha = posGainAlpha;
        _velGainBeta = velGainBeta;
    }

    public EstimationStepOutput Update(NoisySensorObservation obs, double dtSec)
    {
        if (dtSec <= 0.0 || !double.IsFinite(dtSec))
            throw new ArgumentOutOfRangeException(nameof(dtSec));

        // 1. Predict step from previous estimated velocity
        if (_initialized)
        {
            _estPos = new Vec3(
                _estPos.X + _estVel.X * dtSec,
                _estPos.Y + _estVel.Y * dtSec,
                _estPos.Z + _estVel.Z * dtSec);
            _estYawRad += _estYawRateRadPerSec * dtSec;
        }

        bool outlierRejected = false;
        if (obs.GpsValid && obs.GpsPositionWorldM is { } gps &&
            double.IsFinite(gps.X) && double.IsFinite(gps.Y) && double.IsFinite(gps.Z))
        {
            if (!_initialized)
            {
                _estPos = gps;
                _estVel = Vec3.Zero;
                _initialized = true;
                _lastValidGpsUtc = obs.TimestampUtc;
            }
            else
            {
                double innovX = gps.X - _estPos.X;
                double innovY = gps.Y - _estPos.Y;
                double innovDist = Math.Sqrt(innovX * innovX + innovY * innovY);

                if (innovDist > _maxGpsInnovationJumpM)
                {
                    outlierRejected = true;
                    OutlierRejectCount++;
                }
                else
                {
                    _estPos = new Vec3(
                        _estPos.X + _posGainAlpha * innovX,
                        _estPos.Y + _posGainAlpha * innovY,
                        _estPos.Z);
                    _estVel = new Vec3(
                        _estVel.X + (_velGainBeta / dtSec) * innovX,
                        _estVel.Y + (_velGainBeta / dtSec) * innovY,
                        _estVel.Z);
                    _lastValidGpsUtc = obs.TimestampUtc;
                }
            }
        }

        if (obs.DepthValid && obs.DepthZMeters is { } z && double.IsFinite(z))
        {
            _estPos = new Vec3(_estPos.X, _estPos.Y, z);
        }

        if (obs.ImuValid && obs.ImuYawRad is { } yaw && double.IsFinite(yaw))
        {
            _estYawRad = yaw;
        }
        if (obs.ImuValid && obs.ImuYawRateRadPerSec is { } yawRate && double.IsFinite(yawRate))
        {
            _estYawRateRadPerSec = yawRate;
        }

        _lastUpdateUtc = obs.TimestampUtc;

        var horizAvail = HorizontalPositionAvailability.Unavailable;
        double confidence = 0.0;
        string reason = "GPS_UNAVAILABLE";

        if (_initialized && _lastValidGpsUtc is { } lastGps)
        {
            var gpsAge = obs.TimestampUtc - lastGps;
            if (gpsAge <= _maxGpsStaleAge)
            {
                horizAvail = HorizontalPositionAvailability.Available;
                confidence = outlierRejected ? 0.72 : 0.90;
                reason = outlierRejected ? "ESTIMATE_OK_OUTLIER_REJECTED" : "ESTIMATE_OK";
            }
            else
            {
                horizAvail = HorizontalPositionAvailability.Unavailable;
                confidence = 0.20;
                reason = "HORIZONTAL_POSITION_UNAVAILABLE";
            }
        }

        var orientation = new Orientation(0.0, 0.0, _estYawRad * (180.0 / Math.PI));
        var state = new VehicleState(
            Position: _estPos,
            Orientation: orientation,
            LinearVelocity: _estVel,
            AngularVelocity: new Vec3(0.0, 0.0, _estYawRateRadPerSec),
            LinearForce: Vec3.Zero,
            AngularTorque: Vec3.Zero);

        return new EstimationStepOutput(state, confidence, horizAvail, outlierRejected, reason);
    }
}

/// <summary>
/// HYD-F05-01 / HYD-S02: Closed-loop waypoint guidance controller obeying <see cref="ControlStateSourcePolicy"/>.
/// In <see cref="ControlStateSourcePolicy.SimulationClosedLoopEstimated"/> mode:
///   - Reads ONLY from <see cref="IEstimatedDecisionStateReader"/> (DecisionTruthReadCount == 0).
///   - Transitions to <c>ESTIMATION_DEGRADED_HOLD</c> (zero force/torque) when horizontal position is
///     unavailable or confidence falls below threshold; NEVER silently falls back to simulation truth.
///   - Independent referee truth arrival is computed strictly outside the control decision and never leaks in.
/// </summary>
public sealed class EstimatedClosedLoopController
{
    private readonly ControlStateSourcePolicy _policy;
    private readonly double _minConfidence;
    private readonly TimeSpan _maxEstimateAge;
    private readonly double _acceptanceRadiusM;

    public EstimatedClosedLoopController(
        ControlStateSourcePolicy policy,
        double minConfidence = 0.50,
        TimeSpan? maxEstimateAge = null,
        double acceptanceRadiusM = 0.75)
    {
        _policy = policy;
        _minConfidence = minConfidence;
        _maxEstimateAge = maxEstimateAge ?? TimeSpan.FromMilliseconds(500);
        _acceptanceRadiusM = acceptanceRadiusM;
    }

    public ClosedLoopControlStepResult ComputeStep(
        long stepIndex,
        DateTime nowUtc,
        Vec3 goalWorldM,
        EstimationStepOutput latestEstimate,
        IEstimatedDecisionStateReader decisionStateReader,
        ISimulationTruthReferee independentReferee)
    {
        ArgumentNullException.ThrowIfNull(decisionStateReader);
        ArgumentNullException.ThrowIfNull(independentReferee);

        // Referee metrics ONLY (strictly isolated from controller decision variables below)
        var truthSnap = independentReferee.ReadTruthSnapshot();
        double truthGoalDist = truthSnap is null
            ? double.NaN
            : Math.Sqrt(
                Math.Pow(goalWorldM.X - truthSnap.State.Position.X, 2) +
                Math.Pow(goalWorldM.Y - truthSnap.State.Position.Y, 2));
        bool refereeTruthReached = truthSnap is not null && truthGoalDist <= _acceptanceRadiusM;

        // Controller state acquisition: NEVER touches truthSnap in SimulationClosedLoopEstimated mode!
        if (_policy == ControlStateSourcePolicy.SimulationClosedLoopEstimated)
        {
            if (decisionStateReader.Policy != DecisionStateSourcePolicy.EstimatedOnly)
                throw new InvalidOperationException("SimulationClosedLoopEstimated requires EstimatedOnly decision reader.");

            bool readOk = decisionStateReader.TryReadForDecision(
                stepIndex,
                nowUtc,
                _maxEstimateAge,
                out var controllerState,
                out var prov);

            double estErr = truthSnap is null
                ? double.NaN
                : Math.Sqrt(
                    Math.Pow(controllerState.Position.X - truthSnap.State.Position.X, 2) +
                    Math.Pow(controllerState.Position.Y - truthSnap.State.Position.Y, 2) +
                    Math.Pow(controllerState.Position.Z - truthSnap.State.Position.Z, 2));

            if (!readOk ||
                latestEstimate.HorizontalAvailability == HorizontalPositionAvailability.Unavailable ||
                latestEstimate.Confidence < _minConfidence)
            {
                return new ClosedLoopControlStepResult(
                    StepIndex: stepIndex,
                    TimestampUtc: nowUtc,
                    Policy: _policy,
                    ActuationAllowed: false,
                    GateReasonCode: "ESTIMATION_DEGRADED_HOLD",
                    CommandedForceBody: Vec3.Zero,
                    CommandedTorqueBody: Vec3.Zero,
                    ControllerInputState: controllerState,
                    ControllerReachedGoal: false,
                    RefereeTruthReachedGoal: refereeTruthReached,
                    EstimationPositionErrorM: estErr,
                    DecisionTruthReadCount: decisionStateReader.DecisionTruthReadCount,
                    OutlierRejected: latestEstimate.OutlierRejected);
            }

            return ComputeGuidanceFromState(
                stepIndex,
                nowUtc,
                goalWorldM,
                controllerState,
                refereeTruthReached,
                estErr,
                decisionStateReader.DecisionTruthReadCount,
                latestEstimate.OutlierRejected);
        }

        // Reference SIL mode (explicitly opted in)
        if (!decisionStateReader.TryReadForDecision(stepIndex, nowUtc, _maxEstimateAge, out var refState, out _))
        {
            return new ClosedLoopControlStepResult(
                stepIndex, nowUtc, _policy, false, "REFERENCE_STATE_UNAVAILABLE",
                Vec3.Zero, Vec3.Zero, VehicleState.Zero, false, refereeTruthReached,
                0.0, decisionStateReader.DecisionTruthReadCount, latestEstimate.OutlierRejected);
        }

        return ComputeGuidanceFromState(
            stepIndex,
            nowUtc,
            goalWorldM,
            refState,
            refereeTruthReached,
            0.0,
            decisionStateReader.DecisionTruthReadCount,
            latestEstimate.OutlierRejected);
    }

    private ClosedLoopControlStepResult ComputeGuidanceFromState(
        long stepIndex,
        DateTime nowUtc,
        Vec3 goalWorldM,
        VehicleState state,
        bool refereeTruthReached,
        double estErrM,
        long decisionTruthReadCount,
        bool outlierRejected)
    {
        double dx = goalWorldM.X - state.Position.X;
        double dy = goalWorldM.Y - state.Position.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);

        if (dist <= _acceptanceRadiusM)
        {
            return new ClosedLoopControlStepResult(
                StepIndex: stepIndex,
                TimestampUtc: nowUtc,
                Policy: _policy,
                ActuationAllowed: true,
                GateReasonCode: "GOAL_REACHED_BY_ESTIMATE",
                CommandedForceBody: Vec3.Zero,
                CommandedTorqueBody: Vec3.Zero,
                ControllerInputState: state,
                ControllerReachedGoal: true,
                RefereeTruthReachedGoal: refereeTruthReached,
                EstimationPositionErrorM: estErrM,
                DecisionTruthReadCount: decisionTruthReadCount,
                OutlierRejected: outlierRejected);
        }

        double desiredHeadingRad = Math.Atan2(dy, dx);
        double currentYawRad = state.Orientation.YawDeg * (Math.PI / 180.0);
        double headingErr = NormalizeAngleRad(desiredHeadingRad - currentYawRad);

        double desiredSpeed = Math.Clamp(dist * 0.6, 0.25, 1.4);
        var velBody = state.Orientation.WorldToBody(state.LinearVelocity);
        double fx = Math.Clamp((desiredSpeed - velBody.X) * 28.0 + 10.0 * Math.Cos(headingErr), 0.0, 28.0);
        double tz = Math.Clamp(headingErr * 8.0 - state.AngularVelocity.Z * 3.0, -5.0, 5.0);

        return new ClosedLoopControlStepResult(
            StepIndex: stepIndex,
            TimestampUtc: nowUtc,
            Policy: _policy,
            ActuationAllowed: true,
            GateReasonCode: "ACTIVE_GUIDANCE",
            CommandedForceBody: new Vec3(fx, 0.0, 0.0),
            CommandedTorqueBody: new Vec3(0.0, 0.0, tz),
            ControllerInputState: state,
            ControllerReachedGoal: false,
            RefereeTruthReachedGoal: refereeTruthReached,
            EstimationPositionErrorM: estErrM,
            DecisionTruthReadCount: decisionTruthReadCount,
            OutlierRejected: outlierRejected);
    }

    private static double NormalizeAngleRad(double rad)
    {
        while (rad > Math.PI) rad -= 2.0 * Math.PI;
        while (rad < -Math.PI) rad += 2.0 * Math.PI;
        return rad;
    }
}
