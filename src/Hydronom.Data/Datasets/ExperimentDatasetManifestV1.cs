using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Data.Datasets;

public enum DatasetSplitKind
{
    Train = 0,
    Validation = 1,
    Test = 2
}

public enum DatasetSplitGroupingMode
{
    /// <summary>Each run archive is an atomic unit (never split across train/val/test).</summary>
    RunId = 0,

    /// <summary>All runs sharing the same (ScenarioId, VehicleId) pair stay in the same split.</summary>
    ScenarioAndVehicle = 1,

    /// <summary>All runs sharing the same ProfileDigest stay in the same split.</summary>
    ProfileDigest = 2
}

public sealed record DatasetSplitPolicy(
    double TrainRatio,
    double ValidationRatio,
    double TestRatio,
    ulong SplitSeed,
    DatasetSplitGroupingMode GroupingMode = DatasetSplitGroupingMode.RunId)
{
    public void Validate()
    {
        if (!double.IsFinite(TrainRatio) || !double.IsFinite(ValidationRatio) || !double.IsFinite(TestRatio))
            throw new ArgumentOutOfRangeException(nameof(TrainRatio), "Split ratios must be finite numbers.");
        if (TrainRatio <= 0.0 || ValidationRatio < 0.0 || TestRatio < 0.0)
            throw new ArgumentOutOfRangeException(nameof(TrainRatio), "TrainRatio must be > 0 and Validation/Test ratios must be >= 0.");

        double sum = TrainRatio + ValidationRatio + TestRatio;
        if (Math.Abs(sum - 1.0) > 1e-9)
            throw new ArgumentOutOfRangeException(nameof(TrainRatio), $"Split ratios must sum to 1.0 (got {sum:G17}).");
    }
}

public sealed record ExperimentRunReference(
    string RunId,
    string VehicleId,
    string ProfileId,
    string ProfileDigest,
    string ScenarioId,
    string ScenarioDigest,
    string ArchiveManifestDigestSha256,
    ulong RandomSeed,
    long FrameCount,
    long EventCount,
    long DecisionCount,
    string GroupKey,
    DatasetSplitKind Split,
    string ArchiveReferencePath,
    IReadOnlyDictionary<string, string> Tags);

public sealed record DatasetSplitCounts(
    int TrainRuns,
    int ValidationRuns,
    int TestRuns,
    long TrainFrames,
    long ValidationFrames,
    long TestFrames);

public sealed record DatasetIntegrityReport(
    bool IsValid,
    bool DigestValid,
    bool IsLeakFree,
    IReadOnlyList<string> Violations);

/// <summary>
/// Immutable, SHA-256 verified manifest grouping multiple verified <c>HydronomRunArchive</c>
/// runs into a deterministic, leak-free train/validation/test experiment dataset (HYD-F13-03).
/// </summary>
public sealed record ExperimentDatasetManifestV1
{
    public const int CurrentSchemaVersion = 1;
    public const string CurrentSchemaId = "hydronom.experiment_dataset.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string DatasetId { get; init; }
    public required string ExperimentName { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required DatasetSplitPolicy SplitPolicy { get; init; }
    public required DatasetSplitCounts SplitCounts { get; init; }
    public required IReadOnlyList<ExperimentRunReference> Runs { get; init; }
    public required IReadOnlyDictionary<string, string> Tags { get; init; }
    public required string DatasetDigestSha256 { get; init; }

    public string ComputeCanonicalDigest()
    {
        var canonical = this with { DatasetDigestSha256 = string.Empty };
        var json = JsonSerializer.Serialize(canonical, ExperimentDatasetJson.CanonicalOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    public bool IsDigestValid()
    {
        if (SchemaVersion != CurrentSchemaVersion ||
            !string.Equals(SchemaId, CurrentSchemaId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(DatasetDigestSha256))
        {
            return false;
        }

        return string.Equals(ComputeCanonicalDigest(), DatasetDigestSha256, StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ExperimentRunReference> GetSplit(DatasetSplitKind split) =>
        Runs.Where(r => r.Split == split).ToArray();
}

internal static class ExperimentDatasetJson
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
