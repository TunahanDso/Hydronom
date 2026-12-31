using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Sensors.Hardware.Health;

/// <summary>
/// P10.2 Section 8: Complete 12-fault taxonomy for sensor health and reliability supervision.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SensorFaultKind
{
    None = 0,
    Disconnected = 1,
    StuckMeasurement = 2,
    NoiseIncrease = 3,
    SlowDrift = 4,
    BiasShift = 5,
    TimeSkew = 6,
    FutureTimestamp = 7,
    StaleData = 8,
    DuplicateData = 9,
    FrequencyDeviation = 10,
    PhysicallyInconsistent = 11,
    CrossSensorDisagreement = 12
}

public sealed record SensorHealthMonitorOptions
{
    public string SensorId { get; init; } = "sensor0";
    public double ExpectedRateHz { get; init; } = 10.0;
    public double MaxRateDeviationRatio { get; init; } = 0.45;
    public double MaxSampleAgeMs { get; init; } = 1500.0;
    public double MaxFutureSkewMs { get; init; } = 200.0;
    public double MaxClockSkewMs { get; init; } = 500.0;
    public double MinPhysicalValue { get; init; } = -1000.0;
    public double MaxPhysicalValue { get; init; } = 1000.0;
    public double MaxPhysicalRatePerSec { get; init; } = 200.0;
    public int StuckRunThreshold { get; init; } = 6;
    public double BaselineNoiseStd { get; init; } = 0.05;
    public double NoiseSpikeMultiplier { get; init; } = 4.0;
    public double BiasShiftThreshold { get; init; } = 1.5;
    public double DriftSlopeThresholdPerSec { get; init; } = 0.25;
    public double CrossSensorTolerance { get; init; } = 2.0;
    public int WindowSize { get; init; } = 20;
}

public sealed record SensorHealthAssessmentResult(
    string SensorId,
    bool SampleTrustedForFusion,
    SensorHealthState HealthState,
    double ReliabilityScore01,
    IReadOnlyList<SensorFaultKind> ActiveFaults,
    IReadOnlyList<string> Diagnostics);

/// <summary>
/// P10.2 Section 8: Production 12-fault sensor health &amp; anomaly supervisor.
/// Evaluates incoming observations without ever synthesizing fake measurements when a sensor fails.
/// </summary>
public sealed class SensorHealthMonitor
{
    private readonly SensorHealthMonitorOptions _opt;
    private readonly Queue<(DateTime TsUtc, double Value)> _window = new();
    private bool _disconnected;
    private long _lastSequence = -1;
    private DateTime _lastDeviceUtc;
    private double _lastValue = double.NaN;
    private int _stuckRun;
    private double? _referenceBaselineMean;

    public SensorHealthMonitor(SensorHealthMonitorOptions? options = null)
    {
        _opt = options ?? new SensorHealthMonitorOptions();
    }

    public void NotifyDisconnected() => _disconnected = true;
    public void NotifyReconnected()
    {
        _disconnected = false;
        _stuckRun = 0;
        _lastSequence = -1;
    }

    public void SetBaselineMean(double baselineMean) => _referenceBaselineMean = baselineMean;

    public SensorHealthAssessmentResult EvaluateObservation(
        long sequence,
        DateTime deviceUtc,
        DateTime hostUtc,
        double value,
        double? crossSensorReferenceValue = null)
    {
        var faults = new List<SensorFaultKind>();
        var diag = new List<string>();

        // 1. Disconnected
        if (_disconnected)
        {
            faults.Add(SensorFaultKind.Disconnected);
            diag.Add("SENSOR_DISCONNECTED");
            return new SensorHealthAssessmentResult(_opt.SensorId, false, SensorHealthState.Offline, 0.0, faults, diag);
        }

        // 11. Physically inconsistent (NaN/Inf/out-of-range/impossible jump rate)
        if (!double.IsFinite(value) || value < _opt.MinPhysicalValue || value > _opt.MaxPhysicalValue)
        {
            faults.Add(SensorFaultKind.PhysicallyInconsistent);
            diag.Add($"PHYSICAL_RANGE_VIOLATION:{value}");
        }
        else if (_lastDeviceUtc != default && double.IsFinite(_lastValue))
        {
            double dtPhys = (deviceUtc - _lastDeviceUtc).TotalSeconds;
            if (dtPhys > 1e-4)
            {
                double rate = Math.Abs(value - _lastValue) / dtPhys;
                if (rate > _opt.MaxPhysicalRatePerSec)
                {
                    faults.Add(SensorFaultKind.PhysicallyInconsistent);
                    diag.Add($"IMPOSSIBLE_SLEW_RATE:{rate:F2}/s>{_opt.MaxPhysicalRatePerSec:F2}/s");
                }
            }
        }

        // 7. Future timestamp
        double leadMs = (deviceUtc - hostUtc).TotalMilliseconds;
        if (leadMs > _opt.MaxFutureSkewMs)
        {
            faults.Add(SensorFaultKind.FutureTimestamp);
            diag.Add($"FUTURE_TIMESTAMP:{leadMs:F1}ms");
        }

        // 8. Stale data
        double ageMs = (hostUtc - deviceUtc).TotalMilliseconds;
        if (ageMs > _opt.MaxSampleAgeMs)
        {
            faults.Add(SensorFaultKind.StaleData);
            diag.Add($"STALE_DATA:{ageMs:F1}ms");
        }

        // 6. Time skew (large absolute device-vs-host offset without necessarily being stale)
        if (Math.Abs(ageMs) > _opt.MaxClockSkewMs && !faults.Contains(SensorFaultKind.FutureTimestamp))
        {
            faults.Add(SensorFaultKind.TimeSkew);
            diag.Add($"TIME_SKEW:{ageMs:F1}ms");
        }

        // 9. Duplicate data
        if (_lastSequence >= 0 && (sequence == _lastSequence || deviceUtc == _lastDeviceUtc))
        {
            faults.Add(SensorFaultKind.DuplicateData);
            diag.Add($"DUPLICATE_SEQ_OR_TS:seq={sequence}");
        }

        // 10. Unexpected frequency deviation
        if (_lastDeviceUtc != default && deviceUtc > _lastDeviceUtc && _opt.ExpectedRateHz > 0)
        {
            double instHz = 1.0 / (deviceUtc - _lastDeviceUtc).TotalSeconds;
            double relErr = Math.Abs(instHz - _opt.ExpectedRateHz) / _opt.ExpectedRateHz;
            if (relErr > _opt.MaxRateDeviationRatio)
            {
                faults.Add(SensorFaultKind.FrequencyDeviation);
                diag.Add($"FREQ_DEVIATION:measured={instHz:F2}Hz,expected={_opt.ExpectedRateHz:F2}Hz");
            }
        }

        // 2. Stuck measurement
        if (double.IsFinite(value) && double.IsFinite(_lastValue) && Math.Abs(value - _lastValue) < 1e-12)
            _stuckRun++;
        else
            _stuckRun = 1;

        if (_stuckRun >= _opt.StuckRunThreshold)
        {
            faults.Add(SensorFaultKind.StuckMeasurement);
            diag.Add($"STUCK_MEASUREMENT:run={_stuckRun}");
        }

        // 12. Cross-sensor disagreement
        if (crossSensorReferenceValue.HasValue && double.IsFinite(crossSensorReferenceValue.Value) && double.IsFinite(value))
        {
            double diff = Math.Abs(value - crossSensorReferenceValue.Value);
            if (diff > _opt.CrossSensorTolerance)
            {
                faults.Add(SensorFaultKind.CrossSensorDisagreement);
                diag.Add($"CROSS_SENSOR_MISMATCH:diff={diff:F3}>{_opt.CrossSensorTolerance:F3}");
            }
        }

        // Update sliding window for noise / bias shift / drift analysis when value & time are sane
        if (double.IsFinite(value) && !faults.Contains(SensorFaultKind.DuplicateData) && !faults.Contains(SensorFaultKind.FutureTimestamp))
        {
            _window.Enqueue((deviceUtc, value));
            while (_window.Count > Math.Max(6, _opt.WindowSize))
                _window.Dequeue();

            if (!_referenceBaselineMean.HasValue && _window.Count >= 6)
                _referenceBaselineMean = _window.Average(x => x.Value);

            if (_window.Count >= 6)
            {
                var arr = _window.ToArray();
                double mean = arr.Average(x => x.Value);
                double variance = arr.Sum(x => (x.Value - mean) * (x.Value - mean)) / Math.Max(1, arr.Length - 1);
                double std = Math.Sqrt(variance);

                // 3. Noise increase
                if (_opt.BaselineNoiseStd > 0 && std > _opt.BaselineNoiseStd * _opt.NoiseSpikeMultiplier)
                {
                    faults.Add(SensorFaultKind.NoiseIncrease);
                    diag.Add($"NOISE_SPIKE:std={std:F4}>threshold={_opt.BaselineNoiseStd * _opt.NoiseSpikeMultiplier:F4}");
                }

                // 5. Bias shift
                if (_referenceBaselineMean.HasValue && Math.Abs(mean - _referenceBaselineMean.Value) > _opt.BiasShiftThreshold)
                {
                    faults.Add(SensorFaultKind.BiasShift);
                    diag.Add($"BIAS_SHIFT:delta={mean - _referenceBaselineMean.Value:F3}");
                }

                // 4. Slow drift (linear trend over sliding window)
                double t0 = 0.0;
                double spanS = (arr[^1].TsUtc - arr[0].TsUtc).TotalSeconds;
                if (spanS > 0.2)
                {
                    double meanT = arr.Average(x => (x.TsUtc - arr[0].TsUtc).TotalSeconds);
                    double num = 0.0, den = 0.0;
                    foreach (var pt in arr)
                    {
                        double dt = (pt.TsUtc - arr[0].TsUtc).TotalSeconds - meanT;
                        num += dt * (pt.Value - mean);
                        den += dt * dt;
                    }
                    t0 = den > 1e-9 ? num / den : 0.0;
                    if (Math.Abs(t0) > _opt.DriftSlopeThresholdPerSec)
                    {
                        faults.Add(SensorFaultKind.SlowDrift);
                        diag.Add($"DRIFT_DETECTED:slope={t0:F4}/s");
                    }
                }
            }
        }

        if (!faults.Contains(SensorFaultKind.DuplicateData) && !faults.Contains(SensorFaultKind.FutureTimestamp))
        {
            _lastSequence = sequence;
            _lastDeviceUtc = deviceUtc;
            _lastValue = value;
        }

        bool hardReject = faults.Any(f => f is SensorFaultKind.Disconnected
            or SensorFaultKind.StuckMeasurement
            or SensorFaultKind.FutureTimestamp
            or SensorFaultKind.StaleData
            or SensorFaultKind.DuplicateData
            or SensorFaultKind.PhysicallyInconsistent
            or SensorFaultKind.CrossSensorDisagreement);

        var state = hardReject
            ? SensorHealthState.Failing
            : faults.Count > 0
                ? SensorHealthState.Degraded
                : SensorHealthState.Healthy;

        double score = hardReject
            ? 0.0
            : Math.Clamp(1.0 - faults.Count * 0.22, 0.25, 1.0);

        return new SensorHealthAssessmentResult(
            _opt.SensorId,
            SampleTrustedForFusion: !hardReject,
            HealthState: state,
            ReliabilityScore01: score,
            ActiveFaults: faults,
            Diagnostics: diag);
    }
}
