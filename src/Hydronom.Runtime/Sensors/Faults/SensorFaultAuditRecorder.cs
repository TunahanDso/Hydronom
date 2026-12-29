using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Sensors.Faults;

/// <summary>
/// Read-only downstream recovery observation sink allowing estimator or mission telemetry observers
/// to report <c>EstimatorRecoveryObserved</c> and <c>MissionRecoveryObserved</c> independently of
/// the sensor fault adapter (which can ONLY attest <c>SensorDataRestored</c>).
/// </summary>
public interface ISensorFaultDownstreamRecoveryObserver
{
    void RecordEstimatorRecoveryObservation(string faultId, double simTimeSec, string evidence);
    void RecordMissionRecoveryObservation(string faultId, double simTimeSec, string evidence);
}

/// <summary>
/// Deterministic, thread-safe audit recorder that tracks requested vs actually applied sensor fault
/// injection events across PreFault, DuringFault, PostFaultDrain, and PostFault recovery phases.
/// Explicitly separates suppressed, delayed, discarded, normal delivered, adapter-provable sensor restoration,
/// and downstream estimator/mission recovery observations.
/// </summary>
public sealed class SensorFaultAuditRecorder : ISensorFaultDownstreamRecoveryObserver
{
    private sealed class RuleAccumulator
    {
        public ScheduledRuntimeSensorFaultRule Rule { get; }
        public string MatchedSensorId { get; set; } = string.Empty;
        public int PreFaultNormalReadCount { get; set; }
        public int RequestedReadCount { get; set; }
        public int AppliedReadCount { get; set; }
        public int PostFaultNormalReadCount { get; set; }
        public int SuppressedReadCount { get; set; }
        public int DelayedReadCount { get; set; }
        public int DiscardedReadCount { get; set; }
        public int DrainedPostFaultReadCount { get; set; }
        public List<string> DiscardReasons { get; } = new();
        public double? FirstRequestedSimTimeSec { get; set; }
        public double? FirstAppliedSimTimeSec { get; set; }
        public double? LastAppliedSimTimeSec { get; set; }
        public double? SensorDataRestoredSimTimeSec { get; set; }
        public bool EstimatorRecoveryObserved { get; set; }
        public double? EstimatorRecoverySimTimeSec { get; set; }
        public string? EstimatorEvidence { get; set; }
        public bool MissionRecoveryObserved { get; set; }
        public double? MissionRecoverySimTimeSec { get; set; }
        public string? MissionEvidence { get; set; }

        public RuleAccumulator(ScheduledRuntimeSensorFaultRule rule) => Rule = rule;
    }

    private readonly object _gate = new();
    private readonly int _seed;
    private readonly string _sensorSource;
    private readonly string? _auditOutputPath;
    private readonly Dictionary<string, RuleAccumulator> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ScheduledRuntimeSensorFaultRule> _ruleOrder = new();
    private readonly List<SensorFaultEventRecordV1> _events = new();
    private readonly HashSet<string> _lastTickRequestedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lastTickAppliedIds = new(StringComparer.OrdinalIgnoreCase);
    private double _lastSimTimeSec;
    private readonly int _maxEvents;

    public SensorFaultAuditRecorder(
        SensorFaultScheduleConfig schedule,
        string sensorSource,
        int maxEvents = 20_000)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        _seed = schedule.BaseSeed;
        _sensorSource = string.IsNullOrWhiteSpace(sensorSource) ? "unknown" : sensorSource.Trim();
        _auditOutputPath = schedule.AuditOutputPath;
        _maxEvents = Math.Max(256, maxEvents);

        foreach (var rule in schedule.Rules)
        {
            _ruleOrder.Add(rule);
            _rules[rule.FaultId] = new RuleAccumulator(rule);
        }
    }

    public string? AuditOutputPath => _auditOutputPath;
    public int RuleCount => _ruleOrder.Count;

    public void BindRuleToSensor(string faultId, string sensorId)
    {
        lock (_gate)
        {
            if (_rules.TryGetValue(faultId, out var acc) && string.IsNullOrWhiteSpace(acc.MatchedSensorId))
                acc.MatchedSensorId = sensorId;
        }
    }

    public void RecordEstimatorRecoveryObservation(string faultId, double simTimeSec, string evidence)
    {
        if (string.IsNullOrWhiteSpace(faultId) || !double.IsFinite(simTimeSec))
            return;

        lock (_gate)
        {
            if (_rules.TryGetValue(faultId, out var acc) && !acc.EstimatorRecoveryObserved)
            {
                acc.EstimatorRecoveryObserved = true;
                acc.EstimatorRecoverySimTimeSec = simTimeSec;
                acc.EstimatorEvidence = string.IsNullOrWhiteSpace(evidence) ? "ESTIMATOR_RESUMED_ACCEPTING_SENSOR" : evidence.Trim();
            }
        }
    }

    public void RecordMissionRecoveryObservation(string faultId, double simTimeSec, string evidence)
    {
        if (string.IsNullOrWhiteSpace(faultId) || !double.IsFinite(simTimeSec))
            return;

        lock (_gate)
        {
            if (_rules.TryGetValue(faultId, out var acc) && !acc.MissionRecoveryObserved)
            {
                acc.MissionRecoveryObserved = true;
                acc.MissionRecoverySimTimeSec = simTimeSec;
                acc.MissionEvidence = string.IsNullOrWhiteSpace(evidence) ? "MISSION_PROGRESSION_RESUMED" : evidence.Trim();
            }
        }
    }

    public void RecordRead(
        double simTimeSec,
        ScheduledRuntimeSensorFaultRule rule,
        string sensorId,
        string dataKind,
        string phase,
        bool requestedActive,
        bool applied,
        string appliedFaultType,
        bool sampleDelivered,
        DateTime? originalCaptureUtc,
        DateTime deliveryUtc,
        double? effectiveAgeMs,
        string details,
        SensorFaultOutcomeKindV1? explicitOutcome = null,
        string? discardReason = null)
    {
        lock (_gate)
        {
            if (Math.Abs(simTimeSec - _lastSimTimeSec) > 1e-9)
            {
                _lastSimTimeSec = simTimeSec;
                _lastTickRequestedIds.Clear();
                _lastTickAppliedIds.Clear();
            }

            SensorFaultOutcomeKindV1 outcome = explicitOutcome ?? ClassifyOutcome(phase, requestedActive, applied, sampleDelivered, appliedFaultType, discardReason);

            if (_rules.TryGetValue(rule.FaultId, out var acc))
            {
                if (string.IsNullOrWhiteSpace(acc.MatchedSensorId))
                    acc.MatchedSensorId = sensorId;

                if (outcome == SensorFaultOutcomeKindV1.MeasurementDiscarded)
                {
                    acc.DiscardedReadCount++;
                    if (!string.IsNullOrWhiteSpace(discardReason) && !acc.DiscardReasons.Contains(discardReason, StringComparer.Ordinal))
                        acc.DiscardReasons.Add(discardReason);
                }
                else if (outcome == SensorFaultOutcomeKindV1.MeasurementSuppressed)
                {
                    acc.SuppressedReadCount++;
                }
                else if (outcome == SensorFaultOutcomeKindV1.MeasurementDelayed)
                {
                    acc.DelayedReadCount++;
                    if (phase is "PostFault" or "PostFaultDrain")
                        acc.DrainedPostFaultReadCount++;
                }

                if (phase == "PreFault" && !applied && sampleDelivered)
                {
                    acc.PreFaultNormalReadCount++;
                }
                else if (phase == "DuringFault")
                {
                    if (requestedActive)
                    {
                        acc.RequestedReadCount++;
                        acc.FirstRequestedSimTimeSec ??= simTimeSec;
                        _lastTickRequestedIds.Add(rule.FaultId);
                    }
                    if (applied)
                    {
                        acc.AppliedReadCount++;
                        acc.FirstAppliedSimTimeSec ??= simTimeSec;
                        acc.LastAppliedSimTimeSec = simTimeSec;
                        _lastTickAppliedIds.Add(rule.FaultId);
                    }
                }
                else if (phase is "PostFault" or "PostFaultDrain")
                {
                    if (outcome == SensorFaultOutcomeKindV1.MeasurementDiscarded)
                    {
                        // Pending buffered sample explicitly discarded on window exit (not a normal delivered sample)
                    }
                    else if (applied)
                    {
                        // Delayed sample draining from FIFO right after fault window ends
                        acc.AppliedReadCount++;
                        acc.LastAppliedSimTimeSec = simTimeSec;
                        _lastTickAppliedIds.Add(rule.FaultId);
                    }
                    else if (sampleDelivered)
                    {
                        acc.PostFaultNormalReadCount++;
                        if (acc.AppliedReadCount > 0 && acc.SensorDataRestoredSimTimeSec is null)
                        {
                            acc.SensorDataRestoredSimTimeSec = simTimeSec;
                            if (explicitOutcome is null)
                                outcome = SensorFaultOutcomeKindV1.SensorDataRestored;
                        }
                    }
                }
            }

            if (_events.Count < _maxEvents)
            {
                _events.Add(new SensorFaultEventRecordV1(
                    SimTimeSec: simTimeSec,
                    FaultId: rule.FaultId,
                    SensorId: sensorId,
                    DataKind: dataKind,
                    Phase: phase,
                    RequestedFaultType: rule.FaultType.ToString(),
                    RequestedActive: requestedActive,
                    Applied: applied,
                    AppliedFaultType: appliedFaultType,
                    SampleDelivered: sampleDelivered,
                    OriginalCaptureUtc: originalCaptureUtc,
                    DeliveryUtc: deliveryUtc,
                    EffectiveAgeMs: effectiveAgeMs,
                    Details: details,
                    Outcome: outcome,
                    DiscardReason: discardReason));
            }
        }
    }

    private static SensorFaultOutcomeKindV1 ClassifyOutcome(
        string phase,
        bool requestedActive,
        bool applied,
        bool sampleDelivered,
        string appliedFaultType,
        string? discardReason)
    {
        if (!string.IsNullOrWhiteSpace(discardReason))
            return SensorFaultOutcomeKindV1.MeasurementDiscarded;
        if (applied && string.Equals(appliedFaultType, "Delayed", StringComparison.OrdinalIgnoreCase))
            return SensorFaultOutcomeKindV1.MeasurementDelayed;
        if (applied && !sampleDelivered)
            return SensorFaultOutcomeKindV1.MeasurementSuppressed;
        if (applied)
            return SensorFaultOutcomeKindV1.FaultApplied;
        if (requestedActive)
            return SensorFaultOutcomeKindV1.FaultRequested;
        if (sampleDelivered)
            return SensorFaultOutcomeKindV1.NormalSampleDelivered;
        return SensorFaultOutcomeKindV1.MeasurementSuppressed;
    }

    public SensorFaultTelemetrySnapshotV1 BuildSnapshot(double? simTimeSec = null)
    {
        lock (_gate)
        {
            var ruleSummaries = _ruleOrder.Select(r =>
            {
                var acc = _rules[r.FaultId];
                bool restored = acc.AppliedReadCount > 0 && acc.PostFaultNormalReadCount > 0;
                return new SensorFaultRuleLifecycleV1(
                    FaultId: r.FaultId,
                    TargetSensor: r.TargetSensor,
                    MatchedSensorId: acc.MatchedSensorId,
                    RequestedFaultType: r.FaultType.ToString(),
                    StartSimTimeSec: r.StartSimTimeSec,
                    EndSimTimeSec: r.EndSimTimeSec,
                    PreFaultNormalReadCount: acc.PreFaultNormalReadCount,
                    RequestedReadCount: acc.RequestedReadCount,
                    AppliedReadCount: acc.AppliedReadCount,
                    PostFaultNormalReadCount: acc.PostFaultNormalReadCount,
                    FirstRequestedSimTimeSec: acc.FirstRequestedSimTimeSec,
                    FirstAppliedSimTimeSec: acc.FirstAppliedSimTimeSec,
                    LastAppliedSimTimeSec: acc.LastAppliedSimTimeSec,
                    RecoveredSimTimeSec: acc.SensorDataRestoredSimTimeSec,
                    RecoveredToNormal: restored,
                    SuppressedReadCount: acc.SuppressedReadCount,
                    DelayedReadCount: acc.DelayedReadCount,
                    DiscardedReadCount: acc.DiscardedReadCount,
                    DrainedPostFaultReadCount: acc.DrainedPostFaultReadCount,
                    DiscardReasons: acc.DiscardReasons.ToArray(),
                    SensorDataRestored: restored,
                    SensorDataRestoredSimTimeSec: acc.SensorDataRestoredSimTimeSec,
                    LatencyQueueExitPolicy: r.FaultType == ScheduledRuntimeSensorFaultType.GpsLatency
                        ? r.LatencyExitPolicy.ToString()
                        : null);
            }).ToArray();

            var downstream = _ruleOrder.Select(r =>
            {
                var acc = _rules[r.FaultId];
                bool restored = acc.AppliedReadCount > 0 && acc.PostFaultNormalReadCount > 0;
                return new DownstreamRecoveryObservationV1(
                    FaultId: r.FaultId,
                    SensorDataRestored: restored,
                    SensorDataRestoredSimTimeSec: acc.SensorDataRestoredSimTimeSec,
                    EstimatorRecoveryObserved: acc.EstimatorRecoveryObserved,
                    EstimatorRecoverySimTimeSec: acc.EstimatorRecoverySimTimeSec,
                    EstimatorEvidence: acc.EstimatorEvidence,
                    MissionRecoveryObserved: acc.MissionRecoveryObserved,
                    MissionRecoverySimTimeSec: acc.MissionRecoverySimTimeSec,
                    MissionEvidence: acc.MissionEvidence);
            }).ToArray();

            return new SensorFaultTelemetrySnapshotV1(
                SchemaVersion: SensorFaultTelemetrySnapshotV1.CurrentSchemaVersion,
                SimTimeSec: simTimeSec ?? _lastSimTimeSec,
                Seed: _seed,
                SensorSource: _sensorSource,
                RuleCount: _ruleOrder.Count,
                RequestedFaultIds: _lastTickRequestedIds.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                AppliedFaultIds: _lastTickAppliedIds.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                Rules: ruleSummaries,
                Events: _events.ToArray(),
                DownstreamRecovery: downstream);
        }
    }

    public void TryWriteAuditFileIfConfigured()
    {
        if (string.IsNullOrWhiteSpace(_auditOutputPath))
            return;

        var snapshot = BuildSnapshot();
        string fullPath = Path.GetFullPath(_auditOutputPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(fullPath, json);
    }
}
