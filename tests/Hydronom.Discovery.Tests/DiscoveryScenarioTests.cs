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
            Assert.Null(m.Confidence);
        });
    }

    [Fact]
    public void TwoSensorsOfSameType_RemainDistinctIdentities()
    {
        var state = new DiscoverySession().DiscoverSimulated("dual-imu", 12);
        var imus = state.Inventory.Where(i => i.DeviceType == "Imu" && i.Transport == TransportKind.I2c && i.DeviceIdentity is not null).ToArray();
        Assert.True(imus.Length >= 2);
        Assert.Contains(imus, i => i.DeviceIdentity == "who:0x68@addr:0x68");
        Assert.Contains(imus, i => i.DeviceIdentity == "who:0x68@addr:0x69");
    }

    [Fact]
    public void WrongIdentity_IsFlaggedFromUsbClaimMismatch()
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
        Assert.Null(record.QualityMetric);
    }

    [Fact]
    public void ReplacedDevice_ExpiresCalibrationBoundToPreviousIdentity()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 15);
        var imu = session.State.Inventory.Single(i => i.Transport == TransportKind.I2c && i.DeviceType == "Imu" && i.BusAddress == "0x68");
        session.RunCalibration(15, imu.InventoryKey);
        session.EvaluateCandidates();
        session.Activate(session.State.CalibrationHistory.Last(r => r.Kind == CalibrationKind.ImuBias && r.State == CalibrationRecordState.Validated).RecordId);
        session.ApplyReplacementScenario(15);
        Assert.Contains(session.State.Inventory, i => i.DeviceIdentity == "who:0x71@addr:0x68");
        Assert.Contains(session.State.CalibrationHistory, r =>
            r.DeviceIdentity == imu.DeviceIdentity && r.State == CalibrationRecordState.Expired);
    }
}
