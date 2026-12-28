using System.Text.Json;

namespace Hydronom.Studio.Client.Experiments;

/// <summary>One comparison as the laboratory wrote it. Studio repeats the verdict and never calculates one.</summary>
public sealed record LabComparison(string Group, string Metric, int Pairs, double? Baseline, double? Candidate, double? Difference, double? Low, double? High,
    double? AdjustedP, string Status, string Reason);

/// <summary>
/// The <c>analysis.json</c> of the Hydronom Intelligence Lab. Only the published contract version is read; a newer one is refused
/// by name, so that a changed meaning is never shown under an old heading.
/// </summary>
public sealed record LabReport(string File, string Schema, string Label, string Axis, string Reference, string Candidate, int Runs, int Valid, int Assessed, int Passed,
    int Missions, int Completed, int Issues, IReadOnlyList<LabComparison> Comparisons)
{
    public const string SupportedSchema = "hydronom.lab.v1";
    public const long MaxBytes = 128L * 1024 * 1024;
    private static readonly string[] Verdicts = ["IMPROVED", "DEGRADED", "INCONCLUSIVE", "INVALID_COMPARISON", "INSUFFICIENT_DATA"];

    public static LabReport Load(string file)
    {
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("The report is too large");
        try
        {
            using var stream = System.IO.File.OpenRead(file);
            using var json = JsonDocument.Parse(stream);
            var root = json.RootElement;
            string schema = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schema", out var s) ? s.ToString() : "";
            if (schema != SupportedSchema) throw new InvalidDataException($"Unsupported report '{schema}'. Studio reads {SupportedSchema}.");
            var summary = root.GetProperty("summary");
            var config = root.GetProperty("config");
            int Count(string name) => summary.GetProperty(name).GetInt32();
            string[] levels = config.TryGetProperty("levels", out var l) ? [.. l.EnumerateArray().Select(e => e.ToString())] : [];
            return new(Path.GetFullPath(file), schema, Text(config, "label"), Text(config, "axis"), levels.FirstOrDefault() ?? "", levels.LastOrDefault() ?? "",
                Count("runs"), Count("valid"), Count("assessed"), Count("passed"), Count("missions"), Count("completed"), root.GetProperty("issues").GetArrayLength(),
                [.. root.GetProperty("statistics").EnumerateArray().Select(Read)]);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"The report does not follow {SupportedSchema}: {e.Message}", e);
        }
    }

    private static LabComparison Read(JsonElement e)
    {
        string status = e.GetProperty("status").GetString() ?? "";
        if (!Verdicts.Contains(status)) throw new FormatException($"unknown status '{status}'");
        var group = e.GetProperty("group");
        var interval = e.TryGetProperty("ci", out var ci) && ci.ValueKind == JsonValueKind.Array && ci.GetArrayLength() == 2 ? ci : default;
        return new(group.ValueKind == JsonValueKind.Array ? string.Join(" · ", group.EnumerateArray().Where(p => p.ValueKind != JsonValueKind.Null)) : group.ToString(),
            e.GetProperty("metric").GetString() ?? "", e.TryGetProperty("n", out var n) && n.TryGetInt32(out int pairs) ? pairs : 0, Number(e, "baseline"), Number(e, "candidate"),
            Number(e, "delta"), interval.ValueKind == JsonValueKind.Array ? Number(interval[0]) : null, interval.ValueKind == JsonValueKind.Array ? Number(interval[1]) : null,
            Number(e, "holm"), status, Text(e, "reason"));
    }

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
    private static double? Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? Number(v) : null;
    private static double? Number(JsonElement v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
