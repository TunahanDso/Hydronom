using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

/// <summary>Judges the records of earlier runs with the rules of today. The records themselves stay as they are.</summary>
public static class RecordedRuns
{
    /// <param name="given">A scenario for all records. Without it each record is judged with the scenario that its manifest names.</param>
    public static int Evaluate(string root, string scenarios, string? given, string? output)
    {
        var known = (given is not null ? [given] : Directory.EnumerateFiles(scenarios, "*.json")).Select(f => (Path: f, Scenario: FleetScenario.Load(f))).ToDictionary(s => s.Scenario.Id, StringComparer.Ordinal);
        string[] folders = [.. Directory.EnumerateFiles(root, "summary.json", SearchOption.AllDirectories).Select(f => Path.GetDirectoryName(f)!).Order(StringComparer.Ordinal)];
        if (folders.Length == 0) throw new FileNotFoundException("No records in this folder");
        var rows = new (string Text, string Csv)[folders.Length];
        Parallel.For(0, folders.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            string name = Path.GetRelativePath(root, folders[i]).Replace('\\', '/');
            try
            {
                var (scenario, changed) = ScenarioOf(folders[i], known);
                if (changed) name += " [scenario file changed since the run]";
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

    /// <summary>The map of a record. Objects of another map would make every result wrong, so there is no fallback.</summary>
    private static (FleetScenario Scenario, bool Changed) ScenarioOf(string folder, Dictionary<string, (string Path, FleetScenario Scenario)> known)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
        string id = manifest.RootElement.GetProperty("ScenarioId").GetString() ?? "";
        if (!known.TryGetValue(id, out var s)) throw new InvalidDataException($"flown on {id} which is not among {string.Join(' ', known.Keys.Order(StringComparer.Ordinal))}");
        string? hash = manifest.RootElement.TryGetProperty("ScenarioSha256", out var h) ? h.GetString() : null;
        return (s.Scenario, hash is not null && hash != Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(s.Path))));
    }

    private const string Columns = "Record,Result,Declared,FalseCompletion,Seed,TwinMode,LearningMode,Required,Correct,Missed,Wrong,Unresolved,FalsePositives,FalseNegatives,Duplicates,Phantoms,MeanLocalizationErrorM,MaxLocalizationErrorM,ThreeVehicleObjectives,VehiclesRecovered,VehiclesAboveReserve,Collisions,Groundings,NearMisses,ArrivalsOk,Arrivals,FailedCriteria,HardLandings";

    private static string Row(string name, MissionEvaluation e)
    {
        var m = e.Metrics;
        FormattableString row = $"{name},{e.Result},{e.Declared},{e.FalseCompletion},{e.Seed},{e.TwinMode},{e.LearningMode},{m.RequiredObjectives},{m.CorrectObjectives},{m.MissedDetections},{m.WrongClassifications},{m.Unresolved},{m.FalsePositives},{m.FalseNegatives},{m.DuplicateDetections},{m.PhantomCandidates},{m.MeanLocalizationErrorM},{m.MaxLocalizationErrorM},{m.ThreeVehicleObjectives},{m.VehiclesRecovered},{m.VehiclesAboveReserve},{m.Collisions},{m.Groundings},{m.NearMisses},{e.Arrivals.Count(a => a.Satisfied)},{e.Arrivals.Count},{string.Join(' ', e.FailedCriteria)},{m.HardLandings}";
        return row.ToString(CultureInfo.InvariantCulture);
    }
}
