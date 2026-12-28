using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Core.Vehicles;

namespace Hydronom.Data.Versioning;

public enum ParameterChangeKind
{
    Added = 0,
    Removed = 1,
    Modified = 2
}

public sealed record VehicleConfigParameterDiff(
    string ParameterPath,
    ParameterChangeKind ChangeKind,
    string? OldValue,
    string? NewValue);

public sealed record VehicleProfileRevisionRecord(
    int RevisionIndex,
    string ProfileId,
    string VehicleId,
    string ProfileDigestSha256,
    string? ParentProfileDigestSha256,
    DateTime RecordedUtc,
    string Author,
    string ChangeNote,
    string CanonicalProfileJson,
    IReadOnlyList<VehicleConfigParameterDiff> DiffsFromParent);

public sealed record VehicleConfigurationHistoryLedgerV1
{
    public const int CurrentSchemaVersion = 1;
    public const string CurrentSchemaId = "hydronom.vehicle_config_history.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string ProfileId { get; init; }
    public required IReadOnlyList<VehicleProfileRevisionRecord> Revisions { get; init; }
    public required string LedgerDigestSha256 { get; init; }

    public string ComputeCanonicalDigest()
    {
        var canonical = this with { LedgerDigestSha256 = string.Empty };
        var json = JsonSerializer.Serialize(canonical, VehicleConfigHistoryJson.CanonicalOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    public bool IsDigestValid()
    {
        if (SchemaVersion != CurrentSchemaVersion ||
            !string.Equals(SchemaId, CurrentSchemaId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(LedgerDigestSha256))
        {
            return false;
        }

        return string.Equals(ComputeCanonicalDigest(), LedgerDigestSha256, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Tracks immutable, SHA-256 verified revisions of a <see cref="VehicleProfile"/> and computes
/// deterministic structural parameter diffs between any two revisions (HYD-F13-03).
/// </summary>
public sealed class VehicleConfigurationHistoryStore
{
    private readonly List<VehicleProfileRevisionRecord> _revisions = new();

    public VehicleConfigurationHistoryStore(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("ProfileId is required.", nameof(profileId));
        ProfileId = profileId.Trim();
    }

    private VehicleConfigurationHistoryStore(string profileId, IEnumerable<VehicleProfileRevisionRecord> revisions)
    {
        ProfileId = profileId;
        _revisions.AddRange(revisions);
    }

    public string ProfileId { get; }
    public IReadOnlyList<VehicleProfileRevisionRecord> Revisions => _revisions;
    public VehicleProfileRevisionRecord? Latest => _revisions.Count > 0 ? _revisions[^1] : null;

    /// <summary>
    /// Validates the profile via <see cref="VehicleProfileValidator.ValidateAndThrow"/>, canonicalizes it,
    /// computes structural diffs from the previous revision, and appends a new revision record.
    /// Returns <paramref name="wasUnchanged"/> = true without duplicating if identical to Latest.
    /// </summary>
    public VehicleProfileRevisionRecord RecordRevision(
        VehicleProfile profile,
        DateTime recordedUtc,
        string author,
        string changeNote,
        out bool wasUnchanged)
    {
        ArgumentNullException.ThrowIfNull(profile);
        VehicleProfileValidator.ValidateAndThrow(profile);

        if (!string.Equals(profile.ProfileId.Trim(), ProfileId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"ProfileId mismatch: store tracks '{ProfileId}' but received '{profile.ProfileId}'.");
        }

        if (recordedUtc == default || recordedUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("recordedUtc must be a valid UTC timestamp.", nameof(recordedUtc));
        if (string.IsNullOrWhiteSpace(author))
            throw new ArgumentException("Author is required.", nameof(author));
        if (string.IsNullOrWhiteSpace(changeNote))
            throw new ArgumentException("ChangeNote is required.", nameof(changeNote));

        string canonicalJson = SerializeCanonicalProfile(profile);
        string digest = ComputeSha256Hex(canonicalJson);

        if (_revisions.Count > 0)
        {
            var latest = _revisions[^1];
            if (recordedUtc < latest.RecordedUtc)
                throw new InvalidOperationException("Revision timestamp cannot regress below previous revision UTC.");

            if (string.Equals(latest.ProfileDigestSha256, digest, StringComparison.OrdinalIgnoreCase))
            {
                wasUnchanged = true;
                return latest;
            }
        }

        IReadOnlyList<VehicleConfigParameterDiff> diffs = _revisions.Count == 0
            ? Array.Empty<VehicleConfigParameterDiff>()
            : ComputeJsonDiffs(_revisions[^1].CanonicalProfileJson, canonicalJson);

        var record = new VehicleProfileRevisionRecord(
            RevisionIndex: _revisions.Count + 1,
            ProfileId: profile.ProfileId.Trim(),
            VehicleId: profile.VehicleId.Trim(),
            ProfileDigestSha256: digest,
            ParentProfileDigestSha256: _revisions.Count > 0 ? _revisions[^1].ProfileDigestSha256 : null,
            RecordedUtc: recordedUtc,
            Author: author.Trim(),
            ChangeNote: changeNote.Trim(),
            CanonicalProfileJson: canonicalJson,
            DiffsFromParent: diffs);

        _revisions.Add(record);
        wasUnchanged = false;
        return record;
    }

    public IReadOnlyList<VehicleConfigParameterDiff> DiffRevisions(string fromDigestSha256, string toDigestSha256)
    {
        var from = FindByDigest(fromDigestSha256)
            ?? throw new KeyNotFoundException($"Revision digest '{fromDigestSha256}' not found in history for '{ProfileId}'.");
        var to = FindByDigest(toDigestSha256)
            ?? throw new KeyNotFoundException($"Revision digest '{toDigestSha256}' not found in history for '{ProfileId}'.");

        return ComputeJsonDiffs(from.CanonicalProfileJson, to.CanonicalProfileJson);
    }

    public VehicleProfileRevisionRecord? FindByDigest(string digestSha256)
    {
        if (string.IsNullOrWhiteSpace(digestSha256))
            return null;
        return _revisions.FirstOrDefault(r =>
            string.Equals(r.ProfileDigestSha256, digestSha256.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public VehicleConfigurationHistoryLedgerV1 ExportLedger()
    {
        var draft = new VehicleConfigurationHistoryLedgerV1
        {
            SchemaVersion = VehicleConfigurationHistoryLedgerV1.CurrentSchemaVersion,
            SchemaId = VehicleConfigurationHistoryLedgerV1.CurrentSchemaId,
            ProfileId = ProfileId,
            Revisions = _revisions.ToArray(),
            LedgerDigestSha256 = string.Empty
        };

        return draft with { LedgerDigestSha256 = draft.ComputeCanonicalDigest() };
    }

    public string SaveToFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("filePath is required.", nameof(filePath));

        var fullPath = Path.GetFullPath(filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var ledger = ExportLedger();
        var json = JsonSerializer.Serialize(ledger, VehicleConfigHistoryJson.PrettyOptions);
        File.WriteAllText(fullPath, json, Encoding.UTF8);
        return ledger.LedgerDigestSha256;
    }

    public static VehicleConfigurationHistoryStore LoadAndVerifyFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("filePath is required.", nameof(filePath));
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Configuration history ledger file not found: '{filePath}'.", filePath);

        VehicleConfigurationHistoryLedgerV1 ledger;
        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            ledger = JsonSerializer.Deserialize<VehicleConfigurationHistoryLedgerV1>(json, VehicleConfigHistoryJson.PrettyOptions)
                ?? throw new InvalidDataException("History ledger deserialized to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"History ledger JSON is malformed: {ex.Message}", ex);
        }

        if (!ledger.IsDigestValid())
            throw new InvalidDataException("CONFIG_HISTORY_TAMPERED: Ledger SHA-256 digest verification failed.");

        string? expectedParent = null;
        for (int i = 0; i < ledger.Revisions.Count; i++)
        {
            var rev = ledger.Revisions[i];
            if (rev.RevisionIndex != i + 1)
                throw new InvalidDataException($"Non-sequential revision index at position {i}: expected {i + 1}, got {rev.RevisionIndex}.");

            string actualProfileDigest = ComputeSha256Hex(rev.CanonicalProfileJson);
            if (!string.Equals(actualProfileDigest, rev.ProfileDigestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"CONFIG_HISTORY_TAMPERED: Revision {rev.RevisionIndex} profile digest mismatch.");

            if (!string.Equals(rev.ParentProfileDigestSha256, expectedParent, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"CONFIG_HISTORY_CHAIN_BROKEN: Revision {rev.RevisionIndex} parent digest mismatch.");

            expectedParent = rev.ProfileDigestSha256;
        }

        return new VehicleConfigurationHistoryStore(ledger.ProfileId, ledger.Revisions);
    }

    public static string SerializeCanonicalProfile(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var rawJson = JsonSerializer.Serialize(profile, VehicleConfigHistoryJson.CanonicalOptions);
        using var doc = JsonDocument.Parse(rawJson);
        return WriteSortedCanonicalJson(doc.RootElement);
    }

    public static IReadOnlyList<VehicleConfigParameterDiff> ComputeJsonDiffs(string previousJson, string currentJson)
    {
        using var prevDoc = JsonDocument.Parse(previousJson);
        using var currDoc = JsonDocument.Parse(currentJson);

        var prevFlat = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var currFlat = new SortedDictionary<string, string>(StringComparer.Ordinal);

        FlattenElement(prevDoc.RootElement, string.Empty, prevFlat);
        FlattenElement(currDoc.RootElement, string.Empty, currFlat);

        var allKeys = prevFlat.Keys.Union(currFlat.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal);
        var diffs = new List<VehicleConfigParameterDiff>();

        foreach (var key in allKeys)
        {
            bool inPrev = prevFlat.TryGetValue(key, out var oldVal);
            bool inCurr = currFlat.TryGetValue(key, out var newVal);

            if (!inPrev && inCurr)
            {
                diffs.Add(new VehicleConfigParameterDiff(key, ParameterChangeKind.Added, null, newVal));
            }
            else if (inPrev && !inCurr)
            {
                diffs.Add(new VehicleConfigParameterDiff(key, ParameterChangeKind.Removed, oldVal, null));
            }
            else if (inPrev && inCurr && !string.Equals(oldVal, newVal, StringComparison.Ordinal))
            {
                diffs.Add(new VehicleConfigParameterDiff(key, ParameterChangeKind.Modified, oldVal, newVal));
            }
        }

        return diffs;
    }

    private static void FlattenElement(JsonElement element, string prefix, IDictionary<string, string> target)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    var next = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
                    FlattenElement(prop.Value, next, target);
                }
                break;

            case JsonValueKind.Array:
                int idx = 0;
                foreach (var item in element.EnumerateArray())
                {
                    var next = $"{prefix}[{idx}]";
                    FlattenElement(item, next, target);
                    idx++;
                }
                if (idx == 0 && !string.IsNullOrEmpty(prefix))
                    target[prefix] = "[]";
                break;

            default:
                target[prefix] = element.GetRawText();
                break;
        }
    }

    private static string WriteSortedCanonicalJson(JsonElement root)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
        {
            WriteElementSorted(writer, root);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteElementSorted(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteElementSorted(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteElementSorted(writer, item);
                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static string ComputeSha256Hex(string utf8Text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(utf8Text))).ToLowerInvariant();
}

internal static class VehicleConfigHistoryJson
{
    public static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };
}
