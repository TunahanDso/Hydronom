using System.Globalization;

namespace Hydronom.Studio.Client.Localization;

/// <summary>Reads a number with an optional unit and converts it to the unit of the field. A unit of another kind is refused.</summary>
public static class UnitText
{
    /// <summary>Unit text, kind, and factor to the SI unit of that kind.</summary>
    private static readonly Dictionary<string, (string Kind, double Factor)> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mm"] = ("length", 1e-3), ["cm"] = ("length", 1e-2), ["m"] = ("length", 1), ["km"] = ("length", 1e3), ["in"] = ("length", 0.0254), ["ft"] = ("length", 0.3048),
        ["g"] = ("mass", 1e-3), ["kg"] = ("mass", 1), ["t"] = ("mass", 1e3), ["lb"] = ("mass", 0.45359237),
        ["N"] = ("force", 1), ["kgf"] = ("force", 9.80665), ["lbf"] = ("force", 4.4482216152605),
        ["°"] = ("angle", 1), ["deg"] = ("angle", 1), ["rad"] = ("angle", 180 / Math.PI),
        ["m/s"] = ("speed", 1), ["km/h"] = ("speed", 1 / 3.6), ["kt"] = ("speed", 1852.0 / 3600),
        ["°/s"] = ("turn", 1), ["deg/s"] = ("turn", 1), ["rad/s"] = ("turn", 180 / Math.PI), ["rpm"] = ("turn", 6),
        ["Hz"] = ("rate", 1), ["kHz"] = ("rate", 1e3), ["s"] = ("time", 1), ["ms"] = ("time", 1e-3), ["min"] = ("time", 60), ["h"] = ("time", 3600),
        ["m³"] = ("volume", 1), ["m3"] = ("volume", 1), ["l"] = ("volume", 1e-3), ["dm³"] = ("volume", 1e-3), ["cm³"] = ("volume", 1e-6), ["cm3"] = ("volume", 1e-6)
    };

    /// <summary>Converts "35 cm" for a field in metres to 0.35. A bare number is already in the unit of the field.</summary>
    /// <exception cref="FormatException">The text is no number, or its unit does not fit.</exception>
    public static decimal Parse(string text, string fieldUnit)
    {
        text = text.Trim();
        int end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '.' or ',' or '-' or '+')) end++;
        decimal number = DecimalText.Parse(text[..end]);
        string unit = text[end..].Trim();
        if (unit.Length == 0 || unit == fieldUnit) return number;
        var (kind, factor) = Find(unit, fieldUnit) ?? throw new FormatException($"'{unit}' is not a known unit");
        if (Find(fieldUnit, fieldUnit) is not { } field || field.Kind != kind) throw new FormatException($"'{unit}' does not fit a value in {fieldUnit}");
        return Math.Round((decimal)((double)number * factor / field.Factor), 9);
    }

    /// <summary>"kn" is a knot in a speed field and, written "kN", a kilonewton elsewhere.</summary>
    private static (string Kind, double Factor)? Find(string unit, string fieldUnit) =>
        unit.Equals("kn", StringComparison.OrdinalIgnoreCase) ? fieldUnit == "m/s" ? Units["kt"] : ("force", 1e3) : Units.TryGetValue(unit, out var u) ? u : null;
}
