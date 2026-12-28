using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Fusion.Estimation;

public enum MultiRateIngestDisposition
{
    Accepted = 0,
    RejectedDuplicate = 1,
    RejectedLateOutsideWindow = 2,
    RejectedInvalidTimestamp = 3,
    AcceptedWithCalibrationReset = 4
}

public readonly record struct MultiRateIngestResult(
    MultiRateIngestDisposition Disposition,
    string SensorId,
    string SampleId,
    string Reason);

public enum HeldModalityStatus
{
    Missing = 0,
    FreshMeasured = 1,
    HeldWithinTtl = 2,
    ExpiredMissing = 3
}

public sealed record ResolvedModalitySample(
    SensorDataKind Kind,
    HeldModalityStatus Status,
    SensorSample? Sample,
    double AgeMs);

public sealed record MultiRateCohortSnapshot(
    DateTime EvaluationUtc,
    IReadOnlyList<SensorSample> NewlyConsumedOrdered,
    IReadOnlyDictionary<SensorDataKind, ResolvedModalitySample> Modalities,
    long TotalConsumedCount,
    long DuplicateRejectedCount,
    long LateRejectedCount,
    long CalibrationResetCount);

/// <summary>
/// Multi-rate sensor measurement ingestion and cohort buffer (HYD-P01).
///
/// Guarantees:
/// 1. Separates capture time (<c>Timing.CaptureUtc</c>), arrival time (<c>arrivalUtc</c>), and late-acceptance window.
/// 2. Consumes duplicated and out-of-order IMU / GNSS / Depth samples strictly ONCE (ordered by capture time).
/// 3. Immediately invalidates prior buffered and held history for a sensor when its <c>CalibrationId</c> changes.
/// 4. Expires held modality values strictly to <see cref="HeldModalityStatus.ExpiredMissing"/> once TTL elapses.
/// </summary>
public sealed class MultiRateMeasurementBuffer
{
    private sealed class ModalityState
    {
        public string? ActiveCalibrationId { get; set; }
        public SensorSample? LastConsumedSample { get; set; }
        public DateTime LastCaptureUtc { get; set; }
    }

    private readonly double _lateAcceptanceWindowMs;
    private readonly double _maxHoldAgeMs;
    private readonly int _maxSeenIdsPerSensor;

    private readonly List<SensorSample> _pending = new();
    private readonly HashSet<string> _seenSampleIds = new(StringComparer.Ordinal);
    private readonly HashSet<(string SensorId, long Sequence)> _seenSequences = new();
    private readonly Dictionary<string, string> _sensorCalibrationIds = new(StringComparer.Ordinal);
    private readonly Dictionary<SensorDataKind, ModalityState> _modalityStates = new();

    private DateTime _watermarkCaptureUtc = DateTime.MinValue;

    public MultiRateMeasurementBuffer(
        double lateAcceptanceWindowMs = 250.0,
        double maxHoldAgeMs = 1_500.0,
        int maxSeenIdsPerSensor = 10_000)
    {
        if (!double.IsFinite(lateAcceptanceWindowMs) || lateAcceptanceWindowMs < 0.0)
            throw new ArgumentOutOfRangeException(nameof(lateAcceptanceWindowMs));
        if (!double.IsFinite(maxHoldAgeMs) || maxHoldAgeMs <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxHoldAgeMs));
        if (maxSeenIdsPerSensor <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSeenIdsPerSensor));

        _lateAcceptanceWindowMs = lateAcceptanceWindowMs;
        _maxHoldAgeMs = maxHoldAgeMs;
        _maxSeenIdsPerSensor = maxSeenIdsPerSensor;
    }

    public double LateAcceptanceWindowMs => _lateAcceptanceWindowMs;
    public double MaxHoldAgeMs => _maxHoldAgeMs;
    public long TotalConsumedCount { get; private set; }
    public long DuplicateRejectedCount { get; private set; }
    public long LateRejectedCount { get; private set; }
    public long CalibrationResetCount { get; private set; }

    /// <summary>
    /// Ingests a raw sensor sample with explicit <paramref name="arrivalUtc"/> distinct from capture timestamp.
    /// </summary>
    public MultiRateIngestResult Ingest(SensorSample sample, DateTime arrivalUtc)
    {
        if (arrivalUtc == default || arrivalUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("arrivalUtc must be valid UTC.", nameof(arrivalUtc));

        DateTime captureUtc = sample.Timing.CaptureUtc != default ? sample.Timing.CaptureUtc : sample.TimestampUtc;
        if (captureUtc == default || captureUtc.Kind != DateTimeKind.Utc || captureUtc > arrivalUtc.AddMilliseconds(50.0))
        {
            return new MultiRateIngestResult(
                MultiRateIngestDisposition.RejectedInvalidTimestamp,
                sample.Sensor.SensorId,
                sample.SampleId,
                "INVALID_OR_FUTURE_CAPTURE_TIMESTAMP");
        }

        string sensorId = sample.Sensor.SensorId;
        string sampleId = sample.SampleId;
        var seqKey = (sensorId, sample.Sequence);

        // Strict once-only deduplication by SampleId OR (SensorId, Sequence)
        if (_seenSampleIds.Contains(sampleId) || _seenSequences.Contains(seqKey))
        {
            DuplicateRejectedCount++;
            return new MultiRateIngestResult(
                MultiRateIngestDisposition.RejectedDuplicate,
                sensorId,
                sampleId,
                "DUPLICATE_SAMPLE_OR_SEQUENCE");
        }

        // Late-acceptance gate measured against capture watermark (NOT arrival time!)
        if (_watermarkCaptureUtc != DateTime.MinValue)
        {
            double latenessMs = (_watermarkCaptureUtc - captureUtc).TotalMilliseconds;
            if (latenessMs > _lateAcceptanceWindowMs)
            {
                LateRejectedCount++;
                return new MultiRateIngestResult(
                    MultiRateIngestDisposition.RejectedLateOutsideWindow,
                    sensorId,
                    sampleId,
                    $"LATE_OUTSIDE_WINDOW({latenessMs:F1}ms>{_lateAcceptanceWindowMs:F1}ms)");
            }
        }

        // Calibration change invalidates all prior buffered & held history for that sensor/modality!
        bool calibrationChanged = false;
        string calId = string.IsNullOrWhiteSpace(sample.CalibrationId) ? "default" : sample.CalibrationId.Trim();
        if (_sensorCalibrationIds.TryGetValue(sensorId, out var prevCal) &&
            !string.Equals(prevCal, calId, StringComparison.Ordinal))
        {
            calibrationChanged = true;
            CalibrationResetCount++;
            _pending.RemoveAll(s => string.Equals(s.Sensor.SensorId, sensorId, StringComparison.Ordinal));
            if (_modalityStates.TryGetValue(sample.DataKind, out var mod) &&
                mod.LastConsumedSample is { } prevSample &&
                string.Equals(prevSample.Sensor.SensorId, sensorId, StringComparison.Ordinal))
            {
                mod.LastConsumedSample = null;
                mod.LastCaptureUtc = default;
                mod.ActiveCalibrationId = calId;
            }
        }
        _sensorCalibrationIds[sensorId] = calId;

        _seenSampleIds.Add(sampleId);
        _seenSequences.Add(seqKey);
        if (_seenSampleIds.Count > _maxSeenIdsPerSensor * 8)
        {
            _seenSampleIds.Clear();
            _seenSequences.Clear();
            _seenSampleIds.Add(sampleId);
            _seenSequences.Add(seqKey);
        }

        _pending.Add(sample);
        if (captureUtc > _watermarkCaptureUtc)
            _watermarkCaptureUtc = captureUtc;

        return new MultiRateIngestResult(
            calibrationChanged ? MultiRateIngestDisposition.AcceptedWithCalibrationReset : MultiRateIngestDisposition.Accepted,
            sensorId,
            sampleId,
            calibrationChanged ? $"CALIBRATION_CHANGED:{calId}" : "ACCEPTED");
    }

    /// <summary>
    /// Drains all pending samples in exact <c>CaptureUtc</c> order (consuming each sample strictly once)
    /// and resolves every tracked modality's freshness/hold/expiry state at <paramref name="evaluationUtc"/>.
    /// </summary>
    public MultiRateCohortSnapshot ConsumeCohort(DateTime evaluationUtc)
    {
        if (evaluationUtc == default || evaluationUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("evaluationUtc must be valid UTC.", nameof(evaluationUtc));

        var ordered = _pending
            .OrderBy(s => s.Timing.CaptureUtc != default ? s.Timing.CaptureUtc : s.TimestampUtc)
            .ThenBy(s => s.Sequence)
            .ThenBy(s => s.SampleId, StringComparer.Ordinal)
            .ToArray();
        _pending.Clear();

        var freshKindsThisTick = new HashSet<SensorDataKind>();
        foreach (var s in ordered)
        {
            TotalConsumedCount++;
            DateTime capUtc = s.Timing.CaptureUtc != default ? s.Timing.CaptureUtc : s.TimestampUtc;
            if (!_modalityStates.TryGetValue(s.DataKind, out var mod))
            {
                mod = new ModalityState();
                _modalityStates[s.DataKind] = mod;
            }

            if (capUtc >= mod.LastCaptureUtc)
            {
                mod.LastConsumedSample = s;
                mod.LastCaptureUtc = capUtc;
                mod.ActiveCalibrationId = s.CalibrationId;
                freshKindsThisTick.Add(s.DataKind);
            }
        }

        var resolved = new Dictionary<SensorDataKind, ResolvedModalitySample>();
        foreach (var kv in _modalityStates)
        {
            var kind = kv.Key;
            var mod = kv.Value;

            if (mod.LastConsumedSample is not { } lastSample || mod.LastCaptureUtc == default)
            {
                resolved[kind] = new ResolvedModalitySample(kind, HeldModalityStatus.Missing, null, double.PositiveInfinity);
                continue;
            }

            double ageMs = Math.Max(0.0, (evaluationUtc - mod.LastCaptureUtc).TotalMilliseconds);
            if (ageMs > _maxHoldAgeMs)
            {
                // Held value expired -> MUST appear missing (never return stale held sample as valid!)
                resolved[kind] = new ResolvedModalitySample(kind, HeldModalityStatus.ExpiredMissing, null, ageMs);
            }
            else if (freshKindsThisTick.Contains(kind))
            {
                resolved[kind] = new ResolvedModalitySample(kind, HeldModalityStatus.FreshMeasured, lastSample, ageMs);
            }
            else
            {
                resolved[kind] = new ResolvedModalitySample(kind, HeldModalityStatus.HeldWithinTtl, lastSample, ageMs);
            }
        }

        return new MultiRateCohortSnapshot(
            EvaluationUtc: evaluationUtc,
            NewlyConsumedOrdered: ordered,
            Modalities: resolved,
            TotalConsumedCount: TotalConsumedCount,
            DuplicateRejectedCount: DuplicateRejectedCount,
            LateRejectedCount: LateRejectedCount,
            CalibrationResetCount: CalibrationResetCount);
    }
}
