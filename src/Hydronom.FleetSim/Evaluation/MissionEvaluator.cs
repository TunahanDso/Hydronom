using Hydronom.Contracts;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim.Evaluation;

public enum SiteJudgement { Correct, Missed, WrongClassification, Unresolved }

/// <param name="Expected">What a correct mission finds here: Inspected with the kind of the object, NothingBelow, or FalsePositive for a mark without meaning.</param>
/// <param name="Contributors">Vehicles whose finished work led to this result.</param>
public sealed record SiteResult(string SiteId, string Zone, string Expected, string ExpectedKind, string? CandidateId, string Reported, string? ReportedKind, SiteJudgement Judgement, double? LocalizationErrorM,
    IReadOnlyList<string> DuplicateIds, IReadOnlyList<string> Contributors);

public sealed record CriterionResult(string Id, string Required, string Measured, bool Passed);

/// <summary>True place and speed of a vehicle when it reported the end of a task, against the arrival that its kind of task asks for.</summary>
public sealed record ArrivalResult(string TaskId, string Kind, string VehicleId, double ErrorM, double SpeedMps, bool Satisfied);

public sealed record EvaluationMetrics(int RequiredObjectives, int CorrectObjectives, int CorrectDetections, int MissedDetections, int FalsePositives, int FalseNegatives, int WrongClassifications, int Unresolved,
    int DuplicateDetections, int PhantomCandidates, double? MeanLocalizationErrorM, double? MaxLocalizationErrorM, int ThreeVehicleObjectives, int Collisions, int Groundings, int NearMisses,
    int VehiclesRecovered, int VehiclesAboveReserve)
{
    /// <summary>Touchdowns beyond the design speed and within its reserve. They are reported and refute nothing.</summary>
    public int HardLandings { get; init; }
}

/// <param name="Declared">The word of the operation. It is shown beside <paramref name="Result"/> and has no part in it.</param>
/// <param name="FalseCompletion">The operation claimed a completed mission that this evaluation does not confirm.</param>
public sealed record MissionEvaluation(int EvaluatorVersion, string RunId, string ScenarioId, int Seed, string TwinMode, string LearningMode, string Commit, string Result, string Declared, bool FalseCompletion,
    IReadOnlyList<string> FailedCriteria, EvaluationMetrics Metrics, IReadOnlyList<CriterionResult> Criteria, IReadOnlyList<SiteResult> Sites, IReadOnlyList<string> Phantoms, IReadOnlyList<ArrivalResult> Arrivals);

/// <summary>
/// Judges a finished run against the truth of the scenario and the criteria that its manifest fixed before the run.
/// It is the only code that compares results with the truth, and nothing of the autonomy refers to it.
/// </summary>
public static class MissionEvaluator
{
    /// <summary>2: an aircraft that falls to the ground or into the sea counts as a collision, also in records from before the world noted it.</summary>
    public const int Version = 2;

    public static MissionEvaluation Evaluate(RunEvidence e)
    {
        var s = e.Scenario;
        var rules = s.Acceptance;
        double match = rules?.MatchRadiusM ?? 12;

        // ---- Sites and candidates: each candidate belongs to the nearest site, the nearest candidate of a site is its result ----
        var present = s.Sites.Where(q => q.AppearsWith is { } cause ? e.StartedEvents.ContainsKey(cause) : e.SimSeconds >= q.AppearsAtS).ToArray();
        static double Apart(FleetCandidateV1 c, FleetSite q) => Math.Sqrt((c.X - q.X) * (c.X - q.X) + (c.Y - q.Y) * (c.Y - q.Y));
        var home = e.Candidates.Select(c => (Candidate: c, Site: present.Where(q => Apart(c, q) <= match).MinBy(q => Apart(c, q)))).ToArray();
        var phantoms = home.Where(h => h.Site is null).Select(h => h.Candidate).ToArray();
        var sites = present.Select(q =>
        {
            var here = home.Where(h => h.Site == q).Select(h => h.Candidate).OrderBy(c => Apart(c, q)).ToArray();
            var c = here.FirstOrDefault();
            string expected = q.SurfaceSignature < 0 ? "FalsePositive" : q.ObjectKind == "none" ? "NothingBelow" : "Inspected";
            var judged = c switch
            {
                null => SiteJudgement.Missed,
                { Status: "Candidate" or "Unresolved" } => SiteJudgement.Unresolved,
                // A confirmed mark is half of the work. On a mark without meaning it is already a wrong answer.
                { Status: "Confirmed" } => expected == "FalsePositive" ? SiteJudgement.WrongClassification : SiteJudgement.Unresolved,
                _ when c.Status != expected => SiteJudgement.WrongClassification,
                _ when expected == "Inspected" && c.ObjectKind is null or "unclear" => SiteJudgement.Unresolved,
                _ when expected == "Inspected" && c.ObjectKind != q.ObjectKind => SiteJudgement.WrongClassification,
                _ => SiteJudgement.Correct
            };
            string[] by = c is null ? [] : [.. c.FirstSeenBy.Split('+', StringSplitOptions.RemoveEmptyEntries)
                .Concat(e.Tasks.Where(t => t.State == "Completed" && t.Owner is not null && t.Id.Split(':') is [_, var of] && of == c.Id).Select(t => t.Owner!)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            return new SiteResult(q.Id, q.Zone, expected, q.ObjectKind, c?.Id, c?.Status ?? "NotFound", c?.ObjectKind, judged, c is null ? null : Math.Round(Apart(c, q), 2), [.. here.Skip(1).Select(d => d.Id)], by);
        }).ToArray();
        static bool Claims(FleetCandidateV1 c) => c.Status is "Confirmed" or "Inspected";
        int falsePositives = phantoms.Count(Claims) + home.Count(h => h.Site is { } q && (h.Candidate.Status == "Inspected" && q.ObjectKind == "none" || h.Candidate.Status == "Confirmed" && q.SurfaceSignature < 0));
        var errors = sites.Where(q => q.LocalizationErrorM is not null).Select(q => q.LocalizationErrorM!.Value).ToArray();

        // ---- Vehicles ----
        static double Speed(FleetVehicleFrameV1 v) => Math.Sqrt(v.Velocity.X * v.Velocity.X + v.Velocity.Y * v.Velocity.Y + v.Velocity.Z * v.Velocity.Z);
        ArrivalResult? Check(FleetArrival a, FleetVehicleFrameV1? v, string task, double x, double y, double z)
        {
            if (v is null) return null;
            double flat = Math.Sqrt(Math.Pow(v.Position.X - x, 2) + Math.Pow(v.Position.Y - y, 2)), speed = Speed(v);
            bool height = a.Kind switch
            {
                "Landing" => v.Position.Z - Math.Max(0, v.GroundZ) <= a.MaxHeightErrorM, // On the ground, not above it.
                "Surface" => v.Position.Z >= -a.MaxHeightErrorM,
                "Hold" when z < -0.5 || z > 1 => Math.Abs(v.Position.Z - z) <= a.MaxHeightErrorM,
                _ => true
            };
            return new(task, a.Kind, v.Id, Math.Round(flat, 2), Math.Round(speed, 2), flat <= a.RadiusM && height && (a.MaxSpeedMps is not { } most || speed <= most));
        }
        var arrivals = rules is null ? [] : e.Tasks.Where(t => t.State == "Completed").Select(t => rules.TaskArrivals.TryGetValue(t.Kind, out var a) ? Check(a, e.AtEndOfTask.GetValueOrDefault(t.Id), t.Id, t.X, t.Y, t.Z) : null).OfType<ArrivalResult>().ToArray();
        FleetVehicleFrameV1? Vehicle(string id) => e.Vehicles.FirstOrDefault(v => v.Id == id);
        var recovered = rules is null ? [] : rules.FinalStates.Select(f => (Rule: f, Now: Check(f.Arrival, Vehicle(f.VehicleId), "final", f.X, f.Y, 0), Online: Vehicle(f.VehicleId)?.Online == true)).ToArray();
        int above = e.Vehicles.Count(v => v.Detail is { } d && d.Energy.RemainingWh >= d.Energy.ReserveWh);
        int collisions = e.Contacts.Count(c => c.Kind == "Collision"), groundings = e.Contacts.Count(c => c.Kind == "Grounding");

        var m = new EvaluationMetrics(present.Length, sites.Count(q => q.Judgement == SiteJudgement.Correct), sites.Count(q => q.CandidateId is not null), sites.Count(q => q.Judgement == SiteJudgement.Missed), falsePositives,
            sites.Count(q => q.Expected == "Inspected" && q.Reported != "Inspected"), sites.Count(q => q.Judgement == SiteJudgement.WrongClassification), sites.Count(q => q.Judgement == SiteJudgement.Unresolved),
            sites.Sum(q => q.DuplicateIds.Count), phantoms.Length, errors.Length == 0 ? null : Math.Round(errors.Average(), 3), errors.Length == 0 ? null : errors.Max(),
            sites.Count(q => q.Judgement == SiteJudgement.Correct && q.Contributors.Count >= 3), collisions, groundings, e.Contacts.Count(c => c.Kind == "NearMiss"),
            recovered.Count(r => r is { Online: true, Now.Satisfied: true }), above)
        { HardLandings = e.Contacts.Count(c => c.Kind == "HardLanding") };

        // ---- Criteria of the manifest ----
        var criteria = new List<CriterionResult>();
        void Must(string id, string required, string measured, bool passed) => criteria.Add(new(id, required, measured, passed));
        void Most(string id, int limit, int value) => Must(id, $"<= {limit}", $"{value}", value <= limit);
        if (rules is not null)
        {
            Must("RequiredObjectives", $">= {rules.MinCorrectShare:0.##} of {present.Length}", $"{m.CorrectObjectives}", m.CorrectObjectives >= rules.MinCorrectShare * present.Length - 1e-9);
            Most("MissedDetections", rules.MaxMissed, m.MissedDetections);
            Most("WrongClassifications", rules.MaxWrongClassifications, m.WrongClassifications);
            Most("Unresolved", rules.MaxUnresolved, m.Unresolved);
            Most("FalsePositives", rules.MaxFalsePositives, m.FalsePositives);
            Most("DuplicateDetections", rules.MaxDuplicates, m.DuplicateDetections);
            Must("LocalizationError", $"<= {rules.MaxLocalizationErrorM:0.##} m", m.MaxLocalizationErrorM is { } far ? $"{far:0.##} m" : "none", m.MaxLocalizationErrorM is { } worst && worst <= rules.MaxLocalizationErrorM);
            Must("CooperativeObjectives", $">= {rules.MinThreeVehicleObjectives}", $"{m.ThreeVehicleObjectives}", m.ThreeVehicleObjectives >= rules.MinThreeVehicleObjectives);
            Most("Collisions", 0, collisions);
            Most("Groundings", 0, groundings);
            foreach (var (f, now, online) in recovered)
                Must($"Final:{f.VehicleId}", $"{f.Arrival.Kind} within {f.Arrival.RadiusM:0.##} m", now is null ? "no state" : $"{now.ErrorM:0.##} m, {now.SpeedMps:0.##} m/s{(online ? "" : ", offline")}", online && now is { Satisfied: true });
            foreach (var v in e.Vehicles)
                Must($"EnergyReserve:{v.Id}", v.Detail is { } d ? $">= {d.Energy.ReserveWh:0.#} Wh" : "reported", v.Detail is { } r ? $"{r.Energy.RemainingWh:0.#} Wh" : "no state", v.Detail is { } q && q.Energy.RemainingWh >= q.Energy.ReserveWh);
            Must("Duration", $"{rules.MinSeconds:0} to {s.MaxSeconds:0} s", $"{e.SimSeconds:0} s", e.SimSeconds >= rules.MinSeconds && e.SimSeconds <= s.MaxSeconds);
            Most("DuplicateOwnership", 0, e.DuplicateOwnership);
        }
        var failed = criteria.Where(c => !c.Passed).Select(c => c.Id).ToArray();
        string result = Classify(e, rules, m, failed, recovered.Length > 0 && m.VehiclesRecovered == recovered.Length);
        return new(Version, e.RunId, s.Id, e.Seed, e.TwinMode, e.LearningMode, e.Commit, result, e.Declared.Outcome, e.Declared.Outcome == "MissionCompleted" && result != "MissionCompleted", failed, m, criteria, sites,
            [.. phantoms.Select(p => $"{p.Id}:{p.Status}")], arrivals);
    }

    private static string Classify(RunEvidence e, FleetAcceptance? rules, EvaluationMetrics m, string[] failed, bool everybodyHome)
    {
        if (e.Failure is not null) return "RuntimeFailure";
        if (Invalid(e)) return "InvalidExperiment";
        if (m.Collisions + m.Groundings > 0) return "Collision";
        if (e.Vehicles.Any(v => v.Detail is { Energy.RemainingWh: <= 0 })) return "EnergyExhausted";
        if (!e.Declared.Ended) return e.SimSeconds >= e.Scenario.MaxSeconds ? "TimedOut" : "Stopped";
        // Without criteria from before the run nobody can say that it succeeded.
        if (rules is null) return "InvalidExperiment";
        if (failed.Length == 0) return "MissionCompleted";
        if (m.CorrectObjectives > 0) return "MissionPartiallyCompleted";
        return everybodyHome ? "SafeAbort" : "MissionFailed";
    }

    private static bool Invalid(RunEvidence e) =>
        e.Counters.Any(c => c.DecisionTruthReads != 0 || c.PhysicalOutputs != 0 || c.CSharpAllocations != 0) || e.Vehicles.Count != e.Scenario.Vehicles.Length ||
        e.Vehicles.Any(v => !double.IsFinite(v.Position.X + v.Position.Y + v.Position.Z + v.Velocity.X + v.Velocity.Y + v.Velocity.Z));
}
