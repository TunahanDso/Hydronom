namespace Hydronom.FleetAcceptance;

public static class EnduranceCatalog
{
    public static readonly IReadOnlyDictionary<string, int> Durations = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["15min"] = 15 * 60,
        ["15m"] = 15 * 60,
        ["30min"] = 30 * 60,
        ["30m"] = 30 * 60,
        ["1h"] = 3600,
        ["3h"] = 3 * 3600,
        ["8h"] = 8 * 3600,
        ["24h"] = 24 * 3600
    };

    public static int ParseSeconds(string text)
    {
        if (Durations.TryGetValue(text.Trim(), out int seconds)) return seconds;
        if (int.TryParse(text, out int raw) && raw > 0) return raw;
        throw new ArgumentException($"Unknown duration '{text}'. Use 15min, 30min, 1h, 3h, 8h, 24h or a positive second count.");
    }
}
