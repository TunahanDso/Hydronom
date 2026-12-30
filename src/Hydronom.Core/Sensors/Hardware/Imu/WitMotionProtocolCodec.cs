using System;
using System.Buffers.Binary;

namespace Hydronom.Core.Sensors.Hardware.Imu;

public enum WitMotionPacketKind : byte
{
    Unknown = 0x00,
    Time = 0x50,
    Acceleration = 0x51,
    AngularVelocity = 0x52,
    Angle = 0x53,
    Magnetometer = 0x54,
    Quaternion = 0x59
}

public sealed record WitMotionDecodedPacket(
    WitMotionPacketKind Kind,
    double X,
    double Y,
    double Z,
    double? TemperatureC = null,
    double? W = null);

/// <summary>
/// P10 Section 3: Documented WitMotion WT901 / JY901 binary serial protocol codec (WIT Standard Protocol v2.0).
///
/// Datasheet frame format (11 bytes fixed):
///   [0]     = 0x55 header byte
///   [1]     = Packet ID (0x51 Accel, 0x52 Gyro, 0x53 Angle, 0x54 Mag, 0x59 Quaternion)
///   [2..3]  = int16 LE channel 0 (X)
///   [4..5]  = int16 LE channel 1 (Y)
///   [6..7]  = int16 LE channel 2 (Z)
///   [8..9]  = int16 LE temperature (raw / 100.0 °C for 0x51/0x52/0x54) or version/q3
///   [10]    = 8-bit additive checksum: (sum(bytes[0..9]) &amp; 0xFF)
///
/// Datasheet SI scaling:
///   0x51 Accel:       raw / 32768.0 * 16.0 * 9.80665   (m/s^2)
///   0x52 Gyro:        raw / 32768.0 * 2000.0 * PI/180  (rad/s)
///   0x53 Angle:       raw / 32768.0 * 180.0            (deg)
///   0x54 Mag:         raw (LSB, scaled by optional sensitivity uT/LSB; default 1.0 raw unit)
///   Temperature:      raw / 100.0                      (deg C)
/// </summary>
public static class WitMotionProtocolCodec
{
    public const byte HeaderByte = 0x55;
    public const int FrameLength = 11;
    public const double StandardGravityMps2 = 9.80665;
    public const double AccelFullScaleG = 16.0;
    public const double GyroFullScaleDegPerSec = 2000.0;
    public const double AngleFullScaleDeg = 180.0;

    public static byte ComputeChecksum(ReadOnlySpan<byte> firstTenBytes)
    {
        if (firstTenBytes.Length < 10)
            throw new ArgumentException("At least 10 bytes required for WitMotion checksum.", nameof(firstTenBytes));
        int sum = 0;
        for (int i = 0; i < 10; i++)
            sum += firstTenBytes[i];
        return (byte)(sum & 0xFF);
    }

    public static bool TryDecodeFrame(ReadOnlySpan<byte> frame, out WitMotionDecodedPacket? packet, out string errorCode)
    {
        packet = null;
        if (frame.Length != FrameLength)
        {
            errorCode = "WIT_INVALID_LENGTH";
            return false;
        }
        if (frame[0] != HeaderByte)
        {
            errorCode = "WIT_INVALID_HEADER";
            return false;
        }
        byte expected = ComputeChecksum(frame);
        if (frame[10] != expected)
        {
            errorCode = "WIT_CHECKSUM_MISMATCH";
            return false;
        }

        short r0 = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(2, 2));
        short r1 = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(4, 2));
        short r2 = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(6, 2));
        short r3 = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(8, 2));

        var kind = (WitMotionPacketKind)frame[1];
        switch (kind)
        {
            case WitMotionPacketKind.Acceleration:
                packet = new WitMotionDecodedPacket(
                    kind,
                    X: r0 / 32768.0 * AccelFullScaleG * StandardGravityMps2,
                    Y: r1 / 32768.0 * AccelFullScaleG * StandardGravityMps2,
                    Z: r2 / 32768.0 * AccelFullScaleG * StandardGravityMps2,
                    TemperatureC: r3 / 100.0);
                errorCode = string.Empty;
                return true;

            case WitMotionPacketKind.AngularVelocity:
                const double degToRad = Math.PI / 180.0;
                packet = new WitMotionDecodedPacket(
                    kind,
                    X: r0 / 32768.0 * GyroFullScaleDegPerSec * degToRad,
                    Y: r1 / 32768.0 * GyroFullScaleDegPerSec * degToRad,
                    Z: r2 / 32768.0 * GyroFullScaleDegPerSec * degToRad,
                    TemperatureC: r3 / 100.0);
                errorCode = string.Empty;
                return true;

            case WitMotionPacketKind.Angle:
                packet = new WitMotionDecodedPacket(
                    kind,
                    X: r0 / 32768.0 * AngleFullScaleDeg,
                    Y: r1 / 32768.0 * AngleFullScaleDeg,
                    Z: r2 / 32768.0 * AngleFullScaleDeg,
                    TemperatureC: null);
                errorCode = string.Empty;
                return true;

            case WitMotionPacketKind.Magnetometer:
                packet = new WitMotionDecodedPacket(
                    kind,
                    X: r0,
                    Y: r1,
                    Z: r2,
                    TemperatureC: r3 / 100.0);
                errorCode = string.Empty;
                return true;

            case WitMotionPacketKind.Quaternion:
                packet = new WitMotionDecodedPacket(
                    kind,
                    X: r1 / 32768.0,
                    Y: r2 / 32768.0,
                    Z: r3 / 32768.0,
                    TemperatureC: null,
                    W: r0 / 32768.0);
                errorCode = string.Empty;
                return true;

            default:
                errorCode = $"WIT_UNSUPPORTED_PACKET:0x{frame[1]:X2}";
                return false;
        }
    }

    public static byte[] EncodeAcceleration(double axMps2, double ayMps2, double azMps2, double tempC) =>
        EncodeRaw(
            WitMotionPacketKind.Acceleration,
            ClampInt16(axMps2 / (AccelFullScaleG * StandardGravityMps2) * 32768.0),
            ClampInt16(ayMps2 / (AccelFullScaleG * StandardGravityMps2) * 32768.0),
            ClampInt16(azMps2 / (AccelFullScaleG * StandardGravityMps2) * 32768.0),
            ClampInt16(tempC * 100.0));

    public static byte[] EncodeAngularVelocity(double gxRadS, double gyRadS, double gzRadS, double tempC)
    {
        const double radToDeg = 180.0 / Math.PI;
        return EncodeRaw(
            WitMotionPacketKind.AngularVelocity,
            ClampInt16(gxRadS * radToDeg / GyroFullScaleDegPerSec * 32768.0),
            ClampInt16(gyRadS * radToDeg / GyroFullScaleDegPerSec * 32768.0),
            ClampInt16(gzRadS * radToDeg / GyroFullScaleDegPerSec * 32768.0),
            ClampInt16(tempC * 100.0));
    }

    public static byte[] EncodeAngle(double rollDeg, double pitchDeg, double yawDeg, short version = 0) =>
        EncodeRaw(
            WitMotionPacketKind.Angle,
            ClampInt16(rollDeg / AngleFullScaleDeg * 32768.0),
            ClampInt16(pitchDeg / AngleFullScaleDeg * 32768.0),
            ClampInt16(yawDeg / AngleFullScaleDeg * 32768.0),
            version);

    public static byte[] EncodeMagnetometer(short mx, short my, short mz, double tempC) =>
        EncodeRaw(
            WitMotionPacketKind.Magnetometer,
            mx, my, mz,
            ClampInt16(tempC * 100.0));

    private static byte[] EncodeRaw(WitMotionPacketKind kind, short r0, short r1, short r2, short r3)
    {
        byte[] buf = new byte[FrameLength];
        buf[0] = HeaderByte;
        buf[1] = (byte)kind;
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(2, 2), r0);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(4, 2), r1);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(6, 2), r2);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(8, 2), r3);
        buf[10] = ComputeChecksum(buf);
        return buf;
    }

    private static short ClampInt16(double value) =>
        (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
}
