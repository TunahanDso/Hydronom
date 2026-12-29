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
        string agent = File.ReadAllText(Path.Combine(Root(), "src", "Hydronom.Runtime", "Fleet", "FleetVehicleAgent.cs"));
        string[] names = ["Ready", "Transit", "Survey", "Reposition", "Approach", "Return", "Look", "LookAgain", "ToRecovery", "ToMeetingPoint", "Inspect", "InspectAgain", "Descend", "Ascend", "Dive", "Surface", "SurfaceToReconnect",
            "SurfacingAreaClear", "Takeoff", "TakeoffClear", "AbovePad", "Land", "LandingClear", "SettleHold", "SettleSurface", "SettleLanding", "SettleReturn"];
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
