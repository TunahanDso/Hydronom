using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware.Range;

public sealed record TfminiSReading(
    double DistanceMeters,
    ushort SignalStrength,
    double ChipTemperatureC,
    bool IsReliable);

/// <summary>
/// P10.2 Section 5 (Priority 5): Official Benewake TFmini-S 9-byte UART LiDAR rangefinder codec.
///
/// Datasheet 9-byte frame (115200 8N1):
///   [0] = 0x59 header
///   [1] = 0x59 header
///   [2] = Dist_L (cm)
///   [3] = Dist_H (cm)
///   [4] = Strength_L
///   [5] = Strength_H
///   [6] = Temp_L (raw; TempC = raw / 8.0 - 256.0)
///   [7] = Temp_H
///   [8] = Checksum = low 8 bits of sum(bytes[0..7])
///
/// Datasheet reliability guard: strength &lt; 100 or strength == 65535 or dist == 0 marks unreliable measurement.
/// </summary>
public static class TfminiSProtocolCodec
{
    public const byte HeaderByte = 0x59;
    public const int FrameLength = 9;
    public const ushort MinReliableStrength = 100;
    public const double MaxRangeMeters = 12.0;

    public static byte ComputeChecksum(ReadOnlySpan<byte> firstEightBytes)
    {
        if (firstEightBytes.Length < 8)
            throw new ArgumentException("At least 8 bytes required for TFmini-S checksum.");
        int sum = 0;
        for (int i = 0; i < 8; i++)
            sum += firstEightBytes[i];
        return (byte)(sum & 0xFF);
    }

    public static bool TryDecodeFrame(ReadOnlySpan<byte> frame, out TfminiSReading? reading, out string errorCode)
    {
        reading = null;
        if (frame.Length != FrameLength)
        {
            errorCode = "TFMINI_INVALID_LENGTH";
            return false;
        }
        if (frame[0] != HeaderByte || frame[1] != HeaderByte)
        {
            errorCode = "TFMINI_INVALID_HEADER";
            return false;
        }
        if (frame[8] != ComputeChecksum(frame))
        {
            errorCode = "TFMINI_CHECKSUM_MISMATCH";
            return false;
        }

        ushort distCm = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(2, 2));
        ushort strength = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(4, 2));
        ushort rawTemp = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(6, 2));

        double distM = distCm / 100.0;
        double tempC = rawTemp / 8.0 - 256.0;
        bool reliable = distCm > 0 && distM <= MaxRangeMeters && strength >= MinReliableStrength && strength != ushort.MaxValue;

        reading = new TfminiSReading(distM, strength, tempC, reliable);
        errorCode = string.Empty;
        return true;
    }

    public static byte[] EncodeFrame(double distanceMeters, ushort strength, double chipTempC)
    {
        byte[] buf = new byte[FrameLength];
        buf[0] = HeaderByte;
        buf[1] = HeaderByte;
        ushort distCm = (ushort)Math.Clamp(Math.Round(distanceMeters * 100.0), 0, ushort.MaxValue);
        ushort rawTemp = (ushort)Math.Clamp(Math.Round((chipTempC + 256.0) * 8.0), 0, ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), distCm);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), strength);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), rawTemp);
        buf[8] = ComputeChecksum(buf);
        return buf;
    }
}

public sealed class TfminiSRangeSensorBackend : HardwareSensorAdapterBase
{
    public const string DriverNameValue = "Hydronom.TfminiSRange";
    public const string DriverVersionValue = "1.0.0";

    private readonly byte[] _rxChunk = new byte[128];
    private readonly List<byte> _ring = new(256);

    public TfminiSReading? LatestReading { get; private set; }

    public TfminiSRangeSensorBackend(
        HardwareDeviceIdentity deviceIdentity,
        IByteStreamTransport transport,
        string sensorId = "range_tfmini0",
        string frameId = "rangefinder_link",
        double targetRateHz = 50.0,
        ITimeSource? timeSource = null)
        : base(
            identity: SensorIdentity.Create(sensorId, "tfmini_s", SensorDataKind.Custom, frameId, "Benewake TFmini-S LiDAR Rangefinder"),
            deviceIdentity: deviceIdentity,
            transport: transport,
            capabilities: new SensorCapabilitySet(new[]
            {
                SensorCapability.Create("range_1d", 0.94, DriverNameValue, frameId, targetRateHz)
            }),
            targetRateHz: targetRateHz,
            timeSource: timeSource,
            calibrationId: "tfmini_s_factory",
            calibrationStatus: "FactoryCalibrated")
    {
    }

    public override async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen) return null;

        for (int iter = 0; iter < 16; iter++)
        {
            var s = TryDrain();
            if (s is not null) return s;

            int read = await Transport.ReadAsync(_rxChunk, cancellationToken).ConfigureAwait(false);
            if (read <= 0) return TryDrain();

            for (int i = 0; i < read; i++)
                _ring.Add(_rxChunk[i]);
        }

        return TryDrain();
    }

    private SensorSample? TryDrain()
    {
        while (_ring.Count >= TfminiSProtocolCodec.FrameLength)
        {
            if (_ring[0] != TfminiSProtocolCodec.HeaderByte || _ring[1] != TfminiSProtocolCodec.HeaderByte)
            {
                _ring.RemoveAt(0);
                RecordFramingError("TFMINI_RESYNC");
                continue;
            }

            Span<byte> frame = stackalloc byte[TfminiSProtocolCodec.FrameLength];
            for (int i = 0; i < TfminiSProtocolCodec.FrameLength; i++)
                frame[i] = _ring[i];

            if (!TfminiSProtocolCodec.TryDecodeFrame(frame, out var reading, out var err) || reading is null)
            {
                _ring.RemoveAt(0);
                RecordChecksumError(err);
                continue;
            }

            _ring.RemoveRange(0, TfminiSProtocolCodec.FrameLength);
            LatestReading = reading;

            var nowUtc = TimeSource.UtcNow;
            var timing = new SensorTiming(nowUtc, nowUtc, nowUtc, 0.0, 0.0, 50.0, 50.0);
            var quality = reading.IsReliable
                ? SensorQuality.Good(Source.BackendKind, DriverNameValue, simulated: Source.Simulated, confidence: 0.94)
                : SensorQuality.Invalid("TFMINI_LOW_STRENGTH_OR_OUT_OF_RANGE");

            var sample = SensorSample.Create(
                sensor: Identity,
                source: Source,
                sequence: NextSequence(),
                dataKind: SensorDataKind.Custom,
                data: reading,
                quality: quality,
                timing: timing,
                calibrationId: "tfmini_s_factory");

            RecordGoodFrame(nowUtc, nowUtc);
            return sample;
        }

        return null;
    }
}
