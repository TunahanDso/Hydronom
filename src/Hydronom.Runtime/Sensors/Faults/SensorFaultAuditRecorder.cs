using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Sensors.Faults;

/// <summary>
/// Deterministic, thread-safe audit recorder that tracks requested vs actually applied sensor fault
/// injection events across PreFault, DuringFault, and PostFault (recovery) phases.
/// </summary>
public sealed class SensorFaultAuditRecorder
{
    private sealed class RuleAccumulator
    {
        public ScheduledRuntimeSensorFaultRule Rule { get; }
        public string MatchedSensorId { get; set; } = string.Empty;
        public int PreFaultNormalReadCount { get; set; }
        public int RequestedReadCount { get; set; }
        public int AppliedReadCount { get; set; }
        public int PostFaultNormalReadCount { get; set; }
        public double? FirstRequestedSimTimeSec { get; set; }
        public double? FirstAppliedSimTimeSec { get; set; }
        public double? LastAppliedSimTimeSec { get; set; }
        public double? RecoveredSimTimeSec { get; set; }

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
        string details)
    {
        lock (_gate)
        {
            if (Math.Abs(simTimeSec - _lastSimTimeSec) > 1e-9)
            {
                _lastSimTimeSec = simTimeSec;
                _lastTickRequestedIds.Clear();
                _lastTickAppliedIds.Clear();
            }

            if (_rules.TryGetValue(rule.FaultId, out var acc))
            {
                if (string.IsNullOrWhiteSpace(acc.MatchedSensorId))
                    acc.MatchedSensorId = sensorId;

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
                else if (phase == "PostFault")
                {
                    if (applied)
                    {
                        // e.g. delayed sample draining from FIFO right after fault window ends
                        acc.AppliedReadCount++;
                        acc.LastAppliedSimTimeSec = simTimeSec;
                        _lastTickAppliedIds.Add(rule.FaultId);
                    }
                    else if (sampleDelivered)
                    {
                        acc.PostFaultNormalReadCount++;
                        if (acc.AppliedReadCount > 0 && acc.RecoveredSimTimeSec is null)
                            acc.RecoveredSimTimeSec = simTimeSec;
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
                    Details: details));
            }
        }
    }

    public SensorFaultTelemetrySnapshotV1 BuildSnapshot(double? simTimeSec = null)
    {
        lock (_gate)
        {
            var ruleSummaries = _ruleOrder.Select(r =>
            {
                var acc = _rules[r.FaultId];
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
                    RecoveredSimTimeSec: acc.RecoveredSimTimeSec,
                    RecoveredToNormal: acc.AppliedReadCount > 0 && acc.PostFaultNormalReadCount > 0);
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
                Events: _events.ToArray());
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
