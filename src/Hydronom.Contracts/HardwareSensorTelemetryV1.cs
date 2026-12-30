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
/// Versioned read-only hardware sensor telemetry record for Studio Ops and Web Ops integration (P10).
/// Strictly independent of Hydronom.Core, Hydronom.Runtime, and UI frameworks.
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
    DateTimeOffset UpdatedUtc)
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

        // Hard provenance guardrail: Simulation or Replay data can NEVER claim L4..L6 physical verification.
        if (ProvenanceMode != HardwareTelemetryProvenanceV1.Physical &&
            VerificationLevel >= HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly)
            return false;

        // Physical provenance must not claim synthetic simulation level.
        if (ProvenanceMode == HardwareTelemetryProvenanceV1.Physical &&
            VerificationLevel == HardwareVerificationLevelV1.L1_SyntheticSimulation)
            return false;

        return true;
    }
}

/// <summary>
/// Aggregated vehicle-scoped hardware sensor telemetry snapshot for Studio Ops / Web Ops screens.
/// </summary>
public sealed record HardwareSensorSuiteSnapshotV1(
    string SchemaVersion,
    string VehicleId,
    DateTimeOffset GeneratedUtc,
    bool MotorActuationEnabled,
    IReadOnlyList<HardwareSensorTelemetryV1> Sensors)
{
    public const string CurrentSchemaVersion = "hydronom.hardware_sensor_suite.v1";

    public bool IsValid()
    {
        if (!string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
            return false;
        if (string.IsNullOrWhiteSpace(VehicleId) || GeneratedUtc == default || Sensors is null)
            return false;
        return Sensors.All(s => s is not null && s.IsValid());
    }
}
