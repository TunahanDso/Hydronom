using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>Judges the records of earlier runs with the rules of today. The records themselves stay as they are.</summary>
public static class RecordedRuns
{
    public static int Evaluate(string root, string scenarioPath, string? output)
    {
        var scenario = FleetScenario.Load(scenarioPath);
        string[] folders = [.. Directory.EnumerateFiles(root, "summary.json", SearchOption.AllDirectories).Select(f => Path.GetDirectoryName(f)!).Order(StringComparer.Ordinal)];
        if (folders.Length == 0) throw new FileNotFoundException("No records in this folder");
        var rows = new (string Text, string Csv)[folders.Length];
        Parallel.For(0, folders.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            string name = Path.GetRelativePath(root, folders[i]).Replace('\\', '/');
            try
            {
                var e = MissionEvaluator.Evaluate(RunEvidence.Read(folders[i], scenario));
                File.WriteAllText(Path.Combine(folders[i], $"evaluation-v{MissionEvaluator.Version}.json"), JsonSerializer.Serialize(e, new JsonSerializerOptions { WriteIndented = true }));
                rows[i] = ($"{name}: {e.Result} (declared {e.Declared}) {string.Join(' ', e.FailedCriteria)}", Row(name, e));
            }
            // A record that lacks something is named, not judged by guessing.
            catch (Exception x) when (x is InvalidDataException or JsonException or KeyNotFoundException or IOException) { rows[i] = ($"{name}: NOT_EVALUABLE {x.Message}", $"{name},NOT_EVALUABLE{new string(',', Columns.Count(c => c == ',') - 1)}"); }
        });
        foreach (var (text, _) in rows) Console.WriteLine(text);
        File.WriteAllText(output ?? Path.Combine(root, "evaluation.csv"), Columns + "\n" + string.Join('\n', rows.Select(r => r.Csv)) + "\n", new UTF8Encoding(false));
        return 0;
    }

    private const string Columns = "Record,Result,Declared,FalseCompletion,Seed,TwinMode,LearningMode,Required,Correct,Missed,Wrong,Unresolved,FalsePositives,FalseNegatives,Duplicates,Phantoms,MeanLocalizationErrorM,MaxLocalizationErrorM,ThreeVehicleObjectives,VehiclesRecovered,VehiclesAboveReserve,Collisions,Groundings,NearMisses,ArrivalsOk,Arrivals,FailedCriteria,HardLandings";

    private static string Row(string name, MissionEvaluation e)
    {
        var m = e.Metrics;
        FormattableString row = $"{name},{e.Result},{e.Declared},{e.FalseCompletion},{e.Seed},{e.TwinMode},{e.LearningMode},{m.RequiredObjectives},{m.CorrectObjectives},{m.MissedDetections},{m.WrongClassifications},{m.Unresolved},{m.FalsePositives},{m.FalseNegatives},{m.DuplicateDetections},{m.PhantomCandidates},{m.MeanLocalizationErrorM},{m.MaxLocalizationErrorM},{m.ThreeVehicleObjectives},{m.VehiclesRecovered},{m.VehiclesAboveReserve},{m.Collisions},{m.Groundings},{m.NearMisses},{e.Arrivals.Count(a => a.Satisfied)},{e.Arrivals.Count},{string.Join(' ', e.FailedCriteria)},{m.HardLandings}";
        return row.ToString(CultureInfo.InvariantCulture);
    }
}
