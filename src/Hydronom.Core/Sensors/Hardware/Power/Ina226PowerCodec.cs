using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Hardware.Bus;

namespace Hydronom.Core.Sensors.Hardware.Power;

public sealed record Ina226Measurement(
    double BusVoltageV,
    double ShuntVoltageMv,
    double CurrentA,
    double PowerW,
    ushort ManufacturerId,
    ushort DieId,
    bool IdentityVerified);

/// <summary>
/// P10.2 Section 5 (Priority 4): Official Texas Instruments INA226 I2C Current/Voltage/Power Monitor
/// datasheet protocol codec &amp; HAL-backed reader.
///
/// Datasheet register map (big-endian 16-bit registers):
///   0x00 Configuration
///   0x01 Shunt Voltage (int16, 2.5 uV/LSB)
///   0x02 Bus Voltage   (uint16, 1.25 mV/LSB)
///   0x03 Power         (uint16, 25 * Current_LSB W/LSB)
///   0x04 Current       (int16, Current_LSB A/LSB)
///   0x05 Calibration   (uint16, CAL = 0.00512 / (Current_LSB * R_shunt))
///   0xFE Manufacturer ID = 0x5449 ("TI")
///   0xFF Die ID          = 0x2260
/// </summary>
public static class Ina226ProtocolCodec
{
    public const byte DefaultI2cAddress = 0x40;
    public const byte RegConfig = 0x00;
    public const byte RegShuntVoltage = 0x01;
    public const byte RegBusVoltage = 0x02;
    public const byte RegPower = 0x03;
    public const byte RegCurrent = 0x04;
    public const byte RegCalibration = 0x05;
    public const byte RegManufacturerId = 0xFE;
    public const byte RegDieId = 0xFF;

    public const ushort ExpectedManufacturerId = 0x5449; // "TI"
    public const ushort ExpectedDieId = 0x2260;

    public const double ShuntVoltageLsbVolts = 2.5e-6;  // 2.5 uV
    public const double BusVoltageLsbVolts = 1.25e-3;   // 1.25 mV

    public static ushort ComputeCalibrationRegister(double shuntResistanceOhms, double currentLsbAmps)
    {
        if (!double.IsFinite(shuntResistanceOhms) || shuntResistanceOhms <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(shuntResistanceOhms));
        if (!double.IsFinite(currentLsbAmps) || currentLsbAmps <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(currentLsbAmps));

        double raw = 0.00512 / (currentLsbAmps * shuntResistanceOhms);
        if (raw < 1.0 || raw > 32767.0)
            throw new ArgumentOutOfRangeException(nameof(currentLsbAmps), $"Calibration value {raw:F1} out of INA226 15-bit range (1..32767).");
        return (ushort)Math.Round(raw);
    }

    public static double DecodeBusVoltageV(ushort rawBus) => rawBus * BusVoltageLsbVolts;
    public static double DecodeShuntVoltageMv(short rawShunt) => rawShunt * ShuntVoltageLsbVolts * 1000.0;
    public static double DecodeCurrentA(short rawCurrent, double currentLsbAmps) => rawCurrent * currentLsbAmps;
    public static double DecodePowerW(ushort rawPower, double currentLsbAmps) => rawPower * (25.0 * currentLsbAmps);
}

public sealed class Ina226PowerMonitor
{
    private readonly II2cRegisterBus _bus;
    private readonly byte _address;
    private readonly double _shuntOhms;
    private readonly double _currentLsbAmps;

    public Ina226PowerMonitor(
        II2cRegisterBus bus,
        byte i2cAddress = Ina226ProtocolCodec.DefaultI2cAddress,
        double shuntResistanceOhms = 0.01,
        double currentLsbAmps = 0.001)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _address = i2cAddress;
        _shuntOhms = shuntResistanceOhms;
        _currentLsbAmps = currentLsbAmps;
        // Validate calibration fits INA226 register bounds at construction
        _ = Ina226ProtocolCodec.ComputeCalibrationRegister(_shuntOhms, _currentLsbAmps);
    }

    public async ValueTask<Ina226Measurement> ReadMeasurementAsync(CancellationToken ct = default)
    {
        ushort manuf = await ReadUInt16BeAsync(Ina226ProtocolCodec.RegManufacturerId, ct).ConfigureAwait(false);
        ushort die = await ReadUInt16BeAsync(Ina226ProtocolCodec.RegDieId, ct).ConfigureAwait(false);
        bool idOk = manuf == Ina226ProtocolCodec.ExpectedManufacturerId && die == Ina226ProtocolCodec.ExpectedDieId;
        if (!idOk)
            throw new InvalidOperationException($"INA226_IDENTITY_MISMATCH: expected TI(0x5449)/0x2260, got 0x{manuf:X4}/0x{die:X4}.");

        short rawShunt = unchecked((short)await ReadUInt16BeAsync(Ina226ProtocolCodec.RegShuntVoltage, ct).ConfigureAwait(false));
        ushort rawBus = await ReadUInt16BeAsync(Ina226ProtocolCodec.RegBusVoltage, ct).ConfigureAwait(false);
        ushort rawPower = await ReadUInt16BeAsync(Ina226ProtocolCodec.RegPower, ct).ConfigureAwait(false);
        short rawCurrent = unchecked((short)await ReadUInt16BeAsync(Ina226ProtocolCodec.RegCurrent, ct).ConfigureAwait(false));

        return new Ina226Measurement(
            BusVoltageV: Ina226ProtocolCodec.DecodeBusVoltageV(rawBus),
            ShuntVoltageMv: Ina226ProtocolCodec.DecodeShuntVoltageMv(rawShunt),
            CurrentA: Ina226ProtocolCodec.DecodeCurrentA(rawCurrent, _currentLsbAmps),
            PowerW: Ina226ProtocolCodec.DecodePowerW(rawPower, _currentLsbAmps),
            ManufacturerId: manuf,
            DieId: die,
            IdentityVerified: true);
    }

    private async ValueTask<ushort> ReadUInt16BeAsync(byte reg, CancellationToken ct)
    {
        byte[] tx = new[] { reg };
        byte[] rx = new byte[2];
        await _bus.WriteReadAsync(_address, tx, rx, ct).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt16BigEndian(rx);
    }
}
