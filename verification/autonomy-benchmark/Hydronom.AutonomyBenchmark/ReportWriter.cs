using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hydronom.AutonomyBenchmark;

public static class ReportWriter
{
    public static void Write(string outputDir, IReadOnlyList<RunRecord> runs, object manifest)
    {
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "manifest.json"), JsonSerializer.Serialize(manifest, ScenarioCatalog.JsonOptions));
        File.WriteAllText(Path.Combine(outputDir, "runs.json"), JsonSerializer.Serialize(runs, ScenarioCatalog.JsonOptions));
        File.WriteAllText(Path.Combine(outputDir, "runs.csv"), ToCsv(runs));

        var failures = runs.Where(r => r.Status is "failed" or "error" or "timeout" || r.Evaluation?.IndependentSuccess == false)
            .Select(r => new
            {
                r.RunId,
                r.ScenarioId,
                r.ProfileId,
                r.Seed,
                r.Status,
                r.FailureExample,
                IndependentReason = r.Evaluation?.IndependentReason,
                Disagreement = r.Evaluation?.Disagreement,
                Production = r.Production?.TerminalStatus
            }).ToList();
        File.WriteAllText(Path.Combine(outputDir, "failure_examples.json"), JsonSerializer.Serialize(failures, ScenarioCatalog.JsonOptions));

        var unsupported = runs.Where(r => r.Status == "unsupported").ToList();
        File.WriteAllText(Path.Combine(outputDir, "unsupported.json"), JsonSerializer.Serialize(unsupported, ScenarioCatalog.JsonOptions));
    }

    public static string ToCsv(IReadOnlyList<RunRecord> runs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("runId,scenarioId,family,profileId,vehicleFamily,seed,commitSha,status,independentSuccess,productionClaimedSuccess,disagreement,missionCompletion,minimumClearanceM,collisionCount,groundingCount,pathEfficiency,crossTrackErrorM,timeToCompletionSec,energyConsumptionWh,replanningCount,recoveryTimeSec,unnecessaryHoldSec,stalledDurationSec,finalPositionErrorM,finalVelocityMps,productionStatus,unsupportedReason");
        foreach (var r in runs)
        {
            var m = r.Evaluation?.Metrics;
            sb.Append(Csv(r.RunId)).Append(',')
              .Append(Csv(r.ScenarioId)).Append(',')
              .Append(r.Family).Append(',')
              .Append(Csv(r.ProfileId)).Append(',')
              .Append(Csv(r.VehicleFamily)).Append(',')
              .Append(r.Seed).Append(',')
              .Append(Csv(r.CommitSha)).Append(',')
              .Append(Csv(r.Status)).Append(',')
              .Append(Bool(r.Evaluation?.IndependentSuccess)).Append(',')
              .Append(Bool(r.Evaluation?.ProductionClaimedSuccess)).Append(',')
              .Append(Bool(r.Evaluation?.Disagreement)).Append(',')
              .Append(Bool(m?.MissionCompletion)).Append(',')
              .Append(Num(m?.MinimumClearanceM)).Append(',')
              .Append(Int(m?.CollisionCount)).Append(',')
              .Append(Int(m?.GroundingCount)).Append(',')
              .Append(Num(m?.PathEfficiency)).Append(',')
              .Append(Num(m?.CrossTrackErrorM)).Append(',')
              .Append(Num(m?.TimeToCompletionSec)).Append(',')
              .Append(Num(m?.EnergyConsumptionWh)).Append(',')
              .Append(Int(m?.ReplanningCount)).Append(',')
              .Append(Num(m?.RecoveryTimeSec)).Append(',')
              .Append(Num(m?.UnnecessaryHoldSec)).Append(',')
              .Append(Num(m?.StalledDurationSec)).Append(',')
              .Append(Num(m?.FinalPositionErrorM)).Append(',')
              .Append(Num(m?.FinalVelocityMps)).Append(',')
              .Append(Csv(r.Production?.TerminalStatus)).Append(',')
              .Append(Csv(r.UnsupportedReason ?? r.MissingInterface))
              .AppendLine();
        }
        return sb.ToString();
    }

    private static string Csv(string? value)
    {
        value ??= "";
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    private static string Num(double? value) =>
        value is null ? "" : value.Value.ToString("G9", CultureInfo.InvariantCulture);

    private static string Int(int? value) =>
        value is null ? "" : value.Value.ToString(CultureInfo.InvariantCulture);

    private static string Bool(bool? value) =>
        value is null ? "" : (value.Value ? "true" : "false");
}
