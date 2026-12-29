using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class DiscoveryScenarioTests
{
    [Fact]
    public void MissingSensor_IsReportedWithNullMeasurements()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("missing-sensor", seed: 11);
        Assert.Contains("Depth", state.MissingExpectedSensors);
        Assert.Contains("Pressure", state.MissingExpectedSensors);
        var missing = state.Inventory.Where(i => i.IdentityStatus == IdentityStatus.MissingExpected).ToArray();
        Assert.NotEmpty(missing);
        Assert.All(missing, m =>
        {
            Assert.Null(m.DeviceIdentity);
            Assert.Null(m.SamplingRateHz);
            Assert.Null(m.SensorQuality);
            Assert.Null(m.Confidence);
        });
        Assert.DoesNotContain(state.Inventory, i => i.DeviceType == "Depth" && i.IdentityStatus == IdentityStatus.Identified);
    }

    [Fact]
    public void TwoSensorsOfSameType_RemainDistinctIdentities()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("dual-imu", seed: 12);
        var imus = state.Inventory.Where(i => i.DeviceType == "Imu" && i.DeviceIdentity is not null).ToArray();
        Assert.True(imus.Length >= 2);
        Assert.Equal(imus.Length, imus.Select(i => i.DeviceIdentity).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(imus, i => i.DeviceIdentity == "I2C-IMU-A");
        Assert.Contains(imus, i => i.DeviceIdentity == "I2C-IMU-B");
    }

    [Fact]
    public void WrongIdentity_IsFlaggedAndDoesNotInventAReplacementSerial()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("wrong-identity", seed: 13);
        var imu = Assert.Single(state.Inventory, i => i.MountId == "imu_main");
        Assert.Equal(IdentityStatus.IdentityMismatch, imu.IdentityStatus);
        Assert.Equal("I2C-IMU-A", imu.DeviceIdentity);
        Assert.DoesNotContain("CLAIMED", imu.DeviceIdentity);
        Assert.Equal(InventoryEvidenceState.SwappedIdentity, imu.EvidenceState);
    }

    [Fact]
    public void CorruptMeasurement_RejectsCalibrationWithoutFabricatedParameters()
    {
        var truth = SyntheticMeasurements.DefaultTruth(14);
        var engine = new CalibrationEngine();
        var request = new CalibrationRequest
        {
            Kind = CalibrationKind.ImuBias,
            DeviceIdentity = "I2C-IMU-A",
            InventoryKey = "id:I2C-IMU-A|I2c|0x68",
            Seed = 14,
            GyroSamples = SyntheticMeasurements.GyroWindow(truth, corrupt: true)
        };
        var record = engine.Estimate(request, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, record.State);
        Assert.Equal("CORRUPT_MEASUREMENT", record.Reason);
        Assert.Empty(record.Parameters);
        Assert.Null(record.QualityMetric);
    }

    [Fact]
    public void InvalidCalibration_CannotBeActivated()
    {
        var store = new CalibrationStore();
        var rejected = new CalibrationRecord
        {
            RecordId = "r1",
            DeviceIdentity = "I2C-IMU-A",
            InventoryKey = "imu",
            Kind = CalibrationKind.ImuBias,
            State = CalibrationRecordState.Rejected,
            Version = 1,
            Reason = "CORRUPT_MEASUREMENT"
        };
        store.Add(rejected);
        var ex = Assert.Throws<InvalidOperationException>(() => store.Activate("r1", DateTimeOffset.UnixEpoch.AddYears(56)));
        Assert.Equal("ONLY_VALIDATED_CALIBRATION_CAN_BE_ACTIVATED", ex.Message);
    }

    [Fact]
    public void ReplacedDevice_ExpiresCalibrationBoundToPreviousIdentity()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", seed: 15);
        session.RunCalibration(15);
        session.EvaluateCandidates();
        var before = session.State.Inventory.Single(i => i.MountId == "imu_main");
        Assert.Contains(session.State.CalibrationHistory, r => r.DeviceIdentity == before.DeviceIdentity && r.State == CalibrationRecordState.Active);

        session.ApplyReplacementScenario(15);
        Assert.Contains(session.State.Inventory, i => i.DeviceIdentity == "I2C-IMU-REPLACED");
        Assert.DoesNotContain(session.State.CalibrationHistory, r =>
            r.DeviceIdentity == "I2C-IMU-A" && r.State == CalibrationRecordState.Active);
        Assert.Contains(session.State.CalibrationHistory, r =>
            r.DeviceIdentity == "I2C-IMU-A" && r.State == CalibrationRecordState.Expired && r.Reason == "HARDWARE_IDENTITY_CHANGED");
    }

    [Fact]
    public void DelayedUnstableData_IsRejected()
    {
        var truth = SyntheticMeasurements.DefaultTruth(16);
        var (sensor, reference) = SyntheticMeasurements.TimeEvents(truth, delayedUnstable: true);
        var engine = new CalibrationEngine();
        var record = engine.Estimate(new CalibrationRequest
        {
            Kind = CalibrationKind.SensorTimeOffset,
            DeviceIdentity = "USB-GPS-SN-1001",
            InventoryKey = "gps",
            Seed = 16,
            SensorEvents = sensor,
            ReferenceEvents = reference
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, record.State);
        Assert.Equal("DELAYED_OR_UNSTABLE_TIMESTAMPS", record.Reason);
        Assert.Empty(record.Parameters);
    }

    [Fact]
    public void SuddenBiasChange_IsRejected()
    {
        var truth = SyntheticMeasurements.DefaultTruth(17);
        var engine = new CalibrationEngine();
        var record = engine.Estimate(new CalibrationRequest
        {
            Kind = CalibrationKind.ImuBias,
            DeviceIdentity = "I2C-IMU-A",
            InventoryKey = "imu",
            Seed = 17,
            GyroSamples = SyntheticMeasurements.GyroWindow(truth, suddenBias: true)
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, record.State);
        Assert.Equal("SUDDEN_BIAS_CHANGE", record.Reason);
        Assert.Empty(record.Parameters);
    }

    [Fact]
    public void LowObservabilityMagnetometer_IsRejected()
    {
        var truth = SyntheticMeasurements.DefaultTruth(18);
        var engine = new CalibrationEngine();
        var record = engine.Estimate(new CalibrationRequest
        {
            Kind = CalibrationKind.MagnetometerCalibration,
            DeviceIdentity = "I2C-MAG-0",
            InventoryKey = "mag",
            Seed = 18,
            MagSamples = SyntheticMeasurements.MagnetometerSweep(truth, lowObservability: true)
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, record.State);
        Assert.Equal("LOW_OBSERVABILITY_MAG_COVERAGE", record.Reason);
        Assert.Empty(record.Parameters);
    }
}
