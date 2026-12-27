using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

/// <summary>
/// Canonical JSON serialization settings shared across Hydronom.Contracts consumers
/// (Studio, Web Ops, Gateway, Runtime, and visualization/data tools).
/// </summary>
public static class HydronomContractJson
{
    public static JsonSerializerOptions DefaultOptions { get; } = CreateDefaultOptions();

    private static JsonSerializerOptions CreateDefaultOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.Strict,
            WriteIndented = false
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

internal static class ContractValidation
{
    public const int MaxIdentifierLength = 128;

    public static bool IsNonEmptyId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierLength &&
        string.Equals(value, value.Trim(), StringComparison.Ordinal);

    public static bool IsValidVehicleId(string? value) =>
        IsNonEmptyId(value) &&
        !string.Equals(value, "UNKNOWN", StringComparison.OrdinalIgnoreCase);

    public static bool IsValidUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

    public static bool IsValidOptionalUtc(DateTimeOffset? value) =>
        !value.HasValue || IsValidUtc(value.Value);

    public static bool IsValidFrameId(string? value)
    {
        if (!IsNonEmptyId(value))
        {
            return false;
        }

        if (value!.StartsWith('/') || value.EndsWith('/') ||
            value.Contains("//", StringComparison.Ordinal) ||
            value.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in value)
        {
            bool ok = (c >= 'a' && c <= 'z') ||
                      (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') ||
                      c is '_' or '-' or '.' or '/';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidWorldConvention(string? value) =>
        string.Equals(value, "ENU", StringComparison.Ordinal) ||
        string.Equals(value, "NED", StringComparison.Ordinal);

    public static bool IsValidBodyConvention(string? value) =>
        string.Equals(value, "FLU", StringComparison.Ordinal) ||
        string.Equals(value, "FRD", StringComparison.Ordinal);

    public static bool IsValidAnyConvention(string? value) =>
        IsValidWorldConvention(value) ||
        IsValidBodyConvention(value) ||
        string.Equals(value, "Optical", StringComparison.Ordinal);

    public static bool AreWorldAndBodyConventionsCompatible(string? worldConvention, string? bodyConvention) =>
        (string.Equals(worldConvention, "ENU", StringComparison.Ordinal) &&
         string.Equals(bodyConvention, "FLU", StringComparison.Ordinal)) ||
        (string.Equals(worldConvention, "NED", StringComparison.Ordinal) &&
         string.Equals(bodyConvention, "FRD", StringComparison.Ordinal));

    public static bool IsValidUnit01(double value) =>
        double.IsFinite(value) && value >= 0.0 && value <= 1.0;

    public static bool IsValidOptionalUnit01(double? value) =>
        !value.HasValue || IsValidUnit01(value.Value);

    public static bool IsValidOptionalNonNegative(double? value) =>
        !value.HasValue || (double.IsFinite(value.Value) && value.Value >= 0.0);

    public static bool IsValidClockSeparation(
        ClockDomainV1 clockDomain,
        DateTimeOffset domainTimestampUtc,
        DateTimeOffset? realWallClockUtc,
        double? simulationElapsedSeconds = null)
    {
        if (!Enum.IsDefined(clockDomain) || clockDomain == ClockDomainV1.Unknown)
        {
            return false;
        }

        if (!IsValidUtc(domainTimestampUtc))
        {
            return false;
        }

        return clockDomain switch
        {
            ClockDomainV1.RealUtc =>
                realWallClockUtc.HasValue &&
                IsValidUtc(realWallClockUtc.Value) &&
                realWallClockUtc.Value == domainTimestampUtc &&
                !simulationElapsedSeconds.HasValue,
            ClockDomainV1.Simulation or ClockDomainV1.Replay =>
                !realWallClockUtc.HasValue &&
                (!simulationElapsedSeconds.HasValue ||
                 (double.IsFinite(simulationElapsedSeconds.Value) && simulationElapsedSeconds.Value >= 0.0)),
            _ => false
        };
    }
}
