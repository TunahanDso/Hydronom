using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Diagnostics;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Sensors.Lidar.Models;
using Hydronom.Core.Time;
using Hydronom.Simulation.Sensors;

namespace Hydronom.Runtime.Sensors.Faults;

/// <summary>
/// Shared deterministic simulation sensor fault adapter for BOTH <c>Profile</c> and <c>Config</c>
/// sensor sources. Delegates deterministic seeded disturbance/dropout/stuck/outlier/latency/drift
/// execution to <see cref="SensorFaultInjector"/>, strictly preserves original measurement
/// <c>CaptureUtc</c> timestamps, and records requested vs actually applied effects across
/// PreFault, DuringFault, and PostFault recovery phases.
/// </summary>
public sealed class FaultInjectingSensorBackend : ISensorBackend
{
    private const double DegToRad = Math.PI / 180.0;
    private const double LatMeters = 111_320.0;
    private const double HydrostaticKPaPerMeter = 9.97;
    private const double SurfacePressureKPa = 101.325;

    private sealed record BufferedSampleEntry(
        double ReleaseSimTimeSec,
        SensorSample OriginalSample,
        ScheduledRuntimeSensorFaultRule Rule);

    private readonly ISensorBackend _inner;
    private readonly ITimeSource _timeSource;
    private readonly IReadOnlyList<ScheduledRuntimeSensorFaultRule> _rules;
    private readonly SensorFaultAuditRecorder _audit;
    private readonly Dictionary<string, SensorFaultInjector> _injectorsByFaultId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<BufferedSampleEntry> _latencyQueue = new();

    private double? _lastReadSimTimeSec;
    private ImuSampleData? _frozenImu;
    private GpsSampleData? _frozenGps;
    private DepthSampleData? _frozenDepth;
    private DateTime _lastDeliveredCaptureUtc;

    private FaultInjectingSensorBackend(
        ISensorBackend inner,
        ITimeSource timeSource,
        IReadOnlyList<ScheduledRuntimeSensorFaultRule> rules,
        int baseSeed,
        SensorFaultAuditRecorder audit)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _timeSource = timeSource ?? throw new ArgumentNullException(nameof(timeSource));
        // Deterministic precedence sorting so simultaneous overlapping faults compose reproducibly
        // regardless of configuration list order.
        _rules = (rules ?? throw new ArgumentNullException(nameof(rules)))
            .OrderBy(r => r.CompositionPrecedence)
            .ThenBy(r => r.FaultId, StringComparer.Ordinal)
            .ToArray();
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));

        foreach (var rule in _rules)
        {
            _audit.BindRuleToSensor(rule.FaultId, _inner.Identity.SensorId);
            ulong ruleSeed = ComputeDeterministicSeed(baseSeed, _inner.Identity.SensorId, rule.FaultId, rule.SeedOffset);

            var profile = new SensorDisturbanceProfile(
                SensorId: _inner.Identity.SensorId,
                IsGpsSensor: false, // physical underwater GPS blackout is handled by physics/GPS; scheduled rules drive fault injection
                ConstantBias: rule.FaultType == ScheduledRuntimeSensorFaultType.ImuBiasDrift ? rule.ConstantBias : Vec3.Zero,
                RandomWalkStdDevPerSqrtSec: rule.FaultType == ScheduledRuntimeSensorFaultType.ImuBiasDrift ? rule.RandomWalkStdDevPerSqrtSec : Vec3.Zero,
                LatencySec: 0.0,
                OutlierMagnitude: rule.OutlierOffset);

            var injector = new SensorFaultInjector(profile, ruleSeed);
            if (rule.FaultType == ScheduledRuntimeSensorFaultType.GpsDropout)
                injector.AddScheduledFault(new ScheduledSensorFault(_inner.Identity.SensorId, SensorFaultKind.Dropout, rule.StartSimTimeSec, rule.EndSimTimeSec));
            else if (rule.FaultType == ScheduledRuntimeSensorFaultType.ImuStuck)
                injector.AddScheduledFault(new ScheduledSensorFault(_inner.Identity.SensorId, SensorFaultKind.Stuck, rule.StartSimTimeSec, rule.EndSimTimeSec));
            else if (rule.FaultType == ScheduledRuntimeSensorFaultType.Outlier)
                injector.AddScheduledFault(new ScheduledSensorFault(_inner.Identity.SensorId, SensorFaultKind.Outlier, rule.StartSimTimeSec, rule.EndSimTimeSec, rule.OutlierOffset));

            _injectorsByFaultId[rule.FaultId] = injector;
        }
    }

    /// <summary>
    /// Wraps <paramref name="backend"/> ONLY if at least one rule in <paramref name="schedule"/> targets it.
    /// Fault-free runs return <paramref name="backend"/> untouched for zero behavioral or performance drift.
    /// </summary>
    public static ISensorBackend WrapIfTargeted(
        ISensorBackend backend,
        ITimeSource timeSource,
        SensorFaultScheduleConfig? schedule,
        SensorFaultAuditRecorder? audit,
        string? profileMountId = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(timeSource);

        if (schedule is null || !schedule.HasRules || audit is null)
            return backend;

        var matched = schedule.Rules
            .Where(r => r.MatchesBackend(backend.Identity, profileMountId))
            .ToArray();

        if (matched.Length == 0)
            return backend;

        return new FaultInjectingSensorBackend(backend, timeSource, matched, schedule.BaseSeed, audit);
    }

    public SensorIdentity Identity => _inner.Identity;
    public SensorSourceInfo Source => _inner.Source;
    public SensorCapabilitySet Capabilities => _inner.Capabilities;
    public bool IsOpen => _inner.IsOpen;

    public ValueTask OpenAsync(CancellationToken cancellationToken = default) =>
        _inner.OpenAsync(cancellationToken);

    public ValueTask CloseAsync(CancellationToken cancellationToken = default) =>
        _inner.CloseAsync(cancellationToken);

    public ValueTask<SensorHealthSnapshot> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(GetHealthSnapshot());
    }

    public SensorHealthSnapshot GetHealthSnapshot()
    {
        var snap = _inner.GetHealthSnapshot();
        if (_lastDeliveredCaptureUtc == default)
            return snap;
        var now = _timeSource.UtcNow;
        double ageMs = Math.Max(0.0, (now - _lastDeliveredCaptureUtc).TotalMilliseconds);
        return snap with
        {
            TimestampUtc = now,
            LastSampleUtc = _lastDeliveredCaptureUtc,
            LastGoodSampleUtc = _lastDeliveredCaptureUtc,
            LastSampleAgeMs = ageMs
        };
    }

    public async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var raw = await _inner.ReadAsync(cancellationToken).ConfigureAwait(false);
        double simTimeSec = _timeSource.Elapsed.TotalSeconds;
        double dtSec = _lastReadSimTimeSec.HasValue
            ? Math.Max(1e-3, simTimeSec - _lastReadSimTimeSec.Value)
            : 0.05;
        _lastReadSimTimeSec = simTimeSec;
        DateTime deliveryUtc = _timeSource.UtcNow;

        if (raw is null)
        {
            foreach (var rule in _rules)
            {
                _audit.RecordRead(
                    simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                    rule.ClassifyPhase(simTimeSec), rule.IsActiveAt(simTimeSec),
                    applied: false, appliedFaultType: "None", sampleDelivered: false,
                    originalCaptureUtc: null, deliveryUtc: deliveryUtc, effectiveAgeMs: null,
                    details: "INNER_BACKEND_RETURNED_NULL");
            }
            return null;
        }

        SensorSample current = raw.Value;
        DateTime originalCaptureUtc = current.Timing.CaptureUtc;
        bool suppressed = false;
        bool deliveredFromPostFaultDrain = false;
        ScheduledRuntimeSensorFaultRule? drainedPostFaultRule = null;

        // Explicit deterministic handling of pending GPS latency FIFO queue once the latency fault window ends.
        bool latencyRuleActiveNow = _rules.Any(r => r.FaultType == ScheduledRuntimeSensorFaultType.GpsLatency && r.IsActiveAt(simTimeSec));
        if (!latencyRuleActiveNow && _latencyQueue.Count > 0)
        {
            var pendingRule = _latencyQueue.Peek().Rule;
            if (pendingRule.LatencyExitPolicy == LatencyQueueExitPolicy.DrainPendingOnFaultEnd)
            {
                // Drain ONLY the pending fault-window FIFO entries in strict chronological order so the queue
                // terminates deterministically in O(backlog) ticks and transitions cleanly to SensorDataRestored.
                // Any live sample arriving while a buffered entry occupies this tick is explicitly accounted for
                // (never silently dropped).
                if (_latencyQueue.Peek().ReleaseSimTimeSec <= simTimeSec + 1e-9)
                {
                    var released = _latencyQueue.Dequeue();

                    var origTiming = released.OriginalSample.Timing;
                    var delayedTiming = SensorTiming.FromCapture(
                        captureUtc: origTiming.CaptureUtc,
                        receiveUtc: deliveryUtc,
                        publishUtc: deliveryUtc,
                        targetRateHz: origTiming.TargetRateHz,
                        effectiveRateHz: origTiming.EffectiveRateHz);
                    var delayedQuality = released.OriginalSample.Quality.WithTiming(
                        ageMs: delayedTiming.CaptureAgeMs,
                        latencyMs: delayedTiming.CaptureAgeMs,
                        targetRateHz: delayedTiming.TargetRateHz,
                        effectiveRateHz: delayedTiming.EffectiveRateHz);

                    // Explicitly record that this tick's live sample was superseded while draining the delayed FIFO backlog.
                    _audit.RecordRead(
                        simTimeSec, released.Rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase: "PostFaultDrain", requestedActive: false, applied: false,
                        appliedFaultType: "Discarded",
                        sampleDelivered: false, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc, effectiveAgeMs: 0.0,
                        details: $"LIVE_SAMPLE_SUPERSEDED_WHILE_DRAINING_FIFO(remaining={_latencyQueue.Count})",
                        explicitOutcome: SensorFaultOutcomeKindV1.MeasurementDiscarded,
                        discardReason: "LIVE_SAMPLE_SUPERSEDED_DURING_FIFO_DRAIN");

                    current = released.OriginalSample with
                    {
                        TimestampUtc = origTiming.CaptureUtc,
                        Timing = delayedTiming,
                        Quality = delayedQuality,
                        TraceId = $"{released.OriginalSample.TraceId}-postfault-drained"
                    };
                    deliveredFromPostFaultDrain = true;
                    drainedPostFaultRule = released.Rule;

                    _audit.RecordRead(
                        simTimeSec, released.Rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase: "PostFaultDrain", requestedActive: false, applied: true,
                        appliedFaultType: SensorFaultKind.Delayed.ToString(),
                        sampleDelivered: true, originalCaptureUtc: origTiming.CaptureUtc,
                        deliveryUtc: deliveryUtc, effectiveAgeMs: delayedTiming.CaptureAgeMs,
                        details: $"DRAINED_PENDING_FIFO_SAMPLE(ageMs={delayedTiming.CaptureAgeMs:F1},remaining={_latencyQueue.Count})",
                        explicitOutcome: SensorFaultOutcomeKindV1.MeasurementDelayed);
                }
                else
                {
                    // Pending delayed entry's release time has not yet arrived; wait without re-growing the queue.
                    _audit.RecordRead(
                        simTimeSec, pendingRule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase: "PostFaultDrain", requestedActive: false, applied: false,
                        appliedFaultType: "Discarded",
                        sampleDelivered: false, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc, effectiveAgeMs: 0.0,
                        details: $"LIVE_SAMPLE_SUPERSEDED_WAITING_FOR_FIFO_RELEASE(queue={_latencyQueue.Count})",
                        explicitOutcome: SensorFaultOutcomeKindV1.MeasurementDiscarded,
                        discardReason: "LIVE_SAMPLE_SUPERSEDED_DURING_FIFO_DRAIN");

                    suppressed = true;
                    deliveredFromPostFaultDrain = true;
                    drainedPostFaultRule = pendingRule;

                    _audit.RecordRead(
                        simTimeSec, pendingRule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase: "PostFaultDrain", requestedActive: false, applied: true,
                        appliedFaultType: SensorFaultKind.Delayed.ToString(),
                        sampleDelivered: false, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc, effectiveAgeMs: null,
                        details: $"WAITING_FOR_PENDING_FIFO_DRAIN(queue={_latencyQueue.Count})",
                        explicitOutcome: SensorFaultOutcomeKindV1.MeasurementDelayed);
                }
            }
            else
            {
                // Explicit DiscardPendingOnFaultEnd: record EVERY discarded sample with exact count & reason!
                int discardedCount = 0;
                while (_latencyQueue.Count > 0)
                {
                    var dropped = _latencyQueue.Dequeue();
                    discardedCount++;
                    string reason = dropped.ReleaseSimTimeSec <= simTimeSec + 1e-9
                        ? "LATENCY_WINDOW_ENDED_EXPIRED_FIFO_DISCARDED"
                        : "LATENCY_WINDOW_ENDED_PENDING_FIFO_DISCARDED";
                    _audit.RecordRead(
                        simTimeSec, dropped.Rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase: "PostFault", requestedActive: false, applied: false,
                        appliedFaultType: "Discarded",
                        sampleDelivered: false, originalCaptureUtc: dropped.OriginalSample.Timing.CaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - dropped.OriginalSample.Timing.CaptureUtc).TotalMilliseconds,
                        details: $"DISCARDED_PENDING_FIFO_SAMPLE(#{discardedCount},policy=DiscardPendingOnFaultEnd)",
                        explicitOutcome: SensorFaultOutcomeKindV1.MeasurementDiscarded,
                        discardReason: reason);
                }
            }
        }

        // Clear frozen latches when no Stuck rule is active
        if (!_rules.Any(r => r.FaultType == ScheduledRuntimeSensorFaultType.ImuStuck && r.IsActiveAt(simTimeSec)))
        {
            _frozenImu = null;
            _frozenGps = null;
            _frozenDepth = null;
        }

        foreach (var rule in _rules)
        {
            if (deliveredFromPostFaultDrain && ReferenceEquals(rule, drainedPostFaultRule))
                continue;

            string phase = rule.ClassifyPhase(simTimeSec);
            bool requestedActive = rule.IsActiveAt(simTimeSec);

            if (!requestedActive)
            {
                _audit.RecordRead(
                    simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                    phase, requestedActive: false, applied: false, appliedFaultType: "None",
                    sampleDelivered: !suppressed, originalCaptureUtc: current.Timing.CaptureUtc,
                    deliveryUtc: deliveryUtc,
                    effectiveAgeMs: current.Timing.HasOrderedUtc ? (deliveryUtc - current.Timing.CaptureUtc).TotalMilliseconds : null,
                    details: phase == "PreFault" ? "PRE_FAULT_NOMINAL" : "POST_FAULT_SENSOR_DATA_RESTORED");
                continue;
            }

            if (suppressed)
            {
                _audit.RecordRead(
                    simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                    phase, requestedActive: true, applied: false, appliedFaultType: "SuppressedByEarlierRule",
                    sampleDelivered: false, originalCaptureUtc: originalCaptureUtc,
                    deliveryUtc: deliveryUtc, effectiveAgeMs: null,
                    details: "SAMPLE_ALREADY_SUPPRESSED_BY_HIGHER_PRECEDENCE_RULE",
                    explicitOutcome: SensorFaultOutcomeKindV1.FaultRequested);
                continue;
            }

            switch (rule.FaultType)
            {
                case ScheduledRuntimeSensorFaultType.GpsDropout:
                {
                    var inj = _injectorsByFaultId[rule.FaultId];
                    var res = inj.Process(Vec3.Zero, originalCaptureUtc, simTimeSec, dtSec);
                    suppressed = !res.Delivered;
                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: suppressed,
                        appliedFaultType: suppressed ? SensorFaultKind.Dropout.ToString() : "None",
                        sampleDelivered: !suppressed, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc, effectiveAgeMs: null,
                        details: "DROPOUT_SUPPRESSED_SAMPLE");
                    break;
                }

                case ScheduledRuntimeSensorFaultType.GpsLatency:
                {
                    _latencyQueue.Enqueue(new BufferedSampleEntry(
                        ReleaseSimTimeSec: simTimeSec + rule.LatencySec,
                        OriginalSample: current,
                        Rule: rule));

                    if (_latencyQueue.Peek().ReleaseSimTimeSec <= simTimeSec + 1e-9)
                    {
                        var released = _latencyQueue.Dequeue();
                        // CRITICAL: Preserve original physical CaptureUtc and SimulationProvenance!
                        // Advance ReceiveUtc and PublishUtc to actual delivery time so CaptureAgeMs reflects true latency.
                        var origTiming = released.OriginalSample.Timing;
                        var delayedTiming = SensorTiming.FromCapture(
                            captureUtc: origTiming.CaptureUtc,
                            receiveUtc: deliveryUtc,
                            publishUtc: deliveryUtc,
                            targetRateHz: origTiming.TargetRateHz,
                            effectiveRateHz: origTiming.EffectiveRateHz);
                        var delayedQuality = released.OriginalSample.Quality.WithTiming(
                            ageMs: delayedTiming.CaptureAgeMs,
                            latencyMs: delayedTiming.CaptureAgeMs,
                            targetRateHz: delayedTiming.TargetRateHz,
                            effectiveRateHz: delayedTiming.EffectiveRateHz);

                        current = released.OriginalSample with
                        {
                            TimestampUtc = origTiming.CaptureUtc,
                            Timing = delayedTiming,
                            Quality = delayedQuality,
                            TraceId = $"{released.OriginalSample.TraceId}-delayed"
                        };

                        _audit.RecordRead(
                            simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                            phase, requestedActive: true, applied: true,
                            appliedFaultType: SensorFaultKind.Delayed.ToString(),
                            sampleDelivered: true, originalCaptureUtc: origTiming.CaptureUtc,
                            deliveryUtc: deliveryUtc, effectiveAgeMs: delayedTiming.CaptureAgeMs,
                            details: $"RELEASED_DELAYED_SAMPLE(ageMs={delayedTiming.CaptureAgeMs:F1})");
                    }
                    else
                    {
                        suppressed = true;
                        _audit.RecordRead(
                            simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                            phase, requestedActive: true, applied: true,
                            appliedFaultType: SensorFaultKind.Delayed.ToString(),
                            sampleDelivered: false, originalCaptureUtc: originalCaptureUtc,
                            deliveryUtc: deliveryUtc, effectiveAgeMs: null,
                            details: $"BUFFERED_IN_LATENCY_FIFO(latencySec={rule.LatencySec:F3},queue={_latencyQueue.Count})");
                    }
                    break;
                }

                case ScheduledRuntimeSensorFaultType.ImuStuck:
                {
                    var inj = _injectorsByFaultId[rule.FaultId];
                    bool applied = false;
                    if (current.Data is ImuSampleData imu)
                    {
                        _frozenImu ??= imu;
                        var frozen = _frozenImu.Value;
                        _ = inj.Process(new Vec3(imu.RollDeg ?? 0.0, imu.PitchDeg ?? 0.0, imu.YawDeg ?? 0.0), originalCaptureUtc, simTimeSec, dtSec);
                        current = current with { Data = frozen, TraceId = $"{current.TraceId}-stuck" };
                        applied = true;
                    }
                    else if (current.Data is GpsSampleData gps)
                    {
                        _frozenGps ??= gps;
                        _ = inj.Process(new Vec3(gps.X ?? 0.0, gps.Y ?? 0.0, gps.Z ?? 0.0), originalCaptureUtc, simTimeSec, dtSec);
                        current = current with { Data = _frozenGps.Value, TraceId = $"{current.TraceId}-stuck" };
                        applied = true;
                    }
                    else if (current.Data is DepthSampleData depth)
                    {
                        _frozenDepth ??= depth;
                        _ = inj.Process(new Vec3(0, 0, depth.DepthMeters), originalCaptureUtc, simTimeSec, dtSec);
                        current = current with { Data = _frozenDepth.Value, TraceId = $"{current.TraceId}-stuck" };
                        applied = true;
                    }

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: applied,
                        appliedFaultType: applied ? SensorFaultKind.Stuck.ToString() : "None",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: applied ? "FROZEN_SAMPLE_VALUE_HELD" : "UNSUPPORTED_DATA_TYPE_FOR_STUCK");
                    break;
                }

                case ScheduledRuntimeSensorFaultType.ImuBiasDrift:
                {
                    var inj = _injectorsByFaultId[rule.FaultId];
                    bool applied = false;
                    string detail = "UNSUPPORTED_DATA_TYPE_FOR_BIAS_DRIFT";
                    if (current.Data is ImuSampleData imu)
                    {
                        var gyroRes = inj.Process(new Vec3(imu.GxRadSec, imu.GyRadSec, imu.GzRadSec), originalCaptureUtc, simTimeSec, dtSec);
                        var delta = gyroRes.MeasuredValue - new Vec3(imu.GxRadSec, imu.GyRadSec, imu.GzRadSec);
                        double yawBiasDeg = delta.Z * (180.0 / Math.PI) * Math.Max(dtSec, 0.05);
                        var drifted = imu with
                        {
                            GxRadSec = gyroRes.MeasuredValue.X,
                            GyRadSec = gyroRes.MeasuredValue.Y,
                            GzRadSec = gyroRes.MeasuredValue.Z,
                            YawDeg = imu.YawDeg.HasValue ? NormalizeAngleDeg(imu.YawDeg.Value + yawBiasDeg) : null
                        };
                        current = current with { Data = drifted.Sanitized(), TraceId = $"{current.TraceId}-biasdrift" };
                        applied = true;
                        detail = $"IMU_BIAS_DRIFT(dGz={delta.Z:F4}rad/s,rwZ={gyroRes.ActiveRandomWalkBias.Z:F4})";
                    }

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: applied,
                        appliedFaultType: applied ? "ImuBiasDrift" : "None",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: detail);
                    break;
                }

                case ScheduledRuntimeSensorFaultType.DepthOffset:
                {
                    bool applied = false;
                    string detail = "UNSUPPORTED_DATA_TYPE_FOR_DEPTH_OFFSET";
                    if (current.Data is DepthSampleData depth)
                    {
                        double newDepth = Math.Max(0.0, depth.DepthMeters + rule.OffsetMeters);
                        double? newAlt = depth.AltitudeMeters.HasValue ? depth.AltitudeMeters.Value - rule.OffsetMeters : null;
                        double newPressure = SurfacePressureKPa + newDepth * HydrostaticKPaPerMeter;
                        var shifted = depth with
                        {
                            DepthMeters = newDepth,
                            AltitudeMeters = newAlt,
                            PressureKPa = newPressure
                        };
                        current = current with { Data = shifted.Sanitized(), TraceId = $"{current.TraceId}-depthoffset" };
                        applied = true;
                        detail = $"DEPTH_OFFSET(offsetM={rule.OffsetMeters:F3},newDepthM={newDepth:F3})";
                    }

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: applied,
                        appliedFaultType: applied ? "DepthOffset" : "None",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: detail);
                    break;
                }

                case ScheduledRuntimeSensorFaultType.Outlier:
                {
                    var inj = _injectorsByFaultId[rule.FaultId];
                    bool applied = false;
                    string detail = "UNSUPPORTED_DATA_TYPE_FOR_OUTLIER";
                    if (current.Data is GpsSampleData gps)
                    {
                        double gx = gps.X ?? 0.0, gy = gps.Y ?? 0.0, gz = gps.Z ?? 0.0;
                        var res = inj.Process(new Vec3(gx, gy, gz), originalCaptureUtc, simTimeSec, dtSec);
                        double dx = res.MeasuredValue.X - gx;
                        double dy = res.MeasuredValue.Y - gy;
                        double latVal = gps.Latitude ?? 0.0;
                        double lonVal = gps.Longitude ?? 0.0;
                        double cosLat = Math.Cos(latVal * DegToRad);
                        var spiked = gps with
                        {
                            X = gps.X.HasValue ? res.MeasuredValue.X : null,
                            Y = gps.Y.HasValue ? res.MeasuredValue.Y : null,
                            Z = gps.Z.HasValue ? res.MeasuredValue.Z : null,
                            AltitudeMeters = gps.AltitudeMeters.HasValue ? res.MeasuredValue.Z : null,
                            Latitude = gps.Latitude.HasValue ? latVal + dy / LatMeters : null,
                            Longitude = gps.Longitude.HasValue ? lonVal + dx / Math.Max(1e-9, LatMeters * cosLat) : null
                        };
                        current = current with { Data = spiked.Sanitized(), TraceId = $"{current.TraceId}-outlier" };
                        applied = res.AppliedFault == SensorFaultKind.Outlier;
                        detail = $"GPS_OUTLIER(dx={dx:F2}m,dy={dy:F2}m)";
                    }
                    else if (current.Data is ImuSampleData imu)
                    {
                        var res = inj.Process(new Vec3(imu.RollDeg ?? 0.0, imu.PitchDeg ?? 0.0, imu.YawDeg ?? 0.0), originalCaptureUtc, simTimeSec, dtSec);
                        var spiked = imu with
                        {
                            RollDeg = imu.RollDeg.HasValue ? res.MeasuredValue.X : null,
                            PitchDeg = imu.PitchDeg.HasValue ? res.MeasuredValue.Y : null,
                            YawDeg = imu.YawDeg.HasValue ? NormalizeAngleDeg(res.MeasuredValue.Z) : null
                        };
                        current = current with { Data = spiked.Sanitized(), TraceId = $"{current.TraceId}-outlier" };
                        applied = res.AppliedFault == SensorFaultKind.Outlier;
                        detail = $"IMU_OUTLIER(dYaw={rule.OutlierOffset.Z:F2}deg)";
                    }
                    else if (current.Data is DepthSampleData depth)
                    {
                        var res = inj.Process(new Vec3(0.0, 0.0, depth.DepthMeters), originalCaptureUtc, simTimeSec, dtSec);
                        double newDepth = Math.Max(0.0, res.MeasuredValue.Z);
                        var spiked = depth with
                        {
                            DepthMeters = newDepth,
                            AltitudeMeters = -newDepth,
                            PressureKPa = SurfacePressureKPa + newDepth * HydrostaticKPaPerMeter
                        };
                        current = current with { Data = spiked.Sanitized(), TraceId = $"{current.TraceId}-outlier" };
                        applied = res.AppliedFault == SensorFaultKind.Outlier;
                        detail = $"DEPTH_OUTLIER(newDepthM={newDepth:F2})";
                    }

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: applied,
                        appliedFaultType: applied ? SensorFaultKind.Outlier.ToString() : "None",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: detail);
                    break;
                }

                case ScheduledRuntimeSensorFaultType.LidarEmptyScan:
                {
                    bool applied = false;
                    if (current.Data is LaserScan scan)
                    {
                        var emptyScan = scan with
                        {
                            RangesMeters = Array.Empty<double>(),
                            Points = Array.Empty<LidarPoint2D>(),
                            ObstacleHints = Array.Empty<LidarObstacleHint>()
                        };
                        current = current with
                        {
                            Data = emptyScan.Sanitized(),
                            Quality = current.Quality.WithError("LIDAR_EMPTY_SCAN_FAULT"),
                            TraceId = $"{current.TraceId}-lidar-empty"
                        };
                        applied = true;
                    }

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: applied,
                        appliedFaultType: applied ? "LidarEmptyScan" : "None",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: applied ? "LIDAR_EMPTY_SCAN(beams=0)" : "UNSUPPORTED_DATA_TYPE_FOR_LIDAR_EMPTY");
                    break;
                }

                case ScheduledRuntimeSensorFaultType.LidarPartialScan:
                {
                    bool applied = false;
                    string detail = "UNSUPPORTED_DATA_TYPE_FOR_LIDAR_PARTIAL";
                    if (current.Data is LaserScan scan && scan.BeamCount >= 4)
                    {
                        int kept = Math.Max(2, (int)Math.Floor(scan.BeamCount * rule.RetainedFraction));
                        if (kept < scan.BeamCount)
                        {
                            var keptRanges = scan.RangesMeters.Take(kept).ToArray();
                            var keptPoints = scan.Points.Take(kept).ToArray();
                            double newMaxAngle = scan.AngleMinDeg + (kept - 1) * scan.AngleIncrementDeg;
                            var keptHints = scan.ObstacleHints
                                .Where(h => h.BearingDeg >= scan.AngleMinDeg - 1e-6 && h.BearingDeg <= newMaxAngle + 1e-6)
                                .ToArray();
                            var partial = scan with
                            {
                                AngleMaxDeg = newMaxAngle,
                                RangesMeters = keptRanges,
                                Points = keptPoints,
                                ObstacleHints = keptHints
                            };
                            current = current with
                            {
                                Data = partial.Sanitized(),
                                TraceId = $"{current.TraceId}-lidar-partial"
                            };
                            applied = true;
                            detail = $"LIDAR_PARTIAL_SCAN(kept={kept}/{scan.BeamCount})";
                        }
                    }

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: applied,
                        appliedFaultType: applied ? "LidarPartialScan" : "None",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: detail);
                    break;
                }

                case ScheduledRuntimeSensorFaultType.WrongFrame:
                {
                    var wrongSensor = current.Sensor with { FrameId = rule.WrongFrameId };
                    object? updatedData = current.Data;
                    if (current.Data is LaserScan scan)
                    {
                        updatedData = (scan with
                        {
                            PointFrameId = rule.WrongFrameId,
                            BearingFrameId = rule.WrongFrameId
                        }).Sanitized();
                    }
                    var updatedProv = current.SimulationProvenance is { } prov
                        ? prov with { TruthFrameId = rule.WrongFrameId }
                        : (SimObservationProvenance?)null;

                    current = current with
                    {
                        Sensor = wrongSensor.Sanitized(),
                        Data = updatedData,
                        SimulationProvenance = updatedProv,
                        TraceId = $"{current.TraceId}-wrongframe"
                    };

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: true,
                        appliedFaultType: "WrongFrame",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc,
                        effectiveAgeMs: (deliveryUtc - originalCaptureUtc).TotalMilliseconds,
                        details: $"WRONG_FRAME({rule.WrongFrameId})");
                    break;
                }

                case ScheduledRuntimeSensorFaultType.StaleMeasurement:
                {
                    // Backdate capture timestamp by StaleAgeMs while preserving ReceiveUtc/PublishUtc = deliveryUtc
                    // and keeping SimulationProvenance.TruthSampleUtc consistent so downstream staleness gate rejects it.
                    var staleCaptureUtc = originalCaptureUtc - TimeSpan.FromMilliseconds(rule.StaleAgeMs);
                    var staleTiming = SensorTiming.FromCapture(
                        captureUtc: staleCaptureUtc,
                        receiveUtc: deliveryUtc,
                        publishUtc: deliveryUtc,
                        targetRateHz: current.Timing.TargetRateHz,
                        effectiveRateHz: current.Timing.EffectiveRateHz);
                    var staleProv = current.SimulationProvenance is { } prov
                        ? prov with
                        {
                            TruthSampleUtc = staleCaptureUtc,
                            WorldCapturedUtc = prov.WorldCapturedUtc.HasValue ? staleCaptureUtc : null,
                            WorldUpdatedUtc = prov.WorldUpdatedUtc.HasValue ? staleCaptureUtc : null
                        }
                        : (SimObservationProvenance?)null;
                    var staleQuality = current.Quality.WithTiming(
                        ageMs: staleTiming.CaptureAgeMs,
                        latencyMs: staleTiming.ReceiveToPublishMs,
                        targetRateHz: staleTiming.TargetRateHz,
                        effectiveRateHz: staleTiming.EffectiveRateHz);

                    current = current with
                    {
                        TimestampUtc = staleCaptureUtc,
                        Timing = staleTiming,
                        Quality = staleQuality,
                        SimulationProvenance = staleProv,
                        TraceId = $"{current.TraceId}-stale"
                    };

                    _audit.RecordRead(
                        simTimeSec, rule, Identity.SensorId, Identity.DataKind.ToString(),
                        phase, requestedActive: true, applied: true,
                        appliedFaultType: "StaleMeasurement",
                        sampleDelivered: true, originalCaptureUtc: originalCaptureUtc,
                        deliveryUtc: deliveryUtc, effectiveAgeMs: staleTiming.CaptureAgeMs,
                        details: $"STALE_MEASUREMENT(ageMs={staleTiming.CaptureAgeMs:F1})");
                    break;
                }
            }
        }

        if (suppressed)
            return null;

        _lastDeliveredCaptureUtc = current.Timing.CaptureUtc;
        return current;
    }

    /// <summary>
    /// Cross-platform deterministic 64-bit FNV-1a seed derivation from (baseSeed, sensorId, faultId, seedOffset).
    /// Never uses non-deterministic <c>string.GetHashCode()</c>.
    /// </summary>
    public static ulong ComputeDeterministicSeed(int baseSeed, string sensorId, string faultId, int seedOffset)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        string composite = $"{baseSeed}|{sensorId.Trim().ToLowerInvariant()}|{faultId.Trim().ToLowerInvariant()}|{seedOffset}";
        foreach (byte b in Encoding.UTF8.GetBytes(composite))
        {
            hash ^= b;
            hash *= prime;
        }
        return hash == 0 ? 0x9E3779B97F4A7C15UL : hash;
    }

    private static double NormalizeAngleDeg(double deg)
    {
        double a = deg % 360.0;
        if (a > 180.0) a -= 360.0;
        if (a < -180.0) a += 360.0;
        return a;
    }
}
