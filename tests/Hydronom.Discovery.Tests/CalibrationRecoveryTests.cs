using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class CalibrationRecoveryTests
{
    private const int Seed = 20261229;

    [Fact]
    public void EightCalibrationKinds_RecoverSyntheticParametersWithinTolerance()
    {
        var truth = SyntheticMeasurements.DefaultTruth(Seed);
        var engine = new CalibrationEngine();

        var bias = engine.Estimate(Req(CalibrationKind.ImuBias, truth) with
        {
            GyroSamples = SyntheticMeasurements.GyroWindow(truth)
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Candidate, bias.State);
        Assert.InRange(bias.Parameters["gyroBiasXRadS"]!.Value, truth.GyroBiasX - 0.003, truth.GyroBiasX + 0.003);
        Assert.InRange(bias.Parameters["gyroBiasYRadS"]!.Value, truth.GyroBiasY - 0.003, truth.GyroBiasY + 0.003);
        Assert.InRange(bias.Parameters["gyroBiasZRadS"]!.Value, truth.GyroBiasZ - 0.003, truth.GyroBiasZ + 0.003);

        var accel = engine.Estimate(Req(CalibrationKind.AccelerometerOffset, truth) with
        {
            AccelPoses = SyntheticMeasurements.SixFace(truth)
        }, 1, null);
        Assert.InRange(accel.Parameters["accelOffsetXMps2"]!.Value, truth.AccelOffsetX - 0.03, truth.AccelOffsetX + 0.03);
        Assert.InRange(accel.Parameters["accelOffsetYMps2"]!.Value, truth.AccelOffsetY - 0.03, truth.AccelOffsetY + 0.03);
        Assert.InRange(accel.Parameters["accelOffsetZMps2"]!.Value, truth.AccelOffsetZ - 0.03, truth.AccelOffsetZ + 0.03);

        var mag = engine.Estimate(Req(CalibrationKind.MagnetometerCalibration, truth) with
        {
            MagSamples = SyntheticMeasurements.MagnetometerSweep(truth)
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Candidate, mag.State);
        Assert.InRange(mag.Parameters["hardIronX"]!.Value, truth.MagHardIronX - 1.5, truth.MagHardIronX + 1.5);
        Assert.InRange(mag.Parameters["hardIronY"]!.Value, truth.MagHardIronY - 1.5, truth.MagHardIronY + 1.5);
        Assert.InRange(mag.Parameters["hardIronZ"]!.Value, truth.MagHardIronZ - 1.5, truth.MagHardIronZ + 1.5);

        var pressure = engine.Estimate(Req(CalibrationKind.PressureOffset, truth) with
        {
            PressureSamples = SyntheticMeasurements.PressureWindow(truth),
            PressureReferencePa = truth.PressureReferencePa
        }, 1, null);
        Assert.InRange(pressure.Parameters["pressureOffsetPa"]!.Value, truth.PressureOffsetPa - 2.0, truth.PressureOffsetPa + 2.0);

        var (sensor, reference) = SyntheticMeasurements.TimeEvents(truth);
        var time = engine.Estimate(Req(CalibrationKind.SensorTimeOffset, truth) with
        {
            SensorEvents = sensor,
            ReferenceEvents = reference
        }, 1, null);
        Assert.InRange(time.Parameters["timeOffsetSeconds"]!.Value, truth.TimeOffsetSeconds - 1e-9, truth.TimeOffsetSeconds + 1e-9);

        var gravity = SyntheticMeasurements.AlignmentGravity(truth);
        var align = engine.Estimate(Req(CalibrationKind.CoordinateAlignment, truth) with
        {
            AlignmentGravity = gravity,
            AlignmentMagBody = new Vector3(1, 0, 0),
            AlignmentMagSensor = new Vector3(1, 0, 0)
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Candidate, align.State);
        Assert.InRange(align.Parameters["rollRad"]!.Value, truth.AlignRollRad - 0.03, truth.AlignRollRad + 0.03);
        Assert.InRange(align.Parameters["pitchRad"]!.Value, truth.AlignPitchRad - 0.03, truth.AlignPitchRad + 0.03);

        var noise = engine.Estimate(Req(CalibrationKind.NoiseEstimation, truth) with
        {
            NoiseSamples = SyntheticMeasurements.NoiseWindow(truth)
        }, 1, null);
        Assert.InRange(noise.Parameters["noiseStd"]!.Value, truth.NoiseStd * 0.6, truth.NoiseStd * 1.4);

        var drift = engine.Estimate(Req(CalibrationKind.DriftEstimation, truth) with
        {
            DriftSamples = SyntheticMeasurements.DriftWindow(truth)
        }, 1, null);
        Assert.InRange(drift.Parameters["driftPerSecond"]!.Value, truth.DriftPerSecond - 0.0003, truth.DriftPerSecond + 0.0003);

        Assert.Equal(Seed, bias.Seed);
        Assert.Contains("ImuBias", bias.ConfigurationJson);
    }

    [Fact]
    public void InsufficientAccelFaces_DoNotFabricateOffset()
    {
        var truth = SyntheticMeasurements.DefaultTruth(Seed);
        var engine = new CalibrationEngine();
        var record = engine.Estimate(Req(CalibrationKind.AccelerometerOffset, truth) with
        {
            AccelPoses = SyntheticMeasurements.SixFace(truth, incomplete: true)
        }, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, record.State);
        Assert.Empty(record.Parameters);
    }

    [Fact]
    public void PwmAndAnalog_DoNotReceiveInventedIdentity()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("default", Seed);
        var pwm = Assert.Single(state.Inventory, i => i.Transport == TransportKind.Pwm);
        var analog = Assert.Single(state.Inventory, i => i.Transport == TransportKind.Analog);
        Assert.Null(pwm.DeviceIdentity);
        Assert.Null(analog.DeviceIdentity);
        Assert.Equal(IdentityStatus.DeclaredChannelOnly, pwm.IdentityStatus);
        Assert.Equal(IdentityStatus.DeclaredChannelOnly, analog.IdentityStatus);
        Assert.Null(pwm.SamplingRateHz);
    }

    [Fact]
    public void UartWithoutSerial_LeavesIdentityAndUnmeasuredFieldsNull()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("default", Seed);
        var uart = Assert.Single(state.Inventory, i => i.Transport == TransportKind.Uart);
        Assert.Null(uart.DeviceIdentity);
        Assert.Null(uart.Vendor);
        Assert.Null(uart.SamplingRateHz);
        Assert.Null(uart.SensorQuality);
        Assert.Equal(IdentityStatus.Unidentified, uart.IdentityStatus);
    }

    [Fact]
    public void AllSevenBusAdaptersAndHydroLink_ProduceInventory()
    {
        var session = new DiscoverySession();
        var state = session.DiscoverSimulated("default", Seed);
        foreach (var transport in new[]
                 {
                     TransportKind.Usb, TransportKind.Uart, TransportKind.I2c, TransportKind.Spi,
                     TransportKind.Can, TransportKind.Ethernet, TransportKind.HydroLink
                 })
        {
            Assert.Contains(state.Inventory, i => i.Transport == transport);
        }

        Assert.Contains(state.Inventory, i => i.DeviceIdentity == "HL-IMU-101");
        var unidentifiedHydro = state.Inventory.Single(i => i.EndpointLocator == "hydrolink:component:301");
        Assert.Null(unidentifiedHydro.DeviceIdentity);
    }

    [Fact]
    public void Rollback_RestoresPreviousActiveCalibration()
    {
        var session = new DiscoverySession();
        session.DiscoverSimulated("default", Seed);
        var imu = session.State.Inventory.Single(i => i.MountId == "imu_main");
        session.RunCalibration(Seed, imu.InventoryKey);
        session.EvaluateCandidates();
        session.RunCalibration(Seed + 1, imu.InventoryKey);
        session.EvaluateCandidates();
        var active = session.State.CalibrationHistory.Last(r => r.InventoryKey == imu.InventoryKey && r.Kind == CalibrationKind.ImuBias && r.State == CalibrationRecordState.Active);
        Assert.Equal(2, active.Version);
        var restored = session.Rollback(imu.InventoryKey, CalibrationKind.ImuBias);
        Assert.Equal(1, restored.Version);
        Assert.Equal(CalibrationRecordState.Active, restored.State);
        Assert.Contains(session.State.CalibrationHistory, r => r.Version == 2 && r.Kind == CalibrationKind.ImuBias && r.State == CalibrationRecordState.RolledBack);
    }

    private static CalibrationRequest Req(CalibrationKind kind, SyntheticCalibrationTruth truth) => new()
    {
        Kind = kind,
        DeviceIdentity = "DEV-1",
        InventoryKey = "dev-1",
        Seed = truth.Seed
    };
}
