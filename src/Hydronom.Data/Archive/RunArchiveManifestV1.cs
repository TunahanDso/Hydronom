using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Data.Archive;

public sealed record RunArchiveFileDigest(
    long SizeBytes,
    string Sha256Hex);

public sealed record RunArchiveMetadata(
    string RunId,
    string VehicleId,
    string ProfileId,
    string ProfileDigest,
    string ScenarioId,
    string ScenarioDigest,
    string GitCommitSha,
    string SoftwareVersion,
    ulong RandomSeed,
    ClockDomainV1 ClockDomain,
    DateTime CreatedUtc,
    IReadOnlyDictionary<string, string>? Tags = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RunId))
            throw new ArgumentException("RunId is required.", nameof(RunId));
        if (string.IsNullOrWhiteSpace(VehicleId))
            throw new ArgumentException("VehicleId is required.", nameof(VehicleId));
        if (string.IsNullOrWhiteSpace(ProfileId))
            throw new ArgumentException("ProfileId is required.", nameof(ProfileId));
        if (string.IsNullOrWhiteSpace(ProfileDigest))
            throw new ArgumentException("ProfileDigest is required.", nameof(ProfileDigest));
        if (string.IsNullOrWhiteSpace(ScenarioId))
            throw new ArgumentException("ScenarioId is required.", nameof(ScenarioId));
        if (string.IsNullOrWhiteSpace(ScenarioDigest))
            throw new ArgumentException("ScenarioDigest is required.", nameof(ScenarioDigest));
        if (string.IsNullOrWhiteSpace(GitCommitSha))
            throw new ArgumentException("GitCommitSha is required.", nameof(GitCommitSha));
        if (string.IsNullOrWhiteSpace(SoftwareVersion))
            throw new ArgumentException("SoftwareVersion is required.", nameof(SoftwareVersion));
        if (CreatedUtc == default || CreatedUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("CreatedUtc must be a valid UTC DateTime.", nameof(CreatedUtc));
    }
}

public sealed record RunArchiveEventRecord(
    long Sequence,
    DateTime TimestampUtc,
    string Category,
    string Severity,
    string Code,
    string Message,
    string? DataJson = null);

public sealed record RunArchiveDecisionRecord(
    long Sequence,
    DateTime TimestampUtc,
    long TaskRevision,
    long WorldRevision,
    string DecisionSource,
    string Summary,
    bool Allowed,
    string ReasonCode,
    string? PayloadJson = null);

/// <summary>
/// Immutable SHA-256 verified manifest for HydronomRunArchive v1.
/// </summary>
public sealed record RunArchiveManifestV1
{
    public const int CurrentSchemaVersion = 1;
    public const string CurrentSchemaId = "hydronom.run_archive.v1";

    public const string ManifestFileName = "manifest.json";
    public const string TelemetryStreamFileName = "telemetry.ndjson";
    public const string TelemetryIndexFileName = "telemetry.index.bin";
    public const string EventsStreamFileName = "events.ndjson";
    public const string DecisionsStreamFileName = "decisions.ndjson";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string RunId { get; init; }
    public required string VehicleId { get; init; }
    public required string ProfileId { get; init; }
    public required string ProfileDigest { get; init; }
    public required string ScenarioId { get; init; }
    public required string ScenarioDigest { get; init; }
    public required string GitCommitSha { get; init; }
    public required string SoftwareVersion { get; init; }
    public required ulong RandomSeed { get; init; }
    public required ClockDomainV1 ClockDomain { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required DateTime SealedUtc { get; init; }
    public required long FrameCount { get; init; }
    public required long EventCount { get; init; }
    public required long DecisionCount { get; init; }
    public DateTime? FirstTimestampUtc { get; init; }
    public DateTime? LastTimestampUtc { get; init; }
    public required IReadOnlyDictionary<string, string> Tags { get; init; }
    public required IReadOnlyDictionary<string, RunArchiveFileDigest> Files { get; init; }
    public required string ManifestDigestSha256 { get; init; }

    public string ComputeCanonicalManifestDigest()
    {
        var canonical = this with { ManifestDigestSha256 = string.Empty };
        var json = JsonSerializer.Serialize(canonical, RunArchiveJson.CanonicalOptions);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public bool IsDigestValid()
    {
        if (SchemaVersion != CurrentSchemaVersion ||
            !string.Equals(SchemaId, CurrentSchemaId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(ManifestDigestSha256))
        {
            return false;
        }

        var expected = ComputeCanonicalManifestDigest();
        return string.Equals(expected, ManifestDigestSha256, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class RunArchiveJson
{
    public static readonly JsonSerializerOptions NdjsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}
