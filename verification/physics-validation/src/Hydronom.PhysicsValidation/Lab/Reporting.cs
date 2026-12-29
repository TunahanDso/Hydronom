using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hydronom.PhysicsValidation;

public static class Reporting
{
    public static void WriteAll(string labRoot, LabRunResult run)
    {
        string results = Path.Combine(labRoot, "results");
        string plots = Path.Combine(labRoot, "plots");
        Directory.CreateDirectory(results);
        Directory.CreateDirectory(plots);

        WriteErrorCsv(Path.Combine(results, "error_table.csv"), run);
        WriteErrorMarkdown(Path.Combine(results, "error_table.md"), run);
        WriteConvergenceCsv(Path.Combine(results, "convergence.csv"), run);
        WriteFamilyMarkdown(Path.Combine(results, "family_results.md"), run);
        WriteManifest(Path.Combine(results, "run_manifest.json"), run);
        WriteTests(Path.Combine(results, "test_summary.md"), run);
        WritePlots(plots, run);
        WriteFamilyDoc(Path.Combine(labRoot, "docs", "FAMILY_RESULTS.md"), run);
    }

    public static string FindLabRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PhysicsValidation.sln")) ||
                Directory.Exists(Path.Combine(dir.FullName, "docs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static void WriteErrorCsv(string path, LabRunResult run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("experiment_id,title,plant,check,family,expected,measured,abs_error,rel_error,tolerance,outcome,commit,seed,configuration,findings");
        foreach (var e in run.Experiments)
        {
            sb.AppendLine(string.Join(',',
                Csv(e.ExperimentId), Csv(e.TitleTr), Csv(e.PlantLabel), e.Check, Csv(e.VehicleFamily),
                ErrorMath.Fmt(e.ExpectedValue), ErrorMath.Fmt(e.MeasuredValue), ErrorMath.Fmt(e.AbsoluteError),
                ErrorMath.Fmt(e.RelativeError), ErrorMath.Fmt(e.Tolerance), e.Outcome, e.CommitUnderTest, e.Seed,
                Csv(e.Configuration), Csv(e.FindingIds ?? "")));
        }
        File.WriteAllText(path, sb.ToString());
    }

    private static void WriteErrorMarkdown(string path, LabRunResult run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Hata tablosu");
        sb.AppendLine();
        sb.AppendLine($"Commit: `{run.CommitUnderTest}`  ");
        sb.AppendLine($"Seed: `{run.Seed}`  ");
        sb.AppendLine($"HydronomRoot: `{run.HydronomRoot}`");
        sb.AppendLine();
        sb.AppendLine("| ID | Bitki | Sonuç | Beklenen | Ölçülen | Mutlak | Bağıl | Tolerans |");
        sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|");
        foreach (var e in run.Experiments)
        {
            sb.AppendLine($"| {e.ExperimentId} | {e.Plant} | {e.Outcome} | {ErrorMath.Fmt(e.ExpectedValue)} | {ErrorMath.Fmt(e.MeasuredValue)} | {ErrorMath.Fmt(e.AbsoluteError)} | {ErrorMath.Fmt(e.RelativeError)} | {ErrorMath.Fmt(e.Tolerance)} |");
        }
        sb.AppendLine();
        sb.AppendLine("Ölçülmeyen değerler `unmeasured` olarak yazılır; sıfır ile doldurulmaz.");
        File.WriteAllText(path, sb.ToString());
    }

    private static void WriteConvergenceCsv(string path, LabRunResult run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("experiment_id,plant,dt_s,abs_error,observed_order,commit");
        foreach (var c in run.Convergence)
        {
            sb.AppendLine(string.Join(',',
                Csv(c.ExperimentId), Csv(c.PlantLabel), ErrorMath.Fmt(c.DtSeconds), ErrorMath.Fmt(c.AbsoluteError),
                ErrorMath.Fmt(c.ObservedOrder), c.CommitUnderTest));
        }
        File.WriteAllText(path, sb.ToString());
    }

    private static void WriteFamilyMarkdown(string path, LabRunResult run)
    {
        File.WriteAllText(path, FamilyText(run));
    }

    private static void WriteFamilyDoc(string path, LabRunResult run)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, FamilyText(run));
    }

    private static string FamilyText(LabRunResult run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Araç ailesi doğrulama sonuçları");
        sb.AppendLine();
        sb.AppendLine($"Commit `{run.CommitUnderTest}`, seed `{run.Seed}`.");
        sb.AppendLine();
        foreach (var group in run.Experiments.GroupBy(e => e.VehicleFamily))
        {
            int pass = group.Count(e => e.Outcome == Outcome.Pass);
            int fail = group.Count(e => e.Outcome == Outcome.Fail);
            int absent = group.Count(e => e.Outcome == Outcome.Absent);
            sb.AppendLine($"## {group.Key}");
            sb.AppendLine();
            sb.AppendLine($"Pass {pass}, Fail {fail}, Absent {absent}.");
            sb.AppendLine();
            foreach (var e in group)
                sb.AppendLine($"- `{e.ExperimentId}` [{e.Plant}] **{e.Outcome}**: {e.MeasuredResult}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static void WriteManifest(string path, LabRunResult run)
    {
        var payload = new
        {
            commitUnderTest = run.CommitUnderTest,
            hydronomRoot = run.HydronomRoot,
            seed = run.Seed,
            experimentCount = run.Experiments.Count,
            pass = run.Experiments.Count(e => e.Outcome == Outcome.Pass),
            fail = run.Experiments.Count(e => e.Outcome == Outcome.Fail),
            absent = run.Experiments.Count(e => e.Outcome == Outcome.Absent),
            selfCheckPass = run.Tests.Count(t => t.Kind == CheckKind.SelfCheck && t.Passed),
            selfCheckFail = run.Tests.Count(t => t.Kind == CheckKind.SelfCheck && !t.Passed),
            plantPass = run.Tests.Count(t => t.Kind != CheckKind.SelfCheck && t.Passed),
            plantFail = run.Tests.Count(t => t.Kind != CheckKind.SelfCheck && !t.Passed)
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteTests(string path, LabRunResult run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Test özeti");
        sb.AppendLine();
        sb.AppendLine("Self-check laboratuvar referans matematiğidir. Plant/known-defect satırları üretim fiziğini sınar ve kusurları gizlemez.");
        sb.AppendLine();
        foreach (var t in run.Tests)
            sb.AppendLine($"- [{t.Kind}] {(t.Passed ? "PASS" : "FAIL")} `{t.Name}` — {t.Detail}");
        File.WriteAllText(path, sb.ToString());
    }

    private static void WritePlots(string plots, LabRunResult run)
    {
        foreach (var group in run.Convergence.GroupBy(c => c.ExperimentId))
        {
            string svg = ConvergenceSvg(group.Key, group.ToList());
            File.WriteAllText(Path.Combine(plots, group.Key + ".svg"), svg);
        }
    }

    private static string ConvergenceSvg(string title, IReadOnlyList<ConvergenceSample> samples)
    {
        const int w = 640, h = 360, pad = 50;
        double minDt = samples.Min(s => s.DtSeconds);
        double maxDt = samples.Max(s => s.DtSeconds);
        double minE = Math.Max(samples.Min(s => Math.Max(s.AbsoluteError, 1e-18)), 1e-18);
        double maxE = Math.Max(samples.Max(s => s.AbsoluteError), minE * 10);
        double X(double dt) => pad + (Math.Log(dt) - Math.Log(minDt)) / (Math.Log(maxDt) - Math.Log(minDt) + 1e-15) * (w - 2 * pad);
        double Y(double e) => h - pad - (Math.Log(Math.Max(e, 1e-18)) - Math.Log(minE)) / (Math.Log(maxE) - Math.Log(minE) + 1e-15) * (h - 2 * pad);
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns='http://www.w3.org/2000/svg' width='{w}' height='{h}' viewBox='0 0 {w} {h}'>");
        sb.AppendLine("<rect width='100%' height='100%' fill='white'/>");
        sb.AppendLine($"<text x='{pad}' y='24' font-size='16'>{title} log-log |error| vs dt</text>");
        sb.AppendLine($"<line x1='{pad}' y1='{h - pad}' x2='{w - pad}' y2='{h - pad}' stroke='black'/>");
        sb.AppendLine($"<line x1='{pad}' y1='{pad}' x2='{pad}' y2='{h - pad}' stroke='black'/>");
        var pts = string.Join(" ", samples.Select(s => $"{X(s.DtSeconds).ToString("0.##", CultureInfo.InvariantCulture)},{Y(s.AbsoluteError).ToString("0.##", CultureInfo.InvariantCulture)}"));
        sb.AppendLine($"<polyline fill='none' stroke='#0b57d0' stroke-width='2' points='{pts}'/>");
        foreach (var s in samples)
        {
            sb.AppendLine($"<circle cx='{X(s.DtSeconds).ToString("0.##", CultureInfo.InvariantCulture)}' cy='{Y(s.AbsoluteError).ToString("0.##", CultureInfo.InvariantCulture)}' r='4' fill='#0b57d0'/>");
            string order = s.ObservedOrder is double o && double.IsFinite(o) ? o.ToString("0.00", CultureInfo.InvariantCulture) : "n/a";
            sb.AppendLine($"<text x='{X(s.DtSeconds).ToString("0.##", CultureInfo.InvariantCulture)}' y='{(Y(s.AbsoluteError) - 8).ToString("0.##", CultureInfo.InvariantCulture)}' font-size='10'>dt={s.DtSeconds} p={order}</text>");
        }
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }
}
