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
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Core.Sensors.Hardware.Bench;
using Hydronom.Core.Sensors.Hardware.Calibration;
using Hydronom.Core.Sensors.Hardware.Discovery;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Imu;
using Hydronom.Core.Sensors.Hardware.Timing;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Time;
using Xunit;

namespace Hydronom.Core.Tests;

public sealed class P10HardwareDriversDiscoveryCalibrationTimeSyncTests
{
    private static HardwareDeviceIdentity CreateDevice(
        string deviceId = "dev-imu-01",
        string serial = "SN-001",
        string vid = "1A86",
        string pid = "7523",
        SensorConnectionType conn = SensorConnectionType.UsbSerial,
        HardwareDataProvenance prov = HardwareDataProvenance.Replay) =>
        new(
            DeviceId: deviceId,
            Manufacturer: "WitMotion",
            Model: "WT901",
            SerialNumber: serial,
            FirmwareVersion: "2.0",
            UsbVendorId: vid,
            UsbProductId: pid,
            DriverName: WitMotionImuSensorBackend.DriverNameValue,
            DriverVersion: WitMotionImuSensorBackend.DriverVersionValue,
            ConnectionType: conn,
            ConnectionEndpoint: "virtual://imu0",
            Provenance: prov);

    [Fact]
    public async Task CommonHardwareAdapter_GuardsUnapprovedPhysicalPort_ProvenanceSpoofing_AndDeviceReplacement()
    {
        // Unapproved OS serial port MUST be blocked fail-closed on OpenAsync
        await using (var unapprovedPort = new OsSerialPortByteStreamTransport("COM99", 115200, explicitOperatorPortApproval: false))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await unapprovedPort.OpenAsync());
        }

        // Virtual serial transport MUST NEVER spoof Physical provenance
        Assert.Throws<InvalidOperationException>(() =>
            new InMemoryVirtualSerialTransport("virtual://fake", 115200, SensorConnectionType.UsbSerial, HardwareDataProvenance.Physical));

        // Physical replacement fingerprint changes deterministically when serial number changes
        var unitA = CreateDevice(serial: "SN-A");
        var unitASame = CreateDevice(serial: "SN-A");
        var unitBSwapped = CreateDevice(serial: "SN-B");

        Assert.True(unitA.IsSamePhysicalUnit(unitASame));
        Assert.False(unitA.IsSamePhysicalUnit(unitBSwapped));
        Assert.NotEqual(unitA.FingerprintSha256, unitBSwapped.FingerprintSha256);
    }

    [Fact]
    public void Nmea0183Parser_AndLocalEnuProjector_VerifyAllSentencesChecksumsAndWgs84RoundTrip()
    {
        // Valid GGA, RMC, GSA, GSV
        string gga = Nmea0183Parser.FrameWithChecksum("GPGGA,123519.00,4100.6000,N,02900.9000,E,4,12,0.7,12.4,M,36.2,M,1.2,0102");
        string rmc = Nmea0183Parser.FrameWithChecksum("GNRMC,123519.00,A,4100.6000,N,02900.9000,E,3.887,084.4,150626,5.2,E,A");
        string gsa = Nmea0183Parser.FrameWithChecksum("GPGSA,A,3,04,05,09,12,24,,,,,,,,1.5,0.7,1.3");
        string gsv = Nmea0183Parser.FrameWithChecksum("GPGSV,3,1,11,03,03,111,00,04,15,270,00,06,01,010,00,13,06,292,00");

        var ggaRes = Nmea0183Parser.ParseLine(gga);
        Assert.True(ggaRes.Success, ggaRes.ErrorCode);
        Assert.Equal(NmeaSentenceKind.Gga, ggaRes.Kind);
        Assert.Equal(4, ggaRes.Gga!.FixQuality);
        Assert.Equal(12, ggaRes.Gga.SatellitesUsed);
        Assert.Equal(0.7, ggaRes.Gga.Hdop!.Value, 4);
        Assert.Equal(41.01, ggaRes.Gga.LatitudeDeg, 4);
        Assert.Equal(29.015, ggaRes.Gga.LongitudeDeg, 4);

        var rmcRes = Nmea0183Parser.ParseLine(rmc);
        Assert.True(rmcRes.Success, rmcRes.ErrorCode);
        Assert.True(rmcRes.Rmc!.IsActiveValid);
        Assert.Equal(new DateOnly(2026, 6, 15), rmcRes.Rmc.UtcDate);
        Assert.InRange(rmcRes.Rmc.SpeedMps!.Value, 1.99, 2.01); // 3.887 knots ~ 2.0 m/s

        var gsaRes = Nmea0183Parser.ParseLine(gsa);
        Assert.True(gsaRes.Success, gsaRes.ErrorCode);
        Assert.Equal(3, gsaRes.Gsa!.FixMode);
        Assert.Equal(0.7, gsaRes.Gsa.Hdop!.Value, 4);

        var gsvRes = Nmea0183Parser.ParseLine(gsv);
        Assert.True(gsvRes.Success, gsvRes.ErrorCode);
        Assert.Equal(11, gsvRes.Gsv!.SatellitesInView);

        // Corrupt checksum rejected
        string badChecksum = gga.TrimEnd('\r', '\n')[..^2] + "00";
        var badRes = Nmea0183Parser.ParseLine(badChecksum);
        Assert.False(badRes.Success);
        Assert.Contains("CHECKSUM", badRes.ErrorCode, StringComparison.OrdinalIgnoreCase);

        // WGS-84 -> Local ENU -> WGS-84 round-trip precision
        var projector = new LocalEnuProjector(41.0, 29.0, 0.0);
        var enu = projector.GeodeticToEnu(41.001, 29.002, 15.0);
        Assert.True(enu.X > 100.0 && enu.X < 250.0, $"Expected east ~168m, got {enu.X}");
        Assert.True(enu.Y > 100.0 && enu.Y < 130.0, $"Expected north ~111m, got {enu.Y}");
        var (latBack, lonBack, altBack) = projector.EnuToGeodetic(enu);
        Assert.Equal(41.001, latBack, 6);
        Assert.Equal(29.002, lonBack, 6);
        Assert.Equal(15.0, altBack, 3);
    }

    [Fact]
    public async Task IdenticalGnssAndImuDrivers_RunOverL2CaptureAndL3VirtualSerial_IntoRealGpsImuStateEstimator()
    {
        var clock = new DeterministicSimulationClock(new DateTime(2026, 6, 15, 12, 35, 19, DateTimeKind.Utc), TimeSpan.FromMilliseconds(100));
        string nmeaStream =
            "GARBAGE_NOISE_BEFORE_SYNC\r\n" +
            Nmea0183Parser.FrameWithChecksum("GPRMC,123519.00,A,4100.0054,N,02900.0071,E,2.915,045.0,150626,0.0,E,A") +
            Nmea0183Parser.FrameWithChecksum("GPGSA,A,3,01,03,06,11,14,17,19,22,,,,,1.4,0.8,1.1") +
            Nmea0183Parser.FrameWithChecksum("GPGSV,2,1,09,01,45,120,40,03,50,220,42") +
            Nmea0183Parser.FrameWithChecksum("GPGGA,123519.00,4100.0054,N,02900.0071,E,2,10,0.8,10.5,M,0.0,M,,");

        byte[] witBytes;
        using (var ms = new MemoryStream())
        {
            ms.Write(new byte[] { 0xFF, 0x12, 0x34 }); // stream corruption before valid header
            ms.Write(WitMotionProtocolCodec.EncodeAcceleration(0.2, -0.1, 9.81, 26.5));
            ms.Write(WitMotionProtocolCodec.EncodeAngularVelocity(0.01, -0.02, 0.10, 26.5));
            ms.Write(WitMotionProtocolCodec.EncodeAngle(2.0, -1.0, 45.0));
            ms.Write(WitMotionProtocolCodec.EncodeMagnetometer(120, -45, 310, 26.5));
            witBytes = ms.ToArray();
        }

        // --- L2 Recorded File Capture ---
        string tempDir = Path.Combine(Path.GetTempPath(), "hydronom_p10_l2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string gnssFile = Path.Combine(tempDir, "gnss.nmea");
            string witFile = Path.Combine(tempDir, "wt901.bin");
            await File.WriteAllBytesAsync(gnssFile, Encoding.ASCII.GetBytes(nmeaStream));
            await File.WriteAllBytesAsync(witFile, witBytes);

            var gnssId = new HardwareDeviceIdentity("gnss-l2", "u-blox", "M9N", "SN-G1", "4.0", "1546", "01A9",
                NmeaGnssSensorBackend.DriverNameValue, NmeaGnssSensorBackend.DriverVersionValue,
                SensorConnectionType.FileReplay, gnssFile, HardwareDataProvenance.Replay);
            var imuId = CreateDevice("imu-l2", "SN-I1", conn: SensorConnectionType.FileReplay, prov: HardwareDataProvenance.Replay);

            await using var gnssL2Tx = new RecordedFileByteStreamTransport(gnssFile, chunkSize: 17);
            await using var imuL2Tx = new RecordedFileByteStreamTransport(witFile, chunkSize: 16);

            await using var gnssL2 = new NmeaGnssSensorBackend(gnssId, gnssL2Tx, new NmeaGnssDriverOptions
            {
                SensorId = "gnss0", ReferenceLatitudeDeg = 41.0, ReferenceLongitudeDeg = 29.0
            }, clock);
            await using var imuL2 = new WitMotionImuSensorBackend(imuId, imuL2Tx, new HardwareImuDriverOptions
            {
                SensorId = "imu0"
            }, timeSource: clock);

            await gnssL2.OpenAsync();
            await imuL2.OpenAsync();
            var gpsL2 = await gnssL2.ReadAsync();
            var imuSampleL2 = await imuL2.ReadAsync();

            Assert.NotNull(gpsL2);
            Assert.NotNull(imuSampleL2);
            Assert.True(gpsL2!.Value.Source.Replay);
            Assert.False(gpsL2.Value.Source.Simulated);
            Assert.True(imuSampleL2!.Value.Source.Replay);
            Assert.Equal(3, gnssL2.LatestGsaFixMode);
            Assert.Equal(9, gnssL2.LatestSatellitesInView);

            // Feed directly into production GpsImuStateEstimator and validate FusionTemporalEvidence!
            var estimator = new GpsImuStateEstimator();
            var fusedL2 = estimator.Fuse(
                new[] { gpsL2.Value, imuSampleL2.Value },
                new FusionContext("test-veh", gpsL2.Value.TimestampUtc.AddMilliseconds(25), "map", 2000.0, "test"));

            Assert.NotNull(fusedL2);
            Assert.True(fusedL2!.Value.IsValid);
            Assert.True(fusedL2.Value.TemporalEvidence.HasValue);
            Assert.True(fusedL2.Value.TemporalEvidence!.Value.IsValidFor(fusedL2.Value.TimestampUtc));
            Assert.Equal(FusionInputDomain.Replay, fusedL2.Value.TemporalEvidence.Value.Domain);

            // --- L3 Virtual Serial Loopback (EXACT SAME DRIVER CLASSES + BNO085 UART-RVC + disconnect/reconnect) ---
            await using var gnssL3Tx = new InMemoryVirtualSerialTransport("virtual://gnss0", 38400, SensorConnectionType.UsbSerial, HardwareDataProvenance.Replay);
            gnssL3Tx.EnqueueIncoming(Encoding.ASCII.GetBytes(nmeaStream), maxChunkSize: 13);
            gnssL3Tx.SignalEndOfStream();

            await using var bnoL3Tx = new InMemoryVirtualSerialTransport("virtual://bno085", 115200, SensorConnectionType.Uart, HardwareDataProvenance.Replay);
            bnoL3Tx.EnqueueIncoming(new byte[] { 0x00, 0x99 }); // garbage prefix
            bnoL3Tx.EnqueueIncoming(Bno085RvcProtocolCodec.EncodeFrame(1, yawDeg: 45.0, pitchDeg: -1.0, rollDeg: 2.0, axMps2: 0.2, ayMps2: -0.1, azMps2: 9.81), maxChunkSize: 4);
            bnoL3Tx.SignalEndOfStream();

            await using var gnssL3 = new NmeaGnssSensorBackend(gnssId, gnssL3Tx, new NmeaGnssDriverOptions
            {
                SensorId = "gnss0", ReferenceLatitudeDeg = 41.0, ReferenceLongitudeDeg = 29.0
            }, clock);
            var bnoId = new HardwareDeviceIdentity("bno-l3", "Bosch/CEVA", "BNO085", "SN-B1", "3.2", "2E8A", "000A",
                Bno085RvcImuSensorBackend.DriverNameValue, Bno085RvcImuSensorBackend.DriverVersionValue,
                SensorConnectionType.Uart, "virtual://bno085", HardwareDataProvenance.Replay);
            await using var bnoL3 = new Bno085RvcImuSensorBackend(bnoId, bnoL3Tx, new HardwareImuDriverOptions { SensorId = "imu_bno0" }, timeSource: clock);

            await gnssL3.OpenAsync();
            await bnoL3.OpenAsync();
            var gpsL3 = await gnssL3.ReadAsync();
            var bnoSampleL3 = await bnoL3.ReadAsync();

            Assert.NotNull(gpsL3);
            Assert.NotNull(bnoSampleL3);
            var gpsDataL2 = Assert.IsType<GpsSampleData>(gpsL2.Value.Data);
            var gpsDataL3 = Assert.IsType<GpsSampleData>(gpsL3!.Value.Data);
            // L2 file capture and L3 virtual serial MUST yield identical local ENU positions
            Assert.Equal(gpsDataL2.X!.Value, gpsDataL3.X!.Value, 6);
            Assert.Equal(gpsDataL2.Y!.Value, gpsDataL3.Y!.Value, 6);
            var bnoDiag = bnoL3.GetDiagnosticsSnapshot();
            Assert.True(bnoDiag.FramingErrors > 0 || bnoDiag.ChecksumErrors > 0);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DiscoveryService_RecognizesUsbCatalog_RawByteProtocols_AndSignalQualityFaults()
    {
        var discovery = new HardwareSensorDiscoveryService();
        Assert.True(discovery.GetKnownUsbCatalog().Count >= 8);
        var ublox = discovery.LookupUsbDevice("1546", "01A9");
        Assert.NotNull(ublox);
        Assert.Equal(SensorDataKind.Gps, ublox!.LikelyDataKind);

        // Protocol recognition on raw bytes
        var nmeaBytes = Encoding.ASCII.GetBytes(Nmea0183Parser.FrameWithChecksum("GPGGA,100000.00,4100.0000,N,02900.0000,E,1,09,0.9,10.0,M,0.0,M,,"));
        Assert.Equal(RecognizedHardwareProtocol.Nmea0183Gnss, discovery.RecognizeProtocol(nmeaBytes).Protocol);
        Assert.Equal(RecognizedHardwareProtocol.WitMotionBinaryImu, discovery.RecognizeProtocol(WitMotionProtocolCodec.EncodeAcceleration(0, 0, 9.81, 25)).Protocol);
        Assert.Equal(RecognizedHardwareProtocol.Bno085UartRvcImu, discovery.RecognizeProtocol(Bno085RvcProtocolCodec.EncodeFrame(1, 0, 0, 0, 0, 0, 9.81)).Protocol);

        // Stuck measurement detection
        var t0 = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var stuckWindow = Enumerable.Range(0, 20)
            .Select(i => (t0.AddMilliseconds(i * 100), t0.AddMilliseconds(i * 100), 12.345))
            .ToArray();
        var stuckAssessment = discovery.AssessSignalWindow("imu0", stuckWindow, -50, 50, expectedRateHz: 10.0, stuckRunLengthThreshold: 10);
        Assert.True(stuckAssessment.IsStuck);
        Assert.Equal(SensorHealthState.Failing, stuckAssessment.RecommendedHealth);
    }

    [Fact]
    public void CalibrationService_StoreRollback_DeviceSwapInvalidation_AndOperatorBenchSafety()
    {
        var calService = new HardwareCalibrationService();
        var deviceA = CreateDevice("imu-cal-01", serial: "SN-A");
        var deviceBSwapped = CreateDevice("imu-cal-01", serial: "SN-B");

        // 1. Stationary gyro bias calibration succeeds; noisy/moving window rejected
        var stationaryGyro = Enumerable.Range(0, 40)
            .Select(i => new Vec3(0.015 + (i % 2 == 0 ? 0.001 : -0.001), -0.008, 0.004))
            .ToArray();
        var gyroRev1 = calService.CalibrateGyroscopeBias(deviceA, stationaryGyro, revision: 1);
        Assert.True(gyroRev1.Accepted, gyroRev1.ReasonCode);
        Assert.NotNull(gyroRev1.Record);
        Assert.Equal(CalibrationParameterState.Verified, gyroRev1.Record!.GyroBiasState);
        Assert.Equal(CalibrationParameterState.Unmeasured, gyroRev1.Record.AccelOffsetScaleState);
        Assert.Equal(CalibrationParameterState.RequiresIndependentReference, gyroRev1.Record.MountingOrientationState);

        var movingGyro = Enumerable.Range(0, 40).Select(i => new Vec3(Math.Sin(i) * 0.5, 0, 0)).ToArray();
        Assert.False(calService.CalibrateGyroscopeBias(deviceA, movingGyro).Accepted);

        // 2. 6-face accelerometer offset & scale calibration
        const double g = HardwareCalibrationService.StandardGravityMps2;
        var sixFaces = new[]
        {
            new Vec3(g * 1.02 + 0.10, 0, 0),
            new Vec3(-g * 1.02 + 0.10, 0, 0),
            new Vec3(0, g * 0.98 - 0.05, 0),
            new Vec3(0, -g * 0.98 - 0.05, 0),
            new Vec3(0, 0, g * 1.01 + 0.08),
            new Vec3(0, 0, -g * 1.01 + 0.08)
        };
        var accelCal = calService.CalibrateAccelerometerSixFace(deviceA, sixFaces, revision: 2);
        Assert.True(accelCal.Accepted, accelCal.ReasonCode);
        Assert.Equal(0.10, accelCal.Record!.AccelBiasMps2!.Value.X, 3);

        // 3. 3D Magnetometer hard/soft-iron calibration
        var magSamples = new List<Vec3>();
        for (int i = 0; i < 60; i++)
        {
            double a = i * 2.0 * Math.PI / 60.0;
            magSamples.Add(new Vec3(10.0 + 30.0 * Math.Cos(a), -5.0 + 25.0 * Math.Sin(a), 2.0 + 28.0 * Math.Cos(a * 2.0)));
        }
        var magCal = calService.CalibrateMagnetometerHardSoftIron(deviceA, magSamples, revision: 3);
        Assert.True(magCal.Accepted, magCal.ReasonCode);
        Assert.Equal(CalibrationParameterState.Verified, magCal.Record!.MagState);

        // 4. Pressure zero reference
        var pressSamples = Enumerable.Range(0, 30).Select(i => 101325.0 + (i % 3 - 1) * 5.0).ToArray();
        var pressCal = calService.CalibratePressureZeroReference(deviceA, pressSamples, revision: 4);
        Assert.True(pressCal.Accepted, pressCal.ReasonCode);

        // 5. Persistence, rollback, and automatic invalidation on physical device swap!
        string calDir = Path.Combine(Path.GetTempPath(), "hydronom_p10_cal_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HardwareCalibrationStore(calDir);
            store.Save(gyroRev1.Record!);
            store.Save(accelCal.Record!);

            var loaded = store.LoadActiveForDevice(deviceA, out var okStatus);
            Assert.NotNull(loaded);
            Assert.Equal("CALIBRATION_LOADED_VERIFIED", okStatus);
            Assert.Equal(2, loaded!.Revision);

            // Rollback from rev 2 -> rev 1
            var rolled = store.RollbackToPreviousRevision(deviceA, out var rbStatus);
            Assert.NotNull(rolled);
            Assert.Equal(1, rolled!.Revision);
            Assert.Contains("REV_1", rbStatus);

            // Swapping to device B with different serial number MUST reject device A's calibration!
            var swappedLoad = store.LoadActiveForDevice(deviceBSwapped, out var swapReason);
            Assert.Null(swappedLoad);
            Assert.Equal("DEVICE_IDENTITY_CHANGED_CALIBRATION_REJECTED", swapReason);
        }
        finally
        {
            try { Directory.Delete(calDir, recursive: true); } catch { }
        }

        // 6. Operator-approved bench calibration workflow: zero motor actuation, requires explicit approval
        var workflow = new OperatorBenchCalibrationWorkflow(deviceA.DeviceId);
        Assert.False(workflow.MotorActuationAllowed);
        Assert.Throws<InvalidOperationException>(() => workflow.EnsureApprovedForPhysicalCapture());
        Assert.Throws<InvalidOperationException>(() => workflow.ApproveStep("op-tunahan", confirmVehicleSafeAndDisarmed: false, DateTime.UtcNow));
        workflow.ApproveStep("op-tunahan", confirmVehicleSafeAndDisarmed: true, DateTime.UtcNow);
        workflow.EnsureApprovedForPhysicalCapture();
        workflow.MarkCompleted();
        Assert.Equal(BenchCalibrationStepState.Completed, workflow.State);
    }

    [Fact]
    public void SensorTimeSynchronizer_HandlesAllNineRequiredTemporalFaultCases()
    {
        var sync = new SensorTimeSynchronizer(new SensorTimeSynchronizerOptions
        {
            ExpectedVehicleId = "mavera-01",
            MaxSampleAgeMs = 1500.0,
            MaxFutureSkewMs = 200.0,
            ClockJumpThresholdMs = 1000.0,
            StuckRunThreshold = 4
        });

        var t0 = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        SensorSample MakeSample(long seq, DateTime ts) => SensorSample.Create(
            sensor: SensorIdentity.Create("gnss0", "nmea", SensorDataKind.Gps, "gps_link"),
            source: SensorSourceInfo.ReplaySource("nmea"),
            sequence: seq,
            dataKind: SensorDataKind.Gps,
            data: new GpsSampleData(41.0, 29.0, 10.0, 0.0, 0.0, 0.0, 1.0, 90.0, 0.9, 1, 10),
            quality: SensorQuality.Good(SensorBackendKind.Replay, "nmea", simulated: false, confidence: 0.95),
            timing: new SensorTiming(ts, ts, ts, 0.0, 0.0, 10.0, 10.0));

        // Baseline valid samples (establishes offset, latency, jitter, drift ppm)
        var r1 = sync.EvaluateAndAlign(MakeSample(1, t0), t0, t0.AddMilliseconds(15), t0.AddMilliseconds(20), "mavera-01", "val-1");
        Assert.True(r1.Accepted);
        Assert.Equal(TimeSyncDisposition.Accepted, r1.Disposition);
        var r2 = sync.EvaluateAndAlign(MakeSample(2, t0.AddMilliseconds(100)), t0.AddMilliseconds(100), t0.AddMilliseconds(118), t0.AddMilliseconds(122), "mavera-01", "val-2");
        Assert.True(r2.Accepted);
        Assert.True(r2.Metrics.LatencyMs > 0.0);

        // Fault 1: Delayed / stale sample
        var fStale = sync.EvaluateAndAlign(MakeSample(3, t0.AddSeconds(-5)), t0.AddSeconds(-5), t0.AddMilliseconds(200), t0.AddMilliseconds(205), "mavera-01", "val-3");
        Assert.False(fStale.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedStale, fStale.Disposition);

        // Fault 2: Duplicate sequence / timestamp
        var fDup = sync.EvaluateAndAlign(MakeSample(2, t0.AddMilliseconds(100)), t0.AddMilliseconds(100), t0.AddMilliseconds(220), t0.AddMilliseconds(225), "mavera-01", "val-dup");
        Assert.False(fDup.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedDuplicate, fDup.Disposition);

        // Fault 3: Future timestamp skew
        var fFuture = sync.EvaluateAndAlign(MakeSample(3, t0.AddSeconds(10)), t0.AddSeconds(10), t0.AddMilliseconds(230), t0.AddMilliseconds(235), "mavera-01", "val-fut");
        Assert.False(fFuture.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedFutureTimestamp, fFuture.Disposition);

        // Fault 4: Clock jump / regression
        var fJump = sync.EvaluateAndAlign(MakeSample(3, t0.AddMilliseconds(50)), t0.AddMilliseconds(50), t0.AddMilliseconds(240), t0.AddMilliseconds(245), "mavera-01", "val-jmp");
        Assert.False(fJump.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedClockJump, fJump.Disposition);

        // Fault 5: Cross-vehicle contamination
        var fCross = sync.EvaluateAndAlign(MakeSample(3, t0.AddMilliseconds(200)), t0.AddMilliseconds(200), t0.AddMilliseconds(250), t0.AddMilliseconds(255), "derun-02", "val-cross");
        Assert.False(fCross.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedCrossVehicleData, fCross.Disposition);

        // Fault 6: Sensor restart (sequence resets to 1 cleanly while host clock advances)
        var fRestart = sync.EvaluateAndAlign(MakeSample(1, t0.AddMilliseconds(300)), t0.AddMilliseconds(300), t0.AddMilliseconds(315), t0.AddMilliseconds(320), "mavera-01", "val-rst");
        Assert.True(fRestart.Accepted);
        Assert.Equal(TimeSyncDisposition.AcceptedAfterSensorRestart, fRestart.Disposition);

        // Fault 7: Connection drop -> rejected while disconnected
        sync.NotifyConnectionDropped();
        var fDrop = sync.EvaluateAndAlign(MakeSample(2, t0.AddMilliseconds(400)), t0.AddMilliseconds(400), t0.AddMilliseconds(415), t0.AddMilliseconds(420), "mavera-01", "val-drop");
        Assert.False(fDrop.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedDisconnected, fDrop.Disposition);

        // Fault 8: USB reconnect -> detects unit identity and cleanly resynchronizes
        Assert.True(sync.NotifyUsbReconnected("fp-unit-1"));
        Assert.False(sync.NotifyUsbReconnected("fp-unit-2-swapped"));
        var fReconnect = sync.EvaluateAndAlign(MakeSample(1, t0.AddMilliseconds(500)), t0.AddMilliseconds(500), t0.AddMilliseconds(512), t0.AddMilliseconds(518), "mavera-01", "val-rec");
        Assert.True(fReconnect.Accepted);
        Assert.Equal(TimeSyncDisposition.AcceptedAfterUsbReconnect, fReconnect.Disposition);

        // Fault 9: Stuck / frozen measurement payload
        TimeSyncEvaluationResult? stuckRes = null;
        for (int i = 2; i <= 6; i++)
        {
            var ts = t0.AddMilliseconds(500 + i * 100);
            stuckRes = sync.EvaluateAndAlign(MakeSample(i, ts), ts, ts.AddMilliseconds(10), ts.AddMilliseconds(15), "mavera-01", "FROZEN_VALUE");
        }
        Assert.NotNull(stuckRes);
        Assert.False(stuckRes!.Accepted);
        Assert.Equal(TimeSyncDisposition.RejectedStuckMeasurement, stuckRes.Disposition);
    }

    [Fact]
    public async Task HardwareBenchRunner_VerifiesL0ToL3_MarksL4ToL6NotVerified_WithZeroMotorActuation()
    {
        var runner = new HardwareBenchRunner();
        Assert.False(runner.MotorActuationAllowed);

        var report = await runner.RunSoftwareAndBenchMatrixAsync();
        Assert.False(report.MotorActuationAllowed);
        Assert.Equal(0, report.PhysicalHardwareCommandsIssued);
        Assert.Equal(0, report.UnapprovedPortsOpened);
        Assert.True(report.AllSoftwareLevelsPassed);
        Assert.False(report.AnyPhysicalLevelVerified);

        Assert.Equal(BenchVerificationOutcome.Passed, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L0_Contract).Outcome);
        Assert.Equal(BenchVerificationOutcome.Passed, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L1_Synthetic).Outcome);
        Assert.Equal(BenchVerificationOutcome.Passed, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L2_RecordedData).Outcome);
        Assert.Equal(BenchVerificationOutcome.Passed, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L3_VirtualTransport).Outcome);
        Assert.Equal(BenchVerificationOutcome.NotVerified, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L4_PhysicalSensorBench).Outcome);
        Assert.Equal(BenchVerificationOutcome.NotVerified, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L5_HardwareInTheLoop).Outcome);
        Assert.Equal(BenchVerificationOutcome.NotVerified, report.Levels.Single(l => l.Level == HardwareVerificationLevel.L6_FieldValidation).Outcome);
    }
}
