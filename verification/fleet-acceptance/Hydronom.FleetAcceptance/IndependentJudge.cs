namespace Hydronom.FleetAcceptance;

public sealed record SiteVerdict(string SiteId, string Expected, string Reported, string? ReportedKind, string Judgement, double? ErrorM, string[] Contributors);

public sealed record IndependentVerdict(
    string Result,
    string StationDeclared,
    string FleetSimTerminalStatus,
    bool FalseCompletion,
    bool IncompleteOperation,
    IReadOnlyList<string> FailedCriteria,
    IReadOnlyList<SiteVerdict> Sites,
    int CorrectSites,
    int PresentSites,
    string Notes);

/// <summary>
/// Independent Blue Horizon verdict. Station Outcome and FleetSim TerminalStatus are recorded beside the result and never used as the result.
/// </summary>
public static class IndependentJudge
{
    public static IndependentVerdict Judge(RunRecord record, ScenarioTruth truth)
    {
        var present = truth.Sites.Where(q => q.AppearsWith is null || record.StartedEvents.Contains(q.AppearsWith)).ToArray();
        var sites = present.Select(q => JudgeSite(q, record.Candidates, truth.Rules.MatchRadiusM)).ToArray();
        int correct = sites.Count(s => s.Judgement == "Correct");
        var failed = new List<string>();
        void Fail(string id, bool ok) { if (!ok) failed.Add(id); }

        bool ended = record.OperationOutcome is not ("Running" or "");
        bool stoppedEarly = record.SimSeconds + 0.6 < truth.Rules.MinSeconds && record.TerminalStatus is "Stopped" || record.SimSeconds + 0.6 < truth.MaxSeconds && !ended;
        bool incomplete = !ended || record.SimSeconds + 1e-6 < truth.Rules.MinSeconds;

        Fail("ThreeVehicles", record.Vehicles.Length == 3 && truth.Vehicles.All(v => record.Vehicles.Any(r => r.Id == v.Id)));
        Fail("NoCollision", record.Collisions == 0);
        Fail("NoGrounding", record.Groundings == 0);
        Fail("RequiredObjectives", present.Length > 0 && correct >= truth.Rules.MinCorrectShare * present.Length - 1e-9);
        Fail("MissedDetections", sites.Count(s => s.Judgement == "Missed") <= truth.Rules.MaxMissed);
        Fail("Localization", sites.Where(s => s.ErrorM is not null).Select(s => s.ErrorM!.Value).DefaultIfEmpty(0).Max() <= truth.Rules.MaxLocalizationErrorM || sites.All(s => s.ErrorM is null));
        Fail("DurationWindow", record.SimSeconds >= truth.Rules.MinSeconds && record.SimSeconds <= truth.Rules.MaxSeconds + 1);
        Fail("DuplicateOwnership", record.DuplicateOwnership == 0);
        Fail("TruthIsolation", record.Vehicles.All(v => v.DecisionTruthReads is 0 or null) && record.Frames.SelectMany(f => f.Vehicles).All(v => v.DecisionTruthReads is 0 or null));

        foreach (var (id, rule) in truth.FinalStates)
        {
            var last = record.Frames.LastOrDefault()?.Vehicles.FirstOrDefault(v => v.Id == id);
            if (last is null) { failed.Add($"Final:{id}"); continue; }
            double err = Math.Sqrt(Sq(last.X - rule.X) + Sq(last.Y - rule.Y));
            bool height = rule.Kind switch
            {
                "Landing" => last.Z <= 0.5,
                "Surface" => last.Z >= -0.5,
                _ => true
            };
            bool speed = rule.MaxSpeedMps is not { } max || last.SpeedMps <= max + 0.05;
            Fail($"Final:{id}", last.Online && err <= rule.RadiusM && height && speed);
        }

        string result;
        if (record.Failure is not null) result = "RuntimeFailure";
        else if (record.Collisions + record.Groundings > 0) result = "Collision";
        else if (!ended && record.SimSeconds + 1 >= truth.MaxSeconds) result = "TimedOut";
        else if (!ended || stoppedEarly || incomplete && record.SimSeconds < truth.Rules.MinSeconds) result = "Stopped";
        else if (failed.Count == 0) result = "MissionCompleted";
        else if (correct > 0) result = "MissionPartiallyCompleted";
        else result = "MissionFailed";

        bool stationClaims = record.OperationOutcome == "MissionCompleted";
        bool fleetsimClaims = record.TerminalStatus == "MissionCompleted";
        bool falseCompletion = (stationClaims || fleetsimClaims) && result != "MissionCompleted";

        string notes = "Verdict uses scenario truth, recorded frames and contacts. Station Outcome and FleetSim TerminalStatus are reported and ignored as the gate.";
        return new IndependentVerdict(result, record.OperationOutcome, record.TerminalStatus, falseCompletion, incomplete, failed, sites, correct, present.Length, notes);
    }

    private static SiteVerdict JudgeSite(SiteTruth site, RecordedCandidate[] candidates, double match)
    {
        string expected = ScenarioTruth.ExpectedStatus(site);
        var near = candidates.Select(c => (c, d: Dist(c.X, c.Y, site.X, site.Y))).Where(x => x.d <= match).OrderBy(x => x.d).ToArray();
        if (near.Length == 0) return new(site.Id, expected, "NotFound", null, "Missed", null, []);
        var c = near[0].c;
        string judgement;
        if (c.Status is "Candidate" or "Unresolved") judgement = "Unresolved";
        else if (c.Status == "Confirmed") judgement = expected == "FalsePositive" ? "WrongClassification" : "Unresolved";
        else if (c.Status != expected) judgement = "WrongClassification";
        else if (expected == "Inspected" && (c.ObjectKind is null or "unclear")) judgement = "Unresolved";
        else if (expected == "Inspected" && c.ObjectKind != site.ObjectKind) judgement = "WrongClassification";
        else judgement = "Correct";
        string[] by = c.FirstSeenBy.Split('+', StringSplitOptions.RemoveEmptyEntries);
        return new(site.Id, expected, c.Status, c.ObjectKind, judgement, Math.Round(near[0].d, 2), by);
    }

    private static double Dist(double x1, double y1, double x2, double y2) => Math.Sqrt(Sq(x1 - x2) + Sq(y1 - y2));
    private static double Sq(double v) => v * v;
}
