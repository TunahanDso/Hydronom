using System;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Diagnostics;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Hardware.Bus;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware.Depth;

public enum Ms5837Model
{
    Ms5837_30BA = 0,
    Ms5837_02BA = 1
}

public sealed record Ms5837CalibrationProm(
    ushort C0CrcVersion,
    ushort C1Sens,
    ushort C2Off,
    ushort C3Tcs,
    ushort C4Tco,
    ushort C5Tref,
    ushort C6Tempsens)
{
    public ushort[] ToWordArray() => new[] { C0CrcVersion, C1Sens, C2Off, C3Tcs, C4Tco, C5Tref, C6Tempsens };
}

public sealed record Ms5837Reading(
    double PressureMbar,
    double PressurePa,
    double TemperatureC,
    double DepthMeters,
    bool PromCrcValid);

/// <summary>
/// P10.2 Section 5 (Priority 3): Official TE Connectivity MS5837-30BA / MS5837-02BA datasheet
/// PROM CRC-4 verification and 2nd-order temperature-compensated pressure/depth algorithm.
/// </summary>
public static class Ms5837ProtocolCodec
{
    public const byte DefaultI2cAddress = 0x76;
    public const byte CmdReset = 0x1E;
    public const byte CmdAdcRead = 0x00;
    public const byte CmdPromReadBase = 0xA0; // 0xA0..0xAC (7 x 16-bit words)
    public const byte CmdConvertD1Osr4096 = 0x48;
    public const byte CmdConvertD2Osr4096 = 0x58;

    public const double FreshwaterDensityKgM3 = 997.0;
    public const double SeawaterDensityKgM3 = 1025.0;
    public const double StandardGravityMps2 = 9.80665;
    public const double StandardSurfacePressurePa = 101_325.0;

    /// <summary>
    /// Exact TE Connectivity AN520 / MS5837 datasheet 4-bit CRC over the 7 PROM words.
    /// </summary>
    public static byte ComputePromCrc4(ReadOnlySpan<ushort> prom7)
    {
        if (prom7.Length < 7)
            throw new ArgumentException("MS5837 PROM requires 7 16-bit words.", nameof(prom7));

        ushort[] nProm = new ushort[8];
        for (int i = 0; i < 7; i++)
            nProm[i] = prom7[i];
        nProm[0] = (ushort)(nProm[0] & 0x0FFF);
        nProm[7] = 0;

        uint nRem = 0;
        for (int cnt = 0; cnt < 16; cnt++)
        {
            if ((cnt & 1) == 1)
                nRem ^= (ushort)(nProm[cnt >> 1] & 0x00FF);
            else
                nRem ^= (ushort)(nProm[cnt >> 1] >> 8);

            for (int nBit = 8; nBit > 0; nBit--)
            {
                if ((nRem & 0x8000) != 0)
                    nRem = (nRem << 1) ^ 0x3000;
                else
                    nRem <<= 1;
            }
        }

        return (byte)((nRem >> 12) & 0x000F);
    }

    public static bool VerifyPromCrc4(Ms5837CalibrationProm prom)
    {
        byte stored = (byte)((prom.C0CrcVersion >> 12) & 0x0F);
        byte computed = ComputePromCrc4(prom.ToWordArray());
        return stored == computed;
    }

    public static Ms5837Reading Compensate(
        Ms5837CalibrationProm prom,
        uint rawD1Pressure,
        uint rawD2Temperature,
        Ms5837Model model = Ms5837Model.Ms5837_30BA,
        double surfacePressurePa = StandardSurfacePressurePa,
        double waterDensityKgM3 = SeawaterDensityKgM3)
    {
        bool crcOk = VerifyPromCrc4(prom);

        long dT = rawD2Temperature - ((long)prom.C5Tref * 256L);
        long temp = 2000L + (dT * prom.C6Tempsens) / 8388608L;

        long off, sens;
        if (model == Ms5837Model.Ms5837_30BA)
        {
            off = ((long)prom.C2Off * 65536L) + ((long)prom.C4Tco * dT) / 128L;
            sens = ((long)prom.C1Sens * 32768L) + ((long)prom.C3Tcs * dT) / 256L;
        }
        else
        {
            off = ((long)prom.C2Off * 131072L) + ((long)prom.C4Tco * dT) / 64L;
            sens = ((long)prom.C1Sens * 65536L) + ((long)prom.C3Tcs * dT) / 128L;
        }

        // 2nd-order temperature compensation per TE Connectivity MS5837 datasheet
        long ti, offi, sensi;
        if (model == Ms5837Model.Ms5837_30BA)
        {
            if (temp < 2000)
            {
                long t20 = temp - 2000;
                ti = (3L * dT * dT) / 8589934592L;
                offi = (3L * t20 * t20) / 2L;
                sensi = (5L * t20 * t20) / 8L;
                if (temp < -1500)
                {
                    long t15 = temp + 1500;
                    offi += 7L * t15 * t15;
                    sensi += 4L * t15 * t15;
                }
            }
            else
            {
                long t20 = temp - 2000;
                ti = (2L * dT * dT) / 137438953472L;
                offi = (t20 * t20) / 16L;
                sensi = 0;
            }
        }
        else
        {
            if (temp < 2000)
            {
                long t20 = temp - 2000;
                ti = (11L * dT * dT) / 34359738368L;
                offi = (31L * t20 * t20) / 8L;
                sensi = (63L * t20 * t20) / 32L;
            }
            else
            {
                ti = 0;
                offi = 0;
                sensi = 0;
            }
        }

        long off2 = off - offi;
        long sens2 = sens - sensi;
        long temp2 = temp - ti;

        double pressureMbar = model == Ms5837Model.Ms5837_30BA
            ? (((rawD1Pressure * sens2) / 2097152L - off2) / 8192L) / 10.0
            : (((rawD1Pressure * sens2) / 2097152L - off2) / 32768L) / 100.0;

        double pressurePa = pressureMbar * 100.0;
        double tempC = temp2 / 100.0;
        double depthM = (pressurePa - surfacePressurePa) / (waterDensityKgM3 * StandardGravityMps2);

        return new Ms5837Reading(pressureMbar, pressurePa, tempC, depthM, crcOk);
    }
}

/// <summary>
/// P10.2 Section 5: Production MS5837 depth/pressure sensor backend over <see cref="II2cRegisterBus"/>.
/// Emits standard <see cref="SensorSample"/> carrying <see cref="DepthSampleData"/> for CSharpSensorRuntime &amp; fusion.
/// </summary>
public sealed class Ms5837DepthSensorBackend : ISensorBackend
{
    public const string DriverNameValue = "Hydronom.Ms5837Depth";
    public const string DriverVersionValue = "1.0.0";

    private readonly II2cRegisterBus _bus;
    private readonly byte _address;
    private readonly Ms5837Model _model;
    private readonly double _waterDensityKgM3;
    private readonly ITimeSource _timeSource;
    private double _surfacePressurePa;
    private Ms5837CalibrationProm? _prom;
    private long _sequence;
    private long _samplesRead;
    private int _errorCount;
    private DateTime _lastSuccessUtc;
    private string _lastError = string.Empty;

    public Ms5837DepthSensorBackend(
        II2cRegisterBus bus,
        string sensorId = "depth_ms5837",
        string frameId = "depth_link",
        byte i2cAddress = Ms5837ProtocolCodec.DefaultI2cAddress,
        Ms5837Model model = Ms5837Model.Ms5837_30BA,
        double surfacePressurePa = Ms5837ProtocolCodec.StandardSurfacePressurePa,
        double waterDensityKgM3 = Ms5837ProtocolCodec.SeawaterDensityKgM3,
        ITimeSource? timeSource = null)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _address = i2cAddress;
        _model = model;
        _surfacePressurePa = surfacePressurePa;
        _waterDensityKgM3 = waterDensityKgM3;
        _timeSource = timeSource ?? SystemTimeSource.Shared;

        Identity = SensorIdentity.Create(sensorId, "ms5837_i2c", SensorDataKind.Depth, frameId, "TE MS5837 Depth/Pressure Sensor");
        Source = new SensorSourceInfo(
            BackendKind: bus.EvidenceSource == HardwareEvidenceSource.PhysicalSensor ? SensorBackendKind.I2c : SensorBackendKind.Replay,
            RuntimeMode: SensorRuntimeMode.CSharpPrimary,
            BackendName: DriverNameValue,
            Transport: "I2C",
            Endpoint: $"{bus.BusEndpoint}@0x{i2cAddress:X2}",
            Simulated: false,
            Replay: bus.EvidenceSource != HardwareEvidenceSource.PhysicalSensor,
            External: false,
            TraceSource: DriverNameValue);
        Capabilities = new SensorCapabilitySet(new[]
        {
            SensorCapability.Create("depth", 0.96, DriverNameValue, frameId, 20.0),
            SensorCapability.Create("hydrostatic_pressure", 0.96, DriverNameValue, frameId, 20.0),
            SensorCapability.Create("water_temperature", 0.95, DriverNameValue, frameId, 20.0)
        });
    }

    public SensorIdentity Identity { get; }
    public SensorSourceInfo Source { get; }
    public SensorCapabilitySet Capabilities { get; }
    public bool IsOpen => _bus.IsOpen && _prom is not null;
    public Ms5837Reading? LatestReading { get; private set; }

    public void UpdateSurfacePressureZeroPa(double surfacePressurePa)
    {
        if (!double.IsFinite(surfacePressurePa) || surfacePressurePa < 80_000.0 || surfacePressurePa > 115_000.0)
            throw new ArgumentOutOfRangeException(nameof(surfacePressurePa));
        _surfacePressurePa = surfacePressurePa;
    }

    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        await _bus.OpenAsync(cancellationToken).ConfigureAwait(false);
        await _bus.WriteBytesAsync(_address, new[] { Ms5837ProtocolCodec.CmdReset }, cancellationToken).ConfigureAwait(false);

        ushort[] words = new ushort[7];
        byte[] buf = new byte[2];
        for (int i = 0; i < 7; i++)
        {
            byte cmd = (byte)(Ms5837ProtocolCodec.CmdPromReadBase + i * 2);
            await _bus.WriteReadAsync(_address, new[] { cmd }, buf, cancellationToken).ConfigureAwait(false);
            words[i] = (ushort)((buf[0] << 8) | buf[1]);
        }

        var prom = new Ms5837CalibrationProm(words[0], words[1], words[2], words[3], words[4], words[5], words[6]);
        if (!Ms5837ProtocolCodec.VerifyPromCrc4(prom))
        {
            _errorCount++;
            _lastError = "MS5837_PROM_CRC4_MISMATCH";
            throw new InvalidDataException("MS5837_PROM_CRC4_MISMATCH: PROM calibration CRC-4 verification failed.");
        }

        _prom = prom;
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        _prom = null;
        return _bus.CloseAsync(cancellationToken);
    }

    public async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen || _prom is null)
            return null;

        try
        {
            byte[] adc = new byte[3];
            await _bus.WriteBytesAsync(_address, new[] { Ms5837ProtocolCodec.CmdConvertD1Osr4096 }, cancellationToken).ConfigureAwait(false);
            await _bus.WriteReadAsync(_address, new[] { Ms5837ProtocolCodec.CmdAdcRead }, adc, cancellationToken).ConfigureAwait(false);
            uint d1 = ((uint)adc[0] << 16) | ((uint)adc[1] << 8) | adc[2];

            await _bus.WriteBytesAsync(_address, new[] { Ms5837ProtocolCodec.CmdConvertD2Osr4096 }, cancellationToken).ConfigureAwait(false);
            await _bus.WriteReadAsync(_address, new[] { Ms5837ProtocolCodec.CmdAdcRead }, adc, cancellationToken).ConfigureAwait(false);
            uint d2 = ((uint)adc[0] << 16) | ((uint)adc[1] << 8) | adc[2];

            var reading = Ms5837ProtocolCodec.Compensate(_prom, d1, d2, _model, _surfacePressurePa, _waterDensityKgM3);
            LatestReading = reading;

            var nowUtc = _timeSource.UtcNow;
            var data = new DepthSampleData(
                DepthMeters: reading.DepthMeters,
                PressureKPa: reading.PressurePa / 1000.0,
                AltitudeMeters: null,
                TemperatureC: reading.TemperatureC,
                Valid: reading.PromCrcValid && double.IsFinite(reading.DepthMeters));

            var timing = new SensorTiming(nowUtc, nowUtc, nowUtc, 0.0, 0.0, 20.0, 20.0);
            var quality = data.Valid
                ? SensorQuality.Good(Source.BackendKind, DriverNameValue, simulated: false, confidence: 0.96)
                : SensorQuality.Invalid("MS5837_INVALID_READING");

            _samplesRead++;
            _lastSuccessUtc = nowUtc;
            _lastError = string.Empty;

            return SensorSample.Create(
                sensor: Identity,
                source: Source,
                sequence: ++_sequence,
                dataKind: SensorDataKind.Depth,
                data: data,
                quality: quality,
                timing: timing,
                calibrationId: $"ms5837_p0_{_surfacePressurePa:F0}");
        }
        catch (Exception ex)
        {
            _errorCount++;
            _lastError = ex.Message;
            return null;
        }
    }

    public SensorHealthSnapshot GetHealthSnapshot()
    {
        var nowUtc = _timeSource.UtcNow;
        double ageMs = _lastSuccessUtc == default ? double.PositiveInfinity : Math.Max(0.0, (nowUtc - _lastSuccessUtc).TotalMilliseconds);
        return new SensorHealthSnapshot(
            SensorId: Identity.SensorId,
            SourceId: Identity.SourceId,
            DataKind: Identity.DataKind,
            State: IsOpen ? (string.IsNullOrEmpty(_lastError) ? SensorHealthState.Healthy : SensorHealthState.Degraded) : SensorHealthState.Offline,
            TimestampUtc: nowUtc,
            LastSampleUtc: _lastSuccessUtc,
            LastGoodSampleUtc: _lastSuccessUtc,
            LastSampleAgeMs: ageMs,
            EffectiveRateHz: _samplesRead > 0 ? 20.0 : 0.0,
            TargetRateHz: 20.0,
            ErrorCount: _errorCount,
            ConsecutiveFailureCount: string.IsNullOrEmpty(_lastError) ? 0 : 1,
            LastError: _lastError,
            BackendKind: Source.BackendKind,
            BackendName: Source.BackendName,
            Simulated: Source.Simulated,
            Replay: Source.Replay,
            Summary: $"{DriverNameValue} samples={_samplesRead} err={_errorCount}").Sanitized();
    }

    public ValueTask<SensorHealthSnapshot> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(GetHealthSnapshot());

    public ValueTask<SensorSelfTestResult> RunSelfTestAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(IsOpen
            ? SensorSelfTestResult.Pass("MS5837 PROM CRC-4 verified and bus open.")
            : SensorSelfTestResult.Fail("MS5837_CLOSED", "MS5837 backend is not open."));

    public ValueTask DisposeAsync() => CloseAsync();
}

public sealed record Bmp280CalibrationParams(
    ushort DigT1, short DigT2, short DigT3,
    ushort DigP1, short DigP2, short DigP3,
    short DigP4, short DigP5, short DigP6,
    short DigP7, short DigP8, short DigP9);

public sealed record Bmp280Reading(
    double TemperatureC,
    double PressurePa,
    double BarometricAltitudeMeters);

/// <summary>
/// P10.2 Section 5 (Priority 3): Official Bosch Sensortec BMP280 datasheet double-precision
/// temperature &amp; barometric pressure compensation algorithm (BST-BMP280-DS001 Section 8.2).
/// </summary>
public static class Bmp280ProtocolCodec
{
    public const byte DefaultI2cAddress = 0x76;
    public const byte ExpectedChipId = 0x58;
    public const double StandardSeaLevelPressurePa = 101_325.0;

    public static Bmp280Reading Compensate(
        Bmp280CalibrationParams cal,
        int rawAdcT20Bit,
        int rawAdcP20Bit,
        double seaLevelReferencePa = StandardSeaLevelPressurePa)
    {
        // Bosch BMP280 datasheet Section 8.2 exact double-precision temperature compensation
        double var1T = (rawAdcT20Bit / 16384.0 - cal.DigT1 / 1024.0) * cal.DigT2;
        double var2T = ((rawAdcT20Bit / 131072.0 - cal.DigT1 / 8192.0) *
                        (rawAdcT20Bit / 131072.0 - cal.DigT1 / 8192.0)) * cal.DigT3;
        double tFine = var1T + var2T;
        double tempC = tFine / 5120.0;

        // Bosch BMP280 datasheet Section 8.2 exact double-precision pressure compensation
        double var1 = tFine / 2.0 - 64000.0;
        double var2 = var1 * var1 * cal.DigP6 / 32768.0;
        var2 += var1 * cal.DigP5 * 2.0;
        var2 = var2 / 4.0 + cal.DigP4 * 65536.0;
        var1 = (cal.DigP3 * var1 * var1 / 524288.0 + cal.DigP2 * var1) / 524288.0;
        var1 = (1.0 + var1 / 32768.0) * cal.DigP1;

        double pressurePa = 0.0;
        if (Math.Abs(var1) > 1e-9)
        {
            double p = 1048576.0 - rawAdcP20Bit;
            p = (p - var2 / 4096.0) * 6250.0 / var1;
            var1 = cal.DigP9 * p * p / 2147483648.0;
            var2 = p * cal.DigP8 / 32768.0;
            pressurePa = p + (var1 + var2 + cal.DigP7) / 16.0;
        }

        // Standard hypsometric barometric altitude formula
        double altitudeM = pressurePa > 0 && seaLevelReferencePa > 0
            ? 44330.0 * (1.0 - Math.Pow(pressurePa / seaLevelReferencePa, 0.19029495718363465))
            : 0.0;

        return new Bmp280Reading(tempC, pressurePa, altitudeM);
    }
}
