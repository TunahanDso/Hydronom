using System;
using System.Collections.Generic;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Safety;

namespace Hydronom.Core.Control;

[Flags]
public enum MotionAxisMask
{
    None = 0,
    SurgeForward = 1 << 0,
    SurgeReverse = 1 << 1,
    Sway = 1 << 2,
    Heave = 1 << 3,
    Roll = 1 << 4,
    Pitch = 1 << 5,
    Yaw = 1 << 6
}

public sealed record DesiredMotionTargetRequest(
    double DesiredSurgeMps,
    double DesiredSwayMps,
    double DesiredHeaveMps,
    double DesiredYawRateRadPerSec,
    MotionAxisMask RequiredAxes)
{
    public void Validate()
    {
        if (!double.IsFinite(DesiredSurgeMps) || !double.IsFinite(DesiredSwayMps) ||
            !double.IsFinite(DesiredHeaveMps) || !double.IsFinite(DesiredYawRateRadPerSec))
        {
            throw new ArgumentOutOfRangeException(nameof(DesiredSurgeMps), "Motion target values must be finite.");
        }
    }
}

public sealed record SelectedMotionTarget(
    bool Authorized,
    MotionAxisMask AuthorizedAxes,
    double SurgeMps,
    double SwayMps,
    double HeaveMps,
    double YawRateRadPerSec,
    IReadOnlyList<string> RejectedCapabilities,
    string ReasonCode);

public sealed record MotionTrackingBudget(
    double MaxOvershootRatio,
    double MaxSettlingTimeSec,
    double MaxSteadyStateErrorMps,
    double MaxSaturationFraction)
{
    public void Validate()
    {
        if (!double.IsFinite(MaxOvershootRatio) || MaxOvershootRatio < 0.0) throw new ArgumentOutOfRangeException(nameof(MaxOvershootRatio));
        if (!double.IsFinite(MaxSettlingTimeSec) || MaxSettlingTimeSec <= 0.0) throw new ArgumentOutOfRangeException(nameof(MaxSettlingTimeSec));
        if (!double.IsFinite(MaxSteadyStateErrorMps) || MaxSteadyStateErrorMps < 0.0) throw new ArgumentOutOfRangeException(nameof(MaxSteadyStateErrorMps));
        if (!double.IsFinite(MaxSaturationFraction) || MaxSaturationFraction < 0.0 || MaxSaturationFraction > 1.0) throw new ArgumentOutOfRangeException(nameof(MaxSaturationFraction));
    }
}

public sealed record MotionTrackingEvaluation(
    bool Passed,
    double PeakOvershootRatio,
    double SettlingTimeSec,
    double SteadyStateErrorMps,
    double SaturationFraction,
    string Summary);

/// <summary>
/// Platform-agnostic capability-driven motion target selector (HYD-F05-04).
/// Selects authorized axes and clamps speeds strictly from <see cref="VehicleCapabilityProfile"/>
/// and <see cref="VehicleOperationalLimits"/> with ZERO vehicle-name branching.
/// </summary>
public static class CapabilityMotionTargetSelector
{
    public static MotionAxisMask ProjectSupportedAxes(VehicleCapabilityProfile capability, bool canGenerateVerticalForce = false)
    {
        ArgumentNullException.ThrowIfNull(capability);
        var axes = MotionAxisMask.None;
        if (capability.PositiveSurgeAuthority > 1e-6) axes |= MotionAxisMask.SurgeForward;
        if (capability.NegativeSurgeAuthority > 1e-6 && capability.HasReverseAuthority) axes |= MotionAxisMask.SurgeReverse;
        if (capability.CanGenerateLateralForce && (capability.PositiveSwayAuthority > 1e-6 || capability.NegativeSwayAuthority > 1e-6)) axes |= MotionAxisMask.Sway;
        if (canGenerateVerticalForce) axes |= MotionAxisMask.Heave;
        if (capability.CanGenerateYawMoment && (capability.PositiveYawAuthority > 1e-6 || capability.NegativeYawAuthority > 1e-6)) axes |= MotionAxisMask.Yaw;
        return axes;
    }

    public static SelectedMotionTarget SelectTarget(
        VehicleCapabilityProfile capability,
        VehicleOperationalLimits limits,
        DesiredMotionTargetRequest request,
        bool canGenerateVerticalForce = false)
    {
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        var supported = ProjectSupportedAxes(capability, canGenerateVerticalForce);
        var missing = new List<string>();

        void CheckRequired(MotionAxisMask flag, string name)
        {
            if (request.RequiredAxes.HasFlag(flag) && !supported.HasFlag(flag))
                missing.Add(name);
        }

        CheckRequired(MotionAxisMask.SurgeForward, "SurgeForward");
        CheckRequired(MotionAxisMask.SurgeReverse, "SurgeReverse");
        CheckRequired(MotionAxisMask.Sway, "Sway");
        CheckRequired(MotionAxisMask.Heave, "Heave");
        CheckRequired(MotionAxisMask.Yaw, "Yaw");

        // Also reject explicit non-zero commands on unsupported axes
        if (request.DesiredSurgeMps < -1e-6 && !supported.HasFlag(MotionAxisMask.SurgeReverse))
            AddUnique(missing, "SurgeReverse");
        if (Math.Abs(request.DesiredSwayMps) > 1e-6 && !supported.HasFlag(MotionAxisMask.Sway))
            AddUnique(missing, "Sway");
        if (Math.Abs(request.DesiredHeaveMps) > 1e-6 && !supported.HasFlag(MotionAxisMask.Heave))
            AddUnique(missing, "Heave");
        if (Math.Abs(request.DesiredYawRateRadPerSec) > 1e-6 && !supported.HasFlag(MotionAxisMask.Yaw))
            AddUnique(missing, "Yaw");

        if (missing.Count > 0)
        {
            return new SelectedMotionTarget(
                Authorized: false,
                AuthorizedAxes: MotionAxisMask.None,
                SurgeMps: 0.0,
                SwayMps: 0.0,
                HeaveMps: 0.0,
                YawRateRadPerSec: 0.0,
                RejectedCapabilities: missing,
                ReasonCode: $"CAPABILITY_MISSING:{string.Join(",", missing)}");
        }

        double maxFwd = Math.Max(0.0, limits.MaxForwardSpeedMps);
        double maxRev = supported.HasFlag(MotionAxisMask.SurgeReverse) ? Math.Max(0.0, limits.MaxReverseSpeedMps) : 0.0;
        double maxLat = supported.HasFlag(MotionAxisMask.Sway) ? Math.Max(0.0, limits.MaxLateralSpeedMps) : 0.0;
        double maxVert = supported.HasFlag(MotionAxisMask.Heave) ? Math.Max(0.0, limits.MaxVerticalSpeedMps) : 0.0;
        double maxYawRad = Math.Max(0.0, limits.MaxYawRateDegps) * (Math.PI / 180.0);

        double surge = Math.Clamp(request.DesiredSurgeMps, -maxRev, maxFwd);
        double sway = Math.Clamp(request.DesiredSwayMps, -maxLat, maxLat);
        double heave = Math.Clamp(request.DesiredHeaveMps, -maxVert, maxVert);
        double yawRate = Math.Clamp(request.DesiredYawRateRadPerSec, -maxYawRad, maxYawRad);

        return new SelectedMotionTarget(
            Authorized: true,
            AuthorizedAxes: request.RequiredAxes & supported,
            SurgeMps: surge,
            SwayMps: sway,
            HeaveMps: heave,
            YawRateRadPerSec: yawRate,
            RejectedCapabilities: Array.Empty<string>(),
            ReasonCode: "TARGET_AUTHORIZED");
    }

    public static MotionTrackingEvaluation EvaluateStepResponse(
        IReadOnlyList<double> samples,
        double targetValue,
        double dtSeconds,
        int saturatedTickCount,
        MotionTrackingBudget budget)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(budget);
        budget.Validate();
        if (samples.Count == 0 || !double.IsFinite(targetValue) || !double.IsFinite(dtSeconds) || dtSeconds <= 0.0)
            throw new ArgumentException("Invalid step response trace.");

        double absTarget = Math.Max(1e-6, Math.Abs(targetValue));
        double peakOvershoot = 0.0;
        double settleBand = Math.Max(0.05 * absTarget, 0.03);
        int lastOutsideIdx = -1;

        for (int i = 0; i < samples.Count; i++)
        {
            double v = samples[i];
            if (Math.Sign(targetValue) != 0 && Math.Sign(v) == Math.Sign(targetValue))
            {
                double excess = Math.Abs(v) - Math.Abs(targetValue);
                if (excess > 0.0)
                    peakOvershoot = Math.Max(peakOvershoot, excess / absTarget);
            }
            if (Math.Abs(v - targetValue) > settleBand)
                lastOutsideIdx = i;
        }

        double settlingTime = lastOutsideIdx < 0 ? 0.0 : (lastOutsideIdx + 1) * dtSeconds;
        int tailCount = Math.Max(1, samples.Count / 5);
        double tailSum = 0.0;
        for (int i = samples.Count - tailCount; i < samples.Count; i++)
            tailSum += Math.Abs(samples[i] - targetValue);
        double steadyErr = tailSum / tailCount;
        double satFrac = (double)Math.Max(0, saturatedTickCount) / samples.Count;

        bool passed = peakOvershoot <= budget.MaxOvershootRatio &&
                      settlingTime <= budget.MaxSettlingTimeSec &&
                      steadyErr <= budget.MaxSteadyStateErrorMps &&
                      satFrac <= budget.MaxSaturationFraction;

        return new MotionTrackingEvaluation(
            Passed: passed,
            PeakOvershootRatio: peakOvershoot,
            SettlingTimeSec: settlingTime,
            SteadyStateErrorMps: steadyErr,
            SaturationFraction: satFrac,
            Summary: $"overshoot={peakOvershoot:P1} settle={settlingTime:F2}s ssErr={steadyErr:F3} sat={satFrac:P1}");
    }

    private static void AddUnique(List<string> list, string item)
    {
        if (!list.Contains(item, StringComparer.Ordinal))
            list.Add(item);
    }
}
