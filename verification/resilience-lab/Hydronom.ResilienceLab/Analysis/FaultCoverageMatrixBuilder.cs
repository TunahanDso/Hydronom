using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Analysis;

public sealed record FaultCoverageRow(
    string VehicleFamily,
    string Category,
    string Domain,
    string FaultType,
    string ScenarioId,
    string ExecutionMode,
    bool Defined,
    bool Supported,
    bool Executed,
    bool InjectionVerified,
    bool ResponseVerified,
    bool RecoveryVerified,
    bool RegressionProtected,
    string LatestClassification);

public sealed record FaultCoverageMatrixReport(
    DateTime GeneratedUtc,
    string GitCommitSha,
    int TotalDefinedRows,
    int SupportedRows,
    int UnsupportedRows,
    int ExecutedRows,
    int InjectionVerifiedRows,
    int ResponseVerifiedRows,
    int RecoveryVerifiedRows,
    int RegressionProtectedRows,
    double OverallVerifiedCoverageOfAllDefinedPercent,
    double SupportedVerifiedCoveragePercent,
    IReadOnlyList<FaultCoverageRow> Rows);

/// <summary>
/// HYD-RL-21 — Machine-readable Fault Coverage Matrix across Vehicle Families and Fault Categories
/// (Sensor, Actuator, Environment, Communication, Energy, RuntimeLifecycle).
/// NEVER hides unsupported scenarios from overall coverage percentages!
/// </summary>
public static class FaultCoverageMatrixBuilder
{
    public static FaultCoverageMatrixReport Build(
        string scenariosRoot,
        string gitCommitSha,
        string? resultsSearchDir = null)
    {
        // Load any archived manifests or campaign summary entries to populate Executed/Verified columns from real evidence!
        var observedByScenario = new Dictionary<string, (TestClassification Class, bool InjOk, bool RespOk, bool RecOk)>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(resultsSearchDir) && Directory.Exists(resultsSearchDir))
        {
            foreach (string manifestPath in Directory.GetFiles(resultsSearchDir, "manifest.json", SearchOption.AllDirectories))
            {
                try
                {
                    var man = JsonSerializer.Deserialize<EvidenceManifestV1>(File.ReadAllText(manifestPath, Encoding.UTF8), ResilienceJson.Pretty);
                    if (man is null || string.IsNullOrWhiteSpace(man.ScenarioId)) continue;
                    bool inj = man.FaultProofs.Count == 0
                        ? man.Classification == TestClassification.PASS
                        : man.FaultProofs.All(p => p.FaultApplied && p.IndependentApplicationProof);
                    bool resp = man.FaultProofs.Count == 0
                        ? man.Classification == TestClassification.PASS
                        : man.FaultProofs.All(p => p.SystemResponseObserved && p.ReasonMatched);
                    bool rec = man.FaultHandlingOutcome is FaultHandlingOutcomeKind.Recovered or FaultHandlingOutcomeKind.SafeFailClosed or FaultHandlingOutcomeKind.SafeReserveHold or FaultHandlingOutcomeKind.NotApplicable &&
                               man.Classification == TestClassification.PASS;
                    observedByScenario[man.ScenarioId] = (man.Classification, inj, resp, rec);
                }
                catch { }
            }

            foreach (string csvPath in Directory.GetFiles(resultsSearchDir, "*_runs.csv", SearchOption.AllDirectories))
            {
                try
                {
                    foreach (string line in File.ReadLines(csvPath, Encoding.UTF8).Skip(1))
                    {
                        var cols = line.Split(',');
                        if (cols.Length < 8) continue;
                        string scId = cols[0].Trim();
                        if (!Enum.TryParse<TestClassification>(cols[3].Trim(), out var cls)) continue;
                        bool proof = bool.TryParse(cols[7].Trim(), out var p) && p;
                        bool pass = cls == TestClassification.PASS;
                        observedByScenario[scId] = (cls, pass && proof, pass && proof, pass);
                    }
                }
                catch { }
            }

            foreach (string cmpCsv in Directory.GetFiles(resultsSearchDir, "*_comparisons.csv", SearchOption.AllDirectories))
            {
                try
                {
                    foreach (string line in File.ReadLines(cmpCsv, Encoding.UTF8).Skip(1))
                    {
                        var cols = line.Split(',');
                        if (cols.Length < 8) continue;
                        string scId = cols[0].Trim();
                        if (!Enum.TryParse<TestClassification>(cols[6].Trim(), out var candCls)) continue;
                        bool pass = candCls == TestClassification.PASS;
                        if (!observedByScenario.ContainsKey(scId) || pass)
                            observedByScenario[scId] = (candCls, pass, pass, pass);
                    }
                }
                catch { }
            }
        }

        var rows = new List<FaultCoverageRow>();
        var files = Directory.GetFiles(scenariosRoot, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
            if (sc is null || string.IsNullOrWhiteSpace(sc.ScenarioId)) continue;

            var cap = CapabilityMatrix.AssessScenario(sc);
            string domain = sc.Faults.Count == 0 ? "baseline" : string.Join("+", sc.Faults.Select(f => f.Domain).Distinct());
            string faultType = sc.Faults.Count == 0 ? "nominal_mission" : string.Join("+", sc.Faults.Select(f => f.FaultType));
            string category = MapCategory(sc, domain);

            bool hasObs = observedByScenario.TryGetValue(sc.ScenarioId, out var obs);
            bool executed = hasObs && obs.Class is not (TestClassification.NOT_EXECUTED or TestClassification.UNSUPPORTED);
            bool injOk = hasObs && obs.InjOk;
            bool respOk = hasObs && obs.RespOk;
            bool recOk = hasObs && obs.RecOk;
            bool regProtected = cap.IsSupported && executed && obs.Class == TestClassification.PASS;
            string latestCls = hasObs ? obs.Class.ToString() : (cap.IsSupported ? "NOT_EXECUTED" : "UNSUPPORTED");

            rows.Add(new FaultCoverageRow(
                VehicleFamily: sc.VehicleFamily,
                Category: category,
                Domain: domain,
                FaultType: faultType,
                ScenarioId: sc.ScenarioId,
                ExecutionMode: sc.ExecutionMode,
                Defined: true,
                Supported: cap.IsSupported,
                Executed: executed,
                InjectionVerified: injOk,
                ResponseVerified: respOk,
                RecoveryVerified: recOk,
                RegressionProtected: regProtected,
                LatestClassification: latestCls));
        }

        int total = rows.Count;
        int supported = rows.Count(r => r.Supported);
        int unsupported = total - supported;
        int execCount = rows.Count(r => r.Executed);
        int injCount = rows.Count(r => r.InjectionVerified);
        int respCount = rows.Count(r => r.ResponseVerified);
        int recCount = rows.Count(r => r.RecoveryVerified);
        int regCount = rows.Count(r => r.RegressionProtected);

        // Explicitly compute BOTH all-defined percentage (never hiding unsupported!) and supported-only percentage.
        double overallPct = total > 0 ? (100.0 * recCount / total) : 0.0;
        double supportedPct = supported > 0 ? (100.0 * recCount / supported) : 0.0;

        return new FaultCoverageMatrixReport(
            GeneratedUtc: DateTime.UtcNow,
            GitCommitSha: gitCommitSha,
            TotalDefinedRows: total,
            SupportedRows: supported,
            UnsupportedRows: unsupported,
            ExecutedRows: execCount,
            InjectionVerifiedRows: injCount,
            ResponseVerifiedRows: respCount,
            RecoveryVerifiedRows: recCount,
            RegressionProtectedRows: regCount,
            OverallVerifiedCoverageOfAllDefinedPercent: Math.Round(overallPct, 2),
            SupportedVerifiedCoveragePercent: Math.Round(supportedPct, 2),
            Rows: rows);
    }

    public static void WriteOutputs(FaultCoverageMatrixReport report, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "fault_coverage_matrix.json"),
            JsonSerializer.Serialize(report, ResilienceJson.Pretty), new UTF8Encoding(false));

        var csv = new StringBuilder();
        csv.AppendLine("vehicle_family,category,domain,fault_type,scenario_id,execution_mode,defined,supported,executed,injection_verified,response_verified,recovery_verified,regression_protected,latest_classification");
        foreach (var r in report.Rows)
        {
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.VehicleFamily},{r.Category},{r.Domain},{r.FaultType},{r.ScenarioId},{r.ExecutionMode},{r.Defined},{r.Supported},{r.Executed},{r.InjectionVerified},{r.ResponseVerified},{r.RecoveryVerified},{r.RegressionProtected},{r.LatestClassification}"));
        }
        File.WriteAllText(Path.Combine(outputDir, "fault_coverage_matrix.csv"), csv.ToString(), new UTF8Encoding(false));
    }

    private static string MapCategory(ScenarioDefinition sc, string domain)
    {
        if (sc.Tags.Contains("lifecycle", StringComparer.OrdinalIgnoreCase) || domain == "baseline")
            return "RuntimeLifecycle";
        if (domain.Contains("sensor", StringComparison.OrdinalIgnoreCase))
            return "Sensor";
        if (domain.Contains("actuator", StringComparison.OrdinalIgnoreCase))
            return "Actuator";
        if (domain.Contains("process_link", StringComparison.OrdinalIgnoreCase))
            return "Communication";
        if (domain.Contains("energy", StringComparison.OrdinalIgnoreCase))
            return "Energy";
        if (domain.Contains("environment", StringComparison.OrdinalIgnoreCase))
            return "Environment";
        return "RuntimeLifecycle";
    }
}
