using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class DiscoveryScenarioTests
{
    [Fact]
    public void MissingSensor_IsReportedWithNullMeasurements()
    {
        var state = new DiscoverySession().DiscoverSimulated("missing-sensor", 11);
        Assert.Contains("Depth", state.MissingExpectedSensors);
        Assert.Contains("Pressure", state.MissingExpectedSensors);
        Assert.All(state.Inventory.Where(i => i.IdentityStatus == IdentityStatus.MissingExpected), m =>
        {
            Assert.Null(m.DeviceIdentity);
            Assert.Null(m.SamplingRateHz);
        });
    }

    [Fact]
    public void TwoSensorsOfSameType_RemainDistinctIdentities()
    {
        var state = new DiscoverySession().DiscoverSimulated("dual-imu", 12);
        Assert.Contains(state.Inventory, i => i.DeviceIdentity == "I2C-UNIT-A");
        Assert.Contains(state.Inventory, i => i.DeviceIdentity == "I2C-UNIT-B");
    }

    [Fact]
    public void WrongIdentity_IsFlaggedFromDiscoveryManifest()
    {
        var state = new DiscoverySession().DiscoverSimulated("wrong-identity", 13);
        var gps = Assert.Single(state.Inventory, i => i.EndpointLocator == "usb:sim-gps-0");
        Assert.Equal(IdentityStatus.IdentityMismatch, gps.IdentityStatus);
        Assert.Equal("USB-GPS-SN-1001", gps.DeviceIdentity);
    }

    [Fact]
    public void CorruptMeasurement_RejectsCalibrationWithoutFabricatedParameters()
    {
        var truth = SyntheticMeasurements.DefaultTruth(14);
        var request = SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "imu", "imu", truth, true) with
        {
            GyroSamples = SyntheticMeasurements.GyroWindow(truth, corrupt: true)
        };
        var record = new CalibrationEngine().Estimate(request, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, record.State);
        Assert.Empty(record.Parameters);
    }

    [Fact]
    public void ReplacedDevice_ExpiresCalibrationWhenUidChangesOnSameMount()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 15);
        var imu = session.State.Inventory.Single(i => i.DeviceIdentity == "I2C-UNIT-A");
        session.RunCalibration(15, imu.InventoryKey);
        session.EvaluateCandidates();
        session.Activate(session.State.CalibrationHistory.Last(r => r.Kind == CalibrationKind.ImuBias && r.State == CalibrationRecordState.Validated).RecordId);
        session.ApplyReplacementScenario(15);
        Assert.Contains(session.State.Inventory, i => i.DeviceIdentity == "I2C-UNIT-REPLACED");
        Assert.Contains(session.State.CalibrationHistory, r =>
            r.DeviceIdentity == "I2C-UNIT-A" && r.State == CalibrationRecordState.Expired);
    }

    [Fact]
    public void InventoryAndCalibration_AreMarkedSyntheticOrSimulated()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 16);
        Assert.All(session.State.Inventory, r => Assert.True(r.Origin is DataOrigin.SimulatedVirtual or DataOrigin.RecordedDescription));
        var imu = session.State.Inventory.Single(i => i.DeviceIdentity == "I2C-UNIT-A");
        session.RunCalibration(16, imu.InventoryKey);
        Assert.All(session.State.CalibrationHistory, r => Assert.Equal(DataOrigin.SyntheticCalibration, r.Origin));
    }
}
