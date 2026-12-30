using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

/// <summary>
/// Explicit provenance classification for hardware/sensor telemetry displayed in Studio Ops and Web Ops.
/// Simulated or replayed streams must NEVER masquerade as physical hardware.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareTelemetryProvenanceV1
{
    Unknown = 0,
    Simulation = 1,
    Replay = 2,
    Physical = 3
}

/// <summary>
/// P10.2-02: Fine-grained 7-level evidence source carried alongside coarse provenance.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareEvidenceSourceV1
{
    SyntheticFixture = 0,
    SyntheticFileReplay = 1,
    RecordedPhysicalCapture = 2,
    VirtualTransport = 3,
    PhysicalSensor = 4,
    HardwareInTheLoop = 5,
    FieldMeasurement = 6
}

/// <summary>
/// P10 hardware verification maturity level (L0 contract through L6 field-verified).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareVerificationLevelV1
{
    L0_Contract = 0,
    L1_SyntheticSimulation = 1,
    L2_RecordedCaptureReplay = 2,
    L3_VirtualSerialLoopback = 3,
    L4_PhysicalBenchReadOnly = 4,
    L5_VehicleBenchNoActuation = 5,
    L6_FieldVerified = 6
}

/// <summary>
/// Calibration readiness state reported for a sensor channel.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareCalibrationStateV1
{
    Unknown = 0,
    NotRequired = 1,
    Uncalibrated = 2,
    CalibratedValid = 3,
    InvalidatedDeviceReplaced = 4,
    Expired = 5,
    Failed = 6
}

/// <summary>
/// P10.2 Section 9 &amp; 10: Versioned communication link telemetry contract carrying all 9 health metrics.
/// </summary>
public sealed record HardwareCommLinkTelemetryV1(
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
    string? LastError = null)
{
    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(LinkName) &&
        !string.IsNullOrWhiteSpace(Medium) &&
        !string.IsNullOrWhiteSpace(SupportStatus) &&
        !string.IsNullOrWhiteSpace(HealthState) &&
        double.IsFinite(LatencyMs) && LatencyMs >= 0.0 &&
        double.IsFinite(PacketLossRate) && PacketLossRate >= 0.0 && PacketLossRate <= 1.0 &&
        double.IsFinite(BandwidthBps) && BandwidthBps >= 0.0 &&
        double.IsFinite(EffectiveGoodputBps) && EffectiveGoodputBps >= 0.0 &&
        double.IsFinite(JitterMs) && JitterMs >= 0.0 &&
        QueueDepth >= 0 &&
        ReconnectCount >= 0 &&
        double.IsFinite(EnergyConsumedWh) && EnergyConsumedWh >= 0.0;
}

/// <summary>
/// Versioned read-only hardware sensor telemetry record for Studio Ops and Web Ops integration (P10 / P10.2 / P13).
/// </summary>
public sealed record HardwareSensorTelemetryV1(
    string SchemaVersion,
    string SensorName,
    string SensorKind,
    string DeviceId,
    string ConnectionType,
    double MeasurementFrequencyHz,
    double DataAgeMs,
    double LatencyMs,
    HardwareCalibrationStateV1 CalibrationStatus,
    double Confidence01,
    double PacketLossRate,
    string? LastError,
    HardwareTelemetryProvenanceV1 ProvenanceMode,
    HardwareVerificationLevelV1 VerificationLevel,
    string DriverName,
    string DriverVersion,
    string LifecycleState,
    DateTimeOffset UpdatedUtc,
    HardwareEvidenceSourceV1? EvidenceSource = null)
{
    public const string CurrentSchemaVersion = "hydronom.hardware_sensor_telemetry.v1";

    public bool IsValid()
    {
        if (!string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
            return false;
        if (string.IsNullOrWhiteSpace(SensorName) ||
            string.IsNullOrWhiteSpace(SensorKind) ||
            string.IsNullOrWhiteSpace(DeviceId) ||
            string.IsNullOrWhiteSpace(ConnectionType) ||
            string.IsNullOrWhiteSpace(DriverName) ||
            string.IsNullOrWhiteSpace(DriverVersion) ||
            string.IsNullOrWhiteSpace(LifecycleState))
            return false;

        if (!Enum.IsDefined(ProvenanceMode) || ProvenanceMode == HardwareTelemetryProvenanceV1.Unknown)
            return false;
        if (!Enum.IsDefined(VerificationLevel))
            return false;
        if (!Enum.IsDefined(CalibrationStatus))
            return false;
        if (EvidenceSource.HasValue && !Enum.IsDefined(EvidenceSource.Value))
            return false;

        if (!double.IsFinite(MeasurementFrequencyHz) || MeasurementFrequencyHz < 0.0)
            return false;
        if (!double.IsFinite(DataAgeMs) || DataAgeMs < 0.0)
            return false;
        if (!double.IsFinite(LatencyMs) || LatencyMs < 0.0)
            return false;
        if (!double.IsFinite(Confidence01) || Confidence01 < 0.0 || Confidence01 > 1.0)
            return false;
        if (!double.IsFinite(PacketLossRate) || PacketLossRate < 0.0 || PacketLossRate > 1.0)
            return false;
        if (UpdatedUtc == default)
            return false;

        if (ProvenanceMode != HardwareTelemetryProvenanceV1.Physical &&
            VerificationLevel >= HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly)
            return false;

        if (EvidenceSource is HardwareEvidenceSourceV1.SyntheticFixture
            or HardwareEvidenceSourceV1.SyntheticFileReplay
            or HardwareEvidenceSourceV1.VirtualTransport
            && VerificationLevel >= HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly)
            return false;

        if (ProvenanceMode == HardwareTelemetryProvenanceV1.Physical &&
            VerificationLevel == HardwareVerificationLevelV1.L1_SyntheticSimulation)
            return false;

        return true;
    }
}

/// <summary>
/// Aggregated vehicle-scoped hardware sensor &amp; communication link telemetry snapshot.
/// P13-02: Adds optional backward-compatible SessionId, Sequence, SimTimeSeconds, and RealWallClockUtc
/// so simulation clock and real wall clock remain strictly separated during Gateway freshness enforcement.
/// </summary>
public sealed record HardwareSensorSuiteSnapshotV1(
    string SchemaVersion,
    string VehicleId,
    DateTimeOffset GeneratedUtc,
    bool MotorActuationEnabled,
    IReadOnlyList<HardwareSensorTelemetryV1> Sensors,
    IReadOnlyList<HardwareCommLinkTelemetryV1>? CommunicationLinks = null,
    string? SessionId = null,
    long? Sequence = null,
    double? SimTimeSeconds = null,
    DateTimeOffset? RealWallClockUtc = null)
{
    public const string CurrentSchemaVersion = "hydronom.hardware_sensor_suite.v1";

    public bool IsValid()
    {
        if (!string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
            return false;
        if (string.IsNullOrWhiteSpace(VehicleId) || GeneratedUtc == default || Sensors is null)
            return false;
        if (Sequence.HasValue && Sequence.Value < 0)
            return false;
        if (SimTimeSeconds.HasValue && (!double.IsFinite(SimTimeSeconds.Value) || SimTimeSeconds.Value < 0.0))
            return false;
        if (!Sensors.All(s => s is not null && s.IsValid()))
            return false;
        if (CommunicationLinks is not null && !CommunicationLinks.All(l => l is not null && l.IsValid()))
            return false;
        return true;
    }
}
