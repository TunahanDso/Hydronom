using System.Globalization;
using System.Text;

namespace Hydronom.TwinValidation.Rollout;

internal static class Plots
{
    public static void WriteReliabilitySvg(string path, string title, IReadOnlyList<double> horizons, IReadOnlyList<double?> coverages, double target)
    {
        const int width = 720, height = 420, left = 70, right = 30, top = 50, bottom = 60;
        int plotW = width - left - right;
        int plotH = height - top - bottom;
        double X(int i) => horizons.Count == 1 ? left + plotW / 2.0 : left + plotW * i / (double)(horizons.Count - 1);
        double Y(double v) => top + plotH * (1.0 - Math.Clamp(v, 0, 1));
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#0f1720\"/>");
        sb.AppendLine($"<text x=\"{width / 2.0}\" y=\"28\" text-anchor=\"middle\" fill=\"#e8eef5\" font-size=\"16\" font-family=\"sans-serif\">{title}</text>");
        sb.AppendLine($"<line x1=\"{left}\" y1=\"{top}\" x2=\"{left}\" y2=\"{top + plotH}\" stroke=\"#8aa0b5\"/>");
        sb.AppendLine($"<line x1=\"{left}\" y1=\"{top + plotH}\" x2=\"{left + plotW}\" y2=\"{top + plotH}\" stroke=\"#8aa0b5\"/>");
        sb.AppendLine($"<line x1=\"{left}\" y1=\"{Y(target):F1}\" x2=\"{left + plotW}\" y2=\"{Y(target):F1}\" stroke=\"#f0c14a\" stroke-dasharray=\"6 4\"/>");
        var pts = new List<string>();
        for (int i = 0; i < horizons.Count; i++)
        {
            double x = X(i);
            sb.AppendLine($"<text x=\"{x:F1}\" y=\"{top + plotH + 18}\" text-anchor=\"middle\" fill=\"#c5d4e0\" font-size=\"11\" font-family=\"sans-serif\">{horizons[i].ToString(CultureInfo.InvariantCulture)}</text>");
            if (coverages[i] is not { } cov)
            {
                sb.AppendLine($"<text x=\"{x:F1}\" y=\"{top + plotH / 2.0}\" text-anchor=\"middle\" fill=\"#d27b7b\" font-size=\"10\" font-family=\"sans-serif\">n/a</text>");
                continue;
            }
            double y = Y(cov);
            pts.Add($"{x:F1},{y:F1}");
            sb.AppendLine($"<circle cx=\"{x:F1}\" cy=\"{y:F1}\" r=\"4.5\" fill=\"#5ec8c0\"/>");
            sb.AppendLine($"<text x=\"{x:F1}\" y=\"{y - 10:F1}\" text-anchor=\"middle\" fill=\"#d7efec\" font-size=\"10\" font-family=\"sans-serif\">{cov:F2}</text>");
        }
        if (pts.Count >= 2)
            sb.AppendLine($"<polyline fill=\"none\" stroke=\"#5ec8c0\" stroke-width=\"2\" points=\"{string.Join(" ", pts)}\"/>");
        sb.AppendLine("</svg>");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString());
    }

    public static void WriteRmseSvg(string path, string title, IReadOnlyList<double> horizons, Dictionary<string, IReadOnlyList<double?>> series)
    {
        const int width = 760, height = 440, left = 70, right = 160, top = 50, bottom = 60;
        int plotW = width - left - right;
        int plotH = height - top - bottom;
        var values = series.Values.SelectMany(s => s).Where(v => v is not null).Select(v => v!.Value).ToList();
        double ymax = values.Count == 0 ? 1.0 : Math.Max(values.Max() * 1.15, 1e-9);
        string[] colors = ["#5ec8c0", "#f0c14a", "#7aa2ff", "#e08a8a"];
        double X(int i) => horizons.Count == 1 ? left + plotW / 2.0 : left + plotW * i / (double)(horizons.Count - 1);
        double Y(double v) => top + plotH * (1.0 - v / ymax);
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#0f1720\"/>");
        sb.AppendLine($"<text x=\"{(width - right) / 2.0}\" y=\"28\" text-anchor=\"middle\" fill=\"#e8eef5\" font-size=\"16\" font-family=\"sans-serif\">{title}</text>");
        sb.AppendLine($"<line x1=\"{left}\" y1=\"{top}\" x2=\"{left}\" y2=\"{top + plotH}\" stroke=\"#8aa0b5\"/>");
        sb.AppendLine($"<line x1=\"{left}\" y1=\"{top + plotH}\" x2=\"{left + plotW}\" y2=\"{top + plotH}\" stroke=\"#8aa0b5\"/>");
        for (int i = 0; i < horizons.Count; i++)
            sb.AppendLine($"<text x=\"{X(i):F1}\" y=\"{top + plotH + 18}\" text-anchor=\"middle\" fill=\"#c5d4e0\" font-size=\"11\" font-family=\"sans-serif\">{horizons[i].ToString(CultureInfo.InvariantCulture)}</text>");
        int idx = 0;
        foreach (var (name, seq) in series)
        {
            string color = colors[idx % colors.Length];
            var pts = new List<string>();
            for (int i = 0; i < seq.Count; i++)
            {
                if (seq[i] is not { } val) continue;
                pts.Add($"{X(i):F1},{Y(val):F1}");
                sb.AppendLine($"<circle cx=\"{X(i):F1}\" cy=\"{Y(val):F1}\" r=\"3.5\" fill=\"{color}\"/>");
            }
            if (pts.Count >= 2)
                sb.AppendLine($"<polyline fill=\"none\" stroke=\"{color}\" stroke-width=\"2\" points=\"{string.Join(" ", pts)}\"/>");
            int ly = top + 16 + idx * 18;
            sb.AppendLine($"<rect x=\"{width - right + 10}\" y=\"{ly - 8}\" width=\"12\" height=\"12\" fill=\"{color}\"/>");
            sb.AppendLine($"<text x=\"{width - right + 28}\" y=\"{ly + 2}\" fill=\"#e8eef5\" font-size=\"12\" font-family=\"sans-serif\">{name}</text>");
            idx++;
        }
        sb.AppendLine("</svg>");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString());
    }
}
