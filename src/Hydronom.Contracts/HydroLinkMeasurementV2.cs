using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Hydronom.Contracts;

public enum HydroLinkMeasurementKind : byte
{
    Imu = 1,
    Gnss = 2,
    Depth = 3,
    Dvl = 4,
    ScanChunk = 5,
    Battery = 6
}

public enum HydroLinkMeasurementUnit : byte
{
    Meters = 1,
    MetersPerSecond = 2,
    RadiansPerSecond = 3,
    MetersPerSecondSquared = 4,
    Radians = 5,
    Pascals = 6,
    Volts = 7
}

public enum HydroLinkSensorOperationalHealth : byte
{
    OnlineFresh = 0,
    OnlineStale = 1,
    Degraded = 2,
    Faulted = 3,
    Offline = 4
}

public enum MeasurementIngestionStatus : byte
{
    Accepted = 0,
    RejectedInvalidPayload = 1,
    RejectedDuplicateOrStaleId = 2,
    RejectedCaptureCounterRegressed = 3
}

public enum ScanAssemblyStatus : byte
{
    Incomplete = 0,
    Complete = 1,
    RejectedInvalidChunk = 2,
    RejectedDuplicateChunk = 3,
    RejectedMetadataMismatch = 4,
    RejectedCrcMismatch = 5
}

/// <summary>
/// HYD-L03 versioned HR/2 measurement sample payload (fixed 104-byte wire layout matching Rust `hydrust_core::measurement::MeasurementSample`).
/// Carries identity, SI unit, source domain, local monotonic capture counter, converted UTC ticks,
/// per-axis uncertainty, quality, and mounting revision.
/// </summary>
public sealed record HydroLinkMeasurementV2(
    string SensorId,
    ulong MeasurementId,
    HydroLinkMeasurementKind Kind,
    HydroLinkMeasurementUnit Unit,
    DataSourceDomainV1 SourceDomain,
    uint MountRevision,
    ulong LocalCaptureCounterUs,
    long ConvertedUtcTicks,
    double Value0,
    double Value1,
    double Value2,
    double Uncertainty0,
    double Uncertainty1,
    double Uncertainty2,
    byte Quality0To100)
{
    public const int WirePayloadLength = 104;
    public const int SensorIdBytes = 16;

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(SensorId) ||
            Encoding.UTF8.GetByteCount(SensorId.Trim()) is <= 0 or > SensorIdBytes ||
            MeasurementId == 0 ||
            !Enum.IsDefined(Kind) ||
            !Enum.IsDefined(Unit) ||
            !Enum.IsDefined(SourceDomain) || SourceDomain == DataSourceDomainV1.Unknown ||
            Quality0To100 > 100)
        {
            return false;
        }

        if (!double.IsFinite(Value0) || !double.IsFinite(Value1) || !double.IsFinite(Value2))
            return false;

        if (!double.IsFinite(Uncertainty0) || Uncertainty0 < 0.0 ||
            !double.IsFinite(Uncertainty1) || Uncertainty1 < 0.0 ||
            !double.IsFinite(Uncertainty2) || Uncertainty2 < 0.0)
        {
            return false;
        }

        return true;
    }

    public int EncodePayload(Span<byte> destination)
    {
        if (!IsValid())
            throw new ArgumentException("Measurement payload failed validation and cannot be encoded.");
        if (destination.Length < WirePayloadLength)
            throw new ArgumentException($"Destination must be at least {WirePayloadLength} bytes.", nameof(destination));

        destination[..WirePayloadLength].Clear();
        var idBytes = Encoding.UTF8.GetBytes(SensorId.Trim());
        idBytes.CopyTo(destination[0..SensorIdBytes]);

        BinaryPrimitives.WriteUInt64LittleEndian(destination[16..24], MeasurementId);
        destination[24] = (byte)Kind;
        destination[25] = (byte)Unit;
        destination[26] = (byte)SourceDomain;
        destination[27] = Quality0To100;
        BinaryPrimitives.WriteUInt32LittleEndian(destination[28..32], MountRevision);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[32..40], LocalCaptureCounterUs);
        BinaryPrimitives.WriteInt64LittleEndian(destination[40..48], ConvertedUtcTicks);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[48..56], Value0);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[56..64], Value1);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[64..72], Value2);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[72..80], Uncertainty0);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[80..88], Uncertainty1);
        BinaryPrimitives.WriteDoubleLittleEndian(destination[88..96], Uncertainty2);
        // bytes 96..104 reserved = 0
        return WirePayloadLength;
    }

    public static bool TryDecodePayload(ReadOnlySpan<byte> payload, out HydroLinkMeasurementV2? sample)
    {
        sample = null;
        if (payload.Length != WirePayloadLength)
            return false;

        int idLen = payload[0..SensorIdBytes].IndexOf((byte)0);
        if (idLen < 0) idLen = SensorIdBytes;
        if (idLen == 0) return false;
        for (int i = idLen; i < SensorIdBytes; i++)
        {
            if (payload[i] != 0)
                return false;
        }

        string sensorId = Encoding.UTF8.GetString(payload[..idLen]);
        ulong measurementId = BinaryPrimitives.ReadUInt64LittleEndian(payload[16..24]);
        var kind = (HydroLinkMeasurementKind)payload[24];
        var unit = (HydroLinkMeasurementUnit)payload[25];
        var sourceDomain = (DataSourceDomainV1)payload[26];
        byte quality = payload[27];
        uint mountRevision = BinaryPrimitives.ReadUInt32LittleEndian(payload[28..32]);
        ulong captureCounterUs = BinaryPrimitives.ReadUInt64LittleEndian(payload[32..40]);
        long convertedTicks = BinaryPrimitives.ReadInt64LittleEndian(payload[40..48]);
        double v0 = BinaryPrimitives.ReadDoubleLittleEndian(payload[48..56]);
        double v1 = BinaryPrimitives.ReadDoubleLittleEndian(payload[56..64]);
        double v2 = BinaryPrimitives.ReadDoubleLittleEndian(payload[64..72]);
        double u0 = BinaryPrimitives.ReadDoubleLittleEndian(payload[72..80]);
        double u1 = BinaryPrimitives.ReadDoubleLittleEndian(payload[80..88]);
        double u2 = BinaryPrimitives.ReadDoubleLittleEndian(payload[88..96]);

        var candidate = new HydroLinkMeasurementV2(
            sensorId, measurementId, kind, unit, sourceDomain, mountRevision,
            captureCounterUs, convertedTicks, v0, v1, v2, u0, u1, u2, quality);

        if (!candidate.IsValid())
            return false;

        sample = candidate;
        return true;
    }
}

/// <summary>
/// Explicitly separates device/link online presence from measurement freshness so a sensor
/// that is electrically online with stale data is explicitly represented as <see cref="HydroLinkSensorOperationalHealth.OnlineStale"/>.
/// </summary>
public sealed record HydroLinkSensorHealthV2(
    string SensorId,
    bool IsOnline,
    bool IsMeasurementFresh,
    HydroLinkSensorOperationalHealth OperationalHealth,
    ulong LastValidCaptureCounterUs,
    ulong MeasurementAgeUs,
    uint MountRevision,
    uint FaultFlags)
{
    public static HydroLinkSensorHealthV2 Evaluate(
        string sensorId,
        bool isOnline,
        ulong nowCaptureCounterUs,
        ulong? lastValidCaptureCounterUs,
        ulong maxFreshAgeUs,
        uint mountRevision,
        uint faultFlags = 0)
    {
        if (!isOnline)
        {
            return new HydroLinkSensorHealthV2(
                sensorId, false, false, HydroLinkSensorOperationalHealth.Offline,
                lastValidCaptureCounterUs ?? 0, ulong.MaxValue, mountRevision, faultFlags);
        }

        if (faultFlags != 0)
        {
            ulong ageOnFault = lastValidCaptureCounterUs.HasValue && nowCaptureCounterUs >= lastValidCaptureCounterUs.Value
                ? nowCaptureCounterUs - lastValidCaptureCounterUs.Value
                : ulong.MaxValue;
            return new HydroLinkSensorHealthV2(
                sensorId, true, false, HydroLinkSensorOperationalHealth.Faulted,
                lastValidCaptureCounterUs ?? 0, ageOnFault, mountRevision, faultFlags);
        }

        if (!lastValidCaptureCounterUs.HasValue || nowCaptureCounterUs < lastValidCaptureCounterUs.Value)
        {
            return new HydroLinkSensorHealthV2(
                sensorId, true, false, HydroLinkSensorOperationalHealth.OnlineStale,
                lastValidCaptureCounterUs ?? 0, ulong.MaxValue, mountRevision, faultFlags);
        }

        ulong ageUs = nowCaptureCounterUs - lastValidCaptureCounterUs.Value;
        bool fresh = ageUs <= maxFreshAgeUs;
        return new HydroLinkSensorHealthV2(
            sensorId,
            IsOnline: true,
            IsMeasurementFresh: fresh,
            OperationalHealth: fresh ? HydroLinkSensorOperationalHealth.OnlineFresh : HydroLinkSensorOperationalHealth.OnlineStale,
            LastValidCaptureCounterUs: lastValidCaptureCounterUs.Value,
            MeasurementAgeUs: ageUs,
            MountRevision: mountRevision,
            FaultFlags: faultFlags);
    }
}

/// <summary>
/// Per-sensor measurement deduplicator preventing the same measurement identity or a regressing
/// capture counter from entering state fusion twice.
/// </summary>
public sealed class HydroLinkMeasurementDeduplicator
{
    private readonly Dictionary<string, (ulong LastId, ulong LastCaptureUs)> _lastSeen =
        new(StringComparer.OrdinalIgnoreCase);

    public MeasurementIngestionStatus TryAdmit(HydroLinkMeasurementV2 sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (!sample.IsValid())
            return MeasurementIngestionStatus.RejectedInvalidPayload;

        string key = sample.SensorId.Trim();
        if (_lastSeen.TryGetValue(key, out var prev))
        {
            if (sample.MeasurementId <= prev.LastId)
                return MeasurementIngestionStatus.RejectedDuplicateOrStaleId;

            if (sample.LocalCaptureCounterUs < prev.LastCaptureUs)
                return MeasurementIngestionStatus.RejectedCaptureCounterRegressed;
        }

        _lastSeen[key] = (sample.MeasurementId, sample.LocalCaptureCounterUs);
        return MeasurementIngestionStatus.Accepted;
    }

    public void Reset() => _lastSeen.Clear();
}

/// <summary>
/// Linked chunked scan packet separating large LiDAR/sonar scans from low-latency IMU/GNSS streams.
/// </summary>
public sealed record HydroLinkScanChunkV2(
    string SensorId,
    ulong ScanId,
    ushort ChunkIndex,
    ushort TotalChunks,
    uint MountRevision,
    ulong LocalCaptureCounterUs,
    ushort ExpectedTotalCrc16,
    byte[] Data);

public sealed record HydroLinkScanAssemblyResult(
    ScanAssemblyStatus Status,
    ulong ScanId,
    uint MountRevision,
    int ReceivedChunks,
    int ExpectedChunks,
    byte[]? CompleteScanBytes);

/// <summary>
/// Fail-closed chunked scan reassembler. Partial or corrupted scans are NEVER considered valid.
/// </summary>
public sealed class HydroLinkScanStreamAssembler
{
    private ulong? _activeScanId;
    private ushort _expectedChunks;
    private uint _mountRevision;
    private ushort _expectedTotalCrc;
    private byte[]?[]? _chunks;
    private int _receivedCount;

    public HydroLinkScanAssemblyResult IngestChunk(HydroLinkScanChunkV2 chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        if (string.IsNullOrWhiteSpace(chunk.SensorId) ||
            chunk.ScanId == 0 ||
            chunk.TotalChunks == 0 ||
            chunk.ChunkIndex >= chunk.TotalChunks ||
            chunk.Data is null ||
            chunk.Data.Length == 0)
        {
            return new HydroLinkScanAssemblyResult(
                ScanAssemblyStatus.RejectedInvalidChunk, chunk.ScanId, chunk.MountRevision, _receivedCount, _expectedChunks, null);
        }

        if (_activeScanId is null || chunk.ScanId > _activeScanId.Value)
        {
            // New scan ID supersedes any prior incomplete scan (incomplete prior scan is discarded, never emitted)
            _activeScanId = chunk.ScanId;
            _expectedChunks = chunk.TotalChunks;
            _mountRevision = chunk.MountRevision;
            _expectedTotalCrc = chunk.ExpectedTotalCrc16;
            _chunks = new byte[chunk.TotalChunks][];
            _receivedCount = 0;
        }
        else if (chunk.ScanId < _activeScanId.Value)
        {
            return new HydroLinkScanAssemblyResult(
                ScanAssemblyStatus.RejectedMetadataMismatch, chunk.ScanId, chunk.MountRevision, _receivedCount, _expectedChunks, null);
        }
        else if (chunk.TotalChunks != _expectedChunks ||
                 chunk.MountRevision != _mountRevision ||
                 chunk.ExpectedTotalCrc16 != _expectedTotalCrc)
        {
            return new HydroLinkScanAssemblyResult(
                ScanAssemblyStatus.RejectedMetadataMismatch, chunk.ScanId, chunk.MountRevision, _receivedCount, _expectedChunks, null);
        }

        if (_chunks![chunk.ChunkIndex] is not null)
        {
            return new HydroLinkScanAssemblyResult(
                ScanAssemblyStatus.RejectedDuplicateChunk, chunk.ScanId, chunk.MountRevision, _receivedCount, _expectedChunks, null);
        }

        _chunks[chunk.ChunkIndex] = (byte[])chunk.Data.Clone();
        _receivedCount++;

        if (_receivedCount < _expectedChunks)
        {
            return new HydroLinkScanAssemblyResult(
                ScanAssemblyStatus.Incomplete, chunk.ScanId, _mountRevision, _receivedCount, _expectedChunks, null);
        }

        int totalLen = 0;
        for (int i = 0; i < _expectedChunks; i++)
            totalLen += _chunks[i]!.Length;

        var combined = new byte[totalLen];
        int offset = 0;
        for (int i = 0; i < _expectedChunks; i++)
        {
            var part = _chunks[i]!;
            Buffer.BlockCopy(part, 0, combined, offset, part.Length);
            offset += part.Length;
        }

        ushort actualCrc = HydroLinkCompatibility.Crc16CcittFalse(combined);
        ulong completedId = _activeScanId.Value;
        uint completedMount = _mountRevision;
        int expected = _expectedChunks;

        Reset();

        if (actualCrc != _expectedTotalCrc)
        {
            return new HydroLinkScanAssemblyResult(
                ScanAssemblyStatus.RejectedCrcMismatch, completedId, completedMount, expected, expected, null);
        }

        return new HydroLinkScanAssemblyResult(
            ScanAssemblyStatus.Complete, completedId, completedMount, expected, expected, combined);
    }

    public void Reset()
    {
        _activeScanId = null;
        _expectedChunks = 0;
        _mountRevision = 0;
        _chunks = null;
        _receivedCount = 0;
    }
}
