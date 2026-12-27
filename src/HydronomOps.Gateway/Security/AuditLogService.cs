using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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
    bool LocalAutonomyVetoStillApplies);

public interface IAuditLogService
{
    void Record(AuditLogEntry entry);
    IReadOnlyList<AuditLogEntry> GetRecent(int maxCount = 200);
    int Count { get; }
}

/// <summary>
/// Thread-safe structured audit log recording every command/privileged access decision
/// (both ALLOWED and DENIED) in memory and persistently as append-only NDJSON when configured.
/// </summary>
public sealed class AuditLogService : IAuditLogService
{
    private const int MaxInMemoryEntries = 10_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _gate = new();
    private readonly List<AuditLogEntry> _entries = new();
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;

    public AuditLogService(IOptionsMonitor<GatewayAuthOptions> options)
    {
        _options = options;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public void Record(AuditLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_gate)
        {
            if (_entries.Count >= MaxInMemoryEntries)
                _entries.RemoveAt(0);
            _entries.Add(entry);

            var filePath = _options.CurrentValue.AuditLogFilePath;
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                var fullPath = Path.GetFullPath(filePath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);

                var line = JsonSerializer.Serialize(entry, JsonOptions) + "\n";
                File.AppendAllText(fullPath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
    }

    public IReadOnlyList<AuditLogEntry> GetRecent(int maxCount = 200)
    {
        int clamped = Math.Clamp(maxCount, 1, MaxInMemoryEntries);
        lock (_gate)
        {
            int skip = Math.Max(0, _entries.Count - clamped);
            return _entries.Skip(skip).ToArray();
        }
    }
}
