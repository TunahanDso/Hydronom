using Hydronom.FleetAcceptance;

return await Cli.RunAsync(args);

internal static class Cli
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine("""
                Hydronom.FleetAcceptance <command> [options]
                  accept     [--out <folder>] [--skip-full]     run the 20 live acceptance cases
                  judge      <record-folder>                    independent verdict of one record
                  endurance  --duration <15min|30min|1h|3h|8h|24h|pilot> [--seconds <n>] [--seed <n>] [--out <folder>] [--mission-stop-at <s>]
                  report     --cases <folder> [--endurance <folder>] [--out <folder>]
                  matrix     --cases <folder> [--out <folder>]
                Unmeasured metrics are written as not_measured, never as zero.
                Long durations are supported; this package's own pilots stay short.
                """);
            return 0;
        }

        var paths = RepoPaths.Find();
        string commit = RepoPaths.GitHead(paths.Root);
        string? Opt(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        try
        {
            switch (args[0])
            {
                case "accept":
                    return await Accept(paths, commit, Opt("--out") ?? Path.Combine(paths.LabRoot, "artifacts", "accept"), args.Contains("--skip-full"));
                case "judge":
                    if (args.Length < 2) throw new ArgumentException("judge needs a record folder");
                    return Judge(paths, args[1]);
                case "endurance":
                    return await Endure(paths, Opt("--duration") ?? "pilot", Opt("--seconds"), Opt("--seed"), Opt("--out"), Opt("--mission-stop-at"));
                case "report":
                case "matrix":
                    return Report(paths, commit, Opt("--cases"), Opt("--endurance"), Opt("--out") ?? Path.Combine(paths.LabRoot, "artifacts", "report"));
                default:
                    Console.Error.WriteLine($"Unknown command {args[0]}");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static async Task<int> Accept(RepoPaths paths, string commit, string output, bool skipFull)
    {
        paths.EnsureBuilt();
        Directory.CreateDirectory(output);
        var live = new LiveCampaign(paths, Path.Combine(output, "runs"));
        var runner = new CaseRunner(paths, live);
        var results = new List<CaseResult>();
        foreach (var cse in CaseCatalog.All)
        {
            if (skipFull && cse.RequiresFullMission)
            {
                results.Add(new CaseResult(cse.Id, cse.Number, cse.Title, "Blocked", "Full mission skipped by --skip-full", "Full mission skipped by --skip-full", null, null, null));
                continue;
            }
            Console.WriteLine($"Running {cse.Id} {cse.Title}...");
            var result = await runner.RunAsync(cse);
            results.Add(result);
            Console.WriteLine($"  {result.Status}: {result.Evidence}");
        }
        IndependentVerdict? full = results.FirstOrDefault(r => r.Number == 15)?.Verdict;
        ReportWriter.Write(output, commit, results, null, full);
        int failed = results.Count(r => r.Status == "Failed");
        Console.WriteLine($"Passed {results.Count(r => r.Status == "Passed")}, failed {failed}, blocked {results.Count(r => r.Status == "Blocked")}");
        return failed == 0 ? 0 : 1;
    }

    private static int Judge(RepoPaths paths, string folder)
    {
        var record = RunRecord.Read(folder);
        var verdict = IndependentJudge.Judge(record, ScenarioTruth.Load(paths.Scenario));
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(verdict, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return verdict.Result == "MissionCompleted" ? 0 : 3;
    }

    private static async Task<int> Endure(RepoPaths paths, string duration, string? seconds, string? seedText, string? output, string? stopText)
    {
        paths.EnsureBuilt();
        int seed = int.TryParse(seedText, out int s) ? s : 1;
        int wall = duration.Equals("pilot", StringComparison.OrdinalIgnoreCase)
            ? (int.TryParse(seconds, out int p) ? p : 45)
            : seconds is not null && int.TryParse(seconds, out int overrideS) ? overrideS : EnduranceCatalog.ParseSeconds(duration);
        double stopAt = double.TryParse(stopText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double st) ? st : (duration.Equals("pilot", StringComparison.OrdinalIgnoreCase) ? 25 : 90);
        string folder = output ?? Path.Combine(paths.LabRoot, "artifacts", $"endurance-{duration}");
        var agent = new EnduranceAgent(paths);
        var report = await agent.RunAsync(duration, wall, seed, folder, stopAt);
        ReportWriter.WriteMetricsCsv(Path.Combine(folder, "endurance-metrics.csv"), report);
        ReportWriter.WriteHtml(Path.Combine(folder, "report.html"), report.Commit, [], report, null);
        foreach (var m in report.Metrics) Console.WriteLine($"{m.Name}: {m.Display}");
        return report.Failed ? 1 : 0;
    }

    private static int Report(RepoPaths paths, string commit, string? casesFolder, string? enduranceFolder, string output)
    {
        Directory.CreateDirectory(output);
        CaseResult[] cases = [];
        if (casesFolder is not null && File.Exists(Path.Combine(casesFolder, "report.json")))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(casesFolder, "report.json")));
            // Re-emit whatever accept already wrote.
            File.Copy(Path.Combine(casesFolder, "report.html"), Path.Combine(output, "report.html"), true);
            File.Copy(Path.Combine(casesFolder, "acceptance-cases.csv"), Path.Combine(output, "acceptance-cases.csv"), true);
            File.Copy(Path.Combine(casesFolder, "acceptance-matrix.csv"), Path.Combine(output, "acceptance-matrix.csv"), true);
        }
        EnduranceReport? endurance = null;
        if (enduranceFolder is not null && File.Exists(Path.Combine(enduranceFolder, "endurance.json")))
        {
            endurance = System.Text.Json.JsonSerializer.Deserialize<EnduranceReport>(File.ReadAllText(Path.Combine(enduranceFolder, "endurance.json")));
            if (endurance is not null) ReportWriter.WriteMetricsCsv(Path.Combine(output, "endurance-metrics.csv"), endurance);
        }
        if (casesFolder is null) ReportWriter.Write(output, commit, cases, endurance, null);
        else if (endurance is not null)
        {
            var html = Path.Combine(output, "report.html");
            if (File.Exists(html)) File.AppendAllText(html, "<!-- endurance metrics written beside this report -->");
        }
        Console.WriteLine($"Report written to {output}");
        return 0;
    }
}
