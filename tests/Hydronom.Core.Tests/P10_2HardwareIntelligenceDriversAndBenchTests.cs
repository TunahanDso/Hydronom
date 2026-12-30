using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Core.Sensors.Hardware.Bench;
using Hydronom.Core.Sensors.Hardware.Bus;
using Hydronom.Core.Sensors.Hardware.Calibration;
using Hydronom.Core.Sensors.Hardware.Depth;
using Hydronom.Core.Sensors.Hardware.Discovery;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Health;
using Hydronom.Core.Sensors.Hardware.Imu;
using Hydronom.Core.Sensors.Hardware.Power;
using Hydronom.Core.Sensors.Hardware.Range;
using Hydronom.Core.Sensors.Hardware.Registry;
using Hydronom.Core.Time;
using Xunit;

namespace Hydronom.Core.Tests;

public sealed class P10_2HardwareIntelligenceDriversAndBenchTests
{
    [Fact]
    public async Task P10_2_01_RealL4BenchRunner_EnforcesApproval_ReadOnlyGuard_Disconnect_AndHonestNotVerified()
    {
        var runner = new HardwareBenchRunner();

        // 1. Missing operator approval -> NotVerified, zero ports opened, zero bytes written
        var unapproved = await runner.RunReadOnlyL4PhysicalBenchAsync(new L4PhysicalBenchRequest(
            ExplicitOperatorApproval: false,
            OperatorId: "",
            PortName: "COM99",
            BaudRate: 115200,
            Protocol: L4BenchProtocolKind.Nmea0183Gnss,
            ExpectedDeviceId: "ublox-m9n"));
        Assert.Equal(BenchVerificationOutcome.NotVerified, unapproved.Outcome);
        Assert.False(unapproved.PhysicalHardwareVerified);
        Assert.False(unapproved.MotorActuationAllowed);
        Assert.Equal(0, unapproved.BytesWrittenToDevice);

        // 2. Approved read-only session over injected virtual transport -> verifies full L4 checklist
        //    AND strictly refuses to mark PhysicalHardwareVerified=true because transport is virtual!
        var clock = new DeterministicSimulationClock(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(200));
        var sb = new StringBuilder();
        for (int i = 0; i < 6; i++)
        {
            sb.Append(Nmea0183Parser.FrameWithChecksum($"GPRMC,12000{i}.00,A,4100.00{i}0,N,02900.00{i}0,E,1.94,090.0,150626,0.0,E,A"));
            sb.Append(Nmea0183Parser.FrameWithChecksum($"GPGGA,12000{i}.00,4100.00{i}0,N,02900.00{i}0,E,1,10,0.8,10.0,M,0.0,M,,"));
        }

        var l4Report = await runner.RunReadOnlyL4PhysicalBenchAsync(
            new L4PhysicalBenchRequest(
                ExplicitOperatorApproval: true,
                OperatorId: "tunahan",
                PortName: "virtual://bench-gnss",
                BaudRate: 38400,
                Protocol: L4BenchProtocolKind.Nmea0183Gnss,
                ExpectedDeviceId: "bench-ublox-01",
                TargetSampleCount: 5,
                ReadTimeoutMs: 500,
                MaxDurationSeconds: 5.0,
                ExpectedRateHz: 5.0,
                MinValidPacketRate01: 0.90),
            transportFactory: _ =>
            {
                var tx = new InMemoryVirtualSerialTransport("virtual://bench-gnss", 38400, SensorConnectionType.UsbSerial, HardwareDataProvenance.Replay);
                tx.EnqueueIncoming(Encoding.ASCII.GetBytes(sb.ToString()), maxChunkSize: 32);
                tx.SignalEndOfStream();
                return tx;
            },
            timeSource: clock);

        Assert.Equal(BenchVerificationOutcome.Passed, l4Report.Outcome);
        Assert.False(l4Report.PhysicalHardwareVerified); // Virtual transport MUST NEVER claim physical hardware!
        Assert.Equal(HardwareEvidenceSource.VirtualTransport, l4Report.EvidenceSource);
        Assert.False(l4Report.MotorActuationAllowed);
        Assert.Equal(0, l4Report.BytesWrittenToDevice);
        Assert.Equal(5, l4Report.SamplesCollected);
        Assert.True(l4Report.ValidPacketRate01 >= 0.95);
        Assert.True(l4Report.DataIntegrityPassed);
        Assert.True(l4Report.TimestampValidationPassed);
        Assert.True(l4Report.MeasurementConsistencyPassed);
        Assert.False(l4Report.DisconnectDetected);
        Assert.True(l4Report.SafeCleanupCompleted);
        Assert.Contains("\"motorActuationAllowed\": false", l4Report.ToJson(), StringComparison.OrdinalIgnoreCase);

        // 3. Mid-stream disconnect -> detected cleanly & resources safely closed
        var disconnectReport = await runner.RunReadOnlyL4PhysicalBenchAsync(
            new L4PhysicalBenchRequest(true, "tunahan", "virtual://drop", 115200, L4BenchProtocolKind.Bno085UartRvcImu, "bno-drop", TargetSampleCount: 5, ReadTimeoutMs: 200),
            transportFactory: _ =>
            {
                var tx = new InMemoryVirtualSerialTransport("virtual://drop", 115200, SensorConnectionType.Uart, HardwareDataProvenance.Replay);
                tx.EnqueueIncoming(Bno085RvcProtocolCodec.EncodeFrame(1, 0, 0, 0, 0, 0, 9.81));
                tx.SignalEndOfStream();
                return tx;
            },
            timeSource: clock);

        Assert.Equal(BenchVerificationOutcome.Failed, disconnectReport.Outcome);
        Assert.True(disconnectReport.DisconnectDetected);
        Assert.True(disconnectReport.SafeCleanupCompleted);
    }

    [Fact]
    public void P10_2_02_SevenLevelProvenance_AndRecordedCaptureImporter_RejectsSyntheticPhysicalClaimsAndTampering()
    {
        Assert.Equal(7, Enum.GetValues<HardwareEvidenceSource>().Length);
        Assert.True(HardwareEvidenceSourceGuards.IsSynthetic(HardwareEvidenceSource.SyntheticFixture));
        Assert.True(HardwareEvidenceSourceGuards.IsSynthetic(HardwareEvidenceSource.SyntheticFileReplay));
        Assert.False(HardwareEvidenceSourceGuards.CountsAsPhysicalDeviceEvidence(HardwareEvidenceSource.SyntheticFileReplay));
        Assert.False(HardwareEvidenceSourceGuards.CountsAsPhysicalDeviceEvidence(HardwareEvidenceSource.RecordedPhysicalCapture));
        Assert.False(HardwareEvidenceSourceGuards.CountsAsPhysicalDeviceEvidence(HardwareEvidenceSource.VirtualTransport));
        Assert.True(HardwareEvidenceSourceGuards.CountsAsPhysicalDeviceEvidence(HardwareEvidenceSource.PhysicalSensor));

        Assert.Throws<InvalidOperationException>(() =>
            HardwareEvidenceSourceGuards.ThrowIfSyntheticClaimsPhysical(
                HardwareEvidenceSource.SyntheticFileReplay, HardwareVerificationLevel.L4_PhysicalSensorBench));

        string dir = Path.Combine(Path.GetTempPath(), "hydronom_p10_2_cap_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string logPath = Path.Combine(dir, "real_bench_gnss.nmea");
            File.WriteAllText(logPath, Nmea0183Parser.FrameWithChecksum("GPGGA,120000.00,4100.0000,N,02900.0000,E,1,09,0.9,10.0,M,0.0,M,,"));

            // RecordedPhysicalCapture requires operator + device model
            Assert.Throws<InvalidOperationException>(() =>
                RecordedCaptureImporter.CreateManifestForFile(
                    logPath, "cap-bad", HardwareEvidenceSource.RecordedPhysicalCapture, "NMEA-0183", "Gps",
                    "u-blox", "", "SN1", 38400, DateTimeOffset.UtcNow, ""));

            var manifest = RecordedCaptureImporter.CreateManifestForFile(
                logPath, "cap-ok-01", HardwareEvidenceSource.RecordedPhysicalCapture, "NMEA-0183", "Gps",
                "u-blox", "NEO-M9N", "SN-M9N-123", 38400, DateTimeOffset.UtcNow, "tunahan", "Outdoor roof antenna capture");
            string manifestPath = Path.Combine(dir, "capture.manifest.json");
            RecordedCaptureImporter.SaveManifest(manifest, manifestPath);

            var imported = RecordedCaptureImporter.ImportFromManifest(manifestPath, NmeaGnssSensorBackend.DriverNameValue, "1.0.0");
            Assert.Equal(HardwareEvidenceSource.RecordedPhysicalCapture, imported.Manifest.EvidenceSource);
            Assert.Equal("NEO-M9N", imported.DeviceIdentity.Model);

            // Tampering with capture file triggers SHA-256 rejection
            File.AppendAllText(logPath, "TAMPER");
            Assert.Throws<InvalidDataException>(() =>
                RecordedCaptureImporter.ImportFromManifest(manifestPath, NmeaGnssSensorBackend.DriverNameValue, "1.0.0"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Section4_UniversalSensorRegistry_CoversAll27FamiliesHonestlyWithoutFalsePhysicalClaims()
    {
        var registry = new UniversalSensorRegistry();
        var all = registry.GetAll();
        Assert.Equal(27, all.Count);
        Assert.Equal(8, registry.QueryByDomain(SensorFamilyDomain.Navigation).Count);
        Assert.Equal(6, registry.QueryByDomain(SensorFamilyDomain.EnvironmentalPerception).Count);
        Assert.Equal(6, registry.QueryByDomain(SensorFamilyDomain.MarineAndUnderwater).Count);
        Assert.Equal(7, registry.QueryByDomain(SensorFamilyDomain.PowerAndSystemHealth).Count);

        // No physical bench or field verification may be claimed without physical hardware
        Assert.All(all, entry =>
        {
            Assert.False(entry.Support.PhysicalBenchVerified);
            Assert.False(entry.Support.FieldVerified);
        });

        Assert.Equal("Hydronom.UbloxUbxGnss", registry.SelectBestDriverForProtocol("UBX")!.DriverId);
        Assert.Equal("Hydronom.Ms5837Depth", registry.SelectBestDriverForProtocol("MS5837")!.DriverId);
        Assert.Equal("Hydronom.Ina226Power", registry.SelectBestDriverForProtocol("INA226")!.DriverId);
        Assert.Equal("Hydronom.TfminiSRange", registry.SelectBestDriverForProtocol("TFmini-S")!.DriverId);
        Assert.Null(registry.SelectBestDriverForProtocol("UNKNOWN_PROTOCOL"));
    }

    [Fact]
    public async Task Section5_RealDatasheetDrivers_Ubx_Ms5837_Bmp280_Ina226_TfminiS_VerifyExactProtocolVectors()
    {
        var clock = new DeterministicSimulationClock(new DateTime(2026, 6, 15, 12, 0, 1, DateTimeKind.Utc), TimeSpan.FromMilliseconds(100));

        // 1. u-blox UBX NAV-PVT (RTK Fixed) + MON-VER + garbage prefix + bad checksum guard
        var navPvt = new UbxNavPvtData(
            ItowMs: 123400, UtcTime: new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            ValidDate: true, ValidTime: true, FixType: 3, GnssFixOk: true, CarrierSolution: 2,
            NumSatellites: 14, LongitudeDeg: 29.002, LatitudeDeg: 41.001,
            HeightEllipsoidM: 48.0, HeightMslM: 12.0, HorizontalAccuracyM: 0.015, VerticalAccuracyM: 0.025,
            VelNorthMps: 1.5, VelEastMps: 0.5, VelDownMps: 0.0, GroundSpeedMps: 1.581, HeadingMotionDeg: 18.4, Pdop: 0.9);
        byte[] monFrame = UbxProtocolCodec.EncodeMonVerFrame("EXT CORE 4.04 (7f8c)", "00190000", "PROTVER=32.00");
        byte[] pvtFrame = UbxProtocolCodec.EncodeNavPvtFrame(navPvt);

        // Corrupt checksum rejected
        byte[] badPvt = pvtFrame.ToArray();
        badPvt[^1] ^= 0xFF;
        Assert.False(UbxProtocolCodec.TryDecodeFrame(badPvt, out _, out _, out var ubxErr));
        Assert.Equal("UBX_CHECKSUM_MISMATCH", ubxErr);

        await using var ubxTx = new InMemoryVirtualSerialTransport("virtual://ubx0", 38400, SensorConnectionType.UsbSerial, HardwareDataProvenance.Replay);
        ubxTx.EnqueueIncoming(new byte[] { 0xAA, 0xBB }); // garbage prefix
        ubxTx.EnqueueIncoming(monFrame, maxChunkSize: 11);
        ubxTx.EnqueueIncoming(pvtFrame, maxChunkSize: 17);
        ubxTx.SignalEndOfStream();

        var ubxId = new HardwareDeviceIdentity("ubx-01", "u-blox AG", "ZED-F9P", "SN-F9P", "4.04", "1546", "01A9",
            UbxGnssSensorBackend.DriverNameValue, "1.0.0", SensorConnectionType.UsbSerial, "virtual://ubx0", HardwareDataProvenance.Replay);
        await using var ubxBackend = new UbxGnssSensorBackend(ubxId, ubxTx, new NmeaGnssDriverOptions
        {
            SensorId = "gnss_ubx0", ReferenceLatitudeDeg = 41.0, ReferenceLongitudeDeg = 29.0
        }, clock);
        await ubxBackend.OpenAsync();
        var ubxSample = await ubxBackend.ReadAsync();
        Assert.NotNull(ubxSample);
        Assert.NotNull(ubxBackend.ObservedFirmwareVersion);
        Assert.Contains("4.04", ubxBackend.ObservedFirmwareVersion!.SoftwareVersion);
        var gps = Assert.IsType<GpsSampleData>(ubxSample!.Value.Data);
        Assert.Equal(4, gps.FixType); // RTK Fixed!
        Assert.Equal(14, gps.Satellites);
        Assert.True(gps.X > 100.0 && gps.Y > 100.0);

        // 2. TE Connectivity MS5837-30BA PROM CRC-4 + 2nd-order compensation + virtual I2C backend
        ushort[] promRaw = { 0x0000, 34982, 36352, 20328, 22354, 26646, 26146 };
        byte crc4 = Ms5837ProtocolCodec.ComputePromCrc4(promRaw);
        promRaw[0] = (ushort)(crc4 << 12);
        var prom = new Ms5837CalibrationProm(promRaw[0], promRaw[1], promRaw[2], promRaw[3], promRaw[4], promRaw[5], promRaw[6]);
        Assert.True(Ms5837ProtocolCodec.VerifyPromCrc4(prom));

        await using var i2c = new InMemoryVirtualI2cBus("virtual://i2c-1");
        for (int i = 0; i < 7; i++)
            i2c.SetRegister(Ms5837ProtocolCodec.DefaultI2cAddress, (byte)(Ms5837ProtocolCodec.CmdPromReadBase + i * 2),
                (byte)(promRaw[i] >> 8), (byte)(promRaw[i] & 0xFF));
        // Enqueue D1 (4958179) and D2 (6815414) -> TE MS5837-30BA datasheet reference vector!
        uint d1 = 4958179, d2 = 6815414;
        i2c.EnqueueCommandResponse(Ms5837ProtocolCodec.DefaultI2cAddress, Ms5837ProtocolCodec.CmdAdcRead,
            (byte)(d1 >> 16), (byte)((d1 >> 8) & 0xFF), (byte)(d1 & 0xFF));
        i2c.EnqueueCommandResponse(Ms5837ProtocolCodec.DefaultI2cAddress, Ms5837ProtocolCodec.CmdAdcRead,
            (byte)(d2 >> 16), (byte)((d2 >> 8) & 0xFF), (byte)(d2 & 0xFF));

        await using var depthBackend = new Ms5837DepthSensorBackend(i2c, timeSource: clock);
        await depthBackend.OpenAsync();
        var depthSample = await depthBackend.ReadAsync();
        Assert.NotNull(depthSample);
        var depthData = Assert.IsType<DepthSampleData>(depthSample!.Value.Data);
        Assert.True(depthData.Valid);
        Assert.InRange(depthData.TemperatureC!.Value, 19.0, 21.0); // Datasheet ref: 19.81 C
        Assert.True(depthData.PressureKPa > 100.0);

        // 3. Bosch BMP280 official datasheet Section 8.2 reference test vector!
        var bmpCal = new Bmp280CalibrationParams(
            DigT1: 27504, DigT2: 26435, DigT3: -1000,
            DigP1: 36477, DigP2: -10685, DigP3: 3024,
            DigP4: 2855, DigP5: 140, DigP6: -7,
            DigP7: 15500, DigP8: -14600, DigP9: 6000);
        var bmpReading = Bmp280ProtocolCodec.Compensate(bmpCal, rawAdcT20Bit: 519888, rawAdcP20Bit: 415148);
        Assert.InRange(bmpReading.TemperatureC, 25.05, 25.12);     // Bosch datasheet: 25.08 C
        Assert.InRange(bmpReading.PressurePa, 100645.0, 100660.0); // Bosch datasheet: 100653.27 Pa

        // 4. Texas Instruments INA226 datasheet voltage/current/power + chip identity guard
        ushort calReg = Ina226ProtocolCodec.ComputeCalibrationRegister(shuntResistanceOhms: 0.01, currentLsbAmps: 0.001);
        Assert.Equal((ushort)512, calReg);
        await using var pwrBus = new InMemoryVirtualI2cBus("virtual://i2c-pwr");
        await pwrBus.OpenAsync();
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegManufacturerId, 0x54, 0x49); // "TI"
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegDieId, 0x22, 0x60);
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegBusVoltage, 0x4B, 0x00);      // 19200 * 1.25 mV = 24.0 V
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegShuntVoltage, 0x4E, 0x20);    // 20000 * 2.5 uV = 50.0 mV
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegCurrent, 0x13, 0x88);         // 5000 * 1 mA = 5.0 A
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegPower, 0x12, 0xC0);           // 4800 * 25 mW = 120.0 W
        var ina = new Ina226PowerMonitor(pwrBus, 0x40, 0.01, 0.001);
        var pwr = await ina.ReadMeasurementAsync();
        Assert.True(pwr.IdentityVerified);
        Assert.Equal(24.0, pwr.BusVoltageV, 3);
        Assert.Equal(5.0, pwr.CurrentA, 3);
        Assert.Equal(120.0, pwr.PowerW, 3);

        // Wrong manufacturer ID MUST fail closed
        pwrBus.SetRegister(0x40, Ina226ProtocolCodec.RegManufacturerId, 0xDE, 0xAD);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await ina.ReadMeasurementAsync());

        // 5. Benewake TFmini-S 9-byte UART rangefinder
        await using var tfTx = new InMemoryVirtualSerialTransport("virtual://tfmini", 115200, SensorConnectionType.Uart, HardwareDataProvenance.Replay);
        tfTx.EnqueueIncoming(new byte[] { 0x01, 0x02 }); // garbage prefix
        tfTx.EnqueueIncoming(TfminiSProtocolCodec.EncodeFrame(distanceMeters: 4.35, strength: 1250, chipTempC: 31.5));
        tfTx.EnqueueIncoming(TfminiSProtocolCodec.EncodeFrame(distanceMeters: 4.35, strength: 40, chipTempC: 31.5)); // low strength -> unreliable
        tfTx.SignalEndOfStream();

        var tfId = new HardwareDeviceIdentity("tf-01", "Benewake", "TFmini-S", "SN-TF1", "1.0", "0000", "0000",
            TfminiSRangeSensorBackend.DriverNameValue, "1.0.0", SensorConnectionType.Uart, "virtual://tfmini", HardwareDataProvenance.Replay);
        await using var tfBackend = new TfminiSRangeSensorBackend(tfId, tfTx, timeSource: clock);
        await tfBackend.OpenAsync();
        var rGood = await tfBackend.ReadAsync();
        var rWeak = await tfBackend.ReadAsync();
        Assert.NotNull(rGood);
        Assert.True(rGood!.Value.Quality.Valid);
        Assert.Equal(4.35, Assert.IsType<TfminiSReading>(rGood.Value.Data).DistanceMeters, 2);
        Assert.NotNull(rWeak);
        Assert.False(rWeak!.Value.Quality.Valid);
    }

    [Fact]
    public void Section6_MultiBusDiscovery_Covers11Buses_NeverTreatsBridgeAsIdentity_NeverWritesToUnknown()
    {
        var discovery = new MultiBusHardwareDiscoveryManager();
        Assert.Equal(11, discovery.GetSupportedBusKinds().Count);
        Assert.True(discovery.ReadOnlyProbeOnly);
        Assert.Equal(0, discovery.WriteCommandsSentToUnknownDevices);

        // CH340 USB-UART bridge WITHOUT passive bytes MUST NOT confirm sensor identity or auto-select a driver!
        var bridgeOnly = discovery.ClassifyPassiveEndpoint(
            HardwareDiscoveryBusKind.Usb, "COM7", usbVendorId: "1A86", usbProductId: "7523");
        Assert.True(bridgeOnly.IsUsbBridgeChipOnly);
        Assert.False(bridgeOnly.IdentityConfirmedByProtocol);
        Assert.Empty(bridgeOnly.CompatibleDriverIds);
        Assert.True(bridgeOnly.ReadOnlyProbeUsed);

        // Same CH340 bridge WITH passive UBX MON-VER bytes confirms u-blox identity and firmware!
        byte[] mon = UbxProtocolCodec.EncodeMonVerFrame("SPG 5.10", "00190000");
        var confirmed = discovery.ClassifyPassiveEndpoint(
            HardwareDiscoveryBusKind.Usb, "COM7", usbVendorId: "1A86", usbProductId: "7523", passiveRxSample: mon);
        Assert.True(confirmed.IsUsbBridgeChipOnly);
        Assert.True(confirmed.IdentityConfirmedByProtocol);
        Assert.Equal("UBX", confirmed.DetectedProtocol);
        Assert.Contains("SPG 5.10", confirmed.FirmwareVersion);
        Assert.Contains("Hydronom.UbloxUbxGnss", confirmed.CompatibleDriverIds);
    }

    [Fact]
    public void Section7_TenStateCalibrationLifecycle_ValidatesHoldout_ProtectsActive_AndSupportsRollback()
    {
        Assert.Equal(10, Enum.GetValues<CalibrationLifecycleState>().Length);
        var device = new HardwareDeviceIdentity("imu-cal-lc", "WitMotion", "WT901", "SN-LC", "2.0", "1A86", "7523",
            WitMotionImuSensorBackend.DriverNameValue, "1.0.0", SensorConnectionType.UsbSerial, "virtual://imu", HardwareDataProvenance.Replay);

        var calSvc = new HardwareCalibrationService();
        var mgr = new CalibrationLifecycleManager(device);
        Assert.Equal(CalibrationLifecycleState.Uncalibrated, mgr.State);

        // Insufficient samples -> InsufficientEvidence
        mgr.BeginCollecting();
        Assert.Equal(CalibrationLifecycleState.Collecting, mgr.State);
        mgr.SubmitCandidate(calSvc.CalibrateGyroscopeBias(device, new[] { Vec3.Zero }, revision: 1));
        Assert.Equal(CalibrationLifecycleState.InsufficientEvidence, mgr.State);

        // Valid candidate rev 1 -> Holdout validation -> Approved -> Active
        var train1 = Enumerable.Range(0, 35).Select(_ => new Vec3(0.02, -0.01, 0.005)).ToArray();
        var holdout1 = Enumerable.Range(0, 15).Select(_ => new Vec3(0.021, -0.009, 0.004)).ToArray();
        mgr.BeginCollecting();
        mgr.SubmitCandidate(calSvc.CalibrateGyroscopeBias(device, train1, revision: 1));
        Assert.Equal(CalibrationLifecycleState.CandidateReady, mgr.State);
        mgr.RequestIndependentValidation();
        Assert.Equal(CalibrationLifecycleState.ValidationRequired, mgr.State);

        // Cannot approve before validation passes!
        Assert.Throws<InvalidOperationException>(() => mgr.ApproveCandidate("tunahan"));

        var val1 = mgr.ValidateGyroCandidateOnHoldout(holdout1);
        Assert.True(val1.Passed);
        mgr.ApproveCandidate("tunahan");
        Assert.Equal(CalibrationLifecycleState.Approved, mgr.State);
        var t0 = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        mgr.ActivateApprovedCandidate(t0, validityDuration: TimeSpan.FromHours(12));
        Assert.Equal(CalibrationLifecycleState.Active, mgr.State);
        Assert.Equal(1, mgr.ActiveRecord!.Revision);

        // Bad holdout on rev 2 -> Rejected WITHOUT clobbering active rev 1!
        var train2 = Enumerable.Range(0, 35).Select(_ => new Vec3(0.02, -0.01, 0.005)).ToArray();
        var badHoldout = Enumerable.Range(0, 15).Select(_ => new Vec3(0.30, -0.30, 0.30)).ToArray();
        mgr.SubmitCandidate(calSvc.CalibrateGyroscopeBias(device, train2, revision: 2));
        var valBad = mgr.ValidateGyroCandidateOnHoldout(badHoldout);
        Assert.False(valBad.Passed);
        Assert.Equal(CalibrationLifecycleState.Rejected, mgr.State);
        Assert.Equal(1, mgr.ActiveRecord!.Revision);

        // Valid rev 2 activated -> Rollback restores rev 1 -> Expiration check
        mgr.SubmitCandidate(calSvc.CalibrateGyroscopeBias(device, train2, revision: 2));
        Assert.True(mgr.ValidateGyroCandidateOnHoldout(holdout1).Passed);
        mgr.ApproveCandidate("tunahan");
        mgr.ActivateApprovedCandidate(t0.AddHours(1), validityDuration: TimeSpan.FromHours(2));
        Assert.Equal(2, mgr.ActiveRecord!.Revision);
        mgr.CheckExpiration(t0.AddHours(5));
        Assert.Equal(CalibrationLifecycleState.Expired, mgr.State);

        Assert.True(mgr.TryRollback());
        Assert.Equal(CalibrationLifecycleState.RolledBack, mgr.State);
        Assert.Equal(1, mgr.ActiveRecord!.Revision);

        // Temperature drift slope & median time offset estimators
        var tempPts = Enumerable.Range(0, 12).Select(i => (20.0 + i * 1.0, 0.01 + i * 0.002)).ToArray();
        var slope = CalibrationLifecycleManager.EstimateTemperatureDriftSlope(tempPts);
        Assert.NotNull(slope);
        Assert.Equal(0.002, slope!.Value.SlopePerDegC, 5);

        var timePairs = Enumerable.Range(0, 7).Select(i => (t0.AddSeconds(i), t0.AddSeconds(i).AddMilliseconds(25))).ToArray();
        Assert.Equal(25.0, CalibrationLifecycleManager.EstimateTimeOffsetMs(timePairs)!.Value, 3);
    }

    [Fact]
    public void Section8_TwelveFaultSensorHealthMonitor_DetectsAll12FaultClassesAndBlocksCorruptFusion()
    {
        var t0 = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        SensorHealthMonitor MakeMon() => new(new SensorHealthMonitorOptions
        {
            SensorId = "imu_z",
            ExpectedRateHz = 10.0,
            MaxSampleAgeMs = 1000.0,
            MaxFutureSkewMs = 150.0,
            MaxClockSkewMs = 400.0,
            MinPhysicalValue = -50.0,
            MaxPhysicalValue = 50.0,
            MaxPhysicalRatePerSec = 100.0,
            StuckRunThreshold = 4,
            BaselineNoiseStd = 0.05,
            NoiseSpikeMultiplier = 3.0,
            BiasShiftThreshold = 2.0,
            DriftSlopeThresholdPerSec = 0.5,
            CrossSensorTolerance = 1.5
        });

        // 1. Disconnected
        var m1 = MakeMon();
        m1.NotifyDisconnected();
        Assert.Contains(SensorFaultKind.Disconnected, m1.EvaluateObservation(1, t0, t0, 9.81).ActiveFaults);

        // 2. Stuck measurement
        var m2 = MakeMon();
        SensorHealthAssessmentResult? stuck = null;
        for (int i = 0; i < 5; i++)
            stuck = m2.EvaluateObservation(i + 1, t0.AddMilliseconds(i * 100), t0.AddMilliseconds(i * 100), 9.81);
        Assert.Contains(SensorFaultKind.StuckMeasurement, stuck!.ActiveFaults);
        Assert.False(stuck.SampleTrustedForFusion);

        // 3. Noise increase
        var m3 = MakeMon();
        SensorHealthAssessmentResult? noisy = null;
        for (int i = 0; i < 10; i++)
            noisy = m3.EvaluateObservation(i + 1, t0.AddMilliseconds(i * 100), t0.AddMilliseconds(i * 100), i % 2 == 0 ? 11.0 : 8.5);
        Assert.Contains(SensorFaultKind.NoiseIncrease, noisy!.ActiveFaults);

        // 4. Slow drift
        var m4 = MakeMon();
        SensorHealthAssessmentResult? drift = null;
        for (int i = 0; i < 10; i++)
            drift = m4.EvaluateObservation(i + 1, t0.AddMilliseconds(i * 100), t0.AddMilliseconds(i * 100), 9.8 + i * 0.15);
        Assert.Contains(SensorFaultKind.SlowDrift, drift!.ActiveFaults);

        // 5. Bias shift
        var m5 = MakeMon();
        m5.SetBaselineMean(9.81);
        SensorHealthAssessmentResult? bias = null;
        for (int i = 0; i < 7; i++)
            bias = m5.EvaluateObservation(i + 1, t0.AddMilliseconds(i * 100), t0.AddMilliseconds(i * 100), 13.5 + i * 0.001);
        Assert.Contains(SensorFaultKind.BiasShift, bias!.ActiveFaults);

        // 6. Time skew
        var m6 = MakeMon();
        Assert.Contains(SensorFaultKind.TimeSkew, m6.EvaluateObservation(1, t0.AddMilliseconds(-600), t0, 9.81).ActiveFaults);

        // 7. Future timestamp
        var m7 = MakeMon();
        var fut = m7.EvaluateObservation(1, t0.AddSeconds(2), t0, 9.81);
        Assert.Contains(SensorFaultKind.FutureTimestamp, fut.ActiveFaults);
        Assert.False(fut.SampleTrustedForFusion);

        // 8. Stale data
        var m8 = MakeMon();
        var stale = m8.EvaluateObservation(1, t0.AddSeconds(-3), t0, 9.81);
        Assert.Contains(SensorFaultKind.StaleData, stale.ActiveFaults);
        Assert.False(stale.SampleTrustedForFusion);

        // 9. Duplicate data
        var m9 = MakeMon();
        _ = m9.EvaluateObservation(1, t0, t0, 9.81);
        var dup = m9.EvaluateObservation(1, t0, t0.AddMilliseconds(50), 9.82);
        Assert.Contains(SensorFaultKind.DuplicateData, dup.ActiveFaults);
        Assert.False(dup.SampleTrustedForFusion);

        // 10. Frequency deviation
        var m10 = MakeMon();
        _ = m10.EvaluateObservation(1, t0, t0, 9.81);
        var freq = m10.EvaluateObservation(2, t0.AddMilliseconds(500), t0.AddMilliseconds(500), 9.82); // 2 Hz vs 10 Hz
        Assert.Contains(SensorFaultKind.FrequencyDeviation, freq.ActiveFaults);

        // 11. Physically inconsistent (out of range & NaN)
        var m11 = MakeMon();
        var phys = m11.EvaluateObservation(1, t0, t0, 999.0);
        Assert.Contains(SensorFaultKind.PhysicallyInconsistent, phys.ActiveFaults);
        Assert.False(phys.SampleTrustedForFusion);

        // 12. Cross-sensor disagreement
        var m12 = MakeMon();
        var cross = m12.EvaluateObservation(1, t0, t0, 14.0, crossSensorReferenceValue: 9.81);
        Assert.Contains(SensorFaultKind.CrossSensorDisagreement, cross.ActiveFaults);
        Assert.False(cross.SampleTrustedForFusion);
    }
}
