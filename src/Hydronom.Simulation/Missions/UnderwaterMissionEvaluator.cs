using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;

namespace Hydronom.Simulation.Missions;

public enum UnderwaterHorizontalSourceKind
{
    None = 0,
    DvlDeadReckoning = 1,
    AcousticUsbl = 2
}

public sealed record UnderwaterObservabilityAssessment(
    bool GlobalHorizontalPositionFixed,
    bool DepthAndHeadingObservable,
    bool HorizontalUncertaintyGrowing,
    double EnuZFromDepthM,
    string ReasonCode);

public enum UnderwaterDegradedAction
{
    Nominal = 0,
    ControlledSurface = 1,
    HoldDepthAvoidOverheadCeiling = 2,
    AbortAndZeroRemoteTargets = 3,
    EmergencyStopLeakContainment = 4
}

public sealed record UnderwaterDegradedDecision(
    UnderwaterDegradedAction Action,
    bool AllowedToSurface,
    bool OldRemoteTargetsRevived,
    string ReasonCode);

public sealed record UnderwaterDiveScanReport(
    bool Succeeded,
    bool RouteRejectedDueToMissingHorizontalSupport,
    double MaxDepthOvershootM,
    double DepthSettlingTimeSec,
    double MaxHeadingErrorDeg,
    double ScanCoverageFraction,
    string ReasonCode);

/// <summary>
/// Platform-agnostic underwater vehicle (UUV/AUV) observability, dive/scan referee, and constrained-comms
/// degraded-fallback evaluator (HYD-D01..D04).
/// </summary>
public static class UnderwaterMissionEvaluator
{
    /// <summary>
    /// Converts positive-down pressure depth [m] to ENU world Z [m] (+up).
    /// </summary>
    public static double DepthToEnuZ(double depthMeters)
    {
        if (!double.IsFinite(depthMeters) || depthMeters < 0.0)
            throw new ArgumentOutOfRangeException(nameof(depthMeters), "Depth must be finite and non-negative [m].");
        return -depthMeters;
    }

    /// <summary>
    /// Evaluates underwater observability: pressure + IMU alone NEVER fixes global XY, and DVL loss
    /// increases horizontal covariance monotonically (HYD-D02).
    /// </summary>
    public static UnderwaterObservabilityAssessment AssessObservability(
        bool pressureDepthValid,
        bool imuValid,
        UnderwaterHorizontalSourceKind horizontalSource,
        double depthMeters,
        double previousHorizontalVarianceM2,
        double currentHorizontalVarianceM2)
    {
        double zEnu = pressureDepthValid ? DepthToEnuZ(depthMeters) : double.NaN;
        bool globalFixed = horizontalSource == UnderwaterHorizontalSourceKind.AcousticUsbl;
        bool growing = currentHorizontalVarianceM2 > previousHorizontalVarianceM2 + 1e-9;

        string reason = (pressureDepthValid && imuValid)
            ? horizontalSource switch
            {
                UnderwaterHorizontalSourceKind.AcousticUsbl => "ACOUSTIC_GLOBAL_FIX_AND_DEPTH_IMU",
                UnderwaterHorizontalSourceKind.DvlDeadReckoning => "LOCAL_DVL_ONLY_NO_GLOBAL_FIX",
                _ => "PRESSURE_IMU_ONLY_HORIZONTAL_UNOBSERVABLE"
            }
            : "VERTICAL_OR_ATTITUDE_UNOBSERVABLE";

        return new UnderwaterObservabilityAssessment(
            GlobalHorizontalPositionFixed: globalFixed,
            DepthAndHeadingObservable: pressureDepthValid && imuValid,
            HorizontalUncertaintyGrowing: growing,
            EnuZFromDepthM: zEnu,
            ReasonCode: reason);
    }

    public static UnderwaterDiveScanReport EvaluateDiveAndScan(
        bool requiresGlobalHorizontalRoute,
        UnderwaterHorizontalSourceKind availableHorizontalSource,
        IReadOnlyList<double> depthTraceM,
        IReadOnlyList<double> headingErrorDegTrace,
        double targetDepthM,
        double dtSeconds,
        double scanCoverageFraction,
        double maxAllowedOvershootM = 0.35,
        double maxAllowedHeadingErrDeg = 10.0,
        double minRequiredCoverage = 0.85)
    {
        if (requiresGlobalHorizontalRoute && availableHorizontalSource == UnderwaterHorizontalSourceKind.None)
        {
            return new UnderwaterDiveScanReport(
                Succeeded: false,
                RouteRejectedDueToMissingHorizontalSupport: true,
                MaxDepthOvershootM: 0.0,
                DepthSettlingTimeSec: 0.0,
                MaxHeadingErrorDeg: 0.0,
                ScanCoverageFraction: 0.0,
                ReasonCode: "REJECTED_GLOBAL_ROUTE_WITHOUT_HORIZONTAL_OBSERVABILITY");
        }

        double maxOvershoot = 0.0;
        int lastOutside = -1;
        for (int i = 0; i < depthTraceM.Count; i++)
        {
            double excess = depthTraceM[i] - targetDepthM;
            if (excess > maxOvershoot) maxOvershoot = excess;
            if (Math.Abs(depthTraceM[i] - targetDepthM) > 0.12) lastOutside = i;
        }
        double settleSec = lastOutside < 0 ? 0.0 : (lastOutside + 1) * dtSeconds;
        double maxHeadErr = 0.0;
        for (int i = 0; i < headingErrorDegTrace.Count; i++)
            maxHeadErr = Math.Max(maxHeadErr, Math.Abs(headingErrorDegTrace[i]));

        bool ok = maxOvershoot <= maxAllowedOvershootM &&
                  maxHeadErr <= maxAllowedHeadingErrDeg &&
                  scanCoverageFraction >= minRequiredCoverage;

        return new UnderwaterDiveScanReport(
            Succeeded: ok,
            RouteRejectedDueToMissingHorizontalSupport: false,
            MaxDepthOvershootM: maxOvershoot,
            DepthSettlingTimeSec: settleSec,
            MaxHeadingErrorDeg: maxHeadErr,
            ScanCoverageFraction: scanCoverageFraction,
            ReasonCode: ok ? "DIVE_SCAN_PASSED" : "DIVE_SCAN_OUT_OF_BUDGET");
    }

    /// <summary>
    /// Evaluates underwater degraded fallback under comms loss, depth fault, leak, or thruster loss (HYD-D04).
    /// CRITICAL: When <paramref name="overheadObstacleBlocksSurfacing"/> is true, universal blind surfacing is FORBIDDEN.
    /// Old remote targets are NEVER revived after comms reconnect.
    /// </summary>
    public static UnderwaterDegradedDecision EvaluateDegradedFallback(
        bool commsLost,
        bool depthSensorFault,
        bool leakDetected,
        bool thrusterLost,
        bool overheadObstacleBlocksSurfacing,
        long activeSessionEpoch,
        long remoteTargetEpoch)
    {
        bool staleRemoteTarget = remoteTargetEpoch < activeSessionEpoch;
        bool reviveOld = false; // Hard invariant: stale remote targets NEVER revive!

        if (leakDetected)
        {
            if (overheadObstacleBlocksSurfacing)
            {
                return new UnderwaterDegradedDecision(
                    UnderwaterDegradedAction.HoldDepthAvoidOverheadCeiling,
                    AllowedToSurface: false,
                    OldRemoteTargetsRevived: reviveOld,
                    ReasonCode: "LEAK_DETECTED_OVERHEAD_BLOCKED_HOLD_AND_BACKOUT");
            }
            return new UnderwaterDegradedDecision(
                UnderwaterDegradedAction.ControlledSurface,
                AllowedToSurface: true,
                OldRemoteTargetsRevived: reviveOld,
                ReasonCode: "LEAK_DETECTED_CLEAR_SURFACE_ASCENT");
        }

        if (depthSensorFault || thrusterLost || commsLost)
        {
            if (overheadObstacleBlocksSurfacing)
            {
                return new UnderwaterDegradedDecision(
                    UnderwaterDegradedAction.HoldDepthAvoidOverheadCeiling,
                    AllowedToSurface: false,
                    OldRemoteTargetsRevived: reviveOld,
                    ReasonCode: staleRemoteTarget
                        ? "OVERHEAD_BLOCKED_NO_SURFACING_AND_STALE_REMOTE_REJECTED"
                        : "OVERHEAD_BLOCKED_NO_BLIND_SURFACING");
            }

            if (depthSensorFault)
            {
                return new UnderwaterDegradedDecision(
                    UnderwaterDegradedAction.AbortAndZeroRemoteTargets,
                    AllowedToSurface: false,
                    OldRemoteTargetsRevived: reviveOld,
                    ReasonCode: "DEPTH_FAULT_ABORT_SAFE_HOLD");
            }

            return new UnderwaterDegradedDecision(
                UnderwaterDegradedAction.ControlledSurface,
                AllowedToSurface: true,
                OldRemoteTargetsRevived: reviveOld,
                ReasonCode: commsLost ? "COMMS_LOSS_CLEAR_CONTROLLED_SURFACE" : "THRUSTER_LOSS_CLEAR_CONTROLLED_SURFACE");
        }

        if (staleRemoteTarget)
        {
            return new UnderwaterDegradedDecision(
                UnderwaterDegradedAction.AbortAndZeroRemoteTargets,
                AllowedToSurface: false,
                OldRemoteTargetsRevived: false,
                ReasonCode: "STALE_REMOTE_TARGET_EPOCH_REJECTED");
        }

        return new UnderwaterDegradedDecision(
            UnderwaterDegradedAction.Nominal,
            AllowedToSurface: !overheadObstacleBlocksSurfacing,
            OldRemoteTargetsRevived: false,
            ReasonCode: "NOMINAL");
    }
}
