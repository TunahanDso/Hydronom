using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Core.Sensors.Hardware.Discovery;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Imu;
using Hydronom.Core.Time;
using Hydronom.Runtime.Sensors.Hardware;
using Xunit;

namespace Hydronom.Runtime.Tests;

public sealed class P10_2HardwareRuntimeEndToEndTests
{
    [Fact]
    public async Task FullHardwareRuntimeChain_DiscoveryToDriverSelectionToFusionToStateAuthorityToTelemetry_SucceedsAndRejectsFaults()
    {
        var t0 = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var clock = new DeterministicSimulationClock(t0, TimeSpan.FromMilliseconds(100));

        // 1. Prepare realistic UBX RTK GNSS & WitMotion WT901 IMU virtual serial byte streams
        byte[] monVer = UbxProtocolCodec.EncodeMonVerFrame("EXT CORE 4.04", "00190000");
        byte[] pvt1 = UbxProtocolCodec.EncodeNavPvtFrame(new UbxNavPvtData(
            1000, t0, true, true, FixType: 3, GnssFixOk: true, CarrierSolution: 2, NumSatellites: 13,
            LongitudeDeg: 29.001, LatitudeDeg: 41.001, HeightEllipsoidM: 45.0, HeightMslM: 10.0,
            HorizontalAccuracyM: 0.02, VerticalAccuracyM: 0.03, VelNorthMps: 1.0, VelEastMps: 0.5, VelDownMps: 0.0,
            GroundSpeedMps: 1.118, HeadingMotionDeg: 26.5, Pdop: 0.85));
        byte[] pvt2Stale = UbxProtocolCodec.EncodeNavPvtFrame(new UbxNavPvtData(
            1000, t0.AddSeconds(-20), true, true, FixType: 3, GnssFixOk: true, CarrierSolution: 2, NumSatellites: 13,
            LongitudeDeg: 29.999, LatitudeDeg: 41.999, HeightEllipsoidM: 45.0, HeightMslM: 10.0,
            HorizontalAccuracyM: 0.02, VerticalAccuracyM: 0.03, VelNorthMps: 0.0, VelEastMps: 0.0, VelDownMps: 0.0,
            GroundSpeedMps: 0.0, HeadingMotionDeg: 0.0, Pdop: 0.85));

        byte[] imu1;
        using (var ms = new MemoryStream())
        {
            ms.Write(WitMotionProtocolCodec.EncodeAcceleration(0.1, -0.05, 9.81, 25.0));
            ms.Write(WitMotionProtocolCodec.EncodeAngularVelocity(0.01, -0.01, 0.05, 25.0));
            ms.Write(WitMotionProtocolCodec.EncodeAngle(1.0, -0.5, 26.5));
            imu1 = ms.ToArray();
        }

        await using var gnssTx = new InMemoryVirtualSerialTransport("virtual://gnss-ubx", 38400, SensorConnectionType.UsbSerial, HardwareDataProvenance.Replay);
        gnssTx.EnqueueIncoming(monVer);
        gnssTx.EnqueueIncoming(pvt1);
        gnssTx.EnqueueIncoming(pvt2Stale);
        gnssTx.SignalEndOfStream();

        await using var imuTx = new InMemoryVirtualSerialTransport("virtual://imu-wt901", 115200, SensorConnectionType.Uart, HardwareDataProvenance.Replay);
        imuTx.EnqueueIncoming(imu1);
        imuTx.SignalEndOfStream();

        // 2. Wire FULL production Runtime pipeline:
        //    Discovery -> Identification -> Driver Selection -> CSharpSensorRuntime -> TimeSync -> Calibration -> Health -> Fusion -> StateAuthority -> Telemetry
        await using var pipeline = new HardwareRuntimePipeline("mavera-p10-2", clock);

        var discGnss = pipeline.DiscoverAndAttachByteStreamSensor(
            HardwareDiscoveryBusKind.Usb, "gnss_main", gnssTx, monVer,
            HardwareEvidenceSource.VirtualTransport, usbVid: "1546", usbPid: "01A9", serialNumber: "UBX-SN-1",
            referenceLatDeg: 41.0, referenceLonDeg: 29.0, expectedRateHz: 10.0);
        Assert.Equal("UBX", discGnss.DetectedProtocol);
        Assert.Contains("Hydronom.UbloxUbxGnss", discGnss.CompatibleDriverIds);

        var discImu = pipeline.DiscoverAndAttachByteStreamSensor(
            HardwareDiscoveryBusKind.Uart, "imu_main", imuTx, imu1,
            HardwareEvidenceSource.VirtualTransport, usbVid: "1A86", usbPid: "7523", serialNumber: "WT-SN-1",
            expectedRateHz: 10.0);
        Assert.Equal("WitMotion-WT901", discImu.DetectedProtocol);
        Assert.True(discImu.IsUsbBridgeChipOnly);
        Assert.True(discImu.IdentityConfirmedByProtocol);

        Assert.Equal(2, pipeline.SensorRuntime.BackendCount);
        await pipeline.StartAsync();

        // Tick 1: valid UBX RTK GNSS + WT901 IMU -> fused -> accepted by StateAuthorityManager -> telemetry emitted!
        clock.Step(); // t0 + 100ms
        var tick1 = await pipeline.StepOnceAsync();
        Assert.Equal(2, tick1.RawSamplesRead);
        Assert.Equal(2, tick1.TimingAcceptedCount);
        Assert.Equal(2, tick1.HealthAcceptedCount);
        Assert.NotNull(tick1.FusedState);
        Assert.True(tick1.FusedState!.Value.IsValid);
        Assert.NotNull(tick1.StateAuthorityResult);
        Assert.True(tick1.StateAuthorityResult!.Value.Accepted, tick1.StateAuthorityResult.Value.Reason);
        Assert.True(tick1.AuthoritativeState.Pose.X > 50.0 && tick1.AuthoritativeState.Pose.Y > 50.0);
        Assert.True(tick1.TelemetrySnapshot.IsValid());
        Assert.Equal(2, tick1.TelemetrySnapshot.Sensors.Count);
        Assert.All(tick1.TelemetrySnapshot.Sensors, s =>
        {
            Assert.Equal(HardwareTelemetryProvenanceV1.Replay, s.ProvenanceMode);
            Assert.Equal(HardwareEvidenceSourceV1.VirtualTransport, s.EvidenceSource);
            Assert.Equal(HardwareVerificationLevelV1.L3_VirtualSerialLoopback, s.VerificationLevel);
        });

        double committedX = tick1.AuthoritativeState.Pose.X;

        // Tick 2: stale/corrupt GNSS coordinate (20s old!) MUST be rejected by TimeSync and MUST NOT alter AuthoritativeState!
        clock.Step();
        var tick2 = await pipeline.StepOnceAsync();
        Assert.DoesNotContain(tick2.ValidatedSamples, s => s.DataKind == SensorDataKind.Gps);
        Assert.Null(tick2.FusedState);
        Assert.Equal(committedX, tick2.AuthoritativeState.Pose.X, 6);
    }
}
