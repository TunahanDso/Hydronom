using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Data.Archive;

public sealed record TelemetrySeekResult(
    long FrameIndex,
    TelemetryEnvelopeV1 Envelope);

/// <summary>
/// Read-only, integrity-verified reader for HydronomRunArchive v1 bundles.
/// Verifies manifest digest and SHA-256 of every archive stream on Open(), rejecting
/// tampered or corrupted archives fail-closed. Provides O(log N) binary-search Seek(DateTime).
/// </summary>
public sealed class HydronomRunArchiveReader : IDisposable
{
    private readonly record struct IndexEntry(long TimestampUtcTicks, long ByteOffset, int ByteLength);

    private readonly string _archiveDirectory;
    private readonly RunArchiveManifestV1 _manifest;
    private readonly IndexEntry[] _index;
    private readonly FileStream _telemetryReadStream;
    private bool _disposed;

    private HydronomRunArchiveReader(
        string archiveDirectory,
        RunArchiveManifestV1 manifest,
        IndexEntry[] index,
        FileStream telemetryReadStream)
    {
        _archiveDirectory = archiveDirectory;
        _manifest = manifest;
        _index = index;
        _telemetryReadStream = telemetryReadStream;
    }

    public string ArchiveDirectory => _archiveDirectory;
    public RunArchiveManifestV1 Manifest => _manifest;
    public long FrameCount => _index.Length;

    /// <summary>
    /// Opens an archive and verifies manifest schema, manifest SHA-256 self-digest,
    /// file existence, file sizes, SHA-256 hashes of all streams, and index record count consistency.
    /// </summary>
    public static HydronomRunArchiveReader Open(string archiveDirectory)
    {
        if (string.IsNullOrWhiteSpace(archiveDirectory))
            throw new ArgumentException("Archive directory is required.", nameof(archiveDirectory));

        var fullDir = Path.GetFullPath(archiveDirectory);
        if (!Directory.Exists(fullDir))
            throw new DirectoryNotFoundException($"Archive directory does not exist: '{fullDir}'.");

        var manifestPath = Path.Combine(fullDir, RunArchiveManifestV1.ManifestFileName);
        if (!File.Exists(manifestPath))
            throw new InvalidDataException($"Archive manifest is missing: '{manifestPath}'.");

        RunArchiveManifestV1 manifest;
        try
        {
            var json = File.ReadAllText(manifestPath, Encoding.UTF8);
            manifest = JsonSerializer.Deserialize<RunArchiveManifestV1>(json, RunArchiveJson.ManifestOptions)
                ?? throw new InvalidDataException("Archive manifest deserialized to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Archive manifest JSON is malformed: {ex.Message}", ex);
        }

        if (manifest.SchemaVersion != RunArchiveManifestV1.CurrentSchemaVersion ||
            !string.Equals(manifest.SchemaId, RunArchiveManifestV1.CurrentSchemaId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Unsupported archive schema '{manifest.SchemaId}@{manifest.SchemaVersion}'. Expected '{RunArchiveManifestV1.CurrentSchemaId}@{RunArchiveManifestV1.CurrentSchemaVersion}'.");
        }

        if (!manifest.IsDigestValid())
            throw new InvalidDataException("ARCHIVE_MANIFEST_TAMPERED: Manifest self-digest SHA-256 verification failed.");

        var requiredFiles = new[]
        {
            RunArchiveManifestV1.TelemetryStreamFileName,
            RunArchiveManifestV1.TelemetryIndexFileName,
            RunArchiveManifestV1.EventsStreamFileName,
            RunArchiveManifestV1.DecisionsStreamFileName
        };

        foreach (var fileName in requiredFiles)
        {
            if (!manifest.Files.TryGetValue(fileName, out var expectedDigest))
                throw new InvalidDataException($"Archive manifest is missing digest entry for required file '{fileName}'.");

            var filePath = Path.Combine(fullDir, fileName);
            if (!File.Exists(filePath))
                throw new InvalidDataException($"Archive file is missing: '{fileName}'.");

            var actualDigest = HydronomRunArchiveWriter.ComputeFileDigest(filePath);
            if (actualDigest.SizeBytes != expectedDigest.SizeBytes ||
                !string.Equals(actualDigest.Sha256Hex, expectedDigest.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"ARCHIVE_CORRUPTION_DETECTED: File '{fileName}' failed SHA-256 verification " +
                    $"(expected size={expectedDigest.SizeBytes} sha256={expectedDigest.Sha256Hex}, " +
                    $"actual size={actualDigest.SizeBytes} sha256={actualDigest.Sha256Hex}).");
            }
        }

        // Load binary time index into memory for sub-millisecond binary search
        var indexPath = Path.Combine(fullDir, RunArchiveManifestV1.TelemetryIndexFileName);
        var indexBytes = File.ReadAllBytes(indexPath);
        if (indexBytes.Length % HydronomRunArchiveWriter.IndexRecordSizeBytes != 0)
            throw new InvalidDataException("Telemetry index file size is not aligned to record boundary.");

        int recordCount = indexBytes.Length / HydronomRunArchiveWriter.IndexRecordSizeBytes;
        if (recordCount != manifest.FrameCount)
            throw new InvalidDataException($"Telemetry index record count ({recordCount}) does not match manifest FrameCount ({manifest.FrameCount}).");

        var entries = new IndexEntry[recordCount];
        var telemetryPath = Path.Combine(fullDir, RunArchiveManifestV1.TelemetryStreamFileName);
        long telemetryFileLen = new FileInfo(telemetryPath).Length;

        for (int i = 0; i < recordCount; i++)
        {
            var slice = indexBytes.AsSpan(i * HydronomRunArchiveWriter.IndexRecordSizeBytes, HydronomRunArchiveWriter.IndexRecordSizeBytes);
            long ticks = BinaryPrimitives.ReadInt64LittleEndian(slice.Slice(0, 8));
            long offset = BinaryPrimitives.ReadInt64LittleEndian(slice.Slice(8, 8));
            int len = BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(16, 4));

            if (offset < 0 || len <= 0 || offset + len > telemetryFileLen)
                throw new InvalidDataException($"Corrupt telemetry index entry at index {i}.");

            if (i > 0 && ticks < entries[i - 1].TimestampUtcTicks)
                throw new InvalidDataException($"Non-monotonic timestamp in telemetry index at index {i}.");

            entries[i] = new IndexEntry(ticks, offset, len);
        }

        var readStream = new FileStream(telemetryPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
        return new HydronomRunArchiveReader(fullDir, manifest, entries, readStream);
    }

    public TelemetryEnvelopeV1 ReadTelemetryAt(long frameIndex)
    {
        EnsureOpen();
        if (frameIndex < 0 || frameIndex >= _index.Length)
            throw new ArgumentOutOfRangeException(nameof(frameIndex), frameIndex, $"Frame index must be in [0, {_index.Length - 1}].");

        var entry = _index[frameIndex];
        byte[] buffer = new byte[entry.ByteLength];
        _telemetryReadStream.Seek(entry.ByteOffset, SeekOrigin.Begin);
        int totalRead = 0;
        while (totalRead < entry.ByteLength)
        {
            int read = _telemetryReadStream.Read(buffer, totalRead, entry.ByteLength - totalRead);
            if (read <= 0)
                throw new InvalidDataException($"Unexpected EOF reading telemetry frame {frameIndex}.");
            totalRead += read;
        }

        var envelope = JsonSerializer.Deserialize<TelemetryEnvelopeV1>(buffer, HydronomContractJson.DefaultOptions)
            ?? throw new InvalidDataException($"Telemetry frame {frameIndex} deserialized to null.");

        if (!envelope.IsValid())
            throw new InvalidDataException($"Telemetry frame {frameIndex} failed schema validation.");

        return envelope;
    }

    /// <summary>
    /// Performs O(log N) binary search over the time index and returns the first frame whose
    /// DomainTimestampUtc is >= <paramref name="targetUtc"/> (or null if targetUtc is after the last frame).
    /// </summary>
    public TelemetrySeekResult? Seek(DateTime targetUtc)
    {
        EnsureOpen();
        if (targetUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Seek targetUtc must be DateTimeKind.Utc.", nameof(targetUtc));

        if (_index.Length == 0)
            return null;

        long targetTicks = targetUtc.Ticks;
        if (targetTicks > _index[^1].TimestampUtcTicks)
            return null;

        int lo = 0;
        int hi = _index.Length - 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (_index[mid].TimestampUtcTicks < targetTicks)
                lo = mid + 1;
            else
                hi = mid;
        }

        return new TelemetrySeekResult(lo, ReadTelemetryAt(lo));
    }

    public IEnumerable<TelemetryEnvelopeV1> ReadAllTelemetry()
    {
        EnsureOpen();
        for (long i = 0; i < _index.Length; i++)
            yield return ReadTelemetryAt(i);
    }

    public IReadOnlyList<TelemetryEnvelopeV1> ReadTelemetryRange(DateTime fromUtc, DateTime toUtc)
    {
        EnsureOpen();
        if (fromUtc.Kind != DateTimeKind.Utc || toUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Range timestamps must be UTC.");
        if (toUtc < fromUtc)
            throw new ArgumentOutOfRangeException(nameof(toUtc), "toUtc cannot precede fromUtc.");

        var start = Seek(fromUtc);
        if (start is null)
            return Array.Empty<TelemetryEnvelopeV1>();

        var result = new List<TelemetryEnvelopeV1>();
        long toTicks = toUtc.Ticks;
        for (long i = start.FrameIndex; i < _index.Length && _index[i].TimestampUtcTicks <= toTicks; i++)
        {
            result.Add(i == start.FrameIndex ? start.Envelope : ReadTelemetryAt(i));
        }

        return result;
    }

    public IReadOnlyList<RunArchiveEventRecord> ReadAllEvents()
    {
        EnsureOpen();
        return ReadNdjsonRecords<RunArchiveEventRecord>(
            Path.Combine(_archiveDirectory, RunArchiveManifestV1.EventsStreamFileName));
    }

    public IReadOnlyList<RunArchiveDecisionRecord> ReadAllDecisions()
    {
        EnsureOpen();
        return ReadNdjsonRecords<RunArchiveDecisionRecord>(
            Path.Combine(_archiveDirectory, RunArchiveManifestV1.DecisionsStreamFileName));
    }

    private static IReadOnlyList<T> ReadNdjsonRecords<T>(string path)
    {
        var list = new List<T>();
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var item = JsonSerializer.Deserialize<T>(line, RunArchiveJson.NdjsonOptions)
                ?? throw new InvalidDataException($"Null record encountered in '{Path.GetFileName(path)}'.");
            list.Add(item);
        }

        return list;
    }

    private void EnsureOpen()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(HydronomRunArchiveReader));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _telemetryReadStream.Dispose();
        _disposed = true;
    }
}
