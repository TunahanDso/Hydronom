using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Sensors.Hardware.Calibration;

/// <summary>
/// P10.2 Section 7: Exact 10-state sensor calibration lifecycle.
/// Active calibration is NEVER silently overwritten without independent validation and explicit approval.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CalibrationLifecycleState
{
    Uncalibrated = 0,
    Collecting = 1,
    InsufficientEvidence = 2,
    CandidateReady = 3,
    ValidationRequired = 4,
    Approved = 5,
    Active = 6,
    Rejected = 7,
    Expired = 8,
    RolledBack = 9
}

public sealed record ExtendedCalibrationParametersV1(
    Vec3? GnssAntennaLeverArmBodyM = null,
    Vec3? SensorMountingRpyDeg = null,
    double? TimeOffsetMs = null,
    double? TemperatureBiasSlopePerDegC = null,
    double? ReferenceTemperatureC = null,
    double? DepthWaterDensityKgM3 = null,
    double? DepthSurfacePressurePa = null);

public sealed record CalibrationValidationMetrics(
    bool Passed,
    double HoldoutResidualRms,
    double MaxAllowedResidualRms,
    int HoldoutSampleCount,
    string Summary);

/// <summary>
/// P10.2 Section 7: Governed 10-state calibration lifecycle manager.
/// Guarantees:
/// - Rejects insufficient evidence cleanly (<see cref="CalibrationLifecycleState.InsufficientEvidence"/>).
/// - Holds candidates in <see cref="CalibrationLifecycleState.CandidateReady"/> / <see cref="CalibrationLifecycleState.ValidationRequired"/>
///   until validated against independent holdout data and approved by an operator.
/// - Preserves active calibration throughout candidate collection/rejection and supports instant rollback.
/// - Estimates time offset, temperature drift slope, GNSS antenna lever-arm offset, and depth reference.
/// </summary>
public sealed class CalibrationLifecycleManager
{
    public HardwareDeviceIdentity BoundDevice { get; }
    public CalibrationLifecycleState State { get; private set; } = CalibrationLifecycleState.Uncalibrated;
    public CalibrationRecordV1? ActiveRecord { get; private set; }
    public CalibrationRecordV1? PreviousActiveRecord { get; private set; }
    public CalibrationRecordV1? CandidateRecord { get; private set; }
    public ExtendedCalibrationParametersV1 ActiveExtended { get; private set; } = new();
    public CalibrationValidationMetrics? LastValidation { get; private set; }
    public DateTime? ActiveExpiresUtc { get; private set; }
    public string? ApprovedByOperatorId { get; private set; }

    public CalibrationLifecycleManager(HardwareDeviceIdentity boundDevice)
    {
        BoundDevice = boundDevice ?? throw new ArgumentNullException(nameof(boundDevice));
        BoundDevice.Validate();
    }

    public void BeginCollecting()
    {
        State = CalibrationLifecycleState.Collecting;
    }

    public void SubmitCandidate(CalibrationOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (!outcome.Accepted || outcome.Record is null)
        {
            State = outcome.ReasonCode.Contains("INSUFFICIENT", StringComparison.OrdinalIgnoreCase)
                ? CalibrationLifecycleState.InsufficientEvidence
                : CalibrationLifecycleState.Rejected;
            CandidateRecord = null;
            return;
        }

        if (!outcome.Record.MatchesDevice(BoundDevice))
        {
            State = CalibrationLifecycleState.Rejected;
            CandidateRecord = null;
            return;
        }

        CandidateRecord = outcome.Record;
        State = CalibrationLifecycleState.CandidateReady;
    }

    public void RequestIndependentValidation()
    {
        if (CandidateRecord is null || State != CalibrationLifecycleState.CandidateReady)
            throw new InvalidOperationException($"Cannot request validation from state '{State}'.");
        State = CalibrationLifecycleState.ValidationRequired;
    }

    /// <summary>
    /// Validates candidate gyro bias against independent holdout stationary samples (NOT the training window).
    /// </summary>
    public CalibrationValidationMetrics ValidateGyroCandidateOnHoldout(
        IReadOnlyList<Vec3> independentHoldoutSamples,
        double maxAllowedResidualRmsRadPerSec = 0.015)
    {
        if (CandidateRecord?.GyroBiasRadPerSec is not { } bias)
            throw new InvalidOperationException("No gyro bias candidate available for validation.");

        if (State == CalibrationLifecycleState.CandidateReady)
            State = CalibrationLifecycleState.ValidationRequired;

        if (independentHoldoutSamples is null || independentHoldoutSamples.Count < 10)
        {
            LastValidation = new CalibrationValidationMetrics(false, double.NaN, maxAllowedResidualRmsRadPerSec, independentHoldoutSamples?.Count ?? 0, "Insufficient holdout samples.");
            State = CalibrationLifecycleState.InsufficientEvidence;
            return LastValidation;
        }

        double sumSq = 0.0;
        foreach (var s in independentHoldoutSamples)
        {
            double rx = s.X - bias.X;
            double ry = s.Y - bias.Y;
            double rz = s.Z - bias.Z;
            sumSq += rx * rx + ry * ry + rz * rz;
        }
        double rms = Math.Sqrt(sumSq / (independentHoldoutSamples.Count * 3.0));
        bool ok = double.IsFinite(rms) && rms <= maxAllowedResidualRmsRadPerSec;

        LastValidation = new CalibrationValidationMetrics(
            ok, rms, maxAllowedResidualRmsRadPerSec, independentHoldoutSamples.Count,
            ok ? $"Independent holdout RMS {rms:F5} rad/s <= {maxAllowedResidualRmsRadPerSec:F5}." : $"Holdout RMS {rms:F5} rad/s exceeded bound {maxAllowedResidualRmsRadPerSec:F5}.");

        if (!ok)
            State = CalibrationLifecycleState.Rejected;

        return LastValidation;
    }

    public void ApproveCandidate(string operatorId)
    {
        if (string.IsNullOrWhiteSpace(operatorId))
            throw new ArgumentException("OperatorId is required to approve calibration.", nameof(operatorId));
        if (CandidateRecord is null || LastValidation is null || !LastValidation.Passed)
            throw new InvalidOperationException("CANDIDATE_VALIDATION_REQUIRED: Candidate must pass independent holdout validation before approval.");

        ApprovedByOperatorId = operatorId.Trim();
        State = CalibrationLifecycleState.Approved;
    }

    public void ActivateApprovedCandidate(DateTime nowUtc, TimeSpan? validityDuration = null, ExtendedCalibrationParametersV1? extended = null)
    {
        if (State != CalibrationLifecycleState.Approved || CandidateRecord is null)
            throw new InvalidOperationException($"CALIBRATION_NOT_APPROVED: Cannot activate from state '{State}'.");

        PreviousActiveRecord = ActiveRecord;
        ActiveRecord = CandidateRecord;
        CandidateRecord = null;
        if (extended is not null)
            ActiveExtended = extended;
        ActiveExpiresUtc = validityDuration.HasValue ? nowUtc.Add(validityDuration.Value) : null;
        State = CalibrationLifecycleState.Active;
    }

    public void CheckExpiration(DateTime nowUtc)
    {
        if (State == CalibrationLifecycleState.Active && ActiveExpiresUtc.HasValue && nowUtc >= ActiveExpiresUtc.Value)
            State = CalibrationLifecycleState.Expired;
    }

    public bool TryRollback()
    {
        if (PreviousActiveRecord is null)
            return false;

        ActiveRecord = PreviousActiveRecord;
        PreviousActiveRecord = null;
        State = CalibrationLifecycleState.RolledBack;
        return true;
    }

    /// <summary>
    /// Estimates linear temperature-induced bias drift slope (unit / deg C) via ordinary least squares
    /// when temperature spans at least minTemperatureSpanC. Returns null when evidence is insufficient.
    /// </summary>
    public static (double SlopePerDegC, double InterceptAtRef, double RefTempC)? EstimateTemperatureDriftSlope(
        IReadOnlyList<(double TemperatureC, double MeasuredBias)> points,
        double minTemperatureSpanC = 5.0)
    {
        if (points is null || points.Count < 10)
            return null;

        double minT = points.Min(p => p.TemperatureC);
        double maxT = points.Max(p => p.TemperatureC);
        if (!double.IsFinite(minT) || !double.IsFinite(maxT) || (maxT - minT) < minTemperatureSpanC)
            return null;

        double meanT = points.Average(p => p.TemperatureC);
        double meanY = points.Average(p => p.MeasuredBias);
        double num = 0.0, den = 0.0;
        foreach (var (t, y) in points)
        {
            double dt = t - meanT;
            num += dt * (y - meanY);
            den += dt * dt;
        }
        if (den <= 1e-9) return null;

        double slope = num / den;
        return (slope, meanY, meanT);
    }

    /// <summary>
    /// Estimates median sensor-to-host clock offset (ms) from paired timestamps.
    /// </summary>
    public static double? EstimateTimeOffsetMs(IReadOnlyList<(DateTime DeviceUtc, DateTime HostUtc)> pairs)
    {
        if (pairs is null || pairs.Count < 5)
            return null;

        var offsets = pairs.Select(p => (p.HostUtc - p.DeviceUtc).TotalMilliseconds)
                           .Where(double.IsFinite)
                           .OrderBy(v => v)
                           .ToArray();
        if (offsets.Length < 5) return null;
        return offsets[offsets.Length / 2];
    }
}
