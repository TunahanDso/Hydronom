namespace Hydronom.TwinValidation.Rollout;

internal static class SelfTests
{
    public static int Run()
    {
        int failed = 0;
        failed += Check("rmse", Math.Abs((Metrics.Rmse([3, 4]) ?? -1) - Math.Sqrt(12.5)) < 1e-12);
        failed += Check("heading wrap", Math.Abs((Metrics.HeadingError(10, 350) ?? -1) - 20) < 1e-12);
        failed += Check("unmeasured rmse is null", Metrics.Rmse([]) is null);
        failed += Check("missing ratio empty is null", Metrics.MissingRatio(0, 0) is null);
        failed += Check("placeholder xy invalid", !Metrics.HorizontalEstimateValid("Derun_UUV", 0, 0));
        failed += Check("mavera origin valid", Metrics.HorizontalEstimateValid("Mavera_USV", 0, 0));

        var shortCal = Uncertainty.EmpiricalHalfWidth([0.1, 0.2, 0.3]);
        failed += Check("short calibration insufficient", Equals(shortCal["status"], "insufficient_data") && shortCal["half_width"] is null);
        var shortEval = Uncertainty.EvaluateInterval([0.1], shortCal);
        failed += Check("short eval coverage null", shortEval["coverage"] is null);

        var cal = Uncertainty.EmpiricalHalfWidth(Enumerable.Repeat(0.1, 40).ToArray());
        var ev = Uncertainty.EvaluateInterval(Enumerable.Repeat(10.0, 10).ToArray(), cal);
        failed += Check("eval coverage uses calibration width", Equals(ev["status"], "estimated") && Equals(ev["coverage"], 0.0));
        failed += Check("calibration width stays small", cal["half_width"] is double w && w < 1.0);

        var reject = Acceptance.Decide(3, 0.2, 0.91, 0.1, 0.99, true, "synthetic_fixture");
        failed += Check("placeholder rejects", Equals(reject["status"], "REJECT"));
        var far = Acceptance.Decide(3, 9.0, 0.91, 0.1, 0.99, false, "synthetic_fixture");
        failed += Check("far rmse rejects", Equals(far["status"], "REJECT"));

        var v2 = CampaignIo.LoadCsv(Path.Combine(Paths.V2StageB(), "campaign_runs.csv"));
        var legacy = CampaignIo.LoadCsv(Path.Combine(Paths.LegacyStageB(), "campaign_runs.csv"));
        failed += Check("v2 135", v2.Count == 135 && v2.Count(r => r["mission_completed"] == "True") == 135);
        failed += Check("legacy timeouts kept", legacy.Count == 135 && legacy.Count(r => r["terminal_status"] == "MissionTimeout") == 66);
        failed += Check("v2 raw ticks present", File.Exists(Path.Combine(Paths.V2StageB(), "raw_ticks_all_runs.jsonl.gz")));
        failed += Check("legacy raw ticks absent", !File.Exists(Path.Combine(Paths.LegacyStageB(), "raw_ticks_all_runs.jsonl.gz")));
        var ac20 = CampaignIo.LoadCsv(Path.Combine(Paths.Ac20(), "ac20_campaign_cells.csv"));
        failed += Check("ac20 none completed", ac20.Count == 450 && ac20.Count(r => r["mission_completed"] == "True") == 0);

        using var telemetry = CampaignIo.LoadJson(Path.Combine(Paths.V2StageB(), "telemetry_runs_v1.json"));
        int derunSamples = 0, derunZero = 0;
        foreach (var run in telemetry.RootElement.EnumerateArray())
        {
            if (CampaignIo.Str(run, "family") != "Derun_UUV") continue;
            foreach (var sample in run.GetProperty("samples").EnumerateArray())
            {
                derunSamples++;
                var est = sample.GetProperty("estimatedState");
                if (CampaignIo.Num(est, "x") == 0 && CampaignIo.Num(est, "y") == 0) derunZero++;
            }
        }
        failed += Check("derun placeholder 861", derunSamples == 861 && derunZero == 861);
        failed += Check("blue horizon absent", !Directory.Exists(Path.Combine(Paths.RepoRoot(), "docs", "blue-horizon")));

        Console.WriteLine(failed == 0 ? "self-tests: PASS" : $"self-tests: FAIL ({failed})");
        return failed == 0 ? 0 : 1;
    }

    private static int Check(string name, bool ok)
    {
        Console.WriteLine((ok ? "ok  " : "FAIL") + " " + name);
        return ok ? 0 : 1;
    }
}
