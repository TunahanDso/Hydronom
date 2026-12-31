using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class LifecycleAndCliTests
{
    [Fact]
    public void Evaluation_DoesNotActivate_UntilExplicitApproval()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 20);
        var imu = session.State.Inventory.Single(i => i.DeviceIdentity == "I2C-UNIT-A");
        session.RunCalibration(20, imu.InventoryKey);
        session.EvaluateCandidates();
        Assert.DoesNotContain(session.State.CalibrationHistory, r => r.State == CalibrationRecordState.Active);
        Assert.Contains(session.State.CalibrationHistory, r => r.State == CalibrationRecordState.Validated);
        var validated = session.State.CalibrationHistory.Last(r => r.Kind == CalibrationKind.ImuBias && r.State == CalibrationRecordState.Validated);
        session.Activate(validated.RecordId);
        Assert.Equal(CalibrationRecordState.Active, session.State.CalibrationHistory.Single(r => r.RecordId == validated.RecordId).State);
    }

    [Fact]
    public void RejectedCalibration_CannotBeActivated()
    {
        var store = new CalibrationStore();
        store.Add(new CalibrationRecord
        {
            RecordId = "r1",
            DeviceIdentity = "x",
            InventoryKey = "imu",
            Kind = CalibrationKind.ImuBias,
            State = CalibrationRecordState.Rejected,
            Version = 1
        });
        var ex = Assert.Throws<InvalidOperationException>(() => store.Activate("r1", DateTimeOffset.UnixEpoch.AddYears(56)));
        Assert.Equal("ONLY_VALIDATED_CALIBRATION_CAN_BE_ACTIVATED", ex.Message);
    }

    [Fact]
    public void RollbackAndExpiry_FollowLifecycle()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 21);
        var imu = session.State.Inventory.Single(i => i.DeviceIdentity == "I2C-UNIT-A");
        session.RunCalibration(21, imu.InventoryKey);
        session.EvaluateCandidates();
        var v1 = session.State.CalibrationHistory.Last(r => r.Kind == CalibrationKind.ImuBias);
        session.Activate(v1.RecordId);
        session.RunCalibration(22, imu.InventoryKey);
        session.EvaluateCandidates();
        var v2 = session.State.CalibrationHistory.Last(r => r.Kind == CalibrationKind.ImuBias && r.Version == 2);
        session.Activate(v2.RecordId);
        var restored = session.Rollback(imu.InventoryKey, CalibrationKind.ImuBias);
        Assert.Equal(1, restored.Version);
        Assert.Contains(session.State.CalibrationHistory, r => r.Version == 2 && r.Kind == CalibrationKind.ImuBias && r.State == CalibrationRecordState.RolledBack);

        session.ExpireNow(DateTimeOffset.UnixEpoch.AddYears(60));
        Assert.Contains(session.State.CalibrationHistory, r => r.RecordId == restored.RecordId && r.State == CalibrationRecordState.Expired);
    }

    [Fact]
    public void InvalidCalibration_CannotBeActivated()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 23);
        var imu = session.State.Inventory.Single(i => i.DeviceIdentity == "I2C-UNIT-A");
        session.RunCalibration(23, imu.InventoryKey);
        var candidate = session.State.CalibrationHistory.First();
        var rejected = candidate with { State = CalibrationRecordState.Rejected, Reason = "HOLDOUT_QUALITY_FAILED" };
        var storeField = session.State.CalibrationHistory;
        Assert.Contains(storeField, r => r.RecordId == candidate.RecordId);
        var isolated = new CalibrationStore();
        isolated.Add(rejected);
        var ex = Assert.Throws<InvalidOperationException>(() => isolated.Activate(rejected.RecordId, DateTimeOffset.UnixEpoch.AddYears(56)));
        Assert.Equal("ONLY_VALIDATED_CALIBRATION_CAN_BE_ACTIVATED", ex.Message);
    }

    [Fact]
    public void TypeIdentifiedDevice_CanBeCalibratedAgainstLocator()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", 24);
        var mag = session.State.Inventory.Single(i => i.BusAddress == "0x1E");
        Assert.Equal(IdentityStatus.TypeIdentified, mag.IdentityStatus);
        var produced = session.RunCalibration(24, mag.InventoryKey);
        Assert.NotEmpty(produced);
        Assert.All(produced, r => Assert.True(r.BoundToLocatorOnly));
    }

    [Fact]
    public void Cli_RunsDiscoveryCalibrationEvaluateAndExport()
    {
        string dir = Path.Combine(Path.GetTempPath(), "hydronom-discovery-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Equal(0, CliApp.Run(new[] { "--discover-simulated", "--seed", "20261229", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            var stdout = new StringWriter();
            Assert.Equal(0, CliApp.Run(new[] { "--list-inventory", "--state-dir", dir }, stdout, TextWriter.Null));
            Assert.Contains("USB-GPS-SN-1001", stdout.ToString());
            Assert.Equal(0, CliApp.Run(new[] { "--show-capabilities", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--run-calibration", "--seed", "20261229", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--evaluate-calibration", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            var session = new DiscoverySession();
            session.Load(dir);
            Assert.DoesNotContain(session.State.CalibrationHistory, r => r.State == CalibrationRecordState.Active);
            var imu = session.State.Inventory.Single(i => i.DeviceIdentity == "I2C-UNIT-A");
            Assert.Equal(0, CliApp.Run(new[] { "--activate-calibration", "--device", imu.InventoryKey, "--kind", "ImuBias", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--run-calibration", "--seed", "20261230", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--evaluate-calibration", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--activate-calibration", "--device", imu.InventoryKey, "--kind", "ImuBias", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--rollback-calibration", "--device", imu.InventoryKey, "--kind", "ImuBias", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, CliApp.Run(new[] { "--show-calibration-history", "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            string report = Path.Combine(dir, "report.json");
            Assert.Equal(0, CliApp.Run(new[] { "--export-json", "--out", report, "--state-dir", dir }, TextWriter.Null, TextWriter.Null));
            Assert.Contains("USB-GPS-SN-1001", File.ReadAllText(report));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
