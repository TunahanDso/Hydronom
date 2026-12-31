using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware.Imu;

public enum ImuAxisConvention
{
    /// <summary>Hydronom body standard: +X Forward, +Y Left, +Z Up.</summary>
    Flu = 0,
    /// <summary>Aviation/NED body: +X Forward, +Y Right, +Z Down.</summary>
    Frd = 1,
    /// <summary>East-North-Up sensor axes mapped to body.</summary>
    Enu = 2,
    /// <summary>North-East-Down sensor axes mapped to body.</summary>
    Ned = 3
}

public sealed record ImuCalibrationParameters(
    string CalibrationId,
    string DeviceFingerprintSha256,
    Vec3 GyroBiasRadPerSec,
    Vec3 AccelBiasMps2,
    Vec3 AccelScale,
    Vec3 MagHardIronOffset,
    Vec3 MagSoftIronScale,
    double Confidence01)
{
    public static ImuCalibrationParameters Identity(string deviceFingerprint) => new(
        CalibrationId: "uncalibrated_identity",
        DeviceFingerprintSha256: deviceFingerprint,
        GyroBiasRadPerSec: Vec3.Zero,
        AccelBiasMps2: Vec3.Zero,
        AccelScale: new Vec3(1.0, 1.0, 1.0),
        MagHardIronOffset: Vec3.Zero,
        MagSoftIronScale: new Vec3(1.0, 1.0, 1.0),
        Confidence01: 0.0);

    public bool IsValidFor(string activeDeviceFingerprint) =>
        !string.IsNullOrWhiteSpace(CalibrationId) &&
        string.Equals(DeviceFingerprintSha256, activeDeviceFingerprint, StringComparison.OrdinalIgnoreCase) &&
        double.IsFinite(Confidence01) && Confidence01 >= 0.0 && Confidence01 <= 1.0 &&
        IsFinite(GyroBiasRadPerSec) && IsFinite(AccelBiasMps2) &&
        IsPositiveFinite(AccelScale) && IsFinite(MagHardIronOffset) && IsPositiveFinite(MagSoftIronScale);

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    private static bool IsPositiveFinite(Vec3 v) => IsFinite(v) && v.X > 0 && v.Y > 0 && v.Z > 0;
}

public sealed record HardwareImuDriverOptions
{
    public string SensorId { get; init; } = "imu0";
    public string SourceId { get; init; } = "imu_witmotion";
    public string FrameId { get; init; } = "imu_link";
    public double TargetRateHz { get; init; } = 50.0;
    public ImuAxisConvention AxisConvention { get; init; } = ImuAxisConvention.Flu;
    public double MagScaleUtPerLsb { get; init; } = 1.0;
    public int MaxReadIterationsPerSample { get; init; } = 32;
}

public static class ImuAxisConverter
{
    public static Vec3 ToHydronomFlu(Vec3 raw, ImuAxisConvention convention) => convention switch
    {
        ImuAxisConvention.Flu => raw,
        ImuAxisConvention.Frd => new Vec3(raw.X, -raw.Y, -raw.Z),
        ImuAxisConvention.Enu => new Vec3(raw.Y, -raw.X, raw.Z),
        ImuAxisConvention.Ned => new Vec3(raw.X, -raw.Y, -raw.Z),
        _ => raw
    };

    public static (double RollDeg, double PitchDeg, double YawDeg) EulerToHydronomFlu(
        double rollDeg, double pitchDeg, double yawDeg, ImuAxisConvention convention) => convention switch
    {
        ImuAxisConvention.Flu => (rollDeg, pitchDeg, yawDeg),
        ImuAxisConvention.Frd or ImuAxisConvention.Ned => (rollDeg, -pitchDeg, -yawDeg),
        ImuAxisConvention.Enu => (pitchDeg, -rollDeg, yawDeg),
        _ => (rollDeg, pitchDeg, yawDeg)
    };
}

/// <summary>
/// P10 Section 3: Production WitMotion WT901/JY901 9-DOF + Temperature IMU driver.
/// Consumes raw binary 11-byte packets from any <see cref="IByteStreamTransport"/> (L2 capture, L3 virtual serial,
/// or L4 physical UART/USB serial), resynchronizes on stream corruption, applies device-bound calibration,
/// converts axes to Hydronom body FLU, and emits <see cref="SensorSample"/> carrying <see cref="ImuSampleData"/>.
/// </summary>
public sealed class WitMotionImuSensorBackend : HardwareSensorAdapterBase
{
    public const string DriverNameValue = "Hydronom.WitMotionWT901";
    public const string DriverVersionValue = "1.0.0";

    private readonly HardwareImuDriverOptions _options;
    private readonly byte[] _rxChunk = new byte[512];
    private readonly List<byte> _ring = new(1024);

    private ImuCalibrationParameters? _activeCalibration;
    private Vec3? _latestAccel;
    private Vec3? _latestGyro;
    private Vec3? _latestMag;
    private (double Roll, double Pitch, double Yaw)? _latestEuler;
    private double? _latestTempC;

    public WitMotionImuSensorBackend(
        HardwareDeviceIdentity deviceIdentity,
        IByteStreamTransport transport,
        HardwareImuDriverOptions? options = null,
        ImuCalibrationParameters? calibration = null,
        ITimeSource? timeSource = null)
        : base(
            identity: SensorIdentity.Create(
                (options ?? new HardwareImuDriverOptions()).SensorId,
                (options ?? new HardwareImuDriverOptions()).SourceId,
                SensorDataKind.Imu,
                (options ?? new HardwareImuDriverOptions()).FrameId,
                "WitMotion WT901/JY901 9-DOF IMU"),
            deviceIdentity: deviceIdentity,
            transport: transport,
            capabilities: new SensorCapabilitySet(new[]
            {
                SensorCapability.Create("linear_acceleration", 0.95, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions()).TargetRateHz),
                SensorCapability.Create("angular_velocity", 0.95, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions()).TargetRateHz),
                SensorCapability.Create("attitude", 0.90, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions()).TargetRateHz),
                SensorCapability.Create("magnetic_field", 0.80, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions()).TargetRateHz),
                SensorCapability.Create("temperature", 0.95, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions()).TargetRateHz)
            }),
            targetRateHz: (options ?? new HardwareImuDriverOptions()).TargetRateHz,
            timeSource: timeSource)
    {
        _options = options ?? new HardwareImuDriverOptions();
        if (calibration is not null)
            TryApplyCalibration(calibration);
    }

    public bool TryApplyCalibration(ImuCalibrationParameters calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        if (!calibration.IsValidFor(DeviceIdentity.FingerprintSha256))
            return false;

        if (!TryBindCalibration(calibration.CalibrationId, "Verified", calibration.DeviceFingerprintSha256))
            return false;

        _activeCalibration = calibration;
        return true;
    }

    protected override void OnDeviceReplaced(HardwareDeviceIdentity newIdentity)
    {
        // Strictly drop prior calibration on physical unit swap!
        _activeCalibration = null;
    }

    public override async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen)
            return null;

        for (int iter = 0; iter < Math.Max(1, _options.MaxReadIterationsPerSample); iter++)
        {
            while (_ring.Count < WitMotionProtocolCodec.FrameLength)
            {
                int read = await Transport.ReadAsync(_rxChunk, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                    return null;
                for (int i = 0; i < read; i++)
                    _ring.Add(_rxChunk[i]);
            }

            // Resynchronize to 0x55 header byte
            int hdrIdx = _ring.IndexOf(WitMotionProtocolCodec.HeaderByte);
            if (hdrIdx < 0)
            {
                RecordFramingError("WIT_NO_HEADER_IN_BUFFER");
                _ring.Clear();
                continue;
            }
            if (hdrIdx > 0)
            {
                RecordFramingError($"WIT_RESYNC_DROPPED_{hdrIdx}_BYTES");
                _ring.RemoveRange(0, hdrIdx);
                if (_ring.Count < WitMotionProtocolCodec.FrameLength)
                    continue;
            }

            byte[] candidate = _ring.GetRange(0, WitMotionProtocolCodec.FrameLength).ToArray();
            if (!WitMotionProtocolCodec.TryDecodeFrame(candidate, out var pkt, out var err) || pkt is null)
            {
                if (err.Contains("CHECKSUM", StringComparison.Ordinal))
                    RecordChecksumError(err);
                else
                    RecordFramingError(err);
                // Advance 1 byte to resync in case 0x55 was payload noise
                _ring.RemoveAt(0);
                continue;
            }

            _ring.RemoveRange(0, WitMotionProtocolCodec.FrameLength);
            DateTime receiveUtc = TimeSource.UtcNow;

            switch (pkt.Kind)
            {
                case WitMotionPacketKind.Acceleration:
                    _latestAccel = new Vec3(pkt.X, pkt.Y, pkt.Z);
                    if (pkt.TemperatureC.HasValue) _latestTempC = pkt.TemperatureC;
                    break;
                case WitMotionPacketKind.AngularVelocity:
                    _latestGyro = new Vec3(pkt.X, pkt.Y, pkt.Z);
                    if (pkt.TemperatureC.HasValue) _latestTempC = pkt.TemperatureC;
                    break;
                case WitMotionPacketKind.Angle:
                    _latestEuler = (pkt.X, pkt.Y, pkt.Z);
                    break;
                case WitMotionPacketKind.Magnetometer:
                    _latestMag = new Vec3(pkt.X * _options.MagScaleUtPerLsb, pkt.Y * _options.MagScaleUtPerLsb, pkt.Z * _options.MagScaleUtPerLsb);
                    if (pkt.TemperatureC.HasValue) _latestTempC = pkt.TemperatureC;
                    break;
            }

            // Emit a complete IMU sample as soon as Accel + Gyro are available and an Angle/Gyro update completes the group
            if (_latestAccel.HasValue && _latestGyro.HasValue &&
                (pkt.Kind == WitMotionPacketKind.Angle || pkt.Kind == WitMotionPacketKind.AngularVelocity))
            {
                return BuildImuSample(receiveUtc);
            }
        }

        return null;
    }

    private SensorSample BuildImuSample(DateTime receiveUtc)
    {
        var rawAccel = ImuAxisConverter.ToHydronomFlu(_latestAccel!.Value, _options.AxisConvention);
        var rawGyro = ImuAxisConverter.ToHydronomFlu(_latestGyro!.Value, _options.AxisConvention);
        Vec3? rawMag = _latestMag.HasValue
            ? ImuAxisConverter.ToHydronomFlu(_latestMag.Value, _options.AxisConvention)
            : null;

        var cal = _activeCalibration;
        Vec3 accel = cal is not null
            ? new Vec3(
                (rawAccel.X - cal.AccelBiasMps2.X) * cal.AccelScale.X,
                (rawAccel.Y - cal.AccelBiasMps2.Y) * cal.AccelScale.Y,
                (rawAccel.Z - cal.AccelBiasMps2.Z) * cal.AccelScale.Z)
            : rawAccel;

        Vec3 gyro = cal is not null
            ? new Vec3(
                rawGyro.X - cal.GyroBiasRadPerSec.X,
                rawGyro.Y - cal.GyroBiasRadPerSec.Y,
                rawGyro.Z - cal.GyroBiasRadPerSec.Z)
            : rawGyro;

        Vec3? mag = rawMag.HasValue && cal is not null
            ? new Vec3(
                (rawMag.Value.X - cal.MagHardIronOffset.X) * cal.MagSoftIronScale.X,
                (rawMag.Value.Y - cal.MagHardIronOffset.Y) * cal.MagSoftIronScale.Y,
                (rawMag.Value.Z - cal.MagHardIronOffset.Z) * cal.MagSoftIronScale.Z)
            : rawMag;

        (double Roll, double Pitch, double Yaw)? euler = _latestEuler.HasValue
            ? ImuAxisConverter.EulerToHydronomFlu(_latestEuler.Value.Roll, _latestEuler.Value.Pitch, _latestEuler.Value.Yaw, _options.AxisConvention)
            : null;

        var data = new ImuSampleData(
            Ax: accel.X, Ay: accel.Y, Az: accel.Z,
            GxRadSec: gyro.X, GyRadSec: gyro.Y, GzRadSec: gyro.Z,
            Mx: mag?.X, My: mag?.Y, Mz: mag?.Z,
            RollDeg: euler?.Roll, PitchDeg: euler?.Pitch, YawDeg: euler?.Yaw,
            TemperatureC: _latestTempC).Sanitized();

        DateTime publishUtc = TimeSource.UtcNow;
        if (publishUtc < receiveUtc) publishUtc = receiveUtc;
        RecordGoodFrame(receiveUtc, receiveUtc);
        var diag = GetDiagnosticsSnapshot();

        var timing = SensorTiming.FromCapture(
            captureUtc: receiveUtc,
            receiveUtc: receiveUtc,
            publishUtc: publishUtc,
            targetRateHz: TargetRateHz,
            effectiveRateHz: diag.EffectiveRateHz);

        double conf = cal is not null ? Math.Max(0.85, cal.Confidence01) : 0.78;
        var quality = SensorQuality.Good(Source.BackendKind, Source.BackendName, simulated: Source.Simulated, confidence: conf)
            .WithTiming(timing.CaptureAgeMs, diag.LastLatencyMs, TargetRateHz, diag.EffectiveRateHz);

        return SensorSample.Create(
            sensor: Identity,
            source: Source,
            sequence: NextSequence(),
            dataKind: SensorDataKind.Imu,
            data: data,
            quality: quality,
            timing: timing,
            calibrationId: ActiveCalibrationId)
            .WithTags(
                "protocol:witmotion_wt901",
                $"axis:{_options.AxisConvention}",
                $"device:{DeviceIdentity.DeviceId}",
                $"level:{Transport.VerificationLevel}");
    }
}

/// <summary>
/// P10 Section 3: Secondary Bosch/CEVA BNO085 UART-RVC IMU driver matching Hydronom's RP2350/Pico firmware.
/// </summary>
public sealed class Bno085RvcImuSensorBackend : HardwareSensorAdapterBase
{
    public const string DriverNameValue = "Hydronom.Bno085UartRvc";
    public const string DriverVersionValue = "1.0.0";

    private readonly HardwareImuDriverOptions _options;
    private readonly byte[] _rxChunk = new byte[512];
    private readonly List<byte> _ring = new(1024);

    public Bno085RvcImuSensorBackend(
        HardwareDeviceIdentity deviceIdentity,
        IByteStreamTransport transport,
        HardwareImuDriverOptions? options = null,
        ITimeSource? timeSource = null)
        : base(
            identity: SensorIdentity.Create(
                (options ?? new HardwareImuDriverOptions { SourceId = "imu_bno085_rvc" }).SensorId,
                (options ?? new HardwareImuDriverOptions { SourceId = "imu_bno085_rvc" }).SourceId,
                SensorDataKind.Imu,
                (options ?? new HardwareImuDriverOptions()).FrameId,
                "Bosch/CEVA BNO085 UART-RVC IMU"),
            deviceIdentity: deviceIdentity,
            transport: transport,
            capabilities: new SensorCapabilitySet(new[]
            {
                SensorCapability.Create("linear_acceleration", 0.90, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions { TargetRateHz = 100.0 }).TargetRateHz),
                SensorCapability.Create("attitude", 0.95, DriverNameValue, (options ?? new HardwareImuDriverOptions()).FrameId, (options ?? new HardwareImuDriverOptions { TargetRateHz = 100.0 }).TargetRateHz)
            }),
            targetRateHz: (options ?? new HardwareImuDriverOptions { TargetRateHz = 100.0 }).TargetRateHz,
            timeSource: timeSource)
    {
        _options = options ?? new HardwareImuDriverOptions { SourceId = "imu_bno085_rvc", TargetRateHz = 100.0 };
    }

    public override async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen)
            return null;

        for (int iter = 0; iter < Math.Max(1, _options.MaxReadIterationsPerSample); iter++)
        {
            while (_ring.Count < Bno085RvcProtocolCodec.FrameLength)
            {
                int read = await Transport.ReadAsync(_rxChunk, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                    return null;
                for (int i = 0; i < read; i++)
                    _ring.Add(_rxChunk[i]);
            }

            int hdrIdx = -1;
            for (int i = 0; i < _ring.Count - 1; i++)
            {
                if (_ring[i] == Bno085RvcProtocolCodec.Header0 && _ring[i + 1] == Bno085RvcProtocolCodec.Header1)
                {
                    hdrIdx = i;
                    break;
                }
            }

            if (hdrIdx < 0)
            {
                RecordFramingError("BNO085_NO_HEADER");
                byte last = _ring[^1];
                _ring.Clear();
                if (last == Bno085RvcProtocolCodec.Header0) _ring.Add(last);
                continue;
            }
            if (hdrIdx > 0)
            {
                RecordFramingError($"BNO085_RESYNC_DROPPED_{hdrIdx}");
                _ring.RemoveRange(0, hdrIdx);
                if (_ring.Count < Bno085RvcProtocolCodec.FrameLength)
                    continue;
            }

            byte[] frame = _ring.GetRange(0, Bno085RvcProtocolCodec.FrameLength).ToArray();
            if (!Bno085RvcProtocolCodec.TryDecodeFrame(frame, out var decoded, out var err) || decoded is null)
            {
                RecordChecksumError(err);
                _ring.RemoveAt(0);
                continue;
            }

            _ring.RemoveRange(0, Bno085RvcProtocolCodec.FrameLength);
            DateTime receiveUtc = TimeSource.UtcNow;
            var accel = ImuAxisConverter.ToHydronomFlu(new Vec3(decoded.AxMps2, decoded.AyMps2, decoded.AzMps2), _options.AxisConvention);
            var euler = ImuAxisConverter.EulerToHydronomFlu(decoded.RollDeg, decoded.PitchDeg, decoded.YawDeg, _options.AxisConvention);

            var data = new ImuSampleData(
                Ax: accel.X, Ay: accel.Y, Az: accel.Z,
                GxRadSec: 0.0, GyRadSec: 0.0, GzRadSec: 0.0,
                Mx: null, My: null, Mz: null,
                RollDeg: euler.RollDeg, PitchDeg: euler.PitchDeg, YawDeg: euler.YawDeg,
                TemperatureC: null).Sanitized();

            DateTime publishUtc = TimeSource.UtcNow;
            if (publishUtc < receiveUtc) publishUtc = receiveUtc;
            RecordGoodFrame(receiveUtc, receiveUtc);
            var diag = GetDiagnosticsSnapshot();

            var timing = SensorTiming.FromCapture(receiveUtc, receiveUtc, publishUtc, TargetRateHz, diag.EffectiveRateHz);
            var quality = SensorQuality.Good(Source.BackendKind, Source.BackendName, simulated: Source.Simulated, confidence: 0.90)
                .WithTiming(timing.CaptureAgeMs, diag.LastLatencyMs, TargetRateHz, diag.EffectiveRateHz);

            return SensorSample.Create(
                sensor: Identity,
                source: Source,
                sequence: NextSequence(),
                dataKind: SensorDataKind.Imu,
                data: data,
                quality: quality,
                timing: timing,
                calibrationId: ActiveCalibrationId)
                .WithTags(
                    "protocol:bno085_uart_rvc",
                    $"rvc_idx:{decoded.Index}",
                    $"device:{DeviceIdentity.DeviceId}",
                    $"level:{Transport.VerificationLevel}");
        }

        return null;
    }
}
