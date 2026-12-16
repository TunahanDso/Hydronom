using System;
using System.Buffers.Binary;

namespace Hydronom.Core.Communication.HydRust;

/// <summary>HR/1 transport-independent envelope. No legacy Pico/COBS auto-detection.</summary>
public enum HydRustMessageKind : byte { Heartbeat = 1, Status = 2, SensorSample = 3 }

public static class HydRustWire
{
    public const int HeaderLength = 10;
    public const int MaxPayload = 256;
    public const int MaxFrame = HeaderLength + MaxPayload + 2;

    public static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (byte value in bytes)
        {
            crc ^= (ushort)(value << 8);
            for (int i = 0; i < 8; i++)
                crc = unchecked((ushort)((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)));
        }
        return crc;
    }

    private static bool Valid(HydRustMessageKind kind, int length) =>
        (kind is HydRustMessageKind.Heartbeat or HydRustMessageKind.Status or HydRustMessageKind.SensorSample)
        && length <= MaxPayload && (kind != HydRustMessageKind.Heartbeat || length == 0);

    public static int Encode(HydRustMessageKind kind, uint sequence, ReadOnlySpan<byte> payload, Span<byte> output)
    {
        if (!Valid(kind, payload.Length)) throw new ArgumentException("Invalid HR/1 message");
        int end = HeaderLength + payload.Length;
        if (output.Length < end + 2) throw new ArgumentException("Output buffer too small");
        // Copy first so the caller may reuse overlapping input/output storage.
        payload.CopyTo(output[HeaderLength..end]);
        output[0] = (byte)'H'; output[1] = (byte)'R'; output[2] = 1; output[3] = (byte)kind;
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..8], sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(output[8..10], (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(output[end..], Crc16(output[..end]));
        return end + 2;
    }

    public static bool TryDecode(ReadOnlySpan<byte> input, out HydRustMessageKind kind, out uint sequence, out byte[] payload)
    {
        kind = default; sequence = 0; payload = Array.Empty<byte>();
        if (input.Length < HeaderLength + 2 || input[0] != 'H' || input[1] != 'R' || input[2] != 1)
            return false;
        var candidate = (HydRustMessageKind)input[3];
        int length = BinaryPrimitives.ReadUInt16LittleEndian(input[8..10]);
        if (!Valid(candidate, length) || input.Length != HeaderLength + length + 2) return false;
        int end = HeaderLength + length;
        if (BinaryPrimitives.ReadUInt16LittleEndian(input[end..]) != Crc16(input[..end])) return false;
        kind = candidate;
        sequence = BinaryPrimitives.ReadUInt32LittleEndian(input[4..8]);
        payload = input[HeaderLength..end].ToArray();
        return true;
    }
}
