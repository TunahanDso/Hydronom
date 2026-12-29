using System.Globalization;
using System.Text.Json;

namespace Hydronom.TwinValidation.Rollout;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.Error.WriteLine("hydronom-twin-rollout test");
            Console.Error.WriteLine("hydronom-twin-rollout inventory");
            Console.Error.WriteLine("hydronom-twin-rollout evaluate [--output DIR]");
            return args.Length == 0 ? 2 : 0;
        }

        return args[0] switch
        {
            "test" => SelfTests.Run(),
            "inventory" => Inventory(),
            "evaluate" => Evaluate(args),
            _ => Fail("unknown command")
        };
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    private static int Inventory()
    {
        var v2 = CampaignIo.LoadCsv(Path.Combine(Paths.V2StageB(), "campaign_runs.csv"));
        var legacy = CampaignIo.LoadCsv(Path.Combine(Paths.LegacyStageB(), "campaign_runs.csv"));
        var ac20 = CampaignIo.LoadCsv(Path.Combine(Paths.Ac20(), "ac20_campaign_cells.csv"));
        var payload = new Dictionary<string, object?>
        {
            ["v2_stage_b_135"] = new Dictionary<string, object?>
            {
                ["n"] = v2.Count,
                ["completed"] = v2.Count(r => r["mission_completed"] == "True")
            },
            ["legacy_stage_b_135"] = new Dictionary<string, object?>
            {
                ["n"] = legacy.Count,
                ["completed"] = legacy.Count(r => r["mission_completed"] == "True"),
                ["timeout"] = legacy.Count(r => r["terminal_status"] == "MissionTimeout"),
                ["raw_ticks_present"] = File.Exists(Path.Combine(Paths.LegacyStageB(), "raw_ticks_all_runs.jsonl.gz"))
            },
            ["ac20_450"] = new Dictionary<string, object?>
            {
                ["n"] = ac20.Count,
                ["completed"] = ac20.Count(r => r["mission_completed"] == "True")
            }
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static int Evaluate(string[] args)
    {
        string output = Path.Combine(Paths.PackageRoot(), "results");
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--output" && i + 1 < args.Length) output = args[++i];
        }

        var v2 = Evaluator.EvaluateCampaign("v2_stage_b_135", Paths.V2StageB(), Path.Combine(output, "v2_stage_b_135"), useRawTicks: true);
        var legacy = Evaluator.EvaluateCampaign("legacy_stage_b_135", Paths.LegacyStageB(), Path.Combine(output, "legacy_stage_b_135"), useRawTicks: false);

        var ac20Rows = CampaignIo.LoadCsv(Path.Combine(Paths.Ac20(), "ac20_campaign_cells.csv"));
        var ac20 = new Dictionary<string, object?>
        {
            ["campaign_id"] = "ac20_450",
            ["n"] = ac20Rows.Count,
            ["mission_completed_true"] = ac20Rows.Count(r => r["mission_completed"] == "True"),
            ["note"] = "AC20 is a 45-tick identification window. It is not mixed with the 135-run campaigns. No raw tick archive is published, so horizon forecasts are not reconstructed from AC20.",
            ["heldout_pos_rmse_mean_by_arm"] = new Dictionary<string, object?>
            {
                ["Fixed"] = MeanArm(ac20Rows, "Fixed"),
                ["Passive"] = MeanArm(ac20Rows, "Passive"),
                ["Active"] = MeanArm(ac20Rows, "Active")
            },
            ["reference"] = "campaign-recorded pos_rmse_m; ATHENA Phase 1 states held-out RMSE is relative to estimates"
        };
        Directory.CreateDirectory(Path.Combine(output, "ac20_450"));
        Evaluator.WriteJson(Path.Combine(output, "ac20_450", "inventory.json"), ac20);

        var legacyRows = CampaignIo.LoadCsv(Path.Combine(Paths.LegacyStageB(), "campaign_runs.csv"));
        var legacyInv = new Dictionary<string, object?>
        {
            ["campaign_id"] = "legacy_stage_b_135",
            ["n"] = legacyRows.Count,
            ["mission_completed"] = legacyRows.Count(r => r["mission_completed"] == "True"),
            ["mission_timeout"] = legacyRows.Count(r => r["terminal_status"] == "MissionTimeout"),
            ["raw_ticks_present"] = File.Exists(Path.Combine(Paths.LegacyStageB(), "raw_ticks_all_runs.jsonl.gz")),
            ["note"] = "Kept separate from v2 Stage B. Timeout rows remain in the denominator."
        };
        Evaluator.WriteJson(Path.Combine(output, "legacy_stage_b_135", "inventory.json"), legacyInv);

        var questions = Research.Answer(v2);
        Evaluator.WriteJson(Path.Combine(output, "research_questions.json"), questions);
        var report = new Dictionary<string, object?>
        {
            ["agent"] = "ATHENA",
            ["package"] = "Digital Twin Validation and Uncertainty",
            ["evaluation_base_sha"] = Paths.BaseSha,
            ["base_sha"] = Paths.BaseSha,
            ["blue_horizon"] = new Dictionary<string, object?>
            {
                ["accessible_on_this_branch"] = Directory.Exists(Path.Combine(Paths.RepoRoot(), "docs", "blue-horizon")),
                ["note"] = "Blue Horizon records are evaluated only if present. They were not synthesized."
            },
            ["campaigns_kept_separate"] = new[] { "v2_stage_b_135", "legacy_stage_b_135", "ac20_450" },
            ["v2_stage_b_135"] = v2,
            ["legacy_stage_b_135"] = legacy,
            ["legacy_inventory"] = legacyInv,
            ["ac20_450"] = ac20,
            ["research_questions"] = questions,
            ["pr39_inspected_readonly"] = new Dictionary<string, object?>
            {
                ["pr"] = 39,
                ["head"] = "937188a8841b11be74faf2e54079f44f4dc54056",
                ["note"] = "P05 validates paired mission energy and held-out RMSE. Intelligence Lab source was not modified."
            }
        };
        Evaluator.WriteJson(Path.Combine(output, "ATHENA_EVALUATION.json"), report);
        Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["wrote"] = Path.Combine(output, "ATHENA_EVALUATION.json"),
            ["v2_acceptance"] = v2["acceptance"]
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static double? MeanArm(List<Dictionary<string, string>> rows, string arm)
    {
        var vals = rows.Where(r => r["learning_arm"] == arm).Select(r => double.Parse(r["pos_rmse_m"], CultureInfo.InvariantCulture)).ToList();
        return vals.Count == 0 ? null : vals.Average();
    }
}

internal static class Research
{
    public static List<Dictionary<string, object?>> Answer(Dictionary<string, object?> v2)
    {
        var rows = CampaignIo.LoadCsv(Path.Combine(Paths.V2StageB(), "campaign_runs.csv"));
        double Mean(string arm, string key) => rows.Where(r => r["learning_arm"] == arm).Average(r => double.Parse(r[key], CultureInfo.InvariantCulture));
        double Sum(string arm, string key) => rows.Where(r => r["learning_arm"] == arm).Sum(r => double.Parse(r[key], CultureInfo.InvariantCulture));
        int completed(string arm) => rows.Count(r => r["learning_arm"] == arm && r["mission_completed"] == "True");
        int n(string arm) => rows.Count(r => r["learning_arm"] == arm);

        using var telemetry = CampaignIo.LoadJson(Path.Combine(Paths.V2StageB(), "telemetry_runs_v1.json"));
        int samples = 0, evaluated = 0, changed = 0;
        foreach (var run in telemetry.RootElement.EnumerateArray())
        foreach (var sample in run.GetProperty("samples").EnumerateArray())
        {
            samples++;
            if (sample.TryGetProperty("prediction", out var pred))
            {
                if (pred.TryGetProperty("evaluated", out var ev) && ev.ValueKind == JsonValueKind.True) evaluated++;
                if (pred.TryGetProperty("changed", out var ch) && ch.ValueKind == JsonValueKind.True) changed++;
            }
        }

        using var summary = CampaignIo.LoadJson(Path.Combine(Paths.V2StageB(), "campaign_summary.json"));
        double? uniqueTrain = null;
        if (summary.RootElement.TryGetProperty("decomposed_energy_accounting", out var acc))
            uniqueTrain = CampaignIo.Num(acc, "total_unique_training_cost_wh");

        return
        [
            Q(1, "Active model tahmin hatasını azaltırken görev başarısını artırıyor mu?",
                "Tahmin hatası kayıtlarda düşüyor; görev başarısı artmıyor.",
                new Dictionary<string, object?>
                {
                    ["heldout_pos_rmse_m_fixed"] = Mean("Fixed", "heldout_pos_rmse_m"),
                    ["heldout_pos_rmse_m_active"] = Mean("Active", "heldout_pos_rmse_m"),
                    ["heldout_reference"] = "estimate, not physics truth",
                    ["mission_completed_fixed"] = $"{completed("Fixed")}/{n("Fixed")}",
                    ["mission_completed_active"] = $"{completed("Active")}/{n("Active")}",
                    ["n_seeds"] = 3,
                    ["directional_claim"] = false
                }, "answered_descriptively"),
            Q(2, "İyileşme ek enerji maliyetine değer mi?",
                "Gözlenen brüt görev tasarrufu yok. Active görev enerjisi Fixed'den yüksek; öğrenme enerjisi ayrı maliyettir.",
                new Dictionary<string, object?>
                {
                    ["mission_energy_wh_fixed"] = Sum("Fixed", "energy_wh"),
                    ["mission_energy_wh_active"] = Sum("Active", "energy_wh"),
                    ["session_unique_training_cost_wh"] = uniqueTrain,
                    ["payback"] = "INCONCLUSIVE"
                }, "answered_descriptively"),
            Q(3, "Batarya kaybı ile enerji tüketimi ayrılıyor mu?",
                "Kampanya görev enerjisi energy_wh ve öğrenme maliyeti learning_cost_wh olarak ayrılır. Batarya kimyasal kaybı ayrı ölçülmemiştir.",
                new Dictionary<string, object?> { ["energy_basis"] = "separate", ["battery_chemistry_loss_measured"] = false },
                "partially_answered"),
            Q(4, "Model hatası arttığında karar mekanizmasının etkilenmesi ölçülebiliyor mu?",
                "v2 telemetride prediction.changed işaretlenmemiş. Karar etkisi bu arşivden ufuk hatasıyla eşleştirilemez.",
                new Dictionary<string, object?> { ["telemetry_samples"] = samples, ["prediction_evaluated_true"] = evaluated, ["prediction_changed_true"] = changed },
                "cannot_answer_from_v2_horizon_pairs"),
            Q(5, "Bir model hangi koşullarda reddedilmeli?",
                "Placeholder yatay kestirim, yetersiz kapsama, düşük tahmin geçerliliği, 4 s fizik RMSE 5 m üstü veya n<10 seed durumunda model Runtime'a alınmamalıdır.",
                v2["acceptance"], "criteria_defined"),
            Q(6, "Farklı araç, çevre ve seed'lerde sonuçlar genellenebiliyor mu?",
                "Hayır, mevcut kayıtlarla genelleme hükmü kurulamaz. Beş aile ve üç seed betimsel ayrım gösterir. Blue Horizon kayıtları bu dalda yoktur.",
                new Dictionary<string, object?>
                {
                    ["families"] = rows.Select(r => r["family"]).Distinct().OrderBy(x => x).ToArray(),
                    ["seeds"] = rows.Select(r => int.Parse(r["seed"], CultureInfo.InvariantCulture)).Distinct().OrderBy(x => x).ToArray(),
                    ["blue_horizon_accessible"] = false,
                    ["family_forecast_rmse"] = v2["family_position_rmse_physics_4s"]
                }, "cannot_claim_generalization")
        ];
    }

    private static Dictionary<string, object?> Q(int id, string question, string answer, object? evidence, string status) => new()
    {
        ["id"] = id,
        ["question"] = question,
        ["answer"] = answer,
        ["evidence"] = evidence,
        ["status"] = status
    };
}
