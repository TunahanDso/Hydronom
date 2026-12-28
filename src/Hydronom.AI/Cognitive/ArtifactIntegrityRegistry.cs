using System.Security.Cryptography;
using System.Text;

namespace Hydronom.AI.Cognitive;

public enum ArtifactVerificationStatus
{
    Verified = 0,
    QuarantinedHashMismatch = 1,
    QuarantinedMissingFile = 2,
    RejectedSelfApproval = 3
}

public sealed record ArtifactManifestEntry(
    string ArtifactId,
    string Version,
    string Kind,
    string RelativePath,
    string ExpectedSha256,
    string ProposedBy,
    string ApprovedBy,
    DateTimeOffset RegisteredUtc);

public sealed record ArtifactVerificationResult(
    ArtifactVerificationStatus Status,
    string ArtifactId,
    string? ActualSha256,
    string Reason);

public enum DatasetPartition
{
    Train = 0,
    Tune = 1,
    LockedTest = 2
}

public sealed record DatasetSampleRecord(
    string SampleId,
    string RunFamilyId,
    DatasetPartition Partition,
    double FeatureWindowEndTimeSeconds,
    double LabelTargetTimeSeconds);

public sealed record DatasetSplitAuditResult(
    bool IsClean,
    IReadOnlyList<string> LeakedRunFamilyIds,
    IReadOnlyList<string> TemporalLeakageSampleIds,
    string Summary);

/// <summary>
/// Content-addressed model &amp; dataset ledger with real SHA-256 verification, quarantine on single-byte
/// tampering, version rollback, and strict no-self-approval governance (HYD-F11-01 / HYD-A01).
/// </summary>
public sealed class ContentAddressedArtifactRegistry
{
    private readonly Dictionary<string, Stack<ArtifactManifestEntry>> _versionsByArtifact = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _quarantinedArtifactIds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> QuarantinedArtifacts => _quarantinedArtifactIds;

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public ArtifactVerificationResult RegisterAndVerify(ArtifactManifestEntry entry, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Strict no-self-approval rule (HYD-F11-01).
        if (string.IsNullOrWhiteSpace(entry.ProposedBy) ||
            string.IsNullOrWhiteSpace(entry.ApprovedBy) ||
            string.Equals(entry.ProposedBy.Trim(), entry.ApprovedBy.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _quarantinedArtifactIds.Add(entry.ArtifactId);
            return new ArtifactVerificationResult(
                ArtifactVerificationStatus.RejectedSelfApproval,
                entry.ArtifactId,
                null,
                "Self-approval is strictly forbidden; ProposedBy and ApprovedBy must be distinct identities.");
        }

        string fullPath = Path.Combine(baseDirectory, entry.RelativePath);
        if (!File.Exists(fullPath))
        {
            _quarantinedArtifactIds.Add(entry.ArtifactId);
            return new ArtifactVerificationResult(
                ArtifactVerificationStatus.QuarantinedMissingFile,
                entry.ArtifactId,
                null,
                $"Artifact file missing: '{fullPath}'.");
        }

        string actualHash = ComputeFileSha256(fullPath);
        if (!string.Equals(actualHash, entry.ExpectedSha256?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _quarantinedArtifactIds.Add(entry.ArtifactId);
            return new ArtifactVerificationResult(
                ArtifactVerificationStatus.QuarantinedHashMismatch,
                entry.ArtifactId,
                actualHash,
                $"SHA-256 tamper/corruption detected for '{entry.ArtifactId}': expected '{entry.ExpectedSha256}', actual '{actualHash}'. Quarantined.");
        }

        _quarantinedArtifactIds.Remove(entry.ArtifactId);
        if (!_versionsByArtifact.TryGetValue(entry.ArtifactId, out var stack))
        {
            stack = new Stack<ArtifactManifestEntry>();
            _versionsByArtifact[entry.ArtifactId] = stack;
        }

        stack.Push(entry);
        return new ArtifactVerificationResult(
            ArtifactVerificationStatus.Verified,
            entry.ArtifactId,
            actualHash,
            $"Artifact '{entry.ArtifactId}' v{entry.Version} verified against SHA-256.");
    }

    public ArtifactManifestEntry? GetActive(string artifactId) =>
        _versionsByArtifact.TryGetValue(artifactId, out var stack) && stack.Count > 0 ? stack.Peek() : null;

    public ArtifactManifestEntry? Rollback(string artifactId)
    {
        if (!_versionsByArtifact.TryGetValue(artifactId, out var stack) || stack.Count <= 1)
        {
            return null;
        }

        stack.Pop();
        return stack.Peek();
    }

    /// <summary>
    /// Verifies that Train / Tune / LockedTest partitions are disjoint by run-family ID
    /// (adjacent frames from the same route NEVER leak across splits) and that label timestamps
    /// strictly follow feature window end times (HYD-A01).
    /// </summary>
    public static DatasetSplitAuditResult AuditDatasetSplits(IEnumerable<DatasetSampleRecord> samples)
    {
        var partitionsByRunFamily = new Dictionary<string, HashSet<DatasetPartition>>(StringComparer.OrdinalIgnoreCase);
        var temporalLeaks = new List<string>();

        foreach (var s in samples)
        {
            if (!partitionsByRunFamily.TryGetValue(s.RunFamilyId, out var set))
            {
                set = new HashSet<DatasetPartition>();
                partitionsByRunFamily[s.RunFamilyId] = set;
            }

            set.Add(s.Partition);

            if (s.LabelTargetTimeSeconds <= s.FeatureWindowEndTimeSeconds)
            {
                temporalLeaks.Add(s.SampleId);
            }
        }

        var leakedFamilies = partitionsByRunFamily
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        bool clean = leakedFamilies.Length == 0 && temporalLeaks.Count == 0;
        return new DatasetSplitAuditResult(
            IsClean: clean,
            LeakedRunFamilyIds: leakedFamilies,
            TemporalLeakageSampleIds: temporalLeaks,
            Summary: clean
                ? "Dataset split audit passed: zero run-family leakage and zero future-label leakage."
                : $"Dataset split leakage detected: {leakedFamilies.Length} run-family leak(s), {temporalLeaks.Count} temporal leak(s).");
    }
}
