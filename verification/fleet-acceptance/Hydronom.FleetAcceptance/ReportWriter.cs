using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Hydronom.FleetAcceptance;

public static class ReportWriter
{
    public static void Write(string folder, string commit, IReadOnlyList<CaseResult> cases, EnduranceReport? endurance, IndependentVerdict? fullMission)
    {
        Directory.CreateDirectory(folder);
        WriteCasesCsv(Path.Combine(folder, "acceptance-cases.csv"), cases);
        WriteMatrixCsv(Path.Combine(folder, "acceptance-matrix.csv"), cases, fullMission);
        if (endurance is not null) WriteMetricsCsv(Path.Combine(folder, "endurance-metrics.csv"), endurance);
        WriteHtml(Path.Combine(folder, "report.html"), commit, cases, endurance, fullMission);
        File.WriteAllText(Path.Combine(folder, "report.json"), JsonSerializer.Serialize(new
        {
            Commit = commit,
            GeneratedUtc = DateTime.UtcNow,
            Cases = cases,
            Endurance = endurance,
            FullMission = fullMission
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void WriteCasesCsv(string path, IReadOnlyList<CaseResult> cases)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Id,Number,Title,Status,Evidence,BlockedReason,ProductionHookNeeded,RunFolder");
        foreach (var c in cases)
            sb.AppendLine(string.Join(',', Csv(c.Id), c.Number, Csv(c.Title), Csv(c.Status), Csv(c.Evidence), Csv(c.BlockedReason), Csv(c.ProductionHookNeeded), Csv(c.RunFolder)));
        File.WriteAllText(path, sb.ToString());
    }

    public static void WriteMatrixCsv(string path, IReadOnlyList<CaseResult> cases, IndependentVerdict? full)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Item,IndependentStatus,FleetSimOrStationClaim,Notes");
        foreach (var c in cases)
            sb.AppendLine(string.Join(',', Csv(c.Id + " " + c.Title), Csv(c.Status), Csv(c.Verdict is null ? "" : $"station={c.Verdict.StationDeclared}; fleetsim={c.Verdict.FleetSimTerminalStatus}"), Csv(c.Evidence)));
        if (full is not null)
        {
            sb.AppendLine(string.Join(',', Csv("IndependentMissionVerdict"), Csv(full.Result), Csv($"station={full.StationDeclared}; fleetsim={full.FleetSimTerminalStatus}"), Csv($"falseCompletion={full.FalseCompletion}; correct={full.CorrectSites}/{full.PresentSites}")));
        }
        File.WriteAllText(path, sb.ToString());
    }

    public static void WriteMetricsCsv(string path, EnduranceReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Name,Unit,Value,Status,Reason,Commit,Seed,Duration");
        foreach (var m in report.Metrics)
            sb.AppendLine(string.Join(',', Csv(m.Name), Csv(m.Unit), Csv(m.CsvValue), Csv(m.Status), Csv(m.Reason), Csv(report.Commit), report.Seed, Csv(report.DurationName)));
        File.WriteAllText(path, sb.ToString());
    }

    public static void WriteHtml(string path, string commit, IReadOnlyList<CaseResult> cases, EnduranceReport? endurance, IndependentVerdict? full)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>ORION Fleet Acceptance</title>");
        sb.AppendLine("<style>body{font-family:Segoe UI,sans-serif;margin:24px;color:#122} table{border-collapse:collapse;width:100%;margin:12px 0} th,td{border:1px solid #ccd;padding:6px 8px;text-align:left} th{background:#eef} .Passed{color:#0a6} .Failed{color:#b00} .Blocked{color:#a60} .note{color:#456}</style></head><body>");
        sb.AppendLine("<h1>ORION Fleet Integration and Endurance Lab</h1>");
        sb.AppendLine($"<p>Commit <code>{WebUtility.HtmlEncode(commit)}</code>. Independent verdicts do not use FleetSim TerminalStatus as the gate.</p>");
        sb.AppendLine("<h2>Acceptance cases</h2><table><tr><th>Id</th><th>Title</th><th>Status</th><th>Evidence</th></tr>");
        foreach (var c in cases)
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(c.Id)}</td><td>{WebUtility.HtmlEncode(c.Title)}</td><td class=\"{WebUtility.HtmlEncode(c.Status)}\">{WebUtility.HtmlEncode(c.Status)}</td><td>{WebUtility.HtmlEncode(c.Evidence)}</td></tr>");
        sb.AppendLine("</table>");
        if (full is not null)
        {
            sb.AppendLine("<h2>Independent full-mission verdict</h2>");
            sb.AppendLine($"<p>Result <strong>{WebUtility.HtmlEncode(full.Result)}</strong>; station declared {WebUtility.HtmlEncode(full.StationDeclared)}; FleetSim terminal {WebUtility.HtmlEncode(full.FleetSimTerminalStatus)}; false completion {full.FalseCompletion}.</p>");
        }
        if (endurance is not null)
        {
            sb.AppendLine("<h2>Endurance metrics</h2>");
            sb.AppendLine($"<p>Duration {WebUtility.HtmlEncode(endurance.DurationName)}, seed {endurance.Seed}, wall {endurance.WallSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s. Unmeasured values are labelled, never written as zero.</p>");
            sb.AppendLine("<table><tr><th>Metric</th><th>Value</th><th>Status</th></tr>");
            foreach (var m in endurance.Metrics)
                sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(m.Name)}</td><td>{WebUtility.HtmlEncode(m.Display)}</td><td>{WebUtility.HtmlEncode(m.Status)}</td></tr>");
            sb.AppendLine("</table>");
        }
        sb.AppendLine("<p class=\"note\">Raw frames and message logs stay outside the repository. Failed runs are kept in the work folder.</p>");
        sb.AppendLine("</body></html>");
        File.WriteAllText(path, sb.ToString());
    }

    private static string Csv(string? value)
    {
        value ??= "";
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n')) return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }
}
