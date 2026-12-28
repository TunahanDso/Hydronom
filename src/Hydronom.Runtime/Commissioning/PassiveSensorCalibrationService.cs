using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Commissioning;

public sealed record PassiveSensorSample(
    double MonotonicSeconds,
    double Value,
    double BodySpeedMps,
    double BodyAngularRateRadS);

public sealed record PassiveCalibrationReport(
    string DeviceId,
    string SignalName,
    string Unit,
    string ValidOperatingCondition,
    bool AcceptedStaticWindow,
    bool ClockJumpDetected,
    double MedianDtSeconds,
    double DropRate,
    double? EstimatedBias,
    double? EstimatedNoiseStd,
    bool RequiresIndependentReference,
    string Reason,
    EvidenceProvenanceKind Provenance);

/// <summary>
/// HYD-AC-08: Passive sensor calibration, time-sync, and noise characterization (zero actuation requested).
/// - Rejects moving or excessively vibrating windows (a moving window is NEVER treated as static!).
/// - Detects clock regressions/jumps and packet drop rate.
/// - Explicitly flags unobservable orientation/scale requiring an independent reference measurement.
/// </summary>
public sealed class PassiveSensorCalibrationService
{
    public PassiveCalibrationReport AnalyzeWindow(
        string deviceId,
        string signalName,
        string unit,
        string validOperatingCondition,
        IReadOnlyList<PassiveSensorSample> samples,
        double expectedNominalDtSeconds,
        bool isAbsoluteOrientationOrScaleWithoutReference = false,
        double maxStaticSpeedMps = 0.03,
        double maxStaticAngularRateRadS = 0.02)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("DeviceId required.", nameof(deviceId));
        if (samples is null || samples.Count < 10)
        {
            return new PassiveCalibrationReport(
                deviceId, signalName, unit, validOperatingCondition,
                AcceptedStaticWindow: false, ClockJumpDetected: false,
                MedianDtSeconds: 0, DropRate: 1.0, EstimatedBias: null, EstimatedNoiseStd: null,
                RequiresIndependentReference: isAbsoluteOrientationOrScaleWithoutReference,
                Reason: "INSUFFICIENT_SAMPLES", Provenance: EvidenceProvenanceKind.Unknown);
        }

        // 1. Check clock monotonicity, jumps, and packet drops
        var dts = new List<double>(samples.Count - 1);
        bool clockJump = false;
        int dropped = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            double dt = samples[i].MonotonicSeconds - samples[i - 1].MonotonicSeconds;
            if (!double.IsFinite(dt) || dt <= 0 || dt > expectedNominalDtSeconds * 5.0)
            {
                clockJump = true;
                if (dt > expectedNominalDtSeconds * 1.5 && double.IsFinite(dt))
                    dropped += Math.Max(1, (int)Math.Round(dt / expectedNominalDtSeconds) - 1);
                continue;
            }
            if (dt > expectedNominalDtSeconds * 1.5)
                dropped += Math.Max(1, (int)Math.Round(dt / expectedNominalDtSeconds) - 1);
            dts.Add(dt);
        }

        double medianDt = dts.Count > 0 ? dts.OrderBy(x => x).ElementAt(dts.Count / 2) : 0.0;
        double dropRate = (double)dropped / (samples.Count + dropped);

        if (clockJump)
        {
            return new PassiveCalibrationReport(
                deviceId, signalName, unit, validOperatingCondition,
                AcceptedStaticWindow: false, ClockJumpDetected: true,
                MedianDtSeconds: medianDt, DropRate: dropRate,
                EstimatedBias: null, EstimatedNoiseStd: null,
                RequiresIndependentReference: isAbsoluteOrientationOrScaleWithoutReference,
                Reason: "CLOCK_JUMP_OR_REGRESSION_DETECTED", Provenance: EvidenceProvenanceKind.Unknown);
        }

        // 2. Reject moving windows (never classify motion as static bias!)
        bool isStationary = samples.All(s =>
            double.IsFinite(s.Value) &&
            Math.Abs(s.BodySpeedMps) <= maxStaticSpeedMps &&
            Math.Abs(s.BodyAngularRateRadS) <= maxStaticAngularRateRadS);

        if (!isStationary)
        {
            return new PassiveCalibrationReport(
                deviceId, signalName, unit, validOperatingCondition,
                AcceptedStaticWindow: false, ClockJumpDetected: false,
                MedianDtSeconds: medianDt, DropRate: dropRate,
                EstimatedBias: null, EstimatedNoiseStd: null,
                RequiresIndependentReference: isAbsoluteOrientationOrScaleWithoutReference,
                Reason: "WINDOW_NOT_STATIONARY_REJECTED", Provenance: EvidenceProvenanceKind.Unknown);
        }

        double mean = samples.Average(s => s.Value);
        double variance = samples.Sum(s => Math.Pow(s.Value - mean, 2)) / Math.Max(1, samples.Count - 1);
        double std = Math.Sqrt(Math.Max(0.0, variance));

        if (isAbsoluteOrientationOrScaleWithoutReference)
        {
            return new PassiveCalibrationReport(
                deviceId, signalName, unit, validOperatingCondition,
                AcceptedStaticWindow: true, ClockJumpDetected: false,
                MedianDtSeconds: medianDt, DropRate: dropRate,
                EstimatedBias: null, // Unobservable without independent reference!
                EstimatedNoiseStd: std,
                RequiresIndependentReference: true,
                Reason: "REQUIRES_INDEPENDENT_REFERENCE_FOR_ABSOLUTE_OFFSET",
                Provenance: EvidenceProvenanceKind.Measured);
        }

        return new PassiveCalibrationReport(
            deviceId, signalName, unit, validOperatingCondition,
            AcceptedStaticWindow: true, ClockJumpDetected: false,
            MedianDtSeconds: medianDt, DropRate: dropRate,
            EstimatedBias: mean,
            EstimatedNoiseStd: std,
            RequiresIndependentReference: false,
            Reason: "PASSIVE_STATIC_CALIBRATION_ACCEPTED",
            Provenance: EvidenceProvenanceKind.Measured);
    }
}
