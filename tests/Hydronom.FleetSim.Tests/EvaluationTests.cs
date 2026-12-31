using Hydronom.Contracts;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>The independent judge. Each negative case takes a perfect run, changes one thing and keeps the operation claiming that it completed the mission.</summary>
public class EvaluationTests
{
    private static readonly FleetScenario Scenario = FleetScenario.Load(ScenarioFile());

    private static string ScenarioFile()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Hydronom.sln"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("repository");
        return Path.Combine(root, "src", "Hydronom.FleetSim", "Scenarios", "operation_blue_horizon_v1.json");
    }

    private static FleetVehicleFrameV1 Vehicle(string id, double x, double y, double z = 0, double speed = 0, double remainingWh = 80, Vector3SiV1? estimate = null) =>
        new(id, new(x, y, z), new(speed, 0, 0), 0, 0, 0, true, new(0, "AUTO", "Ready", null, 0, 0, "", estimate ?? new(x, y, z), 0, 0.5, "GNSS", 0, null,
            new(200, remainingWh, 0, 0, 0, 0, 0, 0, 0, 0, 40, 0), [], [], 0, new("Disabled", null, 0, null, 0, 0, 0, 0, null, 0, false), 0), null, null, 0, id == "bh-demirag" ? 0 : -15);

    private static RunEvidence Perfect()
    {
        FleetCandidateV1[] found = [.. Scenario.Sites.Select((q, i) => new FleetCandidateV1($"M{i + 1}", q.X + 0.5, q.Y, 0.6,
            q.SurfaceSignature < 0 ? "FalsePositive" : q.ObjectKind == "none" ? "NothingBelow" : "Inspected", 0.99, "bh-demirag", 100, q.SurfaceSignature > 0 && q.ObjectKind != "none" ? q.ObjectKind : null))];
        EvidenceTask[] tasks = [.. found.SelectMany(c => new[]
        {
            new EvidenceTask($"verify:{c.Id}", "verify", "Completed", "bh-mavera", c.X, c.Y, 0, 500),
            new EvidenceTask($"inspect:{c.Id}", "inspect", c.Status == "FalsePositive" ? "Cancelled" : "Completed", c.Status == "FalsePositive" ? null : "bh-derun", c.X, c.Y, -13, 900)
        })];
        return new(Scenario, "r", 1, "Disabled", "Fixed", "c", new("MissionCompleted", true), null, 2800, found, tasks,
            [Vehicle("bh-mavera", -14, -436), Vehicle("bh-derun", -13, -211, -0.2), Vehicle("bh-demirag", 24, -468)], [], Scenario.Events.ToDictionary(e => e.Id, _ => 400.0),
            [new("bh-mavera", 0, 0, 0, 1000), new("bh-derun", 0, 0, 0, 1000), new("bh-demirag", 0, 0, 0, 1000)], 0);
    }

    private static FleetCandidateV1[] Change(RunEvidence e, string site, Func<FleetCandidateV1, FleetCandidateV1?> change)
    {
        var q = Scenario.Sites.Single(s => s.Id == site);
        return [.. e.Candidates.Select(c => Math.Abs(c.X - q.X) < 2 && Math.Abs(c.Y - q.Y) < 2 ? change(c) : c).OfType<FleetCandidateV1>()];
    }

    private static MissionEvaluation Refused(RunEvidence e, string criterion, string result = "MissionPartiallyCompleted")
    {
        var v = MissionEvaluator.Evaluate(e);
        Assert.Equal((result, "MissionCompleted", true), (v.Result, v.Declared, v.FalseCompletion));
        Assert.Contains(criterion, v.FailedCriteria);
        return v;
    }

    [Fact]
    public void Manifest_fixes_the_criteria_and_a_perfect_run_meets_all_of_them()
    {
        Assert.NotNull(Scenario.Acceptance);
        var v = MissionEvaluator.Evaluate(Perfect());
        Assert.Equal(("MissionCompleted", false), (v.Result, v.FalseCompletion));
        Assert.Empty(v.FailedCriteria);
        Assert.Equal((10, 10, 0, 0, 0), (v.Metrics.RequiredObjectives, v.Metrics.CorrectObjectives, v.Metrics.MissedDetections, v.Metrics.FalsePositives, v.Metrics.FalseNegatives));
        Assert.Equal(8, v.Metrics.ThreeVehicleObjectives); // Two marks need no diver.
    }

    [Fact]
    public void Record_is_never_judged_with_the_map_of_another_operation()
    {
        string folder = Directory.CreateTempSubdirectory("hyd-eval-").FullName, scenarios = Path.GetDirectoryName(ScenarioFile())!, run = Path.Combine(folder, "a");
        try
        {
            Directory.CreateDirectory(run);
            File.WriteAllText(Path.Combine(run, "manifest.json"), """{"ScenarioId":"operation_crosscurrent_v1"}""");
            File.WriteAllText(Path.Combine(run, "summary.json"), "{}");
            string Judge(string? given)
            {
                RecordedRuns.Evaluate(folder, scenarios, given, null);
                return File.ReadAllLines(Path.Combine(folder, "evaluation.csv"))[1];
            }
            Assert.StartsWith("a,NOT_EVALUABLE", Judge(ScenarioFile()));
            Assert.False(File.Exists(Path.Combine(run, $"evaluation-v{MissionEvaluator.Version}.json")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void The_word_of_the_operation_changes_nothing()
    {
        var modest = MissionEvaluator.Evaluate(Perfect() with { Declared = new("MissionPartiallyCompleted", true) });
        Assert.Equal(("MissionCompleted", "MissionPartiallyCompleted", false), (modest.Result, modest.Declared, modest.FalseCompletion));
    }

    [Fact]
    public void Missed_place_is_named_and_refutes_the_claim()
    {
        var e = Perfect();
        var v = Refused(e with { Candidates = Change(e, "A1", _ => null) }, "MissedDetections");
        Assert.Equal((1, 1), (v.Metrics.MissedDetections, v.Metrics.FalseNegatives));
        Assert.Equal(("NotFound", SiteJudgement.Missed), (v.Sites.Single(s => s.SiteId == "A1").Reported, v.Sites.Single(s => s.SiteId == "A1").Judgement));
    }

    [Fact]
    public void Wrong_kind_of_object_is_a_wrong_result_and_stays_visible()
    {
        var e = Perfect();
        var v = Refused(e with { Candidates = Change(e, "B2", c => c with { ObjectKind = "pipe-joint" }) }, "WrongClassifications");
        var site = v.Sites.Single(s => s.SiteId == "B2");
        Assert.Equal((SiteJudgement.WrongClassification, "drum", "pipe-joint"), (site.Judgement, site.ExpectedKind, site.ReportedKind));
    }

    [Fact]
    public void Real_object_that_was_called_harmless_is_a_false_negative_and_a_harmless_mark_called_real_a_false_positive()
    {
        var e = Perfect();
        Assert.Equal((1, 1), Refused(e with { Candidates = Change(e, "C1", c => c with { Status = "FalsePositive", ObjectKind = null }) }, "WrongClassifications").Metrics is var m ? (m.WrongClassifications, m.FalseNegatives) : default);
        Assert.Equal(1, Refused(e with { Candidates = Change(e, "A3", c => c with { Status = "Inspected", ObjectKind = "drum" }) }, "FalsePositives").Metrics.FalsePositives);
    }

    [Fact]
    public void Half_done_double_phantom_and_misplaced_results_are_refused()
    {
        var e = Perfect();
        Refused(e with { Candidates = Change(e, "N1", c => c with { Status = "Confirmed", ObjectKind = null }) }, "Unresolved");
        Refused(e with { Candidates = [.. e.Candidates, e.Candidates[0] with { Id = "M99", X = e.Candidates[0].X + 3 }] }, "DuplicateDetections");
        Assert.Equal(["M98:Confirmed"], Refused(e with { Candidates = [.. e.Candidates, new("M98", 0, 0, 1, "Confirmed", 0.9, "bh-demirag", 50, null)] }, "FalsePositives").Phantoms);
        Refused(e with { Candidates = Change(e, "A2", c => c with { X = c.X + 7 }) }, "LocalizationError");
    }

    [Fact]
    public void Only_the_true_final_state_counts_and_not_what_the_vehicle_believes()
    {
        var e = Perfect();
        // Dock, meeting point and pad, each with the vehicle sure to be there while its hull is somewhere else.
        Refused(e with { Vehicles = [Vehicle("bh-mavera", -14, -428, estimate: new(-15, -438, 0)), .. e.Vehicles.Skip(1)] }, "Final:bh-mavera");
        Refused(e with { Vehicles = [e.Vehicles[0], Vehicle("bh-derun", -12, -212, -3, estimate: new(-12, -212, -0.1)), e.Vehicles[2]] }, "Final:bh-derun");
        Refused(e with { Vehicles = [.. e.Vehicles.Take(2), Vehicle("bh-demirag", 25, -468, 6, estimate: new(25, -468, 0))] }, "Final:bh-demirag");
        // And the other way round: a wrong belief does not spoil a real arrival.
        Assert.Equal("MissionCompleted", MissionEvaluator.Evaluate(e with { Vehicles = [Vehicle("bh-mavera", -15, -438, estimate: new(-15, -420, 0)), .. e.Vehicles.Skip(1)] }).Result);
    }

    [Fact]
    public void Vehicle_that_still_moves_has_not_arrived()
    {
        var e = Perfect();
        Refused(e with { Vehicles = [Vehicle("bh-mavera", -15, -438, speed: 0.8), .. e.Vehicles.Skip(1)] }, "Final:bh-mavera");
        Refused(e with { Vehicles = [.. e.Vehicles.Take(2), Vehicle("bh-demirag", 25, -468, speed: 0.5)] }, "Final:bh-demirag");
    }

    [Fact]
    public void Contact_reserve_and_time_refute_the_claim()
    {
        var e = Perfect();
        Refused(e with { Contacts = [new(900, "bh-mavera", "trawler", "Collision", 0)] }, "Collisions", "Collision");
        Refused(e with { Contacts = [new(900, "bh-derun", "ground", "Grounding", 0)] }, "Groundings", "Collision");
        Refused(e with { Vehicles = [Vehicle("bh-mavera", -15, -438, remainingWh: 39), .. e.Vehicles.Skip(1)] }, "EnergyReserve:bh-mavera");
        Refused(e with { SimSeconds = 1200 }, "Duration");
        Refused(e with { SimSeconds = 3601 }, "Duration");
    }

    [Fact]
    public void Aircraft_that_falls_is_a_collision_and_a_firm_landing_is_only_reported()
    {
        var e = Perfect();
        Refused(e with { Contacts = [new(900, "bh-demirag", "sea", "Collision", 0) { ImpactMps = 16.9 }] }, "Collisions", "Collision");
        var firm = MissionEvaluator.Evaluate(e with { Contacts = [new(900, "bh-demirag", "ground", "HardLanding", 0) { ImpactMps = 2.3 }] });
        Assert.Equal(("MissionCompleted", 0, 1), (firm.Result, firm.Metrics.Collisions, firm.Metrics.HardLandings));
    }

    [Theory]
    [InlineData(0, 0, 16.9, "sea", "Collision")]
    [InlineData(0, 0, 0.5, "sea", "Collision")] // An aircraft does not land on water, however softly.
    [InlineData(25, -468, 16.9, "ground", "Collision")]
    [InlineData(25, -468, 2.3, "ground", "HardLanding")]
    [InlineData(25, -468, 1.8, null, null)]
    public void Old_record_without_a_contact_shows_the_fall_in_its_motion(double x, double y, double down, string? other, string? kind)
    {
        double floor = Math.Max(0, Scenario.GroundZ(x, y));
        var read = Read(x, y, [(0.5, floor + 30, -down), (1, floor + 8, -down), (1.5, floor + 0.3, -down), (2, floor, 0), (2.5, floor, 0)]);
        if (kind is null) { Assert.Empty(read.Contacts); return; }
        var hit = Assert.Single(read.Contacts);
        Assert.Equal(("bh-demirag", other, kind, true, down), (hit.VehicleId, hit.OtherId, hit.Kind, hit.FromMotion, hit.ImpactMps!.Value));
    }

    [Fact]
    public void Aircraft_that_brakes_until_it_stands_is_not_taken_for_one_that_falls()
    {
        // A landing of campaign 3: 2.98 m/s at 1.65 m, 1.82 m/s at 0.49 m, then on the ground.
        var found = Motion((0.5, 1.65, -2.98), (1, 0.49, -1.82), (1.5, 0.01, 0.05));
        Assert.Empty(found);
        // And its fall in the same campaign: 15.84 m/s at 10.52 m, 16.91 m/s at 2.29 m.
        Assert.InRange(Assert.Single(Motion((0.5, 10.52, -15.84), (1, 2.29, -16.91), (1.5, 0, 0))).ImpactMps!.Value, 16.9, 17.5);
    }

    private static RunEvidence Read(double x, double y, (double T, double Z, double Vz)[] way)
    {
        string Frame(double t, double z, double vz) => System.Text.Json.JsonSerializer.Serialize(new FleetFrameV1(t, "p", "MissionCompleted",
            [Vehicle("bh-mavera", 0, 0), Vehicle("bh-demirag", x, y) with { Position = new(x, y, z), Velocity = new(0, 0, vz) }], [], new(0, 0, 0, 0, 0, 0, null),
            new(0, 0, 0, 0, 0, 0, 0, 0, false, false), new(0, 0, null, null, 0, 0, 0, 0, 0, 0)) { Tasks = [], Candidates = [] });
        string summary = $$$"""{"RunId":"r","ScenarioId":"{{{Scenario.Id}}}","Seed":1,"SimSeconds":3,"OperationOutcome":"MissionCompleted","Tasks":[],"Contacts":[],"WorldEvents":[],"Vehicles":[],"Fleet":{"DuplicateOwnershipCount":0}}""";
        return RunEvidence.Read(summary, way.Select(w => Frame(w.T, w.Z, w.Vz)), Scenario);
    }

    private static IReadOnlyList<EvidenceContact> Motion(params (double T, double Z, double Vz)[] way) => Read(25, -468, way).Contacts;

    [Fact]
    public void Run_without_an_end_or_with_a_look_at_the_truth_is_no_mission()
    {
        var e = Perfect();
        Assert.Equal("Stopped", MissionEvaluator.Evaluate(e with { Declared = new("Running", false), SimSeconds = 700 }).Result);
        Assert.Equal("TimedOut", MissionEvaluator.Evaluate(e with { Declared = new("Running", false), SimSeconds = 3600 }).Result);
        Assert.Equal("InvalidExperiment", MissionEvaluator.Evaluate(e with { Counters = [new("bh-mavera", 1, 0, 0, 10), .. e.Counters.Skip(1)] }).Result);
        Assert.Equal("InvalidExperiment", MissionEvaluator.Evaluate(e with { Scenario = Scenario with { Acceptance = null } }).Result); // No criteria before the run, no success after it.
        Assert.Equal("RuntimeFailure", MissionEvaluator.Evaluate(e with { Failure = "pipe" }).Result);
    }

    [Fact]
    public void Place_that_never_appeared_is_not_required()
    {
        var e = Perfect();
        var v = MissionEvaluator.Evaluate(e with { StartedEvents = new Dictionary<string, double>(), Candidates = Change(e, "N1", _ => null) });
        Assert.Equal((9, "MissionCompleted"), (v.Metrics.RequiredObjectives, v.Result));
    }

    [Fact]
    public void Record_that_lacks_something_is_not_judged_by_guessing()
    {
        Assert.Throws<InvalidDataException>(() => RunEvidence.Read("""{"ScenarioId":"operation_blue_horizon_v1","SimSeconds":1,"Tasks":[]}""", [], Scenario));
        Assert.Throws<InvalidDataException>(() => RunEvidence.Read("""{"ScenarioId":"another"}""", [], Scenario));
    }
}
