using System;
using System.Collections.Generic;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;

namespace Hydronom.Core.Sensors.Hardware.Timing;

public enum TimeSyncDisposition
{
    Accepted = 0,
    RejectedStale = 1,
    RejectedDuplicate = 2,
    RejectedFutureTimestamp = 3,
    RejectedClockJump = 4,
    AcceptedAfterSensorRestart = 5,
    RejectedDisconnected = 6,
    AcceptedAfterUsbReconnect = 7,
    RejectedStuckMeasurement = 8,
    RejectedCrossVehicleData = 9
}

public sealed record TimeSyncMetricsSnapshot(
    DateTime DeviceTimestampUtc,
    DateTime CaptureTimestampUtc,
    DateTime HostReceiveTimestampUtc,
    DateTime FusionTimestampUtc,
    double ClockOffsetMs,
    double ClockDriftPpm,
    double LatencyMs,
    double JitterMs,
    double TimestampUncertaintyMs);

public sealed record TimeSyncEvaluationResult(
    bool Accepted,
    TimeSyncDisposition Disposition,
    string ReasonCode,
    TimeSyncMetricsSnapshot Metrics,
    SensorSample? SynchronizedSample);

public sealed record SensorTimeSynchronizerOptions
{
    public string ExpectedVehicleId { get; init; } = string.Empty;
    public double MaxSampleAgeMs { get; init; } = 2000.0;
    public double MaxFutureSkewMs { get; init; } = 250.0;
    public double ClockJumpThresholdMs { get; init; } = 1500.0;
    public int StuckRunThreshold { get; init; } = 8;
    public double NominalUncertaintyMs { get; init; } = 5.0;
}

/// <summary>
/// P10 Section 5: Sensor time-synchronization and temporal fault guard.
///
/// Tracks Device, Capture, HostReceive, and Fusion timestamps along with clock offset, drift (ppm),
/// latency, jitter, and uncertainty while explicitly catching:
/// - delayed/stale data
/// - duplicate timestamps or sequences
/// - future-timestamped data
/// - clock jumps / regressions
/// - sensor restarts (sequence reset -> clean resync)
/// - connection drops &amp; USB reconnections (identity re-check)
/// - stuck/frozen measurements
/// - cross-vehicle data contamination
///
/// Emits coherent <see cref="SensorSample"/> values compatible with <c>FusionTemporalEvidence</c>.
/// </summary>
public sealed class SensorTimeSynchronizer
{
    private readonly SensorTimeSynchronizerOptions _options;
    private readonly object _gate = new();

    private bool _disconnected;
    private bool _pendingReconnectResync;
    private string? _boundDeviceFingerprint;
    private long _lastSequence = -1;
    private DateTime _lastDeviceUtc;
    private DateTime _lastHostUtc;
    private DateTime _firstDeviceUtc;
    private DateTime _firstHostUtc;
    private double _smoothedOffsetMs;
    private double _driftPpm;
    private double _lastLatencyMs;
    private double _smoothedJitterMs;
    private bool _hasBaseline;
    private string? _lastFingerprintPayload;
    private int _identicalPayloadRun;

    public SensorTimeSynchronizer(SensorTimeSynchronizerOptions? options = null)
    {
        _options = options ?? new SensorTimeSynchronizerOptions();
    }

    public void NotifyConnectionDropped()
    {
        lock (_gate)
        {
            _disconnected = true;
            _identicalPayloadRun = 0;
        }
    }

    public bool NotifyUsbReconnected(string? observedDeviceFingerprint)
    {
        lock (_gate)
        {
            bool sameDevice = string.IsNullOrWhiteSpace(_boundDeviceFingerprint) ||
                              string.IsNullOrWhiteSpace(observedDeviceFingerprint) ||
                              string.Equals(_boundDeviceFingerprint, observedDeviceFingerprint, StringComparison.OrdinalIgnoreCase);

            _disconnected = false;
            _pendingReconnectResync = true;
            _hasBaseline = false;
            _lastSequence = -1;
            _identicalPayloadRun = 0;
            if (!string.IsNullOrWhiteSpace(observedDeviceFingerprint))
                _boundDeviceFingerprint = observedDeviceFingerprint.Trim();
            return sameDevice;
        }
    }

    public TimeSyncEvaluationResult EvaluateAndAlign(
        SensorSample rawSample,
        DateTime deviceTimestampUtc,
        DateTime hostReceiveUtc,
        DateTime fusionClockUtc,
        string? sampleVehicleId = null,
        string? payloadSignatureForStuckCheck = null)
    {
        lock (_gate)
        {
            // 1. Cross-vehicle isolation check
            if (!string.IsNullOrWhiteSpace(_options.ExpectedVehicleId) &&
                !string.IsNullOrWhiteSpace(sampleVehicleId) &&
                !string.Equals(_options.ExpectedVehicleId.Trim(), sampleVehicleId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Reject(TimeSyncDisposition.RejectedCrossVehicleData,
                    $"CROSS_VEHICLE_DATA_REJECTED:expected={_options.ExpectedVehicleId},got={sampleVehicleId}",
                    deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
            }

            // 2. Disconnected check
            if (_disconnected)
            {
                return Reject(TimeSyncDisposition.RejectedDisconnected,
                    "SENSOR_TRANSPORT_DISCONNECTED",
                    deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
            }

            // 3. Future timestamp skew check
            double leadMs = (deviceTimestampUtc - hostReceiveUtc).TotalMilliseconds;
            if (leadMs > _options.MaxFutureSkewMs)
            {
                return Reject(TimeSyncDisposition.RejectedFutureTimestamp,
                    $"FUTURE_TIMESTAMP_SKEW:{leadMs:F1}ms>{_options.MaxFutureSkewMs:F1}ms",
                    deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
            }

            // 4. Delayed / stale sample check
            double ageMs = (fusionClockUtc - deviceTimestampUtc).TotalMilliseconds;
            if (ageMs > _options.MaxSampleAgeMs)
            {
                return Reject(TimeSyncDisposition.RejectedStale,
                    $"STALE_SAMPLE_AGE:{ageMs:F1}ms>{_options.MaxSampleAgeMs:F1}ms",
                    deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
            }

            // 5. Sensor restart detection (sequence drops cleanly back to 0 or 1 while host clock moved forward)
            bool sensorRestarted = _hasBaseline &&
                                   rawSample.Sequence <= 1 &&
                                   _lastSequence > 1 &&
                                   hostReceiveUtc > _lastHostUtc;

            // 6. Duplicate & clock-jump checks (when not recovering from restart/reconnect)
            if (_hasBaseline && !sensorRestarted && !_pendingReconnectResync)
            {
                if (rawSample.Sequence == _lastSequence || deviceTimestampUtc == _lastDeviceUtc)
                {
                    return Reject(TimeSyncDisposition.RejectedDuplicate,
                        $"DUPLICATE_SAMPLE:seq={rawSample.Sequence},ts={deviceTimestampUtc:O}",
                        deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
                }

                if (deviceTimestampUtc < _lastDeviceUtc)
                {
                    return Reject(TimeSyncDisposition.RejectedClockJump,
                        $"CLOCK_REGRESSION:{(deviceTimestampUtc - _lastDeviceUtc).TotalMilliseconds:F1}ms",
                        deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
                }

                double devStepMs = (deviceTimestampUtc - _lastDeviceUtc).TotalMilliseconds;
                double hostStepMs = (hostReceiveUtc - _lastHostUtc).TotalMilliseconds;
                if (Math.Abs(devStepMs - hostStepMs) > _options.ClockJumpThresholdMs)
                {
                    return Reject(TimeSyncDisposition.RejectedClockJump,
                        $"CLOCK_JUMP_DETECTED:devStep={devStepMs:F1}ms,hostStep={hostStepMs:F1}ms",
                        deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
                }
            }

            // 7. Stuck / frozen measurement detection
            if (!string.IsNullOrEmpty(payloadSignatureForStuckCheck))
            {
                if (string.Equals(_lastFingerprintPayload, payloadSignatureForStuckCheck, StringComparison.Ordinal))
                {
                    _identicalPayloadRun++;
                    if (_identicalPayloadRun >= Math.Max(2, _options.StuckRunThreshold))
                    {
                        return Reject(TimeSyncDisposition.RejectedStuckMeasurement,
                            $"STUCK_MEASUREMENT_DETECTED:identicalRun={_identicalPayloadRun}",
                            deviceTimestampUtc, hostReceiveUtc, fusionClockUtc);
                    }
                }
                else
                {
                    _lastFingerprintPayload = payloadSignatureForStuckCheck;
                    _identicalPayloadRun = 1;
                }
            }

            // 8. Compute offset, drift, latency, jitter, uncertainty
            double rawOffsetMs = (hostReceiveUtc - deviceTimestampUtc).TotalMilliseconds;
            double latencyMs = Math.Max(0.0, rawOffsetMs);

            if (!_hasBaseline || sensorRestarted || _pendingReconnectResync)
            {
                _firstDeviceUtc = deviceTimestampUtc;
                _firstHostUtc = hostReceiveUtc;
                _smoothedOffsetMs = rawOffsetMs;
                _driftPpm = 0.0;
                _smoothedJitterMs = 0.0;
                _hasBaseline = true;
            }
            else
            {
                double instJitter = Math.Abs(latencyMs - _lastLatencyMs);
                _smoothedJitterMs = 0.8 * _smoothedJitterMs + 0.2 * instJitter;
                _smoothedOffsetMs = 0.85 * _smoothedOffsetMs + 0.15 * rawOffsetMs;

                double hostSpanS = (hostReceiveUtc - _firstHostUtc).TotalSeconds;
                double devSpanS = (deviceTimestampUtc - _firstDeviceUtc).TotalSeconds;
                if (hostSpanS >= 0.5)
                    _driftPpm = ((devSpanS - hostSpanS) / hostSpanS) * 1_000_000.0;
            }

            _lastLatencyMs = latencyMs;
            _lastDeviceUtc = deviceTimestampUtc;
            _lastHostUtc = hostReceiveUtc;
            _lastSequence = rawSample.Sequence;

            double uncertaintyMs = _options.NominalUncertaintyMs + _smoothedJitterMs + Math.Abs(_driftPpm) * 1e-3;
            DateTime captureUtc = deviceTimestampUtc <= hostReceiveUtc ? deviceTimestampUtc : hostReceiveUtc;
            DateTime publishUtc = fusionClockUtc >= hostReceiveUtc ? fusionClockUtc : hostReceiveUtc;

            var alignedTiming = SensorTiming.FromCapture(
                captureUtc: captureUtc,
                receiveUtc: hostReceiveUtc,
                publishUtc: publishUtc,
                targetRateHz: rawSample.Timing.TargetRateHz,
                effectiveRateHz: rawSample.Timing.EffectiveRateHz);

            var alignedSample = rawSample with
            {
                TimestampUtc = captureUtc,
                Timing = alignedTiming,
                Quality = rawSample.Quality.WithTiming(
                    Math.Max(0.0, (publishUtc - captureUtc).TotalMilliseconds),
                    latencyMs,
                    rawSample.Timing.TargetRateHz,
                    rawSample.Timing.EffectiveRateHz)
            };

            var metrics = new TimeSyncMetricsSnapshot(
                DeviceTimestampUtc: deviceTimestampUtc,
                CaptureTimestampUtc: captureUtc,
                HostReceiveTimestampUtc: hostReceiveUtc,
                FusionTimestampUtc: publishUtc,
                ClockOffsetMs: _smoothedOffsetMs,
                ClockDriftPpm: _driftPpm,
                LatencyMs: latencyMs,
                JitterMs: _smoothedJitterMs,
                TimestampUncertaintyMs: uncertaintyMs);

            TimeSyncDisposition disp;
            string reason;
            if (_pendingReconnectResync)
            {
                _pendingReconnectResync = false;
                disp = TimeSyncDisposition.AcceptedAfterUsbReconnect;
                reason = "RESYNCED_AFTER_USB_RECONNECT";
            }
            else if (sensorRestarted)
            {
                disp = TimeSyncDisposition.AcceptedAfterSensorRestart;
                reason = "RESYNCED_AFTER_SENSOR_RESTART";
            }
            else
            {
                disp = TimeSyncDisposition.Accepted;
                reason = "TIME_SYNC_OK";
            }

            return new TimeSyncEvaluationResult(true, disp, reason, metrics, alignedSample);
        }
    }

    private TimeSyncEvaluationResult Reject(
        TimeSyncDisposition disp,
        string reason,
        DateTime deviceUtc,
        DateTime hostUtc,
        DateTime fusionUtc)
    {
        var metrics = new TimeSyncMetricsSnapshot(
            DeviceTimestampUtc: deviceUtc,
            CaptureTimestampUtc: deviceUtc,
            HostReceiveTimestampUtc: hostUtc,
            FusionTimestampUtc: fusionUtc,
            ClockOffsetMs: _smoothedOffsetMs,
            ClockDriftPpm: _driftPpm,
            LatencyMs: Math.Max(0.0, (hostUtc - deviceUtc).TotalMilliseconds),
            JitterMs: _smoothedJitterMs,
            TimestampUncertaintyMs: double.PositiveInfinity);

        return new TimeSyncEvaluationResult(false, disp, reason, metrics, null);
    }
}
