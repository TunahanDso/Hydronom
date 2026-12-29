using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace Hydronom.TwinValidation.Rollout;

internal static class CampaignIo
{
    public static List<Dictionary<string, string>> LoadCsv(string path)
    {
        var lines = File.ReadAllLines(path);
        if (lines.Length == 0) return [];
        var header = SplitCsv(lines[0].TrimStart('\uFEFF'));
        var rows = new List<Dictionary<string, string>>();
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cols = SplitCsv(lines[i]);
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int c = 0; c < header.Count; c++)
                row[header[c]] = c < cols.Count ? cols[c] : "";
            rows.Add(row);
        }
        return rows;
    }

    public static JsonDocument LoadJson(string path) => JsonDocument.Parse(File.ReadAllText(path));

    public static Dictionary<string, List<JsonElement>> LoadRawTicks(string path)
    {
        var byRun = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var doc = JsonDocument.Parse(line);
            var root = doc.RootElement.Clone();
            string runId = root.GetProperty("run_id").GetString() ?? "";
            if (!byRun.TryGetValue(runId, out var list))
            {
                list = [];
                byRun[runId] = list;
            }
            list.Add(root);
        }
        foreach (var list in byRun.Values)
            list.Sort((a, b) => a.GetProperty("tick").GetInt32().CompareTo(b.GetProperty("tick").GetInt32()));
        return byRun;
    }

    public static double? Num(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) && double.IsFinite(v)) return v;
        if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s)) return s;
        return null;
    }

    public static string Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) ? el.GetString() ?? "" : "";

    private static List<string> SplitCsv(string line)
    {
        var cols = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (ch == ',' && !quoted)
            {
                cols.Add(cur.ToString());
                cur.Clear();
                continue;
            }
            cur.Append(ch);
        }
        cols.Add(cur.ToString());
        return cols;
    }
}
