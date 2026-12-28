using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Data.Archive;
using Hydronom.Studio.Client.Experiments;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class ComparisonAndArchiveTests : IDisposable
{
    private static readonly Vector3SiV1 Zero = new(0, 0, 0);
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-cmp-{Guid.NewGuid():N}");
    public ComparisonAndArchiveTests() { Localizer.Instance.Use("en"); Directory.CreateDirectory(_home); }
    public void Dispose() => Directory.Delete(_home, true);

    private static SilLegV2 Leg(double x, double y) => new(SilLegKindV2.Waypoint, x, y, 0);
    private static string Hash(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>Moves with constant speed along the route (0,0) → (10,0) → (10,10).</summary>
    private static SimulationRun Run(double speed, string twin = "Shadow", int seed = 1337, double wind = 0, int count = 300, DateTimeOffset? started = null)
    {
        var mission = StudioProject.MaveraSample.ToMission() with
        {
            Legs = [Leg(10, 0), Leg(10, 10)], Obstacles = [new("o", 5, 3, 1)], TwinMode = twin, Seed = seed, Environment = new(0, 0, wind)
        };
        var run = new SimulationRun(mission, 0.78, started ?? DateTimeOffset.UnixEpoch) { Outcome = SimulationOutcome.StoppedByOperator };
        for (int i = 1; i <= count; i++)
        {
            double t = i * SimulationRun.TickSeconds, way = Math.Min(20, speed * t);
            var p = new Vector3SiV1(Math.Min(10, way), Math.Max(0, way - 10), 0);
            var detail = new SilDetailV1(new(speed, 0, 0), Zero, Zero, Zero, null, new("GOTO", "", way < 10 ? 0 : 1, 2, 1, way >= 20),
                [new("port", way is > 4 and < 5 ? 1 : 0.4, 8, true)], null, "Go", way < 10 ? "GOTO" : "TURN", 0, 1);
            run.Append(new(1, mission.ProfileId, "v", i, t, p, 0, 0, 0, "AUTO", detail));
        }
        return run;
    }

    // ---- Comparison ---------------------------------------------------------------------------------------------
    [Fact]
    public void OnlyTheTreatmentMayDiffer_InMatchedRuns()
    {
        ComparedRun Of(SimulationRun r) => ComparedRun.From(r, Guid.NewGuid().ToString(), "r");
        var shadow = Of(Run(1));
        Assert.Empty(RunComparison.Differences([shadow, Of(Run(1, "PredictiveAdvisory")), Of(Run(1.2, "Disabled"))]));
        Assert.Equal(["seed"], RunComparison.Differences([shadow, Of(Run(1, seed: 7))]).Select(d => d.Key));
        Assert.Equal(["wind"], RunComparison.Differences([shadow, Of(Run(1, wind: 5))]).Select(d => d.Key));
        Assert.Equal("PredictiveAdvisory", Of(Run(1, "PredictiveAdvisory")).Treatment["twin"]);
    }

    [Fact]
    public void Alignment_BySameTime_AndBySamePlace_AreDifferentThings()
    {
        var slow = ComparedRun.From(Run(1), "a", "a");
        var fast = ComparedRun.From(Run(2), "b", "b");
        ComparedSample AtTime(ComparedRun r, double t) => r.Samples.First(s => s.Seconds >= t - 1e-9);
        Assert.Equal(25, AtTime(slow, 5).ProgressPct!.Value, 3);
        Assert.Equal(50, AtTime(fast, 5).ProgressPct!.Value, 3);
        Assert.Equal(["waypoint:1", "moving"], RunComparison.CommonEvents([slow, fast]).Where(e => !e.StartsWith("decision")).OrderByDescending(e => e));
        // By event, both runs are at the first waypoint at zero.
        foreach (var r in new[] { slow, fast }) Assert.Equal(10, r.Samples.First(s => RunComparison.At(r, s, ComparisonAxis.Event, "waypoint:1") >= 0).X, 3);
        Assert.Null(RunComparison.At(slow, slow.Samples[0], ComparisonAxis.Event, "waypoint:9"));
        Assert.Equal(2, slow.Samples.Min(s => s.ClearanceM!.Value), 2);
        Assert.All(slow.Samples, s => { Assert.Null(s.EnergyWh); Assert.Null(s.TwinErrorM); });
    }

    [Fact]
    public void Progress_OnACrossingRoute_DoesNotJumpToTheLaterLeg()
    {
        var mission = StudioProject.MaveraSample.ToMission() with { Legs = [Leg(10, 0), Leg(10, 5), Leg(5, 5), Leg(5, -5)], Obstacles = null };
        var run = new SimulationRun(mission, 0.5, DateTimeOffset.UnixEpoch);
        for (int i = 1; i <= 100; i++) run.Append(new(1, mission.ProfileId, "v", i, i * 0.05, new(i * 0.1, 0, 0), 0, 0, 0, "AUTO", null));
        var progress = ComparedRun.From(run, "a", "a").Samples.Select(s => s.ProgressPct!.Value).ToArray();
        Assert.Equal(100 * 5.1 / 30, progress[50], 3);
        Assert.Equal(100 * 10.0 / 30, progress[^1], 3);
    }

    private const string LabRun = """
        {"schema_version":"1.0","run_id":"ID","family":"F","profile_id":"p","profile_digest":"d","scenario_id":"s","scenario_digest":"x","seed":9101,"learning_arm":"ARM","adt_mode":"Shadow",
         "initial_state":{"x":0,"y":0,"z":0,"yawDeg":0},"environment":ENV,"timestep":0.05,"terminalStatus":"SUCCESS","missionCompleted":true,"missionDurationSec":12.5,"energy_wh":0.4,
         "samples":[{"tick":10,"simTimeSec":0.5,"estX":0.1,"estY":0,"estZ":0,"truth":{"x":0,"y":0,"z":0,"vx":1,"vy":0,"vz":0,"yawDeg":3}},{"tick":20,"simTimeSec":1.0,"truth":{"x":1,"y":0,"z":0,"yawDeg":3}}]}
        """;

    [Fact]
    public void LabRuns_KeepMissingValuesMissing_AndCompareByCondition()
    {
        string file = Path.Combine(_home, "telemetry_runs_v1.json");
        string One(string id, string arm, string env) => LabRun.Replace("ID", id).Replace("ARM", arm).Replace("ENV", env);
        File.WriteAllText(file, $"[{One("a", "Fixed", """{"CurrentEastMps":0}""")},{One("b", "Active", """{"CurrentEastMps":0}""")},{One("c", "Active", """{"CurrentEastMps":1}""")}]");
        var runs = ComparedRun.LoadLab(file);
        Assert.Equal(3, runs.Count);
        Assert.Empty(RunComparison.Differences([runs[0], runs[1]]));
        Assert.Equal(["environment"], RunComparison.Differences([runs[0], runs[2]]).Select(d => d.Key));
        Assert.Equal(0.1, runs[0].Samples[0].EstimateErrorM!.Value, 6);
        Assert.Null(runs[0].Samples[1].EstimateErrorM);
        Assert.Null(runs[0].Samples[1].SpeedMps);
        Assert.All(runs[0].Samples, s => { Assert.Null(s.EnergyWh); Assert.Null(s.ProgressPct); });
        Assert.Equal(12.5, runs[0].Metrics.ArrivalSeconds);
        Assert.Null(runs[0].Metrics.PredictionRmseM);
        // A Studio recording and a laboratory run never count as matched.
        Assert.Contains(RunComparison.Differences([runs[0], ComparedRun.From(Run(1), "r", "r")]), d => d.IsUnknown);
        File.WriteAllText(file, "[" + One("a", "Fixed", "{}").Replace("\"1.0\"", "\"2.0\"") + "]");
        Assert.Throws<InvalidDataException>(() => ComparedRun.LoadLab(file));
    }

    [Fact]
    public async Task ComparisonView_ShowsDifferencesForMatchedRunsOnly_AndKeepsColours()
    {
        var problems = new List<Exception>();
        var view = new ComparisonViewModel(a => a(), problems.Add);
        string Saved(SimulationRun r) => SimulationRunArchive.Save(r, _home);
        var start = new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);
        string[] folders = [Saved(Run(1, started: start)), Saved(Run(1.2, "Disabled", started: start.AddSeconds(1))), Saved(Run(1, seed: 5, started: start.AddSeconds(2)))];
        view.ShowRecordings(SimulationRunArchive.List(_home));
        view.Choose(folders[..2]);
        await view.Loading;
        Assert.True(view.IsMatched);
        Assert.Contains("(", view.Metrics.Single(m => m.Label == "Path length (m)").Values[1]);
        int slot = view.Runs.Single(r => r.Run.Id == folders[1]).Slot;
        view.Candidates.Single(c => c.Id == folders[0]).IsOn = false;
        Assert.Equal(slot, Assert.Single(view.Runs).Slot);
        view.Candidates.Single(c => c.Id == folders[2]).IsOn = true;
        await view.Loading;
        Assert.True(view.IsUnmatched);
        Assert.Contains("seed", view.MatchText);
        Assert.DoesNotContain(view.Metrics.SelectMany(m => m.Values), v => v.Contains('('));
        Assert.Empty(problems);
    }

    // ---- Archive --------------------------------------------------------------------------------------------------
    [Fact]
    public void StudioArchive_IsReadByHydronomData_AndGivesTheSameRunBack()
    {
        var run = Run(1);
        var marks = RunMarkers.Events(run, 0).Append(new(MarkerKind.Bookmark, 3, "ışık")).ToArray();
        string folder = HydronomArchive.Write(run, Path.Combine(_home, "a.hydronom-archive"), marks, 2, 12);
        using (var reader = HydronomRunArchiveReader.Open(folder))
        {
            Assert.True(reader.Manifest.IsDigestValid());
            Assert.Equal(201, reader.FrameCount);
            Assert.Equal(HydronomArchive.ObservationSchema, reader.ReadTelemetryAt(0).PayloadSchemaId);
            Assert.Equal(5.0, reader.Seek(DateTime.UnixEpoch.AddSeconds(5))!.Envelope.SimulationElapsedSeconds!.Value, 6);
            Assert.Contains(reader.ReadAllEvents(), e => e.Message == "ışık");
        }
        using var archive = HydronomArchive.Open(folder);
        Assert.Empty(archive.ChangedFiles);
        var back = archive.ToRun();
        Assert.Equal(201, back.Count);
        for (int i = 0; i < back.Count; i++) Assert.Equal(JsonSerializer.Serialize(run[i + 39]), JsonSerializer.Serialize(back[i]));
        Assert.Throws<IOException>(() => HydronomArchive.Write(run, folder, []));
    }

    [Fact]
    public void ForeignArchive_IsOpened_ButItsUnknownPayloadIsNamed()
    {
        var epoch = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc);
        string folder = Path.Combine(_home, "foreign");
        using (var writer = new HydronomRunArchiveWriter(folder, new("r", "v", "p", new string('a', 64), "s", new string('b', 64), "c", "1", 1, ClockDomainV1.Simulation, epoch, new Dictionary<string, string> { ["note"] = "ölçüm <1>" })))
        {
            for (int i = 0; i < 10; i++)
                writer.AppendTelemetry(TelemetryEnvelopeV1.Wrap($"m{i}", "v", i, new DomainProvenanceV1 { SchemaVersion = 1, SchemaId = DomainProvenanceV1.SchemaIdValue, SourceDomain = DataSourceDomainV1.SimulationTruth, ClockDomain = ClockDomainV1.Simulation, IsSimulated = true, IsReplay = false, SourceSystem = "t", TruthTraceId = "t" },
                    epoch.AddSeconds(i), "hydronom.test_motion.v1", 1, new { x = i }, null, i));
            writer.Seal(epoch.AddSeconds(10));
        }
        using (var archive = HydronomArchive.Open(folder))
        {
            Assert.Empty(archive.ChangedFiles);
            Assert.Equal(4, archive.Seek(epoch.AddSeconds(3.5)));
            Assert.Equal(4, archive.Read(4).Sequence);
            Assert.Contains("hydronom.test_motion.v1", Assert.Throws<InvalidDataException>(() => archive.ToRun()).Message);
        }
        File.AppendAllText(Path.Combine(folder, "events.ndjson"), " ");
        using var changed = HydronomArchive.Open(folder);
        Assert.Equal(["events.ndjson"], changed.ChangedFiles);
    }

    // ---- Replay ---------------------------------------------------------------------------------------------------
    [Fact]
    public void DamagedRecording_ShowsWhatIsBeforeTheDamage_AndNamesTheRecord()
    {
        string folder = SimulationRunArchive.Save(Run(1), _home), file = Path.Combine(folder, "observations.ndjson");
        var lines = File.ReadAllLines(file);
        lines[120] = lines[120][..40];
        File.WriteAllLines(file, lines);
        Assert.Throws<InvalidDataException>(() => SimulationRunArchive.Load(folder));
        var run = SimulationRunArchive.Load(folder, keepReadable: true);
        Assert.Equal(120, run.Count);
        Assert.Contains("Observation 121", run.Damage);
        Assert.Equal(RunIntegrity.Changed, run.Integrity);
        Assert.Equal(SimulationOutcome.Interrupted, run.Outcome);
    }

    [Fact]
    public async Task Bookmarks_LiveBesideTheRecording_AndRangeExportIsANewRecording()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        StudioAppViewModel App() => new(new StudioPaths(_home, Path.Combine(_home, "p.json")), Path.Combine(_home, "none", "Hydronom.Runtime.dll"), a => a(),
            _ => throw new InvalidOperationException(), Path.Combine(at.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        await using var app = App();
        string folder = SimulationRunArchive.Save(Run(1), app.Paths.Recordings);
        string hash = Hash(Path.Combine(folder, "observations.ndjson"));
        app.OpenRecording(folder);
        Assert.Contains(app.Markers, m => m is { Kind: MarkerKind.Waypoint, Text: "1 / 2" });
        Assert.Contains(app.Markers, m => m is { Kind: MarkerKind.Saturated, Text: "port" });
        app.TimelineSeconds = 7;
        app.BookmarkCommand.Execute();
        app.TimelineSeconds = 0;
        while (app.TimelineSeconds < 6.9) { double before = app.TimelineSeconds; app.NextMarkerCommand.Execute(); Assert.True(app.TimelineSeconds > before); }
        Assert.Equal(7, app.TimelineSeconds, 2);

        app.OpenRecording(folder);
        Assert.Equal(7, Assert.Single(app.Markers, m => m.Kind == MarkerKind.Bookmark).Seconds, 2);
        Assert.Equal(hash, Hash(Path.Combine(folder, "observations.ndjson")));
        app.TimelineSeconds = 7;
        app.BookmarkCommand.Execute();
        Assert.DoesNotContain(app.Markers, m => m.Kind == MarkerKind.Bookmark);

        (app.RangeFrom, app.RangeTo) = (2, 4);
        app.ExportRangeCommand.Execute();
        var part = SimulationRunArchive.Load(app.SelectedRecording!.Entry.Directory);
        Assert.Equal((41, 2.0, 4.0), (part.Count, Math.Round(part[0].Seconds, 6), Math.Round(part.EndSeconds, 6)));
        Assert.Contains("2.00-4.00", part.PartOf);
        Assert.Equal(300, SimulationRunArchive.Load(folder).Count);
        app.ExportArchiveCommand.Execute();
        app.ExportArchiveCommand.Execute();
        string[] archives = Directory.GetDirectories(Path.Combine(app.Paths.Documents, "Exports"), "*.hydronom-archive");
        Assert.Equal(2, archives.Length);
        await app.OpenArchiveAsync(archives[0]);
        Assert.Equal(41, app.Run!.Count);
    }
}
