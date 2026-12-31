using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class StudioApplicationTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-studio-{Guid.NewGuid():N}");
    private static readonly string Repo = FindRepo();
    private static readonly string Profiles = Path.Combine(Repo, "src", "Hydronom.Runtime", "Vehicles", "Profiles");

    public void Dispose() { if (Directory.Exists(_home)) Directory.Delete(_home, true); }

    private static string FindRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Hydronom.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("Repository root");
    }

    /// <summary>Scripted peer. It moves one centimetre per tick and can complete or fail at a chosen tick.</summary>
    private sealed class ScriptedSession(SilMissionV2 route, int completeAt = int.MaxValue, int failAt = int.MaxValue) : ISimulationSession
    {
        public int Ticks;
        public bool Disposed;

        public Task<SilObservationV1?> StepAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int n = ++Ticks;
            if (n >= failAt) throw new IOException("Runtime exited");
            return Task.FromResult<SilObservationV1?>(Observation(route, n, n >= completeAt));
        }

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private static SilObservationV1 Observation(SilMissionV2 route, int n, bool done = false, double yaw = 0) =>
        new(1, route.ProfileId, "vehicle", n, n * 0.05, new(n * 0.01, 0, 0), 0, 0, yaw, "AUTO",
            new SilDetailV1(new(0.2, 0, 0), new(0, 0, 0), new(1, 0, 0), new(0, 0, 0), new(new(n * 0.01, 0.03, 0), 0, 0, yaw, new(0.2, 0, 0)),
                new(done ? "None" : "Active", "TEST", done ? -1 : 0, route.Legs.Length, 1, done), [new("port_thruster", 0.1, 3, true)],
                new("Shadow", Math.Max(1, n - 2) * 0.05, new(Math.Max(1, n - 2) * 0.01, 0.02, 0), 0, 0.1, 0.1, true, "hash"), "Navigate", "TEST", 0, 0.1));

    private static SilMissionV2 Route => StudioProject.MaveraSample.ToMission();

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition(), "Condition was not reached");
    }

    // ---- Text and theme ----------------------------------------------------------------------------------------
    [Fact]
    public void LanguageResources_HaveTheSameKeysAndPlaceholders_AndCoverEveryUse()
    {
        var english = Localizer.ReadResource("en");
        var turkish = Localizer.ReadResource("tr");
        Assert.Equal(english.Keys.Order(), turkish.Keys.Order());
        static string Slots(string s) => string.Join(',', Regex.Matches(s, @"\{(\d)").Select(m => m.Groups[1].Value).Order());
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(turkish[key]), key);
            Assert.Equal(Slots(text), Slots(turkish[key]));
        }
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repo, "src", "Hydronom.Studio"), "*.axaml", SearchOption.AllDirectories))
            foreach (Match use in Regex.Matches(File.ReadAllText(file), @"\{c:Tr ([\w.]+)\}"))
                Assert.True(english.ContainsKey(use.Groups[1].Value), $"{Path.GetFileName(file)}: {use.Groups[1].Value}");
        foreach (string name in Enum.GetNames<ViewportLayers>().Where(n => n is not ("None" or "Default" or "Selectable"))) Assert.Contains($"layer.{name}", english.Keys);
        foreach (string name in Enum.GetNames<SimulationOutcome>()) Assert.Contains($"result.{name}", english.Keys);
        foreach (string name in Enum.GetNames<SimulationState>()) Assert.Contains($"state.{name}", english.Keys);
    }

    [Fact]
    public void Views_TakeColoursFromThemeTokens()
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repo, "src", "Hydronom.Studio"), "*.axaml", SearchOption.AllDirectories))
            if (Path.GetFileName(file) is not ("Tokens.axaml" or "App.axaml"))
                Assert.DoesNotMatch("\"#[0-9A-Fa-f]{6,8}\"", File.ReadAllText(file));
    }

    // ---- Vehicles and projects ---------------------------------------------------------------------------------
    [Fact]
    public void Catalog_ReadsEveryShippedPackage_AndMaveraMatchesItsFiles()
    {
        var entries = VehicleProfileCatalog.Scan(Profiles);
        Assert.All(entries, e => Assert.Null(e.Error));
        var mavera = Assert.Single(entries, e => e.Profile!.ProfileId == "hydronom_usv_mavera_2026").Profile!;
        Assert.Equal((1.35, 0.68, 16.5, 0.78), (mavera.LengthM, mavera.WidthM, mavera.MassKg, mavera.CollisionRadiusM));
        Assert.Equal(["port_thruster", "starboard_thruster"], mavera.Actuators.Select(a => a.Id));
        Assert.Equal(4, mavera.Sensors.Count);
        using var model = JsonDocument.Parse(mavera.RenderModelUtf8);
        Assert.Equal(-0.58, model.RootElement.GetProperty("thrusters")[0].GetProperty("position")[0].GetDouble());
        Assert.Equal(35, model.RootElement.GetProperty("sensors")[2].GetProperty("rangeM").GetDouble());
    }

    [Fact]
    public void Catalog_KeepsABrokenPackageVisible()
    {
        Directory.CreateDirectory(Path.Combine(_home, "broken"));
        File.WriteAllText(Path.Combine(_home, "broken", "identity.json"), "{");
        Assert.NotNull(Assert.Single(VehicleProfileCatalog.Scan(_home)).Error);
    }

    [Fact]
    public void Project_RoundTrips_AndReportsWhatBlocksARun()
    {
        string file = Path.Combine(_home, "a" + StudioProject.FileExtension);
        var project = StudioProject.MaveraSample with { Environment = new(0.1, -0.2), Seed = 7 };
        project.Save(file);
        var loaded = StudioProject.Load(file);
        Assert.Equal(project.Waypoints, loaded.Waypoints);
        Assert.Equal(project.Obstacles, loaded.Obstacles);
        Assert.Equal((project.Environment, project.Seed), (loaded.Environment, loaded.Seed));
        Assert.Empty(project.Problems());
        Assert.Contains("problem.noWaypoints", (project with { Waypoints = [] }).Problems());
        Assert.Contains("problem.waypointOutside", (project with { GeofenceRadiusM = 5 }).Problems());
        Assert.Contains("problem.waypointInObstacle", (project with { World = [new("o", WorldObjectKind.Obstacle, 12, 0, 0, 1)] }).Problems());
        Assert.Contains("problem.environment", (project with { Environment = new(9, 0) }).Problems());
        File.WriteAllText(file, "{\"version\":3}");
        Assert.Throws<InvalidDataException>(() => StudioProject.Load(file));
    }

    [Fact]
    public void Preferences_FallBackAndReport_WhenDamaged()
    {
        string file = Path.Combine(_home, "preferences.json");
        new StudioPreferences { Language = "tr", LeftWidth = 9999 }.WithRecent("x").Save(file);
        var loaded = StudioPreferences.Load(file, out var problem);
        Assert.Null(problem);
        Assert.Equal(("tr", 600d, "x"), (loaded.Language, loaded.LeftWidth, loaded.RecentProjects[0]));
        File.WriteAllText(file, "not json");
        Assert.Equal(230, StudioPreferences.Load(file, out problem).LeftWidth);
        Assert.NotNull(problem);
    }

    // ---- Recording and playback --------------------------------------------------------------------------------
    [Fact]
    public void Run_InterpolatesOnlyForDisplay_AcrossTheYawWrap()
    {
        var run = new SimulationRun(Route, 0.78, DateTimeOffset.UnixEpoch);
        run.Append(Observation(Route, 1, yaw: 179));
        run.Append(Observation(Route, 2, yaw: -179));
        var middle = run.Sample(0.075)!;
        Assert.Equal(180, Math.Abs(middle.YawDeg), 6);
        Assert.Equal(0.015, middle.Position.X, 9);
        Assert.Equal((179d, -179d), (run[0].YawDeg, run[1].YawDeg));
        Assert.Same(run[1], run.Sample(99));
        Assert.Throws<InvalidDataException>(() => run.Append(Observation(Route, 2)));
        Assert.Equal([0.01, 0, 0, 0.02, 0, 0], run.Trail(1));
        Assert.True(TelemetryChartModel.TwinError(run, 1) is > 0.019 and < 0.021);
    }

    [Fact]
    public void Trail_StaysWithinItsBudget_AndEndsAtTheNewestSample()
    {
        var run = new SimulationRun(Route, 0.78, DateTimeOffset.UnixEpoch);
        for (int i = 1; i <= 1000; i++) run.Append(Observation(Route, i));
        var trail = run.Trail(999, 100);
        Assert.InRange(trail.Length / 3, 90, 101);
        Assert.Equal(10, trail[^3], 9);
    }

    [Fact]
    public void Archive_RoundTrips_AndRejectsMissingSamples()
    {
        var run = new SimulationRun(Route, 0.78, DateTimeOffset.UtcNow) { Outcome = SimulationOutcome.StoppedByOperator };
        for (int i = 1; i <= 5; i++) run.Append(Observation(Route, i));
        string directory = SimulationRunArchive.Save(run, _home);
        var loaded = SimulationRunArchive.Load(directory);
        Assert.Equal(run.Summarize(), loaded.Summarize());
        Assert.Equal(run[4].Detail!.Thrusters, loaded[4].Detail!.Thrusters);
        string data = Path.Combine(directory, SimulationRunArchive.ObservationsName);
        File.WriteAllLines(data, File.ReadAllLines(data)[..4]);
        Assert.Throws<InvalidDataException>(() => SimulationRunArchive.Load(directory));
    }

    [Fact]
    public void Head_NeverRunsPastTheRecording_AndLiveViewTrailsByOneTick()
    {
        var head = new PlaybackHead();
        double end = 1;
        for (int i = 0; i < 400; i++) { end += 0.016; head.Advance(0.016, end, 1, running: true); Assert.True(head.Seconds <= end); }
        Assert.InRange(end - head.Seconds, 0.03, 0.08);
        head.Seek(2, end);
        head.Advance(1, end, 1, running: true);
        Assert.Equal(2, head.Seconds);
        head.Play(end);
        head.Advance(100, end, 1, running: false);
        Assert.Equal((end, false), (head.Seconds, head.Playing));
    }

    // ---- Controller --------------------------------------------------------------------------------------------
    [Fact]
    public async Task Controller_StepsExactlyOneTick_AndStopsItsSession()
    {
        ScriptedSession? session = null;
        await using var controller = new SimulationController(route => session = new ScriptedSession(route));
        controller.Start(Route, 0.78, startPaused: true);
        await Until(() => controller.State == SimulationState.Paused);
        Assert.Equal(1, controller.Run!.Count);
        for (int expected = 2; expected <= 4; expected++)
        {
            controller.Step();
            await Until(() => controller.Run.Count == expected);
        }
        await Task.Delay(120);
        Assert.Equal(4, session!.Ticks);
        Assert.Throws<InvalidOperationException>(() => controller.Start(Route, 0.78));
        await controller.StopAsync();
        Assert.True(session.Disposed);
        Assert.Equal((SimulationState.Finished, SimulationOutcome.StoppedByOperator), (controller.State, controller.Run.Outcome));
    }

    [Theory]
    [InlineData(40, int.MaxValue, 600, SimulationOutcome.MissionCompleted, 40)]
    [InlineData(int.MaxValue, 10, 600, SimulationOutcome.RuntimeFailure, 9)]
    [InlineData(int.MaxValue, int.MaxValue, 2, SimulationOutcome.TimeLimit, 40)]
    public async Task Controller_ReportsHowTheRunEnded(int completeAt, int failAt, double limit, SimulationOutcome outcome, int samples)
    {
        await using var controller = new SimulationController(route => new ScriptedSession(route, completeAt, failAt)) { Speed = SimulationController.MaximumSpeed };
        controller.Start(Route, 0.78, limit);
        await Until(() => !controller.IsActive);
        Assert.Equal((outcome, samples), (controller.Run!.Outcome, controller.Run.Count));
        Assert.Equal(outcome == SimulationOutcome.RuntimeFailure, controller.State == SimulationState.Failed && controller.Run.Error == "Runtime exited");
        Assert.Equal(outcome == SimulationOutcome.MissionCompleted, controller.Run.Summarize().CompletedAtSeconds != null);
    }

    /// <summary>A virus scanner opens new files for a moment, and Windows then refuses to rename their folder. That must not cost the recording.</summary>
    [Fact]
    public async Task Archive_WaitsForAFileThatIsOpenElsewhere()
    {
        var run = new SimulationRun(Route, 0.78, DateTimeOffset.UtcNow);
        for (int i = 1; i <= 5; i++) run.Append(Observation(Route, i));
        var recorder = RunRecorder.Begin(run, _home);
        for (int i = 0; i < run.Count; i++) recorder.Append(run[i]);
        var scanner = new FileStream(Path.Combine(recorder.Folder, SimulationRunArchive.ObservationsName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var saving = Task.Run(() => recorder.Complete(run));
        await Task.Delay(300);
        scanner.Dispose();
        Assert.Equal(5, SimulationRunArchive.Load((await saving)!).Count);
    }

    // ---- Application -------------------------------------------------------------------------------------------
    private StudioAppViewModel CreateApp(int completeAt)
    {
        string runtime = Path.Combine(_home, "Hydronom.Runtime.dll");
        Directory.CreateDirectory(_home);
        File.WriteAllText(runtime, "");
        return new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "p.json")), runtime, action => { lock (_home) action(); },
            route => new ScriptedSession(route, completeAt), Profiles);
    }

    /// <summary>A click runs on the UI thread, so nothing that a session posts can come in between. Here the lock stands for that thread.</summary>
    private void OnUi(Action click) { lock (_home) click(); }

    [Fact]
    public async Task App_RunsTheSample_RecordsIt_AndReplaysTheSameSamples()
    {
        await using var app = CreateApp(completeAt: 30);
        Assert.Null(app.NextFrame());
        Assert.False(app.StartCommand.CanExecute());
        app.OpenSample();
        Assert.Equal("hydronom_usv_mavera_2026", app.SelectedVehicle!.ProfileId);
        Assert.Null(app.NextFrame()!.Sample); // A design preview is never presented as an observation.
        app.Speed = SimulationController.MaximumSpeed;
        OnUi(() => app.StartCommand.Execute());
        await Until(() => app.Recordings.Count == 1);
        Assert.Equal(SimulationOutcome.MissionCompleted, app.Run!.Outcome);
        Assert.True(app.HasResult);
        var original = app.Run;
        app.OpenRecordingCommand.Execute();
        Assert.True(app.ViewingRecording);
        Assert.NotSame(original, app.Run);
        Assert.Equal(original.Count, app.Run!.Count);
        app.TimelineSeconds = 0.5;
        Assert.Equal(0.1, app.NextFrame()!.Sample!.Position.X, 9);
        app.ExportCsvCommand.Execute();
        Assert.Equal(31, File.ReadAllLines(Directory.GetFiles(Path.Combine(_home, "Exports")).Single()).Length);
    }

    [Fact]
    public async Task App_LocksTheMissionWhileRunning_AndUndoRestoresEdits()
    {
        await using var app = CreateApp(completeAt: int.MaxValue);
        app.OpenSample();
        app.AddWaypoint(new(5, 5));
        app.MoveWaypointTo(5, new(6, 5));
        app.GeofenceRadiusM = 30;
        Assert.Equal((5, 6d, 30d), (app.Waypoints.Count, app.Waypoints[4].X, app.GeofenceRadiusM));
        app.UndoCommand.Execute(); app.UndoCommand.Execute(); app.UndoCommand.Execute();
        Assert.Equal((4, 40d), (app.Waypoints.Count, app.GeofenceRadiusM));
        app.RedoCommand.Execute();
        Assert.Equal(5, app.Waypoints.Count);
        OnUi(() => app.StepCommand.Execute());
        await Until(() => app.SimulationState == SimulationState.Paused);
        app.AddWaypoint(new(1, 1));
        app.GeofenceRadiusM = 10;
        Assert.Equal((5, 40d), (app.Project!.Waypoints.Count, app.GeofenceRadiusM));
        await app.StopSimulationAsync();
        Assert.Single(Directory.GetDirectories(Path.Combine(_home, "Recordings")));
    }

    [Fact]
    public async Task App_RefusesAnInvalidMission_WithAReason()
    {
        await using var app = CreateApp(completeAt: 5);
        app.OpenSample();
        app.GeofenceRadiusM = 5;
        OnUi(() => app.StartCommand.Execute());
        Assert.False(app.IsSimulationActive);
        Assert.True(app.LastLogIsError);
        Assert.Equal(Localizer.Instance["problem.waypointOutside"], app.LastLog);
    }

    [Fact]
    public async Task App_NamesMissingParts_AndUnreadableProjects_BeforeARun()
    {
        await using var app = CreateApp(completeAt: 5);
        app.OpenSample();
        Assert.False(app.HasMissionProblem);
        app.SimulationMode = app.SimulationModes.Single(m => m.Mode == SimulationMode.HydRustIntegratedSil);
        Assert.Null(app.HydRustHost);
        Assert.True(app.HasMissionProblem);
        Assert.Equal(Localizer.Instance["log.hostMissing"], app.MissionProblem);
        OnUi(() => app.StartCommand.Execute());
        Assert.False(app.IsSimulationActive);
        Assert.Equal(Localizer.Instance["log.hostMissing"], app.LastLog);

        string damaged = Path.Combine(_home, "damaged.hydronom.json");
        File.WriteAllText(damaged, "{\"version\":3,\"waypoints\":\"no list\"}");
        var before = app.Project;
        app.OpenProjectFile(damaged);
        Assert.True(app.LastLogIsError);
        Assert.Contains(damaged, app.LastLog);
        Assert.Same(before, app.Project);
    }

    [Fact]
    public void Campaign_SeparatesThresholdPassesFromCompletedMissionsAndMotion()
    {
        string file = Client.Experiments.ExperimentCampaign.FindInCheckout(AppContext.BaseDirectory)!;
        var view = new ExperimentsViewModel();
        view.Open(file);
        Assert.Equal(("446 / 450", "0 / 450", "33 / 450"), (view.PassedText, view.CompletedText, view.StationaryText));
        Assert.Equal(45, view.Groups.Count);
        Assert.NotEmpty(view.Finding);
        view.Family = "Yelkin_Sailboat";
        Assert.Equal("86 / 90", view.PassedText);
        view.Mode = "Shadow";
        Assert.Equal(3, view.Groups.Count);
        Directory.CreateDirectory(_home);
        string damaged = Path.Combine(_home, "c.csv");
        File.WriteAllLines(damaged, File.ReadLines(file).Take(3).Select((l, i) => i == 2 ? l.Replace("True", "maybe") : l));
        Assert.Throws<InvalidDataException>(() => Client.Experiments.ExperimentCampaign.Load(damaged));
    }

    [Fact]
    public async Task Commissioning_ReportsNoLinkUntilAGatewayAnswers()
    {
        await using var app = CreateApp(10);
        var commissioning = app.Gateway.Commissioning;
        Assert.DoesNotContain("Connected ·", commissioning.ConnectionBanner);
        Assert.False(commissioning.TryPromoteShadowModel(0, "candidate", DateTimeOffset.UnixEpoch, out string reason));
        Assert.Equal("REJECTED_LINK_DISCONNECTED", reason);
        Assert.True(commissioning.TryApplyGatewayStatusJson("""{"role":"Observer","linkConnected":true,"sessionRevision":3}""", out _));
        Assert.Contains("Connected · Role=Observer · Rev=3", commissioning.ConnectionBanner);
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("en-US")]
    public void NumberFields_ReadPointAndCommaAlikeInEveryRegion(string culture)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new(culture);
            Assert.Equal(0.25m, DecimalText.Parse("0.25"));
            Assert.Equal(-0.25m, DecimalText.Parse("-0,25"));
            Assert.Equal("0.25", DecimalText.Write(0.25m));
            Assert.Throws<FormatException>(() => DecimalText.Parse("1.000,5"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void GatewayWithoutARuntime_IsReportedAsWaitingNotAsAParserError()
    {
        using var json = System.Text.Json.JsonDocument.Parse(
            """{"runtimeConnected":false,"lastVehicleTelemetryUtc":null,"vehicleTelemetry":null,"runtimeSensorState":null}""");
        var error = Assert.Throws<InvalidDataException>(() => new StudioShellViewModel().ObserveSimulation(json.RootElement, DateTimeOffset.UnixEpoch, default));
        Assert.Contains("Waiting", error.Message);
    }

    // ---- Renderer bridge ---------------------------------------------------------------------------------------
    private sealed class RecordingBackend : INativeVizBackend
    {
        public readonly List<string> Calls = [];
        public bool FailRender;
        public uint GetAbiVersion() => 1;
        public IntPtr Create(uint abiVersion, uint width, uint height, uint maxVramMb) { Calls.Add("create"); return 1; }
        public int Resize(IntPtr ctx, uint width, uint height) => 0;
        public int ApplyDelta(IntPtr ctx, byte[] json, nuint size) => 0;
        public int RenderFrame(IntPtr ctx, byte[] pixels, nuint size) => FailRender ? -1 : 0;
        public int GetStats(IntPtr ctx, out VizNativeFrameStats stats) { stats = default; return 0; }
        public void Destroy(IntPtr ctx) { }
        public int SetView(IntPtr ctx, in VizNativeView view) { Calls.Add("view"); return 0; }
        public int SetVehicleModel(IntPtr ctx, byte[] json, nuint size) { Calls.Add("model"); return 0; }
        public int SetTrail(IntPtr ctx, double[] xyz, nuint count) { Calls.Add($"trail{count}"); return 0; }
    }

    [Fact]
    public void Renderer_RestoresOperatorState_AfterTheNativeContextIsLost()
    {
        var backend = new RecordingBackend();
        using var renderer = new PersistentNativeVizRenderer(8, 8, 128, backend);
        renderer.SetVehicleModel([1]);
        renderer.SetTrail([0, 0, 0, 1, 1, 1]);
        renderer.SetView(new ViewportCamera().ToNative(ViewportLayers.Default, new(), 0));
        renderer.RenderFrame([1]);
        renderer.RenderFrame([1]);
        Assert.Equal(["create", "model", "trail2", "view", "view"], backend.Calls);
        backend.FailRender = true;
        Assert.Throws<IOException>(() => renderer.RenderFrame([1]));
        backend.FailRender = false;
        backend.Calls.Clear();
        renderer.RenderFrame([1]);
        Assert.Equal(["create", "model", "trail2", "view"], backend.Calls);
    }

    [Fact]
    public void NativeView_LayoutMatchesTheRustStructure()
    {
        Assert.Equal(120, Marshal.SizeOf<VizNativeView>());
        Assert.Equal(16, (int)Marshal.OffsetOf<VizNativeView>(nameof(VizNativeView.TargetX)));
        Assert.Equal(112, (int)Marshal.OffsetOf<VizNativeView>(nameof(VizNativeView.FloorDepthM)));
    }

    [Fact]
    public void Camera_KeepsItsEyeDirection_WhenPanningAwayFromTheVehicle()
    {
        var camera = new ViewportCamera();
        camera.Select(ViewportCameraKind.Follow, 1.35);
        Assert.Equal(0, camera.ToNative(ViewportLayers.None, new(), 0).TargetX);
        camera.Pan(1, 0, 10, 5, 0, 90);
        Assert.Equal((ViewportCameraKind.Free, false, 11d, 5d, 270d), (camera.Kind, camera.TracksVehicle, camera.TargetX, camera.TargetY, camera.YawDeg));
    }

    [Fact]
    public void Scene_OmitsQuantitiesTheRuntimeDidNotReport()
    {
        var bare = Observation(Route, 1) with { Detail = null };
        var scene = SimulationScene.Build(bare, Route, VizSceneDomainV1.SurfaceSea, 1);
        Assert.True(scene.IsValid());
        Assert.Null(scene.Overlay!.Estimate);
        Assert.Null(scene.Overlay.Thrusters);
        Assert.DoesNotContain("\"route\"", new VizSceneDeltaV1 { Epoch = 1, BaseRevision = 0, Sequence = 1, IsFullSnapshot = true, SimTimeSeconds = 0 }.ToCanonicalJson());
    }

    // ---- Sessions ---------------------------------------------------------------------------------------------
    [Fact]
    public async Task ACrash_LeavesTheSamples_AndTheNextStartClosesTheRecording()
    {
        string root = Path.Combine(_home, "crash");
        var run = new SimulationRun(Route, 0.6, DateTimeOffset.UtcNow);
        var recorder = RunRecorder.Begin(run, root);
        for (int i = 1; i <= 45; i++) recorder.Append(Observation(Route, i));
        // Another Studio is still writing: the folder stays as it is.
        Assert.Empty(SimulationRunArchive.Recover(root));
        Assert.Empty(SimulationRunArchive.List(root));

        // The state on disk after a crash: flushed lines and half of the next one.
        string copy = Path.Combine(_home, "after", Path.GetFileName(recorder.Folder));
        Directory.CreateDirectory(copy);
        File.Copy(Path.Combine(recorder.Folder, SimulationRunArchive.ManifestName), Path.Combine(copy, SimulationRunArchive.ManifestName));
        using (var from = new FileStream(Path.Combine(recorder.Folder, SimulationRunArchive.ObservationsName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var to = File.Create(Path.Combine(copy, SimulationRunArchive.ObservationsName)))
        {
            from.CopyTo(to);
            to.Write("{\"Version\":1,\"Prof"u8);
        }
        string saved = Assert.Single(SimulationRunArchive.Recover(Path.Combine(_home, "after")));
        var back = SimulationRunArchive.Load(saved);
        Assert.InRange(back.Count, 40, 45);
        Assert.Equal((SimulationOutcome.Interrupted, RunIntegrity.Intact), (back.Outcome, back.Integrity));
        Assert.Empty(SimulationRunArchive.Recover(Path.Combine(_home, "after")));
        recorder.Complete(run);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Manager_KeepsSessionsApart_AndLimitsHowManyRun()
    {
        var opened = new List<ScriptedSession>();
        await using var manager = new SimulationSessionManager((r, _) => { var s = new ScriptedSession(r.Mission, failAt: r.Mission.Seed == 2 ? 5 : int.MaxValue); lock (opened) opened.Add(s); return s; });
        SessionRequest Ask(int seed) => new(Route with { Seed = seed }, 0.6);
        var (a, b) = (manager.Create(), manager.Create());
        manager.Start(a, Ask(1));
        manager.Start(b, Ask(2));
        await Until(() => !b.IsActive);
        Assert.True(a.IsActive);
        Assert.Equal((SessionState.Failed, "Runtime exited"), (b.Record!.State, b.Record.TerminalReason));
        Assert.NotEqual(a.Record!.SessionId, b.Record.SessionId);
        Assert.Equal(a.Record.ScenarioId, b.Record.ScenarioId);
        while (manager.ActiveCount < SimulationSessionManager.MaxActive) manager.Start(manager.Create(), Ask(1));
        Assert.Throws<InvalidOperationException>(() => manager.Start(manager.Create(), Ask(1)));
        await manager.StopAllAsync();
        Assert.All(opened, s => Assert.True(s.Disposed));
        Assert.All(manager.Sessions.Where(s => s != b), s => Assert.Equal(SessionState.Aborted, s.Record!.State));
    }

    [Fact]
    public void MissingEvidence_IsNotZero()
    {
        Assert.Equal(EvidenceStatus.Missing, new IntegratedEvidence(10, 20, 5, null, 0, 0).Verdict);
        Assert.Equal(EvidenceStatus.Violated, new IntegratedEvidence(10, 10, 5, 0, 0, 0).Verdict);
        Assert.Equal(EvidenceStatus.Violated, new IntegratedEvidence(10, 20, 5, 0, 1, 0).Verdict);
        Assert.Equal(EvidenceStatus.Violated, new IntegratedEvidence(10, 20, 5, 0, 0, 0, StartedRuntimePid: 11).Verdict);
        Assert.Equal(EvidenceStatus.Proven, new IntegratedEvidence(10, 20, 5, 0, 0, 0, 10, 20).Verdict);
    }
}
