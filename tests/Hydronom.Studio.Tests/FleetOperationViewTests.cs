using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>Records, plans and texts of the operation screen.</summary>
public sealed class FleetOperationViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hyd-fleet-" + Guid.NewGuid().ToString("N"));

    public FleetOperationViewTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly FleetSceneV1 Scene = new("s", "Test", "r", 3, 60, 120, 100, -110, -110, 110, 3, 3, new float[9], [], [], [], [new("A", 0, 0, 20, 20)],
        [new("bh-mavera", "Mavera", "surface", "p", 0.6, []), new("bh-derun", "Derun", "water", "q", 0.4, [])], new(0, 0, 0), new(0, 0, 0), new(0, 0, 0), new(0, 0, 0), "Shadow", "Fixed", "0123456789");

    private static FleetFrameV1 Frame(double t, double x) => new(t, "AerialSurvey", "Running", [new("bh-mavera", new(x, 0, 0), new(0, 0, 0), 0, 0, 0, true, null, null, null, 0, -5)], [], new(0, 0, 0, 0, 0, 1000, null),
        new(0, 0, 0, 0, 0, 0, 0, 0, false, false), new(0, 0, null, null, 0, 0, 0, 0, 0, 0));

    private string Record(params FleetFrameV1[] frames)
    {
        File.WriteAllText(Path.Combine(_folder, "scene.json"), JsonSerializer.Serialize(Scene));
        File.WriteAllLines(Path.Combine(_folder, "frames.jsonl"), frames.Select(f => JsonSerializer.Serialize(f)));
        return _folder;
    }

    /// <summary>The relay trials have no zones: the map of such a record closed Studio.</summary>
    [Fact]
    public void MapShowsTheWholeAreaWhenARecordHasNoZones()
    {
        Assert.Equal((0.0, 0.0, 160.0), FleetViewModel.WorkArea(Scene with { Zones = [] }));
        var (x, _, half) = FleetViewModel.WorkArea(Scene);
        Assert.Equal(0.0, x);
        Assert.InRange(half, 55, 160);
    }

    [Fact]
    public async Task TheAirOfABasinIsShownAndWhatWasNotMeasuredIsNotZero()
    {
        var frame = Frame(0, 1) with { Basin = new(0, 2.5, 0.4, 4008, 3, 40, 115, 46000, 0.5, [], [], []) { FlowFactor = 1.1 }, Performance = new(4, 7, 11, 0, 500, 100) };
        var folder = Record(frame, frame with { T = 1, Links = new(4, 3, 0, 0, 0, 0, 122, 1211, false, false) });
        using (var record = FleetRecording.Load(folder)) Assert.Equal(4008, record.History.World.VisibilityM[0]);
        var text = new Localizer(); text.Use("tr");
        await using var fleet = new FleetViewModel(text, _folder, a => a(), null);
        await fleet.OpenAsync(folder);
        Assert.Contains("görüş 4.0 km", fleet.SeaText);
        Assert.Contains("akustik – ms", fleet.LinkText);
        Assert.EndsWith("CPU %–", fleet.PaceText);
    }

    [Fact]
    public void ARangeSensorIsNamedAfterWhatTheVehicleCarries()
    {
        var scene = Scene with { Vehicles = [new("a", "A", "underwater", "p", 0.3, ["sonar", "underwater-camera"]), new("b", "B", "surface", "p", 2, ["lidar", "sounder"])] };
        Assert.Equal("Sonar", FleetViewModel.SensorKind(scene, "a", "Lidar"));
        Assert.Equal("Lidar", FleetViewModel.SensorKind(scene, "b", "Lidar"));
        Assert.Equal("Dvl", FleetViewModel.SensorKind(scene, "a", "Dvl"));
    }

    [Fact]
    public void A_time_that_stands_twice_in_a_record_does_not_shift_the_frames_after_it()
    {
        using var record = FleetRecording.Load(Record(Frame(0, 1), Frame(0, 2), Frame(1, 3), Frame(2, 4), Frame(2, 5)));
        Assert.Equal(3, record.Count);
        Assert.Equal([1.0, 3.0, 4.0], Enumerable.Range(0, 3).Select(i => record.Frame(i).Vehicles[0].Position.X));
    }

    [Theory]
    [InlineData("tr", "conflict with contact:ais-trawler in 12 s at 1.5 m, gives way", "trol teknesi için yol veriyor: 12 sn, 1.5 m")]
    [InlineData("en", "conflict with contact:ais-trawler in 12 s at 1.5 m, gives way", "Gives way to the trawler: 12 s, 1.5 m")]
    [InlineData("tr", "Mavera completed verify:M3: CONFIRMED", "Mavera: Doğrulama M3, doğrulandı")]
    [InlineData("tr", "something that nobody translated", "something that nobody translated")]
    public void Messages_are_said_in_the_language_of_the_operator(string language, string message, string expected)
    {
        var text = new Localizer();
        text.Use(language);
        Assert.Equal(expected, FleetEventText.Of(message, Scene, text));
    }

    [Theory]
    [InlineData("position by ridge-13 on the chart: accepted innovation 1.9 m, std 3.9 to 1.1 m", "Yerini haritadaki ridge-13 kayasından düzeltti: 1.9 m kayma, belirsizlik 3.9 → 1.1 m")]
    [InlineData("position by ridge-13 on the chart: FIX_OUTSIDE_GATE innovation 9.0 m, std 1.0 to 1.0 m", "ridge-13 kayasına göre konum kabul edilmedi (FIX_OUTSIDE_GATE): 9.0 m kayma, belirsizlik 1.0 m")]
    public void Fix_by_a_charted_rock_is_told_in_the_language_of_the_operator(string message, string expected)
    {
        var text = new Localizer();
        text.Use("tr");
        Assert.Equal(expected, FleetEventText.Of(message, Scene, text));
        Assert.Equal("Kendi kararıyla dönüş", FleetViewModel.TaskName("local:return", text));
        Assert.Equal("İnceleme M1", FleetViewModel.TaskName("inspect:M1", text));
    }

    private static FleetEventV1 Step(double t, string id, string type, string from, string to, string state, string about = "", string? exchange = null, string? at = null, string? verdict = null, string link = "acoustic", long? n = null, string? via = null) =>
        new(t, from, "message", to, $"{type} {state}") { Talk = new(id, type, from, to, link, state, about) { Exchange = exchange, At = at, Verdict = verdict, Sequence = n, Via = via } };

    [Fact]
    public void NetworkCountsOnlyObservedOutcomesInsideReplayWindow()
    {
        var talk = new FleetTalkV1("q", "AidRequest", "A", "B", "acoustic", "delivered", "") { WireBytes = 73, At = "B", Via = "C", LatencyMs = 250 };
        FleetEventV1[] records = [
            new(10, "A", "message", "B", "") { Talk = talk },
            new(12, "A", "message", "B", "") { Talk = talk with { MessageId = "q2", State = "lost" } }
        ];
        var early = Assert.Single(FleetTraffic.Edges(records, 2, 10));
        Assert.True(early.Relay);
        Assert.Equal("C", early.From);
        Assert.Equal(73L, early.ReceivedBytes!.Value);
        Assert.Equal(0, early.Lost);
        Assert.Equal(.5, Assert.Single(FleetTraffic.Edges(records, 2, 12)).Loss!.Value);
        Assert.Empty(FleetTraffic.Edges(records, 2, 133));
    }

    private static IReadOnlyList<FleetTalkRow> Talks(FleetEventV1[] events, int? until = null, string who = "", string channel = "", string language = "en")
    {
        var text = new Localizer();
        text.Use(language);
        return FleetConversationLog.At(events, until ?? events.Length, who, channel, Scene, text);
    }

    [Fact]
    public void Conversation_shows_each_message_once_with_the_state_of_the_shown_moment()
    {
        FleetEventV1[] events =
        [
            Step(1, "d-1", "TrackQuery", "bh-derun", "bh-mavera", "queued", exchange: "r/1", n: 1), Step(1.1, "d-1", "TrackQuery", "bh-derun", "bh-mavera", "sent", exchange: "r/1", n: 1),
            Step(1.6, "d-1", "TrackQuery", "bh-derun", "bh-mavera", "delivered", exchange: "r/1", at: "bh-mavera", n: 1),
            Step(2, "m-1", "TrackAnswer", "bh-mavera", "bh-derun", "queued", "Survey", "r/1", n: 1), Step(3, "m-1", "TrackAnswer", "bh-mavera", "bh-derun", "lost", "Survey", "r/1", "bh-derun", n: 1),
            new(9, "bh-derun", "vehicle", "Derun", "acoustic expired bh-mavera 1") { Talk = new("", "TrackAnswer", "bh-mavera", "bh-derun", "acoustic", "expired", "") { Exchange = "r/1", Sequence = 1 } }
        ];
        Assert.Equal("on its way", Assert.Single(Talks(events, 2)).State);
        Assert.Equal(["waits to be sent", "arrived"], Talks(events, 4).Select(r => r.State));
        var end = Talks(events);
        Assert.Equal([("Mavera", "Derun", "#1", "lost"), ("Derun", "Mavera", "#1", "no answer in time")], end.Select(r => (r.From, r.To, r.Sequence, r.State)));
        Assert.All(end, r => Assert.Equal(FleetTalkTone.Bad, r.Tone));
        Assert.Contains("r/1", end[0].Tip);
    }

    [Fact]
    public void Order_is_taken_only_when_the_answer_arrived_and_a_refusal_says_why()
    {
        FleetEventV1[] events =
        [
            Step(1, "o/0", "FleetCommand", "GROUND", "bh-derun", "delivered", "AssignMission inspect:M3", "r/c1", "bh-derun", link: "rf", n: 2),
            Step(2, "d-2", "FleetCommandResult", "bh-derun", "GROUND", "sent", "", "r/c1", verdict: "ENERGY_41_NEEDS_42", link: "acoustic"),
            Step(3, "d-2", "FleetCommandResult", "bh-derun", "GROUND", "delivered", "", "r/c1", "GROUND", "ENERGY_41_NEEDS_42", "rf", via: "bh-mavera")
        ];
        Assert.Equal("arrived", Talks(events, 2)[^1].State);
        var all = Talks(events);
        Assert.Equal(("refused: not enough energy", "Your task: Inspect M3"), (all[^1].State, all[^1].Words));
        Assert.Equal("Derun (Mavera)", all[0].From); // The way over the boat is a row of its own.
        Assert.Equal("I cannot do this: not enough energy.", all[0].Words);
        Assert.Equal(3, all.Count);
        Assert.Equal(2, Talks(events, channel: "rf").Count);
        Assert.Single(Talks(events, who: "bh-mavera"));
        Assert.Equal("Bunu yapamam: enerjim yetmez.", Talks(events, language: "tr")[0].Words);
    }

    [Fact]
    public void Broadcast_names_who_heard_it_and_an_older_record_does_not_claim_an_arrival()
    {
        FleetEventV1[] news = [Step(1, "m-5", "HazardNotice", "bh-mavera", "BROADCAST", "sent", "(62, -160)"), Step(2, "m-5", "HazardNotice", "bh-mavera", "BROADCAST", "delivered", "(62, -160)", at: "bh-derun"),
            Step(2, "m-5", "HazardNotice", "bh-mavera", "BROADCAST", "lost", "(62, -160)", at: "GROUND")];
        var row = Assert.Single(Talks(news));
        Assert.Equal(("reached Derun · missed Ground station", FleetTalkTone.Waiting), (row.State, row.Tone));
        FleetEventV1[] old = [new(5, "bh-derun", "vehicle", "Derun", "acoustic ask bh-mavera 4"), new(6, "bh-mavera", "vehicle", "Mavera", "acoustic answer bh-derun 4"), new(7, "bh-derun", "vehicle", "Derun", "acoustic received bh-mavera 4"),
            new(8, "bh-derun", "vehicle", "Derun", "contact is back"), new(9, "operation", "lost", "bh-derun", "no sign of Derun for 90 s")];
        Assert.Equal(["accepted", "arrival not recorded", "arrival not recorded"], Talks(old).Select(r => r.State));
    }

    [Fact]
    public async Task Filter_of_the_conversation_never_hides_an_alarm()
    {
        Record(Frame(0, 1), Frame(10, 2));
        File.WriteAllLines(Path.Combine(_folder, "events.jsonl"), new FleetEventV1[]
        {
            Step(1, "d-1", "TrackQuery", "bh-derun", "bh-mavera", "sent", n: 1), new(2, "world", "Collision", "bh-mavera", "bh-mavera and rock"), Step(3, "m-1", "FleetCommand", "GROUND", "bh-mavera", "sent", "AssignMission verify:M1", link: "rf")
        }.Select(e => JsonSerializer.Serialize(e)));
        var text = new Localizer();
        text.Use("en");
        await using var fleet = new FleetViewModel(text, _folder, a => a(), null);
        await fleet.OpenAsync(_folder, atEnd: true);
        Assert.Empty(fleet.Talks); // Closed panels cost nothing.
        fleet.Conversation = true;
        Assert.Equal(2, fleet.Talks.Count);
        fleet.Person = fleet.People.Single(p => p.Value == "bh-derun");
        fleet.Channel = fleet.Channels.Single(c => c.Value == "acoustic");
        fleet.SelectedTalk = Assert.Single(fleet.Talks);
        Assert.True(Assert.Single(fleet.Events).Alarm); // The messages themselves stay out of the list of events.
        text.Use("tr");
        Assert.Equal("Derun", fleet.Person!.Label);
        Assert.Equal("Konum sorusu", Assert.Single(fleet.Talks).Kind);
        fleet.SeekIndex(0);
        Assert.True(fleet.NoTalks);
    }

    [Fact]
    public async Task A_replay_shows_what_the_operation_said_and_what_the_evaluation_found_side_by_side()
    {
        Record(Frame(0, 1), Frame(1, 2));
        File.WriteAllText(Path.Combine(_folder, "summary.json"), """
            {"TerminalStatus":"MissionPartiallyCompleted","Evaluation":{"Declared":"MissionCompleted","Result":"MissionPartiallyCompleted","Metrics":{"CorrectObjectives":9,"RequiredObjectives":10,"MissedDetections":1,"WrongClassifications":0,
            "Unresolved":0,"FalsePositives":0,"Collisions":0,"VehiclesRecovered":3},"Criteria":[{"Id":"RequiredObjectives","Required":">= 1 of 10","Measured":"9","Passed":false},{"Id":"Final:bh-derun","Required":"Surface within 10 m","Measured":"1 m","Passed":true}]}}
            """);
        var text = new Localizer();
        text.Use("en");
        await using var fleet = new FleetViewModel(text, _folder, a => a(), null);
        await fleet.OpenAsync(_folder, atEnd: true);
        Assert.Equal(FleetState.Replay, fleet.State);
        Assert.True(fleet.ShowsResult);
        Assert.Equal("Report of the operation: Mission completed", fleet.DeclaredText);
        Assert.Equal("Independent evaluation: Mission partially completed", fleet.ResultText);
        Assert.Equal([("≥ 100 % of 10", false), ("surfaced ≤ 10 m", true)], fleet.Criteria.Select(c => (c.Required, c.Passed)));
        fleet.SeekIndex(0);
        Assert.False(fleet.ShowsResult);
        text.Use("tr");
        Assert.StartsWith("Bağımsız değerlendirme", fleet.ResultText);
    }

    [Theory]
    [InlineData("""{"Output":"o","Jobs":[{"Record":"r","Film":"a.mp4","Shots":[{"From":5,"To":5}]}]}""")]
    [InlineData("""{"Output":"o","Jobs":[{"Record":"r","Film":"a.mp4","Shots":[{"From":0,"To":5,"Card":"c.png","File":"a.png"}]}]}""")]
    [InlineData("""{"Output":"o","Jobs":[{"Record":"r","Shots":[{"From":5,"To":9}]}]}""")]
    [InlineData("""{"Output":"o","Jobs":[{"Shots":[{"From":5,"File":"a.png"}]}]}""")]
    [InlineData("""{"Output":"o","Jobs":[{"Record":"r","Width":1921,"Shots":[{"From":5,"File":"a.png"}]}]}""")]
    [InlineData("""{"Output":"o","Jobs":[{"Record":"r","Shots":[{"From":5,"File":"a.png","Layers":"Magic"}]}]}""")]
    [InlineData("""{"Output":"o","Jobs":[]}""")]
    [InlineData("nothing")]
    public void An_impossible_plan_is_refused_before_anything_is_drawn(string plan)
    {
        string file = Path.Combine(_folder, "plan.json");
        File.WriteAllText(file, plan);
        Assert.Throws<InvalidDataException>(() => CapturePlan.Load(file));
    }

    [Theory]
    [InlineData("""{"Events":[{"Id":"wind-rise"},{"Id":"x-a"},{"Id":"x-b"}]}""", "sensor-faults")]
    [InlineData("""{"Events":[{"Id":"wind-rise"}]}""", "nominal")]
    [InlineData("""{"Events":[{"Id":"x-a"}]}""", null)]
    [InlineData("""{}""", null)]
    public async Task A_replay_names_the_condition_it_was_flown_in(string manifest, string? condition)
    {
        string campaign = Directory.CreateDirectory(Path.Combine(_folder, "Scenarios", "campaign")).FullName;
        File.WriteAllText(Path.Combine(campaign, "sensor-faults.json"), """[{"Id":"x-a"},{"Id":"x-b"}]""");
        File.WriteAllText(Path.Combine(Record(Frame(0, 1), Frame(1, 2)), "manifest.json"), manifest);
        await using var fleet = new FleetViewModel(new Localizer(), _folder, a => a(), Path.Combine(_folder, "sim.exe"));
        await fleet.OpenAsync(_folder);
        Assert.Equal(FleetState.Replay, fleet.State);
        Assert.Equal(condition, fleet.Condition?.Value);
    }

    /// <summary>Every activity a vehicle reported in the acceptance campaign has a text; the screen shows no program names.</summary>
    [Theory]
    [InlineData("tr"), InlineData("en")]
    public void Every_activity_has_a_text(string language)
    {
        using var texts = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "src", "Hydronom.Studio.Client", "Localization", $"strings.{language}.json")));
        string agent = string.Concat(Directory.GetFiles(Path.Combine(Root(), "src", "Hydronom.Runtime", "Fleet"), "FleetVehicleAgent*.cs").Select(File.ReadAllText));
        string[] names = ["Ready", "Transit", "Survey", "Reposition", "Approach", "Return", "Look", "LookAgain", "ToRecovery", "ToMeetingPoint", "Inspect", "InspectAgain", "Descend", "Ascend", "Dive", "Surface", "SurfaceToReconnect",
            "SurfacingAreaClear", "Takeoff", "TakeoffClear", "AbovePad", "LandApproach", "Land", "LandingClear", "Search", "AtPlace", "SettleHold", "SettleSurface", "SettleLanding", "SettleReturn"];
        Assert.All(names, n => { Assert.True(texts.RootElement.TryGetProperty("fleet.activity." + n, out var t) && t.GetString() is { Length: > 0 }, n); Assert.Contains(n.StartsWith("Settle") ? "Settle" : n, agent); });
    }

    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "Hydronom.sln"))) return d.FullName;
        throw new DirectoryNotFoundException("Hydronom.sln");
    }

    [Fact]
    public void The_command_line_opens_the_operation_a_record_or_a_plan()
    {
        Assert.Equal(new StudioStart(), StudioStart.Parse([]));
        Assert.Equal(new StudioStart(BlueHorizon: true, Language: "en"), StudioStart.Parse(["--blue-horizon", "--language", "en"]));
        Assert.Equal(new StudioStart(BlueHorizon: true, Replay: "x"), StudioStart.Parse(["--replay", "x"]));
        Assert.Throws<ArgumentException>(() => StudioStart.Parse(["--replay"]));
        Assert.Throws<ArgumentException>(() => StudioStart.Parse(["--arm"]));
    }
}
