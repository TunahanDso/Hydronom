using System;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Hardware;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class P10StudioHardwareTelemetryContractTests
{
    [Fact]
    public void HardwareSensorTelemetryV1_RoundTripsJson_AndProjectsStudioDisplayRows()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var snapshot = new HardwareSensorSuiteSnapshotV1(
            SchemaVersion: HardwareSensorSuiteSnapshotV1.CurrentSchemaVersion,
            VehicleId: "mavera-01",
            GeneratedUtc: now,
            MotorActuationEnabled: false,
            Sensors: new[]
            {
                new HardwareSensorTelemetryV1(
                    SchemaVersion: HardwareSensorTelemetryV1.CurrentSchemaVersion,
                    SensorName: "Primary GNSS",
                    SensorKind: "Gps",
                    DeviceId: "ublox-m9n-01",
                    ConnectionType: "UsbSerial",
                    MeasurementFrequencyHz: 5.0,
                    DataAgeMs: 42.0,
                    LatencyMs: 18.5,
                    CalibrationStatus: HardwareCalibrationStateV1.CalibratedValid,
                    Confidence01: 0.94,
                    PacketLossRate: 0.002,
                    LastError: null,
                    ProvenanceMode: HardwareTelemetryProvenanceV1.Replay,
                    VerificationLevel: HardwareVerificationLevelV1.L2_RecordedCaptureReplay,
                    DriverName: "Hydronom.Nmea0183Gnss",
                    DriverVersion: "1.0.0",
                    LifecycleState: "Streaming",
                    UpdatedUtc: now),
                new HardwareSensorTelemetryV1(
                    SchemaVersion: HardwareSensorTelemetryV1.CurrentSchemaVersion,
                    SensorName: "Main IMU",
                    SensorKind: "Imu",
                    DeviceId: "witmotion-wt901-01",
                    ConnectionType: "Uart",
                    MeasurementFrequencyHz: 50.0,
                    DataAgeMs: 2400.0,
                    LatencyMs: 12.0,
                    CalibrationStatus: HardwareCalibrationStateV1.Uncalibrated,
                    Confidence01: 0.72,
                    PacketLossRate: 0.01,
                    LastError: null,
                    ProvenanceMode: HardwareTelemetryProvenanceV1.Replay,
                    VerificationLevel: HardwareVerificationLevelV1.L3_VirtualSerialLoopback,
                    DriverName: "Hydronom.WitMotionWT901",
                    DriverVersion: "1.0.0",
                    LifecycleState: "Degraded",
                    UpdatedUtc: now.AddSeconds(-2.4)),
                new HardwareSensorTelemetryV1(
                    SchemaVersion: HardwareSensorTelemetryV1.CurrentSchemaVersion,
                    SensorName: "Depth Transducer",
                    SensorKind: "Depth",
                    DeviceId: "ms5837-01",
                    ConnectionType: "I2c",
                    MeasurementFrequencyHz: 0.0,
                    DataAgeMs: 5000.0,
                    LatencyMs: 0.0,
                    CalibrationStatus: HardwareCalibrationStateV1.InvalidatedDeviceReplaced,
                    Confidence01: 0.0,
                    PacketLossRate: 1.0,
                    LastError: "DEVICE_REPLACED_RECALIBRATION_REQUIRED",
                    ProvenanceMode: HardwareTelemetryProvenanceV1.Physical,
                    VerificationLevel: HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly,
                    DriverName: "Hydronom.DepthI2c",
                    DriverVersion: "1.0.0",
                    LifecycleState: "Faulted",
                    UpdatedUtc: now.AddSeconds(-5))
            });

        var adapter = new HardwareTelemetryClientAdapter();
        string json = adapter.SerializeSnapshot(snapshot);

        Assert.True(adapter.TryParseSnapshot(json, out var parsed, out var err), err);
        Assert.NotNull(parsed);
        Assert.Equal("mavera-01", parsed!.VehicleId);
        Assert.False(parsed.MotorActuationEnabled);
        Assert.Equal(3, parsed.Sensors.Count);

        var summary = adapter.Project(parsed);
        Assert.Equal(3, summary.TotalSensors);
        Assert.Equal(1, summary.HealthyCount);
        Assert.Equal(1, summary.StaleCount);
        Assert.Equal(1, summary.FaultedCount);
        Assert.Equal(1, summary.PhysicalSensorCount);
        Assert.Equal(2, summary.SimulatedOrReplaySensorCount);
        Assert.Equal(HardwareSensorHealthBadge.Healthy, summary.Rows[0].HealthBadge);
        Assert.False(summary.Rows[0].IsPhysicalHardware);
        Assert.Equal(HardwareSensorHealthBadge.Stale, summary.Rows[1].HealthBadge);
        Assert.Equal(HardwareSensorHealthBadge.Faulted, summary.Rows[2].HealthBadge);
        Assert.True(summary.Rows[2].IsPhysicalHardware);
    }

    [Fact]
    public void HardwareSensorTelemetryV1_RejectsSimulationSpoofingPhysicalVerificationLevel()
    {
        var now = DateTimeOffset.UtcNow;
        var spoofed = new HardwareSensorTelemetryV1(
            SchemaVersion: HardwareSensorTelemetryV1.CurrentSchemaVersion,
            SensorName: "Spoofed GNSS",
            SensorKind: "Gps",
            DeviceId: "sim-01",
            ConnectionType: "VirtualSimulation",
            MeasurementFrequencyHz: 10.0,
            DataAgeMs: 10.0,
            LatencyMs: 5.0,
            CalibrationStatus: HardwareCalibrationStateV1.CalibratedValid,
            Confidence01: 0.99,
            PacketLossRate: 0.0,
            LastError: null,
            ProvenanceMode: HardwareTelemetryProvenanceV1.Simulation,
            VerificationLevel: HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly,
            DriverName: "FakeDriver",
            DriverVersion: "1.0.0",
            LifecycleState: "Streaming",
            UpdatedUtc: now);

        Assert.False(spoofed.IsValid());

        var suite = new HardwareSensorSuiteSnapshotV1(
            HardwareSensorSuiteSnapshotV1.CurrentSchemaVersion,
            "mavera-01",
            now,
            MotorActuationEnabled: false,
            new[] { spoofed });

        Assert.False(suite.IsValid());
        var adapter = new HardwareTelemetryClientAdapter();
        Assert.Throws<ArgumentException>(() => adapter.SerializeSnapshot(suite));
        Assert.False(adapter.TryParseSnapshot("{\"schemaVersion\":\"bad\"}", out _, out var err));
        Assert.Equal("INVALID_HARDWARE_TELEMETRY_CONTRACT", err);
    }
}
