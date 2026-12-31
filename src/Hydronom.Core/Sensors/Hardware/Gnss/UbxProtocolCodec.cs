using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware.Gnss;

public sealed record UbxNavPvtData(
    uint ItowMs,
    DateTime? UtcTime,
    bool ValidDate,
    bool ValidTime,
    byte FixType,           // 0=NoFix, 1=DR, 2=2D, 3=3D, 4=GNSS+DR, 5=TimeOnly
    bool GnssFixOk,
    byte CarrierSolution,   // 0=None, 1=RTK Float, 2=RTK Fixed
    byte NumSatellites,
    double LongitudeDeg,
    double LatitudeDeg,
    double HeightEllipsoidM,
    double HeightMslM,
    double HorizontalAccuracyM,
    double VerticalAccuracyM,
    double VelNorthMps,
    double VelEastMps,
    double VelDownMps,
    double GroundSpeedMps,
    double HeadingMotionDeg,
    double Pdop)
{
    /// <summary>Maps UBX fixType + carrSoln into Hydronom GpsSampleData FixType (0=none, 1=3D, 4=RTK Fixed, 5=RTK Float).</summary>
    public int ToHydronomFixType()
    {
        if (!GnssFixOk || FixType < 2) return 0;
        return CarrierSolution switch
        {
            2 => 4, // RTK Fixed
            1 => 5, // RTK Float
            _ => FixType >= 3 ? 1 : 1
        };
    }
}

public sealed record UbxMonVerData(
    string SoftwareVersion,
    string HardwareVersion,
    IReadOnlyList<string> Extensions);

public sealed record UbxFrame(
    byte MessageClass,
    byte MessageId,
    byte[] Payload);

/// <summary>
/// P10.2 Section 5 (Priority 2): Official u-blox UBX binary protocol codec (M8/M9/F9 Interface Description).
///
/// Frame layout:
///   [0] = 0xB5 (SYNC_CHAR_1)
///   [1] = 0x62 (SYNC_CHAR_2)
///   [2] = Class
///   [3] = ID
///   [4..5] = Payload length (uint16 LE)
///   [6..6+len-1] = Payload
///   [6+len]   = CK_A (8-bit Fletcher checksum)
///   [6+len+1] = CK_B (8-bit Fletcher checksum)
/// </summary>
public static class UbxProtocolCodec
{
    public const byte SyncChar1 = 0xB5;
    public const byte SyncChar2 = 0x62;
    public const int HeaderLength = 6;
    public const int ChecksumLength = 2;
    public const int MaxPayloadLength = 4096;

    public const byte ClassNav = 0x01;
    public const byte IdNavPvt = 0x07;
    public const int NavPvtPayloadLength = 92;

    public const byte ClassMon = 0x0A;
    public const byte IdMonVer = 0x04;

    public static (byte CkA, byte CkB) ComputeFletcherChecksum(ReadOnlySpan<byte> classThroughPayload)
    {
        byte a = 0;
        byte b = 0;
        for (int i = 0; i < classThroughPayload.Length; i++)
        {
            a = unchecked((byte)(a + classThroughPayload[i]));
            b = unchecked((byte)(b + a));
        }
        return (a, b);
    }

    public static byte[] EncodeFrame(byte msgClass, byte msgId, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayloadLength)
            throw new ArgumentOutOfRangeException(nameof(payload), "UBX payload exceeds maximum length.");

        byte[] frame = new byte[HeaderLength + payload.Length + ChecksumLength];
        frame[0] = SyncChar1;
        frame[1] = SyncChar2;
        frame[2] = msgClass;
        frame[3] = msgId;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4, 2), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(6));

        var (ckA, ckB) = ComputeFletcherChecksum(frame.AsSpan(2, 4 + payload.Length));
        frame[6 + payload.Length] = ckA;
        frame[7 + payload.Length] = ckB;
        return frame;
    }

    public static bool TryDecodeFrame(ReadOnlySpan<byte> buffer, out UbxFrame? frame, out int bytesConsumed, out string errorCode)
    {
        frame = null;
        bytesConsumed = 0;
        if (buffer.Length < HeaderLength + ChecksumLength)
        {
            errorCode = "UBX_INCOMPLETE";
            return false;
        }
        if (buffer[0] != SyncChar1 || buffer[1] != SyncChar2)
        {
            errorCode = "UBX_BAD_SYNC";
            return false;
        }

        ushort payloadLen = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        if (payloadLen > MaxPayloadLength)
        {
            errorCode = "UBX_OVERSIZE_PAYLOAD";
            return false;
        }

        int totalLen = HeaderLength + payloadLen + ChecksumLength;
        if (buffer.Length < totalLen)
        {
            errorCode = "UBX_INCOMPLETE";
            return false;
        }

        var (ckA, ckB) = ComputeFletcherChecksum(buffer.Slice(2, 4 + payloadLen));
        if (buffer[6 + payloadLen] != ckA || buffer[7 + payloadLen] != ckB)
        {
            errorCode = "UBX_CHECKSUM_MISMATCH";
            return false;
        }

        frame = new UbxFrame(buffer[2], buffer[3], buffer.Slice(6, payloadLen).ToArray());
        bytesConsumed = totalLen;
        errorCode = string.Empty;
        return true;
    }

    public static bool TryParseNavPvt(ReadOnlySpan<byte> payload, out UbxNavPvtData? data, out string errorCode)
    {
        data = null;
        if (payload.Length != NavPvtPayloadLength)
        {
            errorCode = $"UBX_NAV_PVT_BAD_LENGTH:{payload.Length}";
            return false;
        }

        uint iTow = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        ushort year = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
        byte month = payload[6];
        byte day = payload[7];
        byte hour = payload[8];
        byte min = payload[9];
        byte sec = payload[10];
        byte valid = payload[11];
        bool validDate = (valid & 0x01) != 0;
        bool validTime = (valid & 0x02) != 0;

        DateTime? utc = null;
        if (validDate && validTime && year >= 2000 && month is >= 1 and <= 12 && day is >= 1 and <= 31 && hour < 24 && min < 60 && sec < 60)
        {
            int nano = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(16, 4));
            try
            {
                var baseDt = new DateTime(year, month, day, hour, min, sec, DateTimeKind.Utc);
                utc = baseDt.AddTicks(nano / 100);
            }
            catch (ArgumentOutOfRangeException)
            {
                utc = null;
            }
        }

        byte fixType = payload[20];
        byte flags = payload[21];
        bool gnssFixOk = (flags & 0x01) != 0;
        byte carrSoln = (byte)((flags >> 6) & 0x03);
        byte numSv = payload[23];

        double lonDeg = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(24, 4)) * 1e-7;
        double latDeg = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(28, 4)) * 1e-7;
        double heightM = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(32, 4)) * 1e-3;
        double hMslM = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(36, 4)) * 1e-3;
        double hAccM = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(40, 4)) * 1e-3;
        double vAccM = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(44, 4)) * 1e-3;
        double velNMps = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(48, 4)) * 1e-3;
        double velEMps = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(52, 4)) * 1e-3;
        double velDMps = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(56, 4)) * 1e-3;
        double gSpeedMps = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(60, 4)) * 1e-3;
        double headMotDeg = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(64, 4)) * 1e-5;
        double pDop = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(76, 2)) * 0.01;

        if (latDeg is < -90.0 or > 90.0 || lonDeg is < -180.0 or > 180.0)
        {
            errorCode = "UBX_NAV_PVT_COORD_OUT_OF_RANGE";
            return false;
        }

        data = new UbxNavPvtData(
            iTow, utc, validDate, validTime, fixType, gnssFixOk, carrSoln, numSv,
            lonDeg, latDeg, heightM, hMslM, hAccM, vAccM,
            velNMps, velEMps, velDMps, gSpeedMps, headMotDeg, pDop);
        errorCode = string.Empty;
        return true;
    }

    public static byte[] EncodeNavPvtFrame(UbxNavPvtData data)
    {
        byte[] p = new byte[NavPvtPayloadLength];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0, 4), data.ItowMs);
        if (data.UtcTime is { } dt)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4, 2), (ushort)dt.Year);
            p[6] = (byte)dt.Month;
            p[7] = (byte)dt.Day;
            p[8] = (byte)dt.Hour;
            p[9] = (byte)dt.Minute;
            p[10] = (byte)dt.Second;
            p[11] = (byte)((data.ValidDate ? 0x01 : 0) | (data.ValidTime ? 0x02 : 0));
            BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(16, 4), dt.Millisecond * 1_000_000);
        }

        p[20] = data.FixType;
        p[21] = (byte)((data.GnssFixOk ? 0x01 : 0) | ((data.CarrierSolution & 0x03) << 6));
        p[23] = data.NumSatellites;
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(24, 4), (int)Math.Round(data.LongitudeDeg * 1e7));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(28, 4), (int)Math.Round(data.LatitudeDeg * 1e7));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(32, 4), (int)Math.Round(data.HeightEllipsoidM * 1e3));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(36, 4), (int)Math.Round(data.HeightMslM * 1e3));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(40, 4), (uint)Math.Max(0, Math.Round(data.HorizontalAccuracyM * 1e3)));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(44, 4), (uint)Math.Max(0, Math.Round(data.VerticalAccuracyM * 1e3)));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(48, 4), (int)Math.Round(data.VelNorthMps * 1e3));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(52, 4), (int)Math.Round(data.VelEastMps * 1e3));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(56, 4), (int)Math.Round(data.VelDownMps * 1e3));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(60, 4), (int)Math.Round(data.GroundSpeedMps * 1e3));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(64, 4), (int)Math.Round(data.HeadingMotionDeg * 1e5));
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(76, 2), (ushort)Math.Clamp(Math.Round(data.Pdop * 100.0), 0, ushort.MaxValue));
        return EncodeFrame(ClassNav, IdNavPvt, p);
    }

    public static bool TryParseMonVer(ReadOnlySpan<byte> payload, out UbxMonVerData? data, out string errorCode)
    {
        data = null;
        if (payload.Length < 40)
        {
            errorCode = $"UBX_MON_VER_TOO_SHORT:{payload.Length}";
            return false;
        }

        string sw = ReadNullTerminatedAscii(payload.Slice(0, 30));
        string hw = ReadNullTerminatedAscii(payload.Slice(30, 10));
        var ext = new List<string>();
        for (int offset = 40; offset + 30 <= payload.Length; offset += 30)
        {
            string s = ReadNullTerminatedAscii(payload.Slice(offset, 30));
            if (!string.IsNullOrWhiteSpace(s))
                ext.Add(s);
        }

        data = new UbxMonVerData(sw, hw, ext);
        errorCode = string.Empty;
        return true;
    }

    public static byte[] EncodeMonVerFrame(string swVersion, string hwVersion, params string[] extensions)
    {
        int extCount = extensions?.Length ?? 0;
        byte[] p = new byte[40 + extCount * 30];
        WriteFixedAscii(swVersion, p.AsSpan(0, 30));
        WriteFixedAscii(hwVersion, p.AsSpan(30, 10));
        for (int i = 0; i < extCount; i++)
            WriteFixedAscii(extensions![i], p.AsSpan(40 + i * 30, 30));
        return EncodeFrame(ClassMon, IdMonVer, p);
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> span)
    {
        int end = span.IndexOf((byte)0);
        var slice = end >= 0 ? span[..end] : span;
        return Encoding.ASCII.GetString(slice).Trim();
    }

    private static void WriteFixedAscii(string text, Span<byte> dest)
    {
        dest.Clear();
        if (string.IsNullOrEmpty(text)) return;
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        bytes.AsSpan(0, Math.Min(bytes.Length, dest.Length - 1)).CopyTo(dest);
    }
}

/// <summary>
/// P10.2 Section 5: Production u-blox UBX binary GNSS/RTK driver running identically over
/// L2 recorded captures, L3 virtual serial, and operator-approved L4 OS serial ports.
/// </summary>
public sealed class UbxGnssSensorBackend : HardwareSensorAdapterBase
{
    public const string DriverNameValue = "Hydronom.UbloxUbxGnss";
    public const string DriverVersionValue = "1.0.0";

    private readonly NmeaGnssDriverOptions _options;
    private readonly byte[] _rxChunk = new byte[512];
    private readonly List<byte> _ring = new(2048);
    private LocalEnuProjector? _projector;

    public UbxMonVerData? ObservedFirmwareVersion { get; private set; }
    public UbxNavPvtData? LatestNavPvt { get; private set; }

    public UbxGnssSensorBackend(
        HardwareDeviceIdentity deviceIdentity,
        IByteStreamTransport transport,
        NmeaGnssDriverOptions? options = null,
        ITimeSource? timeSource = null)
        : base(
            identity: SensorIdentity.Create(
                (options ?? new NmeaGnssDriverOptions()).SensorId,
                (options ?? new NmeaGnssDriverOptions()).SourceId,
                SensorDataKind.Gps,
                (options ?? new NmeaGnssDriverOptions()).FrameId,
                "u-blox UBX Binary GNSS/RTK Receiver"),
            deviceIdentity: deviceIdentity,
            transport: transport,
            capabilities: new SensorCapabilitySet(new[]
            {
                SensorCapability.Create("global_position", 0.98, DriverNameValue, (options ?? new NmeaGnssDriverOptions()).FrameId, (options ?? new NmeaGnssDriverOptions()).TargetRateHz),
                SensorCapability.Create("local_position", 0.95, DriverNameValue, "map", (options ?? new NmeaGnssDriverOptions()).TargetRateHz),
                SensorCapability.Create("ground_velocity", 0.92, DriverNameValue, "map", (options ?? new NmeaGnssDriverOptions()).TargetRateHz),
                SensorCapability.Create("rtk_fix_status", 0.98, DriverNameValue, (options ?? new NmeaGnssDriverOptions()).FrameId, (options ?? new NmeaGnssDriverOptions()).TargetRateHz)
            }),
            targetRateHz: (options ?? new NmeaGnssDriverOptions()).TargetRateHz,
            timeSource: timeSource,
            calibrationId: "gnss_ubx_wgs84_enu_v1",
            calibrationStatus: "ReferenceGeodetic")
    {
        _options = options ?? new NmeaGnssDriverOptions();
        if (_options.ReferenceLatitudeDeg.HasValue && _options.ReferenceLongitudeDeg.HasValue)
            _projector = new LocalEnuProjector(_options.ReferenceLatitudeDeg.Value, _options.ReferenceLongitudeDeg.Value, _options.ReferenceAltitudeM);
    }

    public override async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen)
            return null;

        for (int iter = 0; iter < Math.Max(1, _options.MaxReadIterationsPerSample); iter++)
        {
            var sample = TryDrainNavPvt();
            if (sample is not null)
                return sample;

            int read = await Transport.ReadAsync(_rxChunk, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                return TryDrainNavPvt();

            for (int i = 0; i < read; i++)
                _ring.Add(_rxChunk[i]);
        }

        return TryDrainNavPvt();
    }

    private SensorSample? TryDrainNavPvt()
    {
        while (_ring.Count >= UbxProtocolCodec.HeaderLength + UbxProtocolCodec.ChecksumLength)
        {
            if (_ring[0] != UbxProtocolCodec.SyncChar1 || _ring[1] != UbxProtocolCodec.SyncChar2)
            {
                _ring.RemoveAt(0);
                RecordFramingError("UBX_RESYNC_BYTE");
                continue;
            }

            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_ring);
            if (!UbxProtocolCodec.TryDecodeFrame(span, out var frame, out int consumed, out var err))
            {
                if (err == "UBX_INCOMPLETE")
                    return null;

                _ring.RemoveAt(0);
                if (err.Contains("CHECKSUM", StringComparison.Ordinal))
                    RecordChecksumError(err);
                else
                    RecordFramingError(err);
                continue;
            }

            _ring.RemoveRange(0, consumed);
            if (frame is null)
                continue;

            if (frame.MessageClass == UbxProtocolCodec.ClassMon && frame.MessageId == UbxProtocolCodec.IdMonVer)
            {
                if (UbxProtocolCodec.TryParseMonVer(frame.Payload, out var mon, out _))
                    ObservedFirmwareVersion = mon;
                continue;
            }

            if (frame.MessageClass == UbxProtocolCodec.ClassNav && frame.MessageId == UbxProtocolCodec.IdNavPvt)
            {
                if (!UbxProtocolCodec.TryParseNavPvt(frame.Payload, out var pvt, out var parseErr) || pvt is null)
                {
                    RecordFramingError(parseErr);
                    continue;
                }

                LatestNavPvt = pvt;
                if (_projector is null && _options.AutoSetReferenceFromFirstFix && pvt.GnssFixOk)
                    _projector = new LocalEnuProjector(pvt.LatitudeDeg, pvt.LongitudeDeg, pvt.HeightMslM);

                double? lx = null, ly = null, lz = null;
                if (_projector is not null && pvt.GnssFixOk)
                {
                    var enu = _projector.GeodeticToEnu(pvt.LatitudeDeg, pvt.LongitudeDeg, pvt.HeightMslM);
                    lx = enu.X;
                    ly = enu.Y;
                    lz = enu.Z;
                }

                int fixType = pvt.ToHydronomFixType();
                double conf = fixType switch
                {
                    4 => 0.99, // RTK Fixed
                    5 => 0.94, // RTK Float
                    1 => Math.Clamp(0.92 - pvt.HorizontalAccuracyM * 0.03, 0.45, 0.92),
                    _ => 0.15
                };

                var gpsData = new GpsSampleData(
                    Latitude: pvt.LatitudeDeg,
                    Longitude: pvt.LongitudeDeg,
                    AltitudeMeters: pvt.HeightMslM,
                    X: lx,
                    Y: ly,
                    Z: lz,
                    SpeedMps: pvt.GroundSpeedMps,
                    CourseDeg: pvt.HeadingMotionDeg,
                    Hdop: pvt.Pdop,
                    FixType: fixType,
                    Satellites: pvt.NumSatellites);

                var receiveUtc = TimeSource.UtcNow;
                var captureUtc = pvt.UtcTime is { } dt && dt <= receiveUtc ? dt : receiveUtc;
                var timing = new SensorTiming(
                    CaptureUtc: captureUtc,
                    ReceiveUtc: receiveUtc,
                    PublishUtc: receiveUtc,
                    CaptureAgeMs: Math.Max(0.0, (receiveUtc - captureUtc).TotalMilliseconds),
                    ReceiveToPublishMs: 0.0,
                    TargetRateHz: _options.TargetRateHz,
                    EffectiveRateHz: _options.TargetRateHz);

                var quality = pvt.GnssFixOk
                    ? SensorQuality.Good(Source.BackendKind, DriverNameValue, simulated: Source.Simulated, confidence: conf)
                    : SensorQuality.Invalid("UBX_NO_FIX");

                var sample = SensorSample.Create(
                    sensor: Identity,
                    source: Source,
                    sequence: NextSequence(),
                    dataKind: SensorDataKind.Gps,
                    data: gpsData,
                    quality: quality,
                    timing: timing,
                    calibrationId: "gnss_ubx_wgs84_enu_v1");

                RecordGoodFrame(captureUtc, receiveUtc);
                return sample;
            }
        }

        return null;
    }
}
