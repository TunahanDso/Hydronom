using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Security;

public sealed record AuditLogEntry(
    string AuditId,
    DateTime TimestampUtc,
    string OperatorId,
    string Role,
    string Endpoint,
    string HttpMethod,
    string? CommandId,
    string? CorrelationId,
    string? CommandKind,
    string? VehicleId,
    string Decision,
    int HttpStatusCode,
    string ReasonCode,
    string RemoteIp,
    bool LocalAutonomyVetoStillApplies,
    string? RuntimeId = null,
    string? RuntimeAckStatus = null,
    string? TransactionStage = null);

public sealed record AuditStorageDiagnostics(
    bool PersistenceEnabled,
    string? ActiveLogPath,
    int InMemoryEntryCount,
    long WriteFailureCount,
    string? LastWriteError,
    long RotationCount);

public interface IAuditLogService
{
    void Record(AuditLogEntry entry);
    IReadOnlyList<AuditLogEntry> GetRecent(int maxCount = 200);
    int Count { get; }
    long WriteFailureCount { get; }
    string? LastWriteError { get; }
    AuditStorageDiagnostics GetDiagnostics();
}

/// <summary>
/// Thread-safe structured persistent audit log (P07-07):
/// - Enabled by default as append-only NDJSON when PersistAuditLogToDisk=true and AuditLogFilePath is set.
/// - Reloads persisted audit entries on startup so audit history survives Gateway restarts.
/// - Supports file size rotation, file count retention, and total disk space cap.
/// - Never silently drops write failures: records WriteFailureCount + LastWriteError + stderr warning
///   (and throws when FailOnAuditWriteError=true).
/// - Automatically redacts bearer tokens, HMAC keys, and password/secret parameters.
/// </summary>
public sealed class AuditLogService : IAuditLogService
{
    private const int MaxInMemoryEntries = 10_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Regex SecretPattern = new(
        @"(?i)(Bearer\s+[A-Za-z0-9._\-]+|hyd1\.[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+|(?:password|secret|hmac[_-]?key|signing[_-]?key|api[_-]?key|token)\s*[:=]\s*[^\s,;""']+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly List<AuditLogEntry> _entries = new();
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;

    private long _writeFailureCount;
    private long _rotationCount;
    private string? _lastWriteError;
    private bool _hydratedFromDisk;

    public AuditLogService(IOptionsMonitor<GatewayAuthOptions> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        TryHydrateExistingEntriesFromDisk();
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                EnsureHydrated_NoLock();
                return _entries.Count;
            }
        }
    }

    public long WriteFailureCount
    {
        get { lock (_gate) return _writeFailureCount; }
    }

    public string? LastWriteError
    {
        get { lock (_gate) return _lastWriteError; }
    }

    public AuditStorageDiagnostics GetDiagnostics()
    {
        lock (_gate)
        {
            EnsureHydrated_NoLock();
            var opts = _options.CurrentValue;
            string? path = opts.PersistAuditLogToDisk && !string.IsNullOrWhiteSpace(opts.AuditLogFilePath)
                ? Path.GetFullPath(opts.AuditLogFilePath)
                : null;
            return new AuditStorageDiagnostics(
                PersistenceEnabled: path is not null,
                ActiveLogPath: path,
                InMemoryEntryCount: _entries.Count,
                WriteFailureCount: _writeFailureCount,
                LastWriteError: _lastWriteError,
                RotationCount: _rotationCount);
        }
    }

    public void Record(AuditLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var sanitized = SanitizeEntry(entry);

        lock (_gate)
        {
            EnsureHydrated_NoLock();

            if (_entries.Count >= MaxInMemoryEntries)
                _entries.RemoveAt(0);
            _entries.Add(sanitized);

            var opts = _options.CurrentValue;
            if (!opts.PersistAuditLogToDisk || string.IsNullOrWhiteSpace(opts.AuditLogFilePath))
                return;

            try
            {
                var fullPath = Path.GetFullPath(opts.AuditLogFilePath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);

                var line = JsonSerializer.Serialize(sanitized, JsonOptions) + "\n";
                RotateIfNeeded_NoLock(fullPath, opts, Encoding.UTF8.GetByteCount(line));
                File.AppendAllText(fullPath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                EnforceRetentionAndDiskCap_NoLock(fullPath, opts);
            }
            catch (Exception ex)
            {
                _writeFailureCount++;
                _lastWriteError = $"{ex.GetType().Name}: {RedactSecrets(ex.Message)}";
                Console.Error.WriteLine($"[AUDIT-WRITE-ERROR] count={_writeFailureCount} err={_lastWriteError}");
                if (opts.FailOnAuditWriteError)
                    throw new IOException($"AUDIT_PERSISTENCE_FAILED: {_lastWriteError}", ex);
            }
        }
    }

    public IReadOnlyList<AuditLogEntry> GetRecent(int maxCount = 200)
    {
        int clamped = Math.Clamp(maxCount, 1, MaxInMemoryEntries);
        lock (_gate)
        {
            EnsureHydrated_NoLock();
            int skip = Math.Max(0, _entries.Count - clamped);
            return _entries.Skip(skip).ToArray();
        }
    }

    public static string RedactSecrets(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return SecretPattern.Replace(value, "[REDACTED]");
    }

    private static AuditLogEntry SanitizeEntry(AuditLogEntry entry) => entry with
    {
        OperatorId = RedactSecrets(entry.OperatorId),
        ReasonCode = RedactSecrets(entry.ReasonCode),
        Endpoint = RedactSecrets(entry.Endpoint),
        RemoteIp = RedactSecrets(entry.RemoteIp),
        RuntimeId = entry.RuntimeId is null ? null : RedactSecrets(entry.RuntimeId),
        RuntimeAckStatus = entry.RuntimeAckStatus is null ? null : RedactSecrets(entry.RuntimeAckStatus),
        TransactionStage = entry.TransactionStage is null ? null : RedactSecrets(entry.TransactionStage)
    };

    private void TryHydrateExistingEntriesFromDisk()
    {
        lock (_gate)
        {
            EnsureHydrated_NoLock();
        }
    }

    private void EnsureHydrated_NoLock()
    {
        if (_hydratedFromDisk)
            return;
        _hydratedFromDisk = true;

        var opts = _options.CurrentValue;
        if (!opts.PersistAuditLogToDisk || string.IsNullOrWhiteSpace(opts.AuditLogFilePath))
            return;

        try
        {
            string fullPath = Path.GetFullPath(opts.AuditLogFilePath);
            var filesToRead = new List<string>();

            var rotated = ListRotatedFiles(fullPath)
                .OrderBy(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName);
            filesToRead.AddRange(rotated);
            if (File.Exists(fullPath))
                filesToRead.Add(fullPath);

            foreach (var file in filesToRead)
            {
                foreach (var line in File.ReadLines(file, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<AuditLogEntry>(line, JsonOptions);
                        if (parsed is not null)
                        {
                            if (_entries.Count >= MaxInMemoryEntries)
                                _entries.RemoveAt(0);
                            _entries.Add(parsed);
                        }
                    }
                    catch (JsonException)
                    {
                        // Skip malformed historical line without crashing startup
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _writeFailureCount++;
            _lastWriteError = $"HYDRATE_ERROR:{ex.GetType().Name}: {RedactSecrets(ex.Message)}";
            Console.Error.WriteLine($"[AUDIT-HYDRATE-ERROR] {_lastWriteError}");
        }
    }

    private void RotateIfNeeded_NoLock(string activePath, GatewayAuthOptions opts, int incomingBytes)
    {
        long maxFileBytes = Math.Max(4096, opts.MaxAuditFileBytes);
        if (!File.Exists(activePath))
            return;

        var fi = new FileInfo(activePath);
        if (fi.Length + incomingBytes <= maxFileBytes)
            return;

        string dir = Path.GetDirectoryName(activePath) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(activePath);
        string ext = Path.GetExtension(activePath);
        string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff");
        string rotatedPath = Path.Combine(dir, $"{stem}.{stamp}.{_rotationCount + 1}{ext}");

        File.Move(activePath, rotatedPath, overwrite: false);
        _rotationCount++;
    }

    private static void EnforceRetentionAndDiskCap_NoLock(string activePath, GatewayAuthOptions opts)
    {
        int maxRetained = Math.Max(0, opts.MaxRetainedAuditFiles);
        long maxTotalBytes = Math.Max(8192, opts.MaxTotalAuditBytes);

        var rotated = ListRotatedFiles(activePath)
            .OrderBy(f => f.LastWriteTimeUtc)
            .ToList();

        // Enforce file count limit
        while (rotated.Count > maxRetained)
        {
            var oldest = rotated[0];
            oldest.Delete();
            rotated.RemoveAt(0);
        }

        // Enforce total disk-space cap across active + rotated files
        long activeSize = File.Exists(activePath) ? new FileInfo(activePath).Length : 0;
        long totalSize = activeSize + rotated.Sum(f => f.Length);
        while (totalSize > maxTotalBytes && rotated.Count > 0)
        {
            var oldest = rotated[0];
            totalSize -= oldest.Length;
            oldest.Delete();
            rotated.RemoveAt(0);
        }
    }

    private static IEnumerable<FileInfo> ListRotatedFiles(string activePath)
    {
        string? dir = Path.GetDirectoryName(activePath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return Array.Empty<FileInfo>();

        string stem = Path.GetFileNameWithoutExtension(activePath);
        string ext = Path.GetExtension(activePath);
        string activeName = Path.GetFileName(activePath);

        return new DirectoryInfo(dir)
            .EnumerateFiles($"{stem}.*{ext}", SearchOption.TopDirectoryOnly)
            .Where(f => !string.Equals(f.Name, activeName, StringComparison.OrdinalIgnoreCase));
    }
}
