using System;
using System.Buffers.Binary;

namespace Hydronom.Core.Sensors.Hardware.Imu;

public sealed record Bno085RvcFrame(
    byte Index,
    double YawDeg,
    double PitchDeg,
    double RollDeg,
    double AxMps2,
    double AyMps2,
    double AzMps2,
    byte MotionIntent,
    byte MotionRequest);

/// <summary>
/// P10 Section 3: Documented Bosch/CEVA BNO085 UART-RVC protocol codec (Hillcrest Labs SH-2 / RVC datasheet).
/// Matches Hydronom's existing RP2350/Pico BNO085 RVC node protocol.
///
/// Datasheet 19-byte binary frame:
///   [0..1]   = 0xAA, 0xAA header
///   [2]      = Sequence index (0..255)
///   [3..4]   = int16 LE Yaw   (0.01 deg)
///   [5..6]   = int16 LE Pitch (0.01 deg)
///   [7..8]   = int16 LE Roll  (0.01 deg)
///   [9..10]  = int16 LE Ax    (1 mg = 0.00980665 m/s^2)
///   [11..12] = int16 LE Ay    (1 mg)
///   [13..14] = int16 LE Az    (1 mg)
///   [15]     = Motion intent
///   [16]     = Motion request
///   [17]     = Reserved
///   [18]     = 8-bit sum of bytes[2..17] mod 256
/// </summary>
public static class Bno085RvcProtocolCodec
{
    public const byte Header0 = 0xAA;
    public const byte Header1 = 0xAA;
    public const int FrameLength = 19;
    public const double MilliGToMps2 = 0.00980665;

    public static byte ComputeChecksum(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 18)
            throw new ArgumentException("At least 18 bytes required for BNO085 RVC checksum.", nameof(frame));
        int sum = 0;
        for (int i = 2; i <= 17; i++)
            sum += frame[i];
        return (byte)(sum & 0xFF);
    }

    public static bool TryDecodeFrame(ReadOnlySpan<byte> frame, out Bno085RvcFrame? decoded, out string errorCode)
    {
        decoded = null;
        if (frame.Length != FrameLength)
        {
            errorCode = "BNO085_INVALID_LENGTH";
            return false;
        }
        if (frame[0] != Header0 || frame[1] != Header1)
        {
            errorCode = "BNO085_INVALID_HEADER";
            return false;
        }
        if (frame[18] != ComputeChecksum(frame))
        {
            errorCode = "BNO085_CHECKSUM_MISMATCH";
            return false;
        }

        byte idx = frame[2];
        double yaw = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(3, 2)) * 0.01;
        double pitch = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(5, 2)) * 0.01;
        double roll = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(7, 2)) * 0.01;
        double ax = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(9, 2)) * MilliGToMps2;
        double ay = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(11, 2)) * MilliGToMps2;
        double az = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(13, 2)) * MilliGToMps2;

        decoded = new Bno085RvcFrame(idx, yaw, pitch, roll, ax, ay, az, frame[15], frame[16]);
        errorCode = string.Empty;
        return true;
    }

    public static byte[] EncodeFrame(
        byte index,
        double yawDeg,
        double pitchDeg,
        double rollDeg,
        double axMps2,
        double ayMps2,
        double azMps2,
        byte motionIntent = 0,
        byte motionRequest = 0)
    {
        byte[] buf = new byte[FrameLength];
        buf[0] = Header0;
        buf[1] = Header1;
        buf[2] = index;
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(3, 2), ClampInt16(yawDeg * 100.0));
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(5, 2), ClampInt16(pitchDeg * 100.0));
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(7, 2), ClampInt16(rollDeg * 100.0));
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(9, 2), ClampInt16(axMps2 / MilliGToMps2));
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(11, 2), ClampInt16(ayMps2 / MilliGToMps2));
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(13, 2), ClampInt16(azMps2 / MilliGToMps2));
        buf[15] = motionIntent;
        buf[16] = motionRequest;
        buf[17] = 0;
        buf[18] = ComputeChecksum(buf);
        return buf;
    }

    private static short ClampInt16(double value) =>
        (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
}
