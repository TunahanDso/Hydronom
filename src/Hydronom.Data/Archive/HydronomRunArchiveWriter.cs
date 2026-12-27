using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Data.Archive;

/// <summary>
/// Writes an immutable, time-indexed, SHA-256 verified HydronomRunArchive v1 bundle.
///
/// Layout:
/// - telemetry.ndjson    : UTF-8 NDJSON stream of versioned TelemetryEnvelopeV1 frames
/// - telemetry.index.bin : Fixed 24-byte little-endian records [TimestampUtcTicks:i64][ByteOffset:i64][ByteLength:i32][Reserved:i32]
/// - events.ndjson       : UTF-8 NDJSON stream of operational/safety events
/// - decisions.ndjson    : UTF-8 NDJSON stream of autonomy decision records
/// - manifest.json       : SHA-256 verified immutable manifest written on Seal()
/// </summary>
public sealed class HydronomRunArchiveWriter : IDisposable
{
    public const int IndexRecordSizeBytes = 24;

    private static readonly byte[] NewLineBytes = { (byte)'\n' };

    private readonly string _archiveDirectory;
    private readonly RunArchiveMetadata _metadata;
    private readonly FileStream _telemetryStream;
    private readonly FileStream _indexStream;
    private readonly FileStream _eventsStream;
    private readonly FileStream _decisionsStream;
    private readonly byte[] _indexBuffer = new byte[IndexRecordSizeBytes];

    private long _frameCount;
    private long _eventCount;
    private long _decisionCount;
    private long _lastTelemetryTicks = long.MinValue;
    private DateTime? _firstTimestampUtc;
    private DateTime? _lastTimestampUtc;
    private bool _sealed;
    private bool _disposed;

    public HydronomRunArchiveWriter(string archiveDirectory, RunArchiveMetadata metadata, bool overwriteExisting = false)
    {
        if (string.IsNullOrWhiteSpace(archiveDirectory))
            throw new ArgumentException("Archive directory path is required.", nameof(archiveDirectory));

        ArgumentNullException.ThrowIfNull(metadata);
        metadata.Validate();

        _archiveDirectory = Path.GetFullPath(archiveDirectory);
        _metadata = metadata;

        var manifestPath = Path.Combine(_archiveDirectory, RunArchiveManifestV1.ManifestFileName);
        if (File.Exists(manifestPath) && !overwriteExisting)
            throw new InvalidOperationException($"Sealed archive already exists at '{_archiveDirectory}'.");

        Directory.CreateDirectory(_archiveDirectory);

        var mode = overwriteExisting ? FileMode.Create : FileMode.CreateNew;
        _telemetryStream = new FileStream(Path.Combine(_archiveDirectory, RunArchiveManifestV1.TelemetryStreamFileName), mode, FileAccess.Write, FileShare.None, 65536);
        _indexStream = new FileStream(Path.Combine(_archiveDirectory, RunArchiveManifestV1.TelemetryIndexFileName), mode, FileAccess.Write, FileShare.None, 32768);
        _eventsStream = new FileStream(Path.Combine(_archiveDirectory, RunArchiveManifestV1.EventsStreamFileName), mode, FileAccess.Write, FileShare.None, 16384);
        _decisionsStream = new FileStream(Path.Combine(_archiveDirectory, RunArchiveManifestV1.DecisionsStreamFileName), mode, FileAccess.Write, FileShare.None, 16384);
    }

    public string ArchiveDirectory => _archiveDirectory;
    public long FrameCount => _frameCount;
    public long EventCount => _eventCount;
    public long DecisionCount => _decisionCount;
    public bool IsSealed => _sealed;

    public void AppendTelemetry(TelemetryEnvelopeV1 envelope)
    {
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(envelope);

        if (!envelope.IsValid())
            throw new ArgumentException("TelemetryEnvelopeV1 failed validation and cannot be archived.", nameof(envelope));

        var utc = envelope.DomainTimestampUtc.UtcDateTime;
        long ticks = utc.Ticks;
        if (ticks < _lastTelemetryTicks)
            throw new InvalidOperationException(
                $"Telemetry timestamps must be monotonically non-decreasing (previous={new DateTime(_lastTelemetryTicks, DateTimeKind.Utc):O}, got={utc:O}).");

        long byteOffset = _telemetryStream.Position;
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, HydronomContractJson.DefaultOptions);
        _telemetryStream.Write(jsonBytes, 0, jsonBytes.Length);
        _telemetryStream.Write(NewLineBytes, 0, NewLineBytes.Length);

        // Write fixed-size 24-byte time index entry for O(log N) binary-search Seek(DateTime)
        BinaryPrimitives.WriteInt64LittleEndian(_indexBuffer.AsSpan(0, 8), ticks);
        BinaryPrimitives.WriteInt64LittleEndian(_indexBuffer.AsSpan(8, 8), byteOffset);
        BinaryPrimitives.WriteInt32LittleEndian(_indexBuffer.AsSpan(16, 4), jsonBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(_indexBuffer.AsSpan(20, 4), 0);
        _indexStream.Write(_indexBuffer, 0, IndexRecordSizeBytes);

        _lastTelemetryTicks = ticks;
        _firstTimestampUtc ??= utc;
        _lastTimestampUtc = utc;
        _frameCount++;
    }

    public void AppendEvent(RunArchiveEventRecord record)
    {
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(record);

        if (record.TimestampUtc == default || record.TimestampUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Event TimestampUtc must be UTC.", nameof(record));

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(record, RunArchiveJson.NdjsonOptions);
        _eventsStream.Write(jsonBytes, 0, jsonBytes.Length);
        _eventsStream.Write(NewLineBytes, 0, NewLineBytes.Length);
        _eventCount++;
    }

    public void AppendDecision(RunArchiveDecisionRecord record)
    {
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(record);

        if (record.TimestampUtc == default || record.TimestampUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Decision TimestampUtc must be UTC.", nameof(record));

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(record, RunArchiveJson.NdjsonOptions);
        _decisionsStream.Write(jsonBytes, 0, jsonBytes.Length);
        _decisionsStream.Write(NewLineBytes, 0, NewLineBytes.Length);
        _decisionCount++;
    }

    /// <summary>
    /// Flushes and closes all data streams, computes SHA-256 digests of every stream file,
    /// writes the signed manifest.json, and marks the archive immutable.
    /// </summary>
    public RunArchiveManifestV1 Seal(DateTime? sealedUtc = null)
    {
        EnsureWritable();
        var sealTime = sealedUtc ?? _lastTimestampUtc ?? _metadata.CreatedUtc;
        if (sealTime.Kind != DateTimeKind.Utc)
            throw new ArgumentException("SealedUtc must be UTC.", nameof(sealedUtc));

        CloseStreams();
        _sealed = true;

        var streamFiles = new[]
        {
            RunArchiveManifestV1.TelemetryStreamFileName,
            RunArchiveManifestV1.TelemetryIndexFileName,
            RunArchiveManifestV1.EventsStreamFileName,
            RunArchiveManifestV1.DecisionsStreamFileName
        };

        var fileDigests = new SortedDictionary<string, RunArchiveFileDigest>(StringComparer.Ordinal);
        foreach (var fileName in streamFiles)
        {
            var fullPath = Path.Combine(_archiveDirectory, fileName);
            fileDigests[fileName] = ComputeFileDigest(fullPath);
        }

        var sortedTags = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (_metadata.Tags is not null)
        {
            foreach (var kv in _metadata.Tags)
                sortedTags[kv.Key] = kv.Value;
        }

        var unsignedManifest = new RunArchiveManifestV1
        {
            SchemaVersion = RunArchiveManifestV1.CurrentSchemaVersion,
            SchemaId = RunArchiveManifestV1.CurrentSchemaId,
            RunId = _metadata.RunId.Trim(),
            VehicleId = _metadata.VehicleId.Trim(),
            ProfileId = _metadata.ProfileId.Trim(),
            ProfileDigest = _metadata.ProfileDigest.Trim(),
            ScenarioId = _metadata.ScenarioId.Trim(),
            ScenarioDigest = _metadata.ScenarioDigest.Trim(),
            GitCommitSha = _metadata.GitCommitSha.Trim(),
            SoftwareVersion = _metadata.SoftwareVersion.Trim(),
            RandomSeed = _metadata.RandomSeed,
            ClockDomain = _metadata.ClockDomain,
            CreatedUtc = _metadata.CreatedUtc,
            SealedUtc = sealTime,
            FrameCount = _frameCount,
            EventCount = _eventCount,
            DecisionCount = _decisionCount,
            FirstTimestampUtc = _firstTimestampUtc,
            LastTimestampUtc = _lastTimestampUtc,
            Tags = sortedTags,
            Files = fileDigests,
            ManifestDigestSha256 = string.Empty
        };

        var manifest = unsignedManifest with
        {
            ManifestDigestSha256 = unsignedManifest.ComputeCanonicalManifestDigest()
        };

        var manifestPath = Path.Combine(_archiveDirectory, RunArchiveManifestV1.ManifestFileName);
        var manifestJson = JsonSerializer.Serialize(manifest, RunArchiveJson.ManifestOptions);
        File.WriteAllText(manifestPath, manifestJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return manifest;
    }

    internal static RunArchiveFileDigest ComputeFileDigest(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        var hash = SHA256.HashData(fs);
        return new RunArchiveFileDigest(fs.Length, Convert.ToHexString(hash).ToLowerInvariant());
    }

    private void EnsureWritable()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(HydronomRunArchiveWriter));
        if (_sealed)
            throw new InvalidOperationException("Cannot append to a sealed HydronomRunArchive.");
    }

    private void CloseStreams()
    {
        _telemetryStream.Flush(flushToDisk: false);
        _indexStream.Flush(flushToDisk: false);
        _eventsStream.Flush(flushToDisk: false);
        _decisionsStream.Flush(flushToDisk: false);

        _telemetryStream.Dispose();
        _indexStream.Dispose();
        _eventsStream.Dispose();
        _decisionsStream.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        if (!_sealed)
            CloseStreams();

        _disposed = true;
    }
}
