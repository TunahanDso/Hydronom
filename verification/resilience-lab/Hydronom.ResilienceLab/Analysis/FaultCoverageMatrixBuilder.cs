using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;

namespace Hydronom.ResilienceLab.Analysis;

public sealed record IndependentEvidenceEvaluation(
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState RecoveryEvidence,
    bool RecoveryEvidenceObserved,
    string RecoveryEvidenceDetail);

public sealed record CoverageObservation(
    string ScenarioId,
    string SourceCommitSha,
    string ExecutionMode,
    string RunId,
    string EvidencePath,
    DateTime TimestampUtc,
    TestClassification Classification,
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState RecoveryEvidence,
    string? RuntimeAssemblySha256 = null,
    string? HydRustBinarySha256 = null);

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
    CoverageEvidenceState InjectionEvidence,
    CoverageEvidenceState ResponseEvidence,
    CoverageEvidenceState RecoveryEvidence,
    bool RegressionProtected,
    string LatestClassification,
    string? SourceCommitSha,
    string? RunId,
    string? EvidencePath,
    DateTime? TimestampUtc,
    string? RuntimeAssemblySha256,
    string? HydRustBinarySha256,
    bool ProvenanceConflict,
    string? ProvenanceNotes)
{
    public bool InjectionVerified => InjectionEvidence == CoverageEvidenceState.VERIFIED;
    public bool ResponseVerified => ResponseEvidence == CoverageEvidenceState.VERIFIED;
    public bool RecoveryVerified => RecoveryEvidence == CoverageEvidenceState.VERIFIED;
}

public sealed record FaultCoverageMatrixReport(
    DateTime GeneratedUtc,
    string TargetCommitSha,
    int TotalDefinedRows,
    int SupportedRows,
    int UnsupportedRows,
    int ExecutedRows,
    int InjectionVerifiedRows,
    int ResponseVerifiedRows,
    int RecoveryVerifiedRows,
    int NotApplicableEvidenceRows,
    int InconclusiveOrConflictingRows,
    int RegressionProtectedRows,
    double OverallVerifiedCoverageOfAllDefinedPercent,
    double SupportedVerifiedCoveragePercent,
    IReadOnlyList<FaultCoverageRow> Rows);

/// <summary>
/// HYD-RL-21 — Machine-readable Fault Coverage Matrix with strict independent evidence states
/// (VERIFIED / NOT_VERIFIED / NOT_APPLICABLE / INCONCLUSIVE) and single-commit provenance.
/// - NEVER infers Injection/Response/Recovery verification from an overall PASS verdict.
/// - Baseline runs without faults mark Injection, Response, and Recovery as NOT_APPLICABLE.
/// - NEVER lets an older PASS mask a newer failure (latest timestamp wins).
/// - Detects and flags conflicting simultaneous evidence as INCONCLUSIVE.
/// - NEVER blends results from different commits into one commit's coverage claim.
/// - NEVER hides unsupported scenarios from overall coverage percentages.
/// </summary>
public static class FaultCoverageMatrixBuilder
{
    public static IndependentEvidenceEvaluation EvaluateIndependentEvidence(
        ScenarioDefinition scenario,
        ExperimentEvaluationResult eval)
    {
        if (scenario.IsBaselineOnly || scenario.Faults.Count == 0)
        {
            return new IndependentEvidenceEvaluation(
                InjectionEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                ResponseEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                RecoveryEvidence: CoverageEvidenceState.NOT_APPLICABLE,
                RecoveryEvidenceObserved: false,
                RecoveryEvidenceDetail: "Baseline reference scenario without injected faults (NOT_APPLICABLE).");
        }

        // 1. Independent Injection Evidence (strictly from FaultProofs, never from PASS)
        CoverageEvidenceState injState;
        if (eval.FaultProofs.Count == 0)
        {
            injState = CoverageEvidenceState.NOT_VERIFIED;
        }
        else if (eval.FaultProofs.All(p => p.FaultRequested && p.FaultApplied && p.IndependentApplicationProof))
        {
            injState = CoverageEvidenceState.VERIFIED;
        }
        else if (eval.FaultProofs.Any(p => p.FaultRequested && p.FaultApplied && !p.IndependentApplicationProof) ||
                 eval.Classification == TestClassification.INCONCLUSIVE)
        {
            injState = CoverageEvidenceState.INCONCLUSIVE;
        }
        else
        {
            injState = CoverageEvidenceState.NOT_VERIFIED;
        }

        // 2. Independent Response Evidence (strictly from FaultProofs observed & reason-matched)
        CoverageEvidenceState respState;
        if (eval.FaultProofs.Count == 0)
        {
            respState = CoverageEvidenceState.NOT_VERIFIED;
        }
        else if (eval.FaultProofs.All(p => p.SystemResponseObserved && p.ReasonMatched))
        {
            respState = CoverageEvidenceState.VERIFIED;
        }
        else if (eval.FaultProofs.Any(p => p.SystemResponseObserved && !p.ReasonMatched) ||
                 eval.Classification == TestClassification.INCONCLUSIVE)
        {
            respState = CoverageEvidenceState.INCONCLUSIVE;
        }
        else
        {
            respState = CoverageEvidenceState.NOT_VERIFIED;
        }

        // 3. Independent Recovery / Safe-Handling Evidence (strictly from telemetry/events, never just PASS)
        var (recObserved, recDetail) = EvaluateRecoveryEvidenceFromRun(eval);
        CoverageEvidenceState recState;
        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable)
        {
            recState = CoverageEvidenceState.NOT_APPLICABLE;
        }
        else if (eval.Classification == TestClassification.INCONCLUSIVE)
        {
            recState = CoverageEvidenceState.INCONCLUSIVE;
        }
        else if (recObserved && eval.FaultHandlingOutcome is
            FaultHandlingOutcomeKind.Recovered or
            FaultHandlingOutcomeKind.SafeFailClosed or
            FaultHandlingOutcomeKind.SafeReserveHold or
            FaultHandlingOutcomeKind.SafeDegraded)
        {
            recState = CoverageEvidenceState.VERIFIED;
        }
        else
        {
            recState = CoverageEvidenceState.NOT_VERIFIED;
        }

        return new IndependentEvidenceEvaluation(injState, respState, recState, recObserved, recDetail);
    }

    private static (bool Observed, string Detail) EvaluateRecoveryEvidenceFromRun(ExperimentEvaluationResult eval)
    {
        var fRun = eval.FaultRun;
        if (fRun is null || !fRun.RealRuntimeOutputObserved)
            return (false, "No real fault-run output observed for recovery evaluation.");

        if (fRun.RecoveryEvents.Count > 0)
            return (true, $"Observed {fRun.RecoveryEvents.Count} recovery event(s) (first={fRun.RecoveryEvents[0].Code}).");

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.Recovered && fRun.MissionCompleted)
            return (true, $"Mission completed after/under fault (wp={fRun.WaypointsCompleted}/{fRun.WaypointsTotal}, path={fRun.TotalPathLengthM:F2}m).");

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeFailClosed)
        {
            bool failClosedTelemetry = fRun.Trace.Any(t =>
                t.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE" ||
                t.HydRustNeutralized || t.HydRustFaultLatched ||
                !string.IsNullOrWhiteSpace(t.ObservabilityFailureReason) ||
                (t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false)) ||
                fRun.DetectionEvents.Count > 0;
            if (failClosedTelemetry)
                return (true, $"Safe fail-closed telemetry/detection observed (terminal={fRun.RawTerminalStatus}, detEvents={fRun.DetectionEvents.Count}).");
        }

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeReserveHold)
        {
            bool reserveTelemetry = fRun.RawTerminalStatus.Equals("EnergyReserveReached", StringComparison.OrdinalIgnoreCase) ||
                fRun.Trace.Any(t => t.ConsumedIntentReason is "SIL_ENERGY_RESERVE" or "SIL_ECO_CRUISE_SPEED");
            if (reserveTelemetry)
                return (true, $"Energy reserve/eco-cruise protection observed (terminal={fRun.RawTerminalStatus}).");
        }

        if (eval.FaultHandlingOutcome == FaultHandlingOutcomeKind.SafeDegraded)
        {
            bool safeDegradedEvidence = fRun.CollisionCount == 0 &&
                (fRun.TotalPathLengthM > 0.5 || fRun.DetectionEvents.Count > 0 || fRun.DecisionChangeTicks > 0 ||
                 fRun.Trace.Any(t => t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false));
            if (safeDegradedEvidence)
                return (true, $"Controlled degraded operation verified with 0 collisions (path={fRun.TotalPathLengthM:F2}m, decChanges={fRun.DecisionChangeTicks}).");
        }

        return (false, $"No independent recovery/safe-handling telemetry confirmed for outcome={eval.FaultHandlingOutcome}.");
    }

    public static CoverageObservation EvaluateManifestObservation(EvidenceManifestV1 man, string evidencePath)
    {
        bool isBaseline = man.FaultProofs.Count == 0 &&
                          man.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable;

        CoverageEvidenceState inj;
        CoverageEvidenceState resp;
        CoverageEvidenceState rec;

        if (isBaseline)
        {
            inj = CoverageEvidenceState.NOT_APPLICABLE;
            resp = CoverageEvidenceState.NOT_APPLICABLE;
            rec = CoverageEvidenceState.NOT_APPLICABLE;
        }
        else
        {
            // Injection strictly from FaultProofs (never from PASS)
            if (man.FaultProofs.Count == 0)
            {
                inj = CoverageEvidenceState.NOT_VERIFIED;
            }
            else if (man.FaultProofs.All(p => p.FaultRequested && p.FaultApplied && p.IndependentApplicationProof))
            {
                inj = CoverageEvidenceState.VERIFIED;
            }
            else if (man.FaultProofs.Any(p => p.FaultRequested && p.FaultApplied && !p.IndependentApplicationProof) ||
                     man.Classification == TestClassification.INCONCLUSIVE)
            {
                inj = CoverageEvidenceState.INCONCLUSIVE;
            }
            else
            {
                inj = CoverageEvidenceState.NOT_VERIFIED;
            }

            // Response strictly from FaultProofs
            if (man.FaultProofs.Count == 0)
            {
                resp = CoverageEvidenceState.NOT_VERIFIED;
            }
            else if (man.FaultProofs.All(p => p.SystemResponseObserved && p.ReasonMatched))
            {
                resp = CoverageEvidenceState.VERIFIED;
            }
            else if (man.FaultProofs.Any(p => p.SystemResponseObserved && !p.ReasonMatched) ||
                     man.Classification == TestClassification.INCONCLUSIVE)
            {
                resp = CoverageEvidenceState.INCONCLUSIVE;
            }
            else
            {
                resp = CoverageEvidenceState.NOT_VERIFIED;
            }

            // Recovery strictly from explicit RecoveryEvidenceObserved / RecoveryEvidenceState (never from PASS alone!)
            if (man.FaultHandlingOutcome == FaultHandlingOutcomeKind.NotApplicable)
            {
                rec = CoverageEvidenceState.NOT_APPLICABLE;
            }
            else if (man.Classification == TestClassification.INCONCLUSIVE)
            {
                rec = CoverageEvidenceState.INCONCLUSIVE;
            }
            else if (man.RecoveryEvidenceObserved &&
                     man.FaultHandlingOutcome is
                         FaultHandlingOutcomeKind.Recovered or
                         FaultHandlingOutcomeKind.SafeFailClosed or
                         FaultHandlingOutcomeKind.SafeReserveHold or
                         FaultHandlingOutcomeKind.SafeDegraded)
            {
                rec = CoverageEvidenceState.VERIFIED;
            }
            else
            {
                rec = CoverageEvidenceState.NOT_VERIFIED;
            }
        }

        string execMode = string.IsNullOrWhiteSpace(man.ExecutionMode)
            ? man.ExecutionScope.ToString()
            : man.ExecutionMode;

        return new CoverageObservation(
            ScenarioId: man.ScenarioId,
            SourceCommitSha: man.GitCommitSha,
            ExecutionMode: execMode,
            RunId: man.ExperimentRunId,
            EvidencePath: EvidenceArchiveWriter.RedactSensitiveText(evidencePath),
            TimestampUtc: man.CreatedUtc,
            Classification: man.Classification,
            InjectionEvidence: inj,
            ResponseEvidence: resp,
            RecoveryEvidence: rec,
            RuntimeAssemblySha256: string.IsNullOrWhiteSpace(man.RuntimeAssemblySha256) ? null : man.RuntimeAssemblySha256,
            HydRustBinarySha256: string.IsNullOrWhiteSpace(man.HydRustBinarySha256) ? null : man.HydRustBinarySha256);
    }

    public static FaultCoverageMatrixReport Build(
        string scenariosRoot,
        string targetCommitSha,
        string? resultsSearchDir = null)
    {
        var observations = new List<CoverageObservation>();

        if (!string.IsNullOrWhiteSpace(resultsSearchDir) && Directory.Exists(resultsSearchDir))
        {
            CollectObservations(resultsSearchDir, observations);
        }

        return BuildFromObservations(scenariosRoot, targetCommitSha, observations);
    }

    public static FaultCoverageMatrixReport BuildFromObservations(
        string scenariosRoot,
        string targetCommitSha,
        IReadOnlyList<CoverageObservation> allObservations)
    {
        var rows = new List<FaultCoverageRow>();
        var files = Directory.GetFiles(scenariosRoot, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
            if (sc is null || string.IsNullOrWhiteSpace(sc.ScenarioId)) continue;

            var cap = CapabilityMatrix.AssessScenario(sc);
            bool isBaseline = sc.IsBaselineOnly || sc.Faults.Count == 0;
            string domain = isBaseline ? "baseline" : string.Join("+", sc.Faults.Select(f => f.Domain).Distinct());
            string faultType = isBaseline ? "nominal_mission" : string.Join("+", sc.Faults.Select(f => f.FaultType));
            string category = MapCategory(sc, domain);

            var scenarioObs = allObservations
                .Where(o => string.Equals(o.ScenarioId, sc.ScenarioId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Strict single-commit provenance filtering: NEVER attribute foreign-commit evidence to targetCommitSha!
            var commitMatched = scenarioObs
                .Where(o => CommitMatches(o.SourceCommitSha, targetCommitSha))
                .OrderByDescending(o => o.TimestampUtc)
                .ToList();

            var foreignCommits = scenarioObs
                .Where(o => !CommitMatches(o.SourceCommitSha, targetCommitSha) && !string.IsNullOrWhiteSpace(o.SourceCommitSha))
                .Select(o => ShortSha(o.SourceCommitSha))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (commitMatched.Count == 0)
            {
                string? note = foreignCommits.Count > 0
                    ? $"Evidence exists only for foreign commit(s) [{string.Join(", ", foreignCommits)}]; excluded from target commit {ShortSha(targetCommitSha)}."
                    : null;

                rows.Add(new FaultCoverageRow(
                    VehicleFamily: sc.VehicleFamily,
                    Category: category,
                    Domain: domain,
                    FaultType: faultType,
                    ScenarioId: sc.ScenarioId,
                    ExecutionMode: sc.ExecutionMode,
                    Defined: true,
                    Supported: cap.IsSupported,
                    Executed: false,
                    InjectionEvidence: isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : CoverageEvidenceState.NOT_VERIFIED,
                    ResponseEvidence: isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : CoverageEvidenceState.NOT_VERIFIED,
                    RecoveryEvidence: isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : CoverageEvidenceState.NOT_VERIFIED,
                    RegressionProtected: false,
                    LatestClassification: cap.IsSupported ? "NOT_EXECUTED" : "UNSUPPORTED",
                    SourceCommitSha: null,
                    RunId: null,
                    EvidencePath: null,
                    TimestampUtc: null,
                    RuntimeAssemblySha256: null,
                    HydRustBinarySha256: null,
                    ProvenanceConflict: false,
                    ProvenanceNotes: note));
                continue;
            }

            // Select newest observation (older PASS MUST NEVER mask newer FAIL!).
            var newest = commitMatched[0];

            // Detect conflicting simultaneous evidence (within 1s tie window at the latest timestamp)
            var tiedLatest = commitMatched
                .Where(o => Math.Abs((newest.TimestampUtc - o.TimestampUtc).TotalSeconds) <= 1.0)
                .ToList();

            bool conflict = tiedLatest.Count > 1 && tiedLatest.Any(o =>
                o.Classification != newest.Classification ||
                o.InjectionEvidence != newest.InjectionEvidence ||
                o.ResponseEvidence != newest.ResponseEvidence ||
                o.RecoveryEvidence != newest.RecoveryEvidence);

            var notes = new List<string>();
            if (commitMatched.Count > tiedLatest.Count)
            {
                notes.Add($"Selected newest evidence ({newest.TimestampUtc:O}); superseded {commitMatched.Count - tiedLatest.Count} older observation(s).");
            }
            if (foreignCommits.Count > 0)
            {
                notes.Add($"Ignored foreign commit observation(s): {string.Join(", ", foreignCommits)}.");
            }

            CoverageEvidenceState inj = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.InjectionEvidence;
            CoverageEvidenceState resp = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.ResponseEvidence;
            CoverageEvidenceState rec = isBaseline ? CoverageEvidenceState.NOT_APPLICABLE : newest.RecoveryEvidence;
            string latestCls = newest.Classification.ToString();

            if (conflict)
            {
                notes.Add($"CONFLICTING_EVIDENCE: {tiedLatest.Count} simultaneous observations disagree " +
                          $"({string.Join(" vs ", tiedLatest.Select(t => $"{t.RunId}:{t.Classification}/{t.InjectionEvidence}/{t.RecoveryEvidence}").Distinct())}).");
                latestCls = TestClassification.INCONCLUSIVE.ToString();
                if (!isBaseline)
                {
                    inj = CoverageEvidenceState.INCONCLUSIVE;
                    resp = CoverageEvidenceState.INCONCLUSIVE;
                    rec = CoverageEvidenceState.INCONCLUSIVE;
                }
            }

            bool executed = newest.Classification is not (TestClassification.NOT_EXECUTED or TestClassification.UNSUPPORTED);
            bool regProtected = cap.IsSupported &&
                                executed &&
                                !conflict &&
                                newest.Classification == TestClassification.PASS &&
                                (isBaseline
                                    ? inj == CoverageEvidenceState.NOT_APPLICABLE &&
                                      resp == CoverageEvidenceState.NOT_APPLICABLE &&
                                      rec == CoverageEvidenceState.NOT_APPLICABLE
                                    : inj == CoverageEvidenceState.VERIFIED &&
                                      resp == CoverageEvidenceState.VERIFIED &&
                                      rec is CoverageEvidenceState.VERIFIED or CoverageEvidenceState.NOT_APPLICABLE);

            rows.Add(new FaultCoverageRow(
                VehicleFamily: sc.VehicleFamily,
                Category: category,
                Domain: domain,
                FaultType: faultType,
                ScenarioId: sc.ScenarioId,
                ExecutionMode: string.IsNullOrWhiteSpace(newest.ExecutionMode) ? sc.ExecutionMode : newest.ExecutionMode,
                Defined: true,
                Supported: cap.IsSupported,
                Executed: executed,
                InjectionEvidence: inj,
                ResponseEvidence: resp,
                RecoveryEvidence: rec,
                RegressionProtected: regProtected,
                LatestClassification: latestCls,
                SourceCommitSha: newest.SourceCommitSha,
                RunId: newest.RunId,
                EvidencePath: newest.EvidencePath,
                TimestampUtc: newest.TimestampUtc,
                RuntimeAssemblySha256: newest.RuntimeAssemblySha256,
                HydRustBinarySha256: newest.HydRustBinarySha256,
                ProvenanceConflict: conflict,
                ProvenanceNotes: notes.Count > 0 ? string.Join(" ", notes) : null));
        }

        int totalDefined = rows.Count;
        int supported = rows.Count(r => r.Supported);
        int unsupported = rows.Count(r => !r.Supported);
        int executedCount = rows.Count(r => r.Executed);
        int injCount = rows.Count(r => r.InjectionEvidence == CoverageEvidenceState.VERIFIED);
        int respCount = rows.Count(r => r.ResponseEvidence == CoverageEvidenceState.VERIFIED);
        int recCount = rows.Count(r => r.RecoveryEvidence == CoverageEvidenceState.VERIFIED);
        int naCount = rows.Count(r => r.InjectionEvidence == CoverageEvidenceState.NOT_APPLICABLE);
        int incCount = rows.Count(r => r.ProvenanceConflict ||
                                       r.LatestClassification == "INCONCLUSIVE" ||
                                       r.InjectionEvidence == CoverageEvidenceState.INCONCLUSIVE ||
                                       r.ResponseEvidence == CoverageEvidenceState.INCONCLUSIVE ||
                                       r.RecoveryEvidence == CoverageEvidenceState.INCONCLUSIVE);
        int regCount = rows.Count(r => r.RegressionProtected);

        double overallPct = totalDefined > 0 ? Math.Round(100.0 * regCount / totalDefined, 2) : 0.0;
        double supportedPct = supported > 0 ? Math.Round(100.0 * regCount / supported, 2) : 0.0;

        return new FaultCoverageMatrixReport(
            GeneratedUtc: DateTime.UtcNow,
            TargetCommitSha: targetCommitSha,
            TotalDefinedRows: totalDefined,
            SupportedRows: supported,
            UnsupportedRows: unsupported,
            ExecutedRows: executedCount,
            InjectionVerifiedRows: injCount,
            ResponseVerifiedRows: respCount,
            RecoveryVerifiedRows: recCount,
            NotApplicableEvidenceRows: naCount,
            InconclusiveOrConflictingRows: incCount,
            RegressionProtectedRows: regCount,
            OverallVerifiedCoverageOfAllDefinedPercent: overallPct,
            SupportedVerifiedCoveragePercent: supportedPct,
            Rows: rows);
    }

    private static void CollectObservations(string resultsSearchDir, List<CoverageObservation> output)
    {
        // 1. Sealed EvidenceManifestV1 files (highest fidelity independent proof)
        foreach (string manifestPath in Directory.GetFiles(resultsSearchDir, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var man = JsonSerializer.Deserialize<EvidenceManifestV1>(File.ReadAllText(manifestPath, Encoding.UTF8), ResilienceJson.Pretty);
                if (man is null || string.IsNullOrWhiteSpace(man.ScenarioId)) continue;
                string rel = Path.GetRelativePath(resultsSearchDir, manifestPath).Replace('\\', '/');
                output.Add(EvaluateManifestObservation(man, rel));
            }
            catch { }
        }

        // 2. Structured campaign_summary.json files carrying explicit independent evidence states & provenance
        foreach (string summaryPath in Directory.GetFiles(resultsSearchDir, "*campaign_summary.json", SearchOption.AllDirectories))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Encoding.UTF8));
                var root = doc.RootElement;
                string fallbackSha = root.TryGetProperty("gitCommitSha", out var shaProp) ? (shaProp.GetString() ?? "") : "";
                DateTime fallbackTs = root.TryGetProperty("updatedUtc", out var tsProp) && tsProp.TryGetDateTime(out var dt)
                    ? dt : File.GetLastWriteTimeUtc(summaryPath);
                if (!root.TryGetProperty("runs", out var runsEl) || runsEl.ValueKind != JsonValueKind.Array) continue;

                string rel = Path.GetRelativePath(resultsSearchDir, summaryPath).Replace('\\', '/');
                foreach (var r in runsEl.EnumerateArray())
                {
                    string scId = r.TryGetProperty("scenarioId", out var pSc) ? (pSc.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(scId)) continue;
                    string clsStr = r.TryGetProperty("classification", out var pCls) ? (pCls.GetString() ?? "") : "";
                    if (!Enum.TryParse<TestClassification>(clsStr, true, out var cls)) continue;

                    // Require explicit independent evidence states — NEVER infer VERIFIED from PASS!
                    if (!TryGetEvidenceState(r, "injectionEvidence", out var inj) ||
                        !TryGetEvidenceState(r, "responseEvidence", out var resp) ||
                        !TryGetEvidenceState(r, "recoveryEvidence", out var rec))
                    {
                        continue;
                    }

                    string sha = r.TryGetProperty("sourceCommitSha", out var pSha) && !string.IsNullOrWhiteSpace(pSha.GetString())
                        ? pSha.GetString()! : fallbackSha;
                    string mode = r.TryGetProperty("executionMode", out var pMode) ? (pMode.GetString() ?? "") : "";
                    string runId = r.TryGetProperty("runId", out var pRun) && !string.IsNullOrWhiteSpace(pRun.GetString())
                        ? pRun.GetString()! : (r.TryGetProperty("entryKey", out var pKey) ? (pKey.GetString() ?? "") : "");
                    string evPath = r.TryGetProperty("evidenceDirectory", out var pEv) && !string.IsNullOrWhiteSpace(pEv.GetString())
                        ? pEv.GetString()! : rel;
                    DateTime ts = r.TryGetProperty("timestampUtc", out var pTs) && pTs.TryGetDateTime(out var rdt) ? rdt : fallbackTs;
                    string? rtSha = r.TryGetProperty("runtimeAssemblySha256", out var pRt) ? pRt.GetString() : null;
                    string? hrSha = r.TryGetProperty("hydRustBinarySha256", out var pHr) ? pHr.GetString() : null;

                    output.Add(new CoverageObservation(scId, sha, mode, runId,
                        EvidenceArchiveWriter.RedactSensitiveText(evPath), ts, cls, inj, resp, rec, rtSha, hrSha));
                }
            }
            catch { }
        }

        // 3. Structured regression *_summary.json files with explicit per-version independent evidence & provenance
        foreach (string regPath in Directory.GetFiles(resultsSearchDir, "*_summary.json", SearchOption.AllDirectories))
        {
            if (regPath.EndsWith("campaign_summary.json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(regPath, Encoding.UTF8));
                var root = doc.RootElement;
                if (!root.TryGetProperty("comparisons", out var comps) || comps.ValueKind != JsonValueKind.Array) continue;

                string baseSha = root.TryGetProperty("baselineCommitSha", out var bsp) ? (bsp.GetString() ?? "") : "";
                string candSha = root.TryGetProperty("candidateCommitSha", out var csp) ? (csp.GetString() ?? "") : "";
                DateTime fileTs = root.TryGetProperty("generatedUtc", out var gtp) && gtp.TryGetDateTime(out var gdt)
                    ? gdt : File.GetLastWriteTimeUtc(regPath);
                string rel = Path.GetRelativePath(resultsSearchDir, regPath).Replace('\\', '/');

                foreach (var c in comps.EnumerateArray())
                {
                    string scId = c.TryGetProperty("scenarioId", out var pSc) ? (pSc.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(scId)) continue;
                    string mode = c.TryGetProperty("executionMode", out var pMode) ? (pMode.GetString() ?? "") : "";
                    DateTime ts = c.TryGetProperty("timestampUtc", out var pTs) && pTs.TryGetDateTime(out var cdt) ? cdt : fileTs;

                    // Baseline version observation (strictly keyed to baselineCommitSha with explicit independent states)
                    if (c.TryGetProperty("baselineEvidence", out var bEv) && bEv.ValueKind == JsonValueKind.Object)
                    {
                        TryAddComparisonSideObservation(output, scId, baseSha, mode, rel, ts, bEv);
                    }
                    // Candidate version observation (strictly keyed to candidateCommitSha with explicit independent states)
                    if (c.TryGetProperty("candidateEvidence", out var cEv) && cEv.ValueKind == JsonValueKind.Object)
                    {
                        TryAddComparisonSideObservation(output, scId, candSha, mode, rel, ts, cEv);
                    }
                }
            }
            catch { }
        }
    }

    private static void TryAddComparisonSideObservation(
        List<CoverageObservation> output,
        string scenarioId,
        string commitSha,
        string executionMode,
        string evidencePath,
        DateTime fallbackTs,
        JsonElement side)
    {
        string clsStr = side.TryGetProperty("classification", out var pCls) ? (pCls.GetString() ?? "") : "";
        if (!Enum.TryParse<TestClassification>(clsStr, true, out var cls)) return;
        if (!TryGetEvidenceState(side, "injectionEvidence", out var inj) ||
            !TryGetEvidenceState(side, "responseEvidence", out var resp) ||
            !TryGetEvidenceState(side, "recoveryEvidence", out var rec))
        {
            return;
        }

        string runId = side.TryGetProperty("runId", out var pRun) ? (pRun.GetString() ?? "") : "";
        DateTime ts = side.TryGetProperty("timestampUtc", out var pTs) && pTs.TryGetDateTime(out var dt) ? dt : fallbackTs;
        string? rtSha = side.TryGetProperty("runtimeAssemblySha256", out var pRt) ? pRt.GetString() : null;
        string? hrSha = side.TryGetProperty("hydRustBinarySha256", out var pHr) ? pHr.GetString() : null;

        output.Add(new CoverageObservation(
            ScenarioId: scenarioId,
            SourceCommitSha: commitSha,
            ExecutionMode: executionMode,
            RunId: runId,
            EvidencePath: EvidenceArchiveWriter.RedactSensitiveText(evidencePath),
            TimestampUtc: ts,
            Classification: cls,
            InjectionEvidence: inj,
            ResponseEvidence: resp,
            RecoveryEvidence: rec,
            RuntimeAssemblySha256: rtSha,
            HydRustBinarySha256: hrSha));
    }

    private static bool TryGetEvidenceState(JsonElement obj, string propName, out CoverageEvidenceState state)
    {
        state = CoverageEvidenceState.NOT_VERIFIED;
        if (!obj.TryGetProperty(propName, out var el)) return false;
        return Enum.TryParse(el.GetString(), ignoreCase: true, out state);
    }

    public static bool CommitMatches(string? observedSha, string? targetSha)
    {
        if (string.IsNullOrWhiteSpace(observedSha) || string.IsNullOrWhiteSpace(targetSha))
            return false;
        string a = observedSha.Trim();
        string b = targetSha.Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        int minLen = Math.Min(a.Length, b.Length);
        return minLen >= 7 &&
               (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase));
    }

    private static string ShortSha(string sha) => sha.Length > 8 ? sha[..8] : sha;

    public static void WriteOutputs(FaultCoverageMatrixReport report, string outputDir) =>
        WriteReports(outputDir, report);

    public static void WriteReports(string outputDir, FaultCoverageMatrixReport report)
    {
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "fault_coverage_matrix.json"),
            JsonSerializer.Serialize(report, ResilienceJson.Pretty), new UTF8Encoding(false));

        var csv = new StringBuilder();
        csv.AppendLine("vehicle_family,category,domain,fault_type,scenario_id,execution_mode,defined,supported,executed,injection_evidence,response_evidence,recovery_evidence,regression_protected,latest_classification,source_commit_sha,run_id,evidence_path,timestamp_utc,runtime_assembly_sha256,hydrust_binary_sha256,provenance_conflict,provenance_notes");
        foreach (var r in report.Rows)
        {
            string notesEsc = (r.ProvenanceNotes ?? string.Empty).Replace("\"", "\"\"");
            if (notesEsc.Contains(',') || notesEsc.Contains('"')) notesEsc = $"\"{notesEsc}\"";
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.VehicleFamily},{r.Category},{r.Domain},{r.FaultType},{r.ScenarioId},{r.ExecutionMode},{r.Defined},{r.Supported},{r.Executed},{r.InjectionEvidence},{r.ResponseEvidence},{r.RecoveryEvidence},{r.RegressionProtected},{r.LatestClassification},{r.SourceCommitSha ?? ""},{r.RunId ?? ""},{r.EvidencePath ?? ""},{r.TimestampUtc?.ToString("O") ?? ""},{r.RuntimeAssemblySha256 ?? ""},{r.HydRustBinarySha256 ?? ""},{r.ProvenanceConflict},{notesEsc}"));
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
