using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Hardware;

/// <summary>
/// Read-only operational health badge computed for a sensor channel in Studio Ops.
/// </summary>
public enum HardwareSensorHealthBadge
{
    Healthy = 0,
    Degraded = 1,
    Stale = 2,
    Faulted = 3
}

/// <summary>
/// Immutable UI-ready row projected from <see cref="HardwareSensorTelemetryV1"/> without coupling
/// Studio XAML views to Hydronom.Core or hardware drivers.
/// </summary>
public sealed record HardwareSensorDisplayRow(
    string SensorName,
    string SensorKind,
    string DeviceId,
    string ConnectionType,
    double MeasurementFrequencyHz,
    double DataAgeMs,
    double LatencyMs,
    string CalibrationStatus,
    double Confidence01,
    double PacketLossRate,
    string LastError,
    string ProvenanceBadge,
    string VerificationBadge,
    HardwareSensorHealthBadge HealthBadge,
    bool IsPhysicalHardware,
    bool IsProducingData = true,
    bool IsAwaitingCalibration = false,
    DateTimeOffset LastDataUtc = default,
    string EvidenceSourceBadge = "");

/// <summary>
/// Immutable UI-ready communication link row projected from <see cref="HardwareCommLinkTelemetryV1"/>.
/// </summary>
public sealed record HardwareCommLinkDisplayRow(
    string LinkName,
    string Medium,
    string SupportStatus,
    bool IsActive,
    bool IsDegraded,
    double LatencyMs,
    double PacketLossRate,
    double BandwidthBps,
    double EffectiveGoodputBps,
    double JitterMs,
    int QueueDepth,
    long ReconnectCount,
    string HealthState,
    double EnergyConsumedWh,
    DateTimeOffset? LastSuccessUtc,
    string LastError);

/// <summary>
/// Aggregated suite-level summary for Studio Ops hardware status header bars answering all 9 P10.2 Section 10 operator questions.
/// </summary>
public sealed record HardwareSuiteHealthSummary(
    string VehicleId,
    DateTimeOffset GeneratedUtc,
    int TotalSensors,
    int HealthyCount,
    int DegradedCount,
    int StaleCount,
    int FaultedCount,
    int PhysicalSensorCount,
    int SimulatedOrReplaySensorCount,
    bool MotorActuationEnabled,
    IReadOnlyList<HardwareSensorDisplayRow> Rows,
    int ProducingDataCount = 0,
    int AwaitingCalibrationCount = 0,
    int ActiveLinkCount = 0,
    int DegradedLinkCount = 0,
    IReadOnlyList<HardwareCommLinkDisplayRow>? LinkRows = null);

/// <summary>
/// Versioned JSON serialization, validation, and projection adapter for Studio Ops hardware &amp; link telemetry (P10 / P10.2).
/// </summary>
public sealed class HardwareTelemetryClientAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    public double StaleAgeThresholdMs { get; }
    public double DegradedPacketLossThreshold { get; }
    public double DegradedConfidenceThreshold { get; }

    public HardwareTelemetryClientAdapter(
        double staleAgeThresholdMs = 1500.0,
        double degradedPacketLossThreshold = 0.05,
        double degradedConfidenceThreshold = 0.65)
    {
        if (!double.IsFinite(staleAgeThresholdMs) || staleAgeThresholdMs <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(staleAgeThresholdMs));
        if (!double.IsFinite(degradedPacketLossThreshold) || degradedPacketLossThreshold < 0.0 || degradedPacketLossThreshold > 1.0)
            throw new ArgumentOutOfRangeException(nameof(degradedPacketLossThreshold));
        if (!double.IsFinite(degradedConfidenceThreshold) || degradedConfidenceThreshold < 0.0 || degradedConfidenceThreshold > 1.0)
            throw new ArgumentOutOfRangeException(nameof(degradedConfidenceThreshold));

        StaleAgeThresholdMs = staleAgeThresholdMs;
        DegradedPacketLossThreshold = degradedPacketLossThreshold;
        DegradedConfidenceThreshold = degradedConfidenceThreshold;
    }

    public string SerializeSnapshot(HardwareSensorSuiteSnapshotV1 snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.IsValid())
            throw new ArgumentException("HardwareSensorSuiteSnapshotV1 failed strict contract validation.", nameof(snapshot));
        return JsonSerializer.Serialize(snapshot, JsonOptions);
    }

    public bool TryParseSnapshot(string json, out HardwareSensorSuiteSnapshotV1? snapshot, out string? error)
    {
        snapshot = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "EMPTY_HARDWARE_TELEMETRY_JSON";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<HardwareSensorSuiteSnapshotV1>(json, JsonOptions);
            if (parsed is null)
            {
                error = "NULL_HARDWARE_TELEMETRY_PAYLOAD";
                return false;
            }

            if (!parsed.IsValid())
            {
                error = "INVALID_HARDWARE_TELEMETRY_CONTRACT";
                return false;
            }

            snapshot = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"MALFORMED_HARDWARE_TELEMETRY_JSON: {ex.Message}";
            return false;
        }
    }

    public HardwareSuiteHealthSummary Project(HardwareSensorSuiteSnapshotV1 snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.IsValid())
            throw new ArgumentException("HardwareSensorSuiteSnapshotV1 failed strict contract validation.", nameof(snapshot));

        var rows = new List<HardwareSensorDisplayRow>(snapshot.Sensors.Count);
        int healthy = 0, degraded = 0, stale = 0, faulted = 0, physical = 0, nonPhysical = 0;
        int producing = 0, awaitingCal = 0;

        foreach (var s in snapshot.Sensors)
        {
            var badge = EvaluateHealth(s);
            switch (badge)
            {
                case HardwareSensorHealthBadge.Healthy: healthy++; break;
                case HardwareSensorHealthBadge.Degraded: degraded++; break;
                case HardwareSensorHealthBadge.Stale: stale++; break;
                case HardwareSensorHealthBadge.Faulted: faulted++; break;
            }

            bool isPhys = s.ProvenanceMode == HardwareTelemetryProvenanceV1.Physical;
            if (isPhys) physical++; else nonPhysical++;

            bool isProducing = s.MeasurementFrequencyHz > 0.0 && s.DataAgeMs <= StaleAgeThresholdMs &&
                               !s.LifecycleState.Equals("Offline", StringComparison.OrdinalIgnoreCase);
            if (isProducing) producing++;

            bool needsCal = s.CalibrationStatus is HardwareCalibrationStateV1.Uncalibrated
                or HardwareCalibrationStateV1.Expired
                or HardwareCalibrationStateV1.InvalidatedDeviceReplaced;
            if (needsCal) awaitingCal++;

            rows.Add(new HardwareSensorDisplayRow(
                SensorName: s.SensorName,
                SensorKind: s.SensorKind,
                DeviceId: s.DeviceId,
                ConnectionType: s.ConnectionType,
                MeasurementFrequencyHz: s.MeasurementFrequencyHz,
                DataAgeMs: s.DataAgeMs,
                LatencyMs: s.LatencyMs,
                CalibrationStatus: s.CalibrationStatus.ToString(),
                Confidence01: s.Confidence01,
                PacketLossRate: s.PacketLossRate,
                LastError: string.IsNullOrWhiteSpace(s.LastError) ? "-" : s.LastError,
                ProvenanceBadge: s.ProvenanceMode.ToString().ToUpperInvariant(),
                VerificationBadge: s.VerificationLevel.ToString(),
                HealthBadge: badge,
                IsPhysicalHardware: isPhys,
                IsProducingData: isProducing,
                IsAwaitingCalibration: needsCal,
                LastDataUtc: s.UpdatedUtc,
                EvidenceSourceBadge: s.EvidenceSource?.ToString() ?? s.ProvenanceMode.ToString()));
        }

        var linkRows = new List<HardwareCommLinkDisplayRow>();
        int activeLinks = 0, degradedLinks = 0;
        if (snapshot.CommunicationLinks is not null)
        {
            foreach (var l in snapshot.CommunicationLinks)
            {
                if (l.IsActive) activeLinks++;
                if (l.IsDegraded) degradedLinks++;
                linkRows.Add(new HardwareCommLinkDisplayRow(
                    l.LinkName, l.Medium, l.SupportStatus, l.IsActive, l.IsDegraded,
                    l.LatencyMs, l.PacketLossRate, l.BandwidthBps, l.EffectiveGoodputBps,
                    l.JitterMs, l.QueueDepth, l.ReconnectCount, l.HealthState,
                    l.EnergyConsumedWh, l.LastSuccessUtc, string.IsNullOrWhiteSpace(l.LastError) ? "-" : l.LastError));
            }
        }

        return new HardwareSuiteHealthSummary(
            VehicleId: snapshot.VehicleId,
            GeneratedUtc: snapshot.GeneratedUtc,
            TotalSensors: rows.Count,
            HealthyCount: healthy,
            DegradedCount: degraded,
            StaleCount: stale,
            FaultedCount: faulted,
            PhysicalSensorCount: physical,
            SimulatedOrReplaySensorCount: nonPhysical,
            MotorActuationEnabled: snapshot.MotorActuationEnabled,
            Rows: rows,
            ProducingDataCount: producing,
            AwaitingCalibrationCount: awaitingCal,
            ActiveLinkCount: activeLinks,
            DegradedLinkCount: degradedLinks,
            LinkRows: linkRows);
    }

    private HardwareSensorHealthBadge EvaluateHealth(HardwareSensorTelemetryV1 s)
    {
        if (!string.IsNullOrWhiteSpace(s.LastError) ||
            s.LifecycleState.Equals("Faulted", StringComparison.OrdinalIgnoreCase) ||
            s.LifecycleState.Equals("Failing", StringComparison.OrdinalIgnoreCase) ||
            s.CalibrationStatus is HardwareCalibrationStateV1.Failed or HardwareCalibrationStateV1.InvalidatedDeviceReplaced)
        {
            return HardwareSensorHealthBadge.Faulted;
        }

        if (s.DataAgeMs > StaleAgeThresholdMs)
            return HardwareSensorHealthBadge.Stale;

        if (s.PacketLossRate >= DegradedPacketLossThreshold ||
            s.Confidence01 < DegradedConfidenceThreshold ||
            s.CalibrationStatus is HardwareCalibrationStateV1.Uncalibrated or HardwareCalibrationStateV1.Expired)
        {
            return HardwareSensorHealthBadge.Degraded;
        }

        return HardwareSensorHealthBadge.Healthy;
    }
}
