using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.FleetSim.Evaluation;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>The referee of the rescue gets records in which one thing at a time is wrong. It has to find each of them, and must not find anything in the good one.</summary>
public sealed class ReliefEvaluatorTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("hydronom-referee-").FullName;
    private static readonly FleetScenario S = ConfluenceScenario.Build(1, "normal");
    private static readonly FleetSite[] People = [.. S.Sites.Where(q => q.Person)];

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Story
    {
        public double AboveReserveWh = 50, StandS = 14, StandOffM = 8, StandMps = 0;
        public bool Sees = true, Together = true;
        public string? NoKitFor;
        /// <summary>A case that is called served although nobody was there.</summary>
        public bool Boasts;
        public int KitsMore, FalseKits;
        public string[] Contacts = [];
        public bool AwayAtTheEnd;
        public string Phase = "Finished";
        /// <summary>The carrier drives off in the very moment in which the kit has changed hands, before the next frame.</summary>
        public bool LeavesAtOnce;
        /// <summary>The river carries the first person on after the hand-over, and word of it reaches the station so much later.</summary>
        public double DriftMps, WordLateS, CaseOffM;
    }

    /// <summary>One carrier goes from person to person. Frames twice a second, as in a real record.</summary>
    private ReliefEvaluation Judge(Story story)
    {
        string carrier = S.Supplies[0].VehicleId;
        var given = new Dictionary<string, double>();
        double t = 0;
        using (var w = new StreamWriter(Path.Combine(_folder, "frames.jsonl")))
        {
            void Frame(double x, double y, FleetSite? near, bool home)
            {
                var vehicles = S.Vehicles.Select(v =>
                {
                    bool me = v.Id == carrier;
                    var energy = new FleetEnergyV1(100, 60, 0, 0, 0, 0, 0, 0, 0, 5, 60 - story.AboveReserveWh, 100);
                    return new FleetVehicleFrameV1(v.Id, me && !home ? new(x, y, 0) : new(v.X, v.Y, v.Z), new(me && near is not null ? story.StandMps : 0, 0, 0), 0, 0, 0, true, Detail(energy), 0, 0, 10, 0);
                }).ToArray();
                FleetReturnV1[] seen = near is not null && story.Sees ? [new("ground-camera", "mark", story.StandOffM, 0, 0, 0.5, 0.9, null)] : [];
                double Gone(FleetSite p, double until) => p == People[0] && given.TryGetValue(p.Id, out double at) ? story.DriftMps * (until - at) : 0;
                double Word(FleetSite p) => given[p.Id] + (p == People[0] ? story.WordLateS : 0);
                var cases = People.Where(p => given.ContainsKey(p.Id) && t >= Word(p)).Select(p => new FleetCandidateV1("k-" + p.Id, p.X + Gone(p, Word(p)) + (p == People[0] ? story.CaseOffM : 0), p.Y, 1, "Served", 1, carrier, 0, null)).ToList();
                if (story.Boasts) cases.Add(new("k-nobody", -900, -900, 1, "Served", 1, carrier, 0, null));
                var f = new FleetFrameV1(t, "Response", "Running", vehicles, [], new(0, 0, 0, 0, 0, 1000, null), new(0, 0, 0, 0, 0, 0, 0, 0, false, false), Score())
                {
                    Candidates = [.. cases], Sensing = [new(carrier, seen, [])],
                    Basin = Basin([.. People.Select(p => new FleetPersonFrameV1(p.Id, p.X + Gone(p, t), p.Y, 0, false, given.TryGetValue(p.Id, out double at) ? at : null))])
                };
                w.WriteLine(JsonSerializer.Serialize(f));
                t = Math.Round(t + 0.5, 1);
            }
            foreach (var p in People)
            {
                double from = t;
                for (; t < from + story.StandS;)
                {
                    if (!story.LeavesAtOnce && t - from >= 10 && !given.ContainsKey(p.Id) && p.Id != story.NoKitFor) given[p.Id] = t;
                    Frame(p.X + story.StandOffM, p.Y, p, false);
                }
                if (story.LeavesAtOnce) given[p.Id] = t - 0.1;
                Frame(0, 0, null, false);
            }
            for (int i = 0; i < 4; i++) Frame(500, 500, null, !story.AwayAtTheEnd);
        }
        var deliveries = given.Select(g => new { PersonId = g.Key, VehicleId = carrier, AtS = g.Value }).ToList();
        for (int i = 0; i < story.KitsMore; i++) deliveries.Add(new { PersonId = People[0].Id, VehicleId = carrier, AtS = t });
        for (int i = 0; i < story.FalseKits; i++) deliveries.Add(new { PersonId = "nobody", VehicleId = carrier, AtS = t });
        string summary = JsonSerializer.Serialize(new
        {
            RunId = "test", Seed = 1, OperationOutcome = "Completed", story.Phase, SimSeconds = t, Deliveries = deliveries,
            Contacts = story.Contacts.Select(k => new { Kind = k, VehicleId = carrier, OtherId = "wall" })
        });
        return ReliefEvaluator.Evaluate(_folder, summary, S);
    }

    [Theory]
    [InlineData(10.5, true)]
    [InlineData(6, false)]
    public void Carrier_that_leaves_right_after_the_hand_over_has_stood_by_and_one_that_was_too_short_has_not(double standsS, bool served)
    {
        var e = Judge(new() { LeavesAtOnce = true, StandS = standsS });
        Assert.Equal(served ? People.Length : 0, e.Served);
        Assert.Equal(served, e.Criteria.First(c => c.Id == "A-03").Passed);
    }

    /// <summary>With mixed faults, seed 22, the radio was out for two minutes: the station closed the case where the boat was by then, 60 m from where it got its kit.</summary>
    [Theory]
    [InlineData(0, 14, true)]
    [InlineData(60, 14, false)] // Nobody is at that place.
    [InlineData(0, 6, false)] // He is there, but what he got was no hand-over.
    public void Word_that_comes_late_is_judged_by_where_the_person_is_by_then(double caseOffM, double standsS, bool founded)
    {
        var e = Judge(new() { DriftMps = 2, WordLateS = 30, CaseOffM = caseOffM, StandS = standsS, LeavesAtOnce = true });
        Assert.Equal(founded, e.Criteria.First(c => c.Id == "A-03").Passed);
    }

    private static FleetNodeDetailV1 Detail(FleetEnergyV1 e)
    {
        // Everything that the referee does not read stays empty.
        var made = (FleetNodeDetailV1)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FleetNodeDetailV1));
        return made with { Energy = e };
    }

    private static FleetScoreV1 Score() => (FleetScoreV1)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FleetScoreV1));
    private static FleetBasinFrameV1 Basin(FleetPersonFrameV1[] people) =>
        (FleetBasinFrameV1)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FleetBasinFrameV1)) with { People = people, BridgesDown = [], Slides = [] };

    private static string[] NotMet(ReliefEvaluation e) => [.. e.Criteria.Where(c => !c.Passed).Select(c => c.Id)];

    [Fact]
    public void A_good_rescue_meets_every_criterion()
    {
        var e = Judge(new());
        Assert.Empty(NotMet(e));
        Assert.Equal("MissionCompleted", e.Result);
        Assert.Equal(People.Length, e.Served);
        Assert.False(e.FalseCompletion);
    }

    public static TheoryData<string, string> Faults() => new()
    {
        { "blind", "A-01" }, { "short", "A-02" }, { "far", "A-02" }, { "moving", "A-02" }, { "forgotten", "A-02" }, { "boast", "A-03" }, { "false-kit", "A-04" }, { "twice", "A-05" }, { "collision", "A-06" },
        { "grounding", "A-07" }, { "reserve", "A-08" }, { "away", "A-09" }, { "open", "A-10" }
    };

    [Theory, MemberData(nameof(Faults))]
    public void One_fault_in_the_record_is_found_and_the_mission_is_not_complete(string fault, string criterion)
    {
        var e = Judge(fault switch
        {
            "blind" => new() { Sees = false },
            "short" => new() { StandS = 6 },
            "far" => new() { StandOffM = 14 },
            "moving" => new() { StandMps = 0.8 },
            "forgotten" => new() { NoKitFor = People[^1].Id },
            "boast" => new() { Boasts = true },
            "false-kit" => new() { FalseKits = 1 },
            "twice" => new() { KitsMore = 1 },
            "collision" => new() { Contacts = ["Collision"] },
            "grounding" => new() { Contacts = ["Grounding"] },
            "reserve" => new() { AboveReserveWh = -0.1 },
            "away" => new() { AwayAtTheEnd = true },
            _ => new() { Phase = "Return" }
        });
        Assert.Contains(criterion, NotMet(e));
        Assert.NotEqual("MissionCompleted", e.Result);
        Assert.True(e.FalseCompletion);
    }
}
