using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Data.Archive;

namespace Hydronom.Data.Datasets;

/// <summary>
/// Builds, verifies, persists, and exports deterministic leak-free experiment datasets
/// from SHA-256 verified <see cref="HydronomRunArchiveReader"/> bundles (HYD-F13-03).
/// </summary>
public static class ExperimentDatasetBuilder
{
    /// <summary>
    /// Opens and integrity-verifies every input archive, rejects duplicates or tampered archives,
    /// performs deterministic group-level leak-free train/val/test assignment independent of input
    /// enumeration order, and emits a SHA-256 sealed <see cref="ExperimentDatasetManifestV1"/>.
    /// </summary>
    public static ExperimentDatasetManifestV1 BuildFromArchives(
        string datasetId,
        string experimentName,
        IEnumerable<string> archiveDirectories,
        DatasetSplitPolicy splitPolicy,
        DateTime createdUtc,
        string? baseDirectoryForRelativePaths = null,
        IReadOnlyDictionary<string, string>? tags = null)
    {
        if (string.IsNullOrWhiteSpace(datasetId))
            throw new ArgumentException("datasetId is required.", nameof(datasetId));
        if (string.IsNullOrWhiteSpace(experimentName))
            throw new ArgumentException("experimentName is required.", nameof(experimentName));
        ArgumentNullException.ThrowIfNull(archiveDirectories);
        ArgumentNullException.ThrowIfNull(splitPolicy);
        splitPolicy.Validate();

        if (createdUtc == default || createdUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("createdUtc must be a valid UTC timestamp.", nameof(createdUtc));

        var dirList = archiveDirectories.ToList();
        if (dirList.Count == 0)
            throw new ArgumentException("At least one run archive directory is required.", nameof(archiveDirectories));

        var loadedRuns = new List<(RunArchiveManifestV1 Manifest, string ReferencePath, string GroupKey)>(dirList.Count);
        var seenRunIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var dir in dirList)
        {
            using var reader = HydronomRunArchiveReader.Open(dir);
            var m = reader.Manifest;

            if (!seenRunIds.Add(m.RunId))
                throw new InvalidOperationException($"DUPLICATE_RUN_ID: Run '{m.RunId}' appears more than once in dataset '{datasetId}'.");

            string refPath = ResolveNormalizedReferencePath(reader.ArchiveDirectory, baseDirectoryForRelativePaths);
            string groupKey = ComputeGroupKey(m, splitPolicy.GroupingMode);
            loadedRuns.Add((m, refPath, groupKey));
        }

        // Canonical deterministic ordering of groups using SHA-256(seed || groupKey),
        // completely independent of filesystem enumeration order or caller list order.
        var distinctGroups = loadedRuns
            .Select(r => r.GroupKey)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => ComputeSplitOrderHash(splitPolicy.SplitSeed, k))
            .ThenBy(k => k, StringComparer.Ordinal)
            .ToList();

        var groupAssignments = AssignGroupsToSplits(distinctGroups, splitPolicy);

        // Emit runs in canonical RunId order so manifest digest is 100% invariant to caller input order.
        var orderedReferences = loadedRuns
            .OrderBy(r => r.Manifest.RunId, StringComparer.Ordinal)
            .Select(r => new ExperimentRunReference(
                RunId: r.Manifest.RunId,
                VehicleId: r.Manifest.VehicleId,
                ProfileId: r.Manifest.ProfileId,
                ProfileDigest: r.Manifest.ProfileDigest,
                ScenarioId: r.Manifest.ScenarioId,
                ScenarioDigest: r.Manifest.ScenarioDigest,
                ArchiveManifestDigestSha256: r.Manifest.ManifestDigestSha256,
                RandomSeed: r.Manifest.RandomSeed,
                FrameCount: r.Manifest.FrameCount,
                EventCount: r.Manifest.EventCount,
                DecisionCount: r.Manifest.DecisionCount,
                GroupKey: r.GroupKey,
                Split: groupAssignments[r.GroupKey],
                ArchiveReferencePath: r.ReferencePath,
                Tags: new SortedDictionary<string, string>(
                    r.Manifest.Tags.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                    StringComparer.Ordinal)))
            .ToArray();

        var splitCounts = new DatasetSplitCounts(
            TrainRuns: orderedReferences.Count(r => r.Split == DatasetSplitKind.Train),
            ValidationRuns: orderedReferences.Count(r => r.Split == DatasetSplitKind.Validation),
            TestRuns: orderedReferences.Count(r => r.Split == DatasetSplitKind.Test),
            TrainFrames: orderedReferences.Where(r => r.Split == DatasetSplitKind.Train).Sum(r => r.FrameCount),
            ValidationFrames: orderedReferences.Where(r => r.Split == DatasetSplitKind.Validation).Sum(r => r.FrameCount),
            TestFrames: orderedReferences.Where(r => r.Split == DatasetSplitKind.Test).Sum(r => r.FrameCount));

        var sortedTags = tags is null
            ? new SortedDictionary<string, string>(StringComparer.Ordinal)
            : new SortedDictionary<string, string>(
                tags.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                StringComparer.Ordinal);

        var draft = new ExperimentDatasetManifestV1
        {
            SchemaVersion = ExperimentDatasetManifestV1.CurrentSchemaVersion,
            SchemaId = ExperimentDatasetManifestV1.CurrentSchemaId,
            DatasetId = datasetId.Trim(),
            ExperimentName = experimentName.Trim(),
            CreatedUtc = createdUtc,
            SplitPolicy = splitPolicy,
            SplitCounts = splitCounts,
            Runs = orderedReferences,
            Tags = sortedTags,
            DatasetDigestSha256 = string.Empty
        };

        return draft with { DatasetDigestSha256 = draft.ComputeCanonicalDigest() };
    }

    public static DatasetIntegrityReport VerifyDataset(ExperimentDatasetManifestV1 manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var violations = new List<string>();

        bool digestValid = manifest.IsDigestValid();
        if (!digestValid)
            violations.Add("DATASET_DIGEST_MISMATCH");

        bool leakFree = true;
        var seenRunIds = new HashSet<string>(StringComparer.Ordinal);
        var groupSplitMap = new Dictionary<string, DatasetSplitKind>(StringComparer.Ordinal);

        foreach (var run in manifest.Runs)
        {
            if (!seenRunIds.Add(run.RunId))
            {
                leakFree = false;
                violations.Add($"DUPLICATE_RUN_ID:{run.RunId}");
            }

            if (groupSplitMap.TryGetValue(run.GroupKey, out var existingSplit))
            {
                if (existingSplit != run.Split)
                {
                    leakFree = false;
                    violations.Add($"GROUP_SPLIT_LEAKAGE:{run.GroupKey}({existingSplit}!={run.Split})");
                }
            }
            else
            {
                groupSplitMap[run.GroupKey] = run.Split;
            }
        }

        if (manifest.SplitCounts.TrainRuns != manifest.Runs.Count(r => r.Split == DatasetSplitKind.Train) ||
            manifest.SplitCounts.ValidationRuns != manifest.Runs.Count(r => r.Split == DatasetSplitKind.Validation) ||
            manifest.SplitCounts.TestRuns != manifest.Runs.Count(r => r.Split == DatasetSplitKind.Test))
        {
            violations.Add("SPLIT_COUNT_METADATA_MISMATCH");
        }

        return new DatasetIntegrityReport(
            IsValid: violations.Count == 0,
            DigestValid: digestValid,
            IsLeakFree: leakFree,
            Violations: violations);
    }

    public static void SaveManifest(ExperimentDatasetManifestV1 manifest, string filePath)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("filePath is required.", nameof(filePath));

        var report = VerifyDataset(manifest);
        if (!report.IsValid)
            throw new InvalidOperationException($"Cannot save invalid dataset manifest: {string.Join(", ", report.Violations)}");

        var fullPath = Path.GetFullPath(filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(manifest, ExperimentDatasetJson.PrettyOptions);
        File.WriteAllText(fullPath, json, Encoding.UTF8);
    }

    public static ExperimentDatasetManifestV1 LoadAndVerifyManifest(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("filePath is required.", nameof(filePath));
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Experiment dataset manifest not found: '{filePath}'.", filePath);

        ExperimentDatasetManifestV1 manifest;
        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            manifest = JsonSerializer.Deserialize<ExperimentDatasetManifestV1>(json, ExperimentDatasetJson.PrettyOptions)
                ?? throw new InvalidDataException("Dataset manifest deserialized to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Dataset manifest JSON is malformed: {ex.Message}", ex);
        }

        var report = VerifyDataset(manifest);
        if (!report.IsValid)
            throw new InvalidDataException($"DATASET_INTEGRITY_FAILED: {string.Join(", ", report.Violations)}");

        return manifest;
    }

    private static string ResolveNormalizedReferencePath(string fullArchivePath, string? baseDir)
    {
        if (string.IsNullOrWhiteSpace(baseDir))
            return Path.GetFileName(fullArchivePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        var rel = Path.GetRelativePath(Path.GetFullPath(baseDir), fullArchivePath);
        return rel.Replace('\\', '/');
    }

    private static string ComputeGroupKey(RunArchiveManifestV1 manifest, DatasetSplitGroupingMode mode) =>
        mode switch
        {
            DatasetSplitGroupingMode.RunId => $"run:{manifest.RunId}",
            DatasetSplitGroupingMode.ScenarioAndVehicle => $"sv:{manifest.ScenarioId}|{manifest.VehicleId}",
            DatasetSplitGroupingMode.ProfileDigest => $"profile:{manifest.ProfileDigest}",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported grouping mode.")
        };

    private static ulong ComputeSplitOrderHash(ulong seed, string groupKey)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(groupKey);
        byte[] payload = new byte[8 + keyBytes.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(0, 8), seed);
        keyBytes.CopyTo(payload.AsSpan(8));
        byte[] digest = SHA256.HashData(payload);
        return BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, 8));
    }

    private static Dictionary<string, DatasetSplitKind> AssignGroupsToSplits(
        IReadOnlyList<string> orderedGroups,
        DatasetSplitPolicy policy)
    {
        int total = orderedGroups.Count;
        int valTarget = policy.ValidationRatio > 0.0
            ? (int)Math.Round(total * policy.ValidationRatio, MidpointRounding.AwayFromZero)
            : 0;
        int testTarget = policy.TestRatio > 0.0
            ? (int)Math.Round(total * policy.TestRatio, MidpointRounding.AwayFromZero)
            : 0;

        // Guarantee at least 1 group in each requested non-zero split whenever total >= activeSplits,
        // while keeping at least 1 group in Train.
        int activeSplits = 1 + (policy.ValidationRatio > 0.0 ? 1 : 0) + (policy.TestRatio > 0.0 ? 1 : 0);
        if (total >= activeSplits)
        {
            if (policy.ValidationRatio > 0.0 && valTarget == 0) valTarget = 1;
            if (policy.TestRatio > 0.0 && testTarget == 0) testTarget = 1;
        }

        while (valTarget + testTarget >= total && (valTarget > 0 || testTarget > 0))
        {
            if (testTarget >= valTarget && testTarget > 0) testTarget--;
            else if (valTarget > 0) valTarget--;
        }

        int trainCount = total - valTarget - testTarget;
        var map = new Dictionary<string, DatasetSplitKind>(total, StringComparer.Ordinal);
        for (int i = 0; i < total; i++)
        {
            DatasetSplitKind split = i < trainCount
                ? DatasetSplitKind.Train
                : i < trainCount + valTarget
                    ? DatasetSplitKind.Validation
                    : DatasetSplitKind.Test;
            map[orderedGroups[i]] = split;
        }

        return map;
    }
}
