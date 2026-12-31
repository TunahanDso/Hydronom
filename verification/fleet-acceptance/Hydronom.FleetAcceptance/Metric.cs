using System.Globalization;
using System.Text.Json.Serialization;

namespace Hydronom.FleetAcceptance;

/// <summary>
/// A measured quantity. Unmeasured values stay null and are written as "not_measured", never as zero.
/// </summary>
public sealed record Metric(string Name, string Unit, double? Value, string Status, string? Reason = null)
{
    public const string MeasuredStatus = "measured";
    public const string NotMeasuredStatus = "not_measured";

    public static Metric Measured(string name, string unit, double value) =>
        new(name, unit, value, MeasuredStatus);

    public static Metric NotMeasured(string name, string unit, string reason) =>
        new(name, unit, null, NotMeasuredStatus, reason);

    [JsonIgnore]
    public bool IsMeasured => Status == MeasuredStatus && Value is not null;

    public string CsvValue => IsMeasured ? Value!.Value.ToString("G17", CultureInfo.InvariantCulture) : NotMeasuredStatus;

    public string Display => IsMeasured
        ? $"{Value!.Value.ToString("0.###", CultureInfo.InvariantCulture)} {Unit}".Trim()
        : $"not measured ({Reason})";
}

public static class MetricMath
{
    public static Metric FromNullable(string name, string unit, double? value, string missingReason) =>
        value is { } v && double.IsFinite(v) ? Metric.Measured(name, unit, v) : Metric.NotMeasured(name, unit, missingReason);
}
