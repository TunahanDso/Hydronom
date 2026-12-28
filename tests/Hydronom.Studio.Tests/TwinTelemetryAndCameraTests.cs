using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class TwinTelemetryAndCameraTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-twin-{Guid.NewGuid():N}");
    public TwinTelemetryAndCameraTests() { Localizer.Instance.Use("en"); Directory.CreateDirectory(_home); }
    public void Dispose() => Directory.Delete(_home, true);

    private static SilObservationV1 At(int i, bool twin = true, bool estimate = true, int waypoint = 0, double y = 0)
    {
        double t = i * 0.05;
        var zero = new Vector3SiV1(0, 0, 0);
        return new(1, StudioProject.MaveraSample.ProfileId, "v", i, t, new(t, y, 0), 0, 0, 0, "AUTO", new(new(1, 0, 0), zero, new(3, 0, 0), zero,
            estimate ? new(new(t + 0.1, y, 0), 0, 0, 1, new(1, 0, 0)) : null, new("GOTO", "", waypoint, 4, 1, false),
            [new("port_thruster", 0.5, 8, true), new("starboard_thruster", -0.25, -4, true)], twin ? new("Shadow", t, new(t, y + 0.2, 0), 2, 0.15, 0.05, true, "hash") : null,
            "Go", "", 0.4, 1, new("Planar", true, 0.8, [], ""), null, new(1, 2, 3)));
    }

    private static SimulationRun Run(int count, string mode = "Shadow", Func<int, SilObservationV1>? make = null)
    {
        var run = new SimulationRun(StudioProject.MaveraSample.ToMission() with { TwinMode = mode }, 0.78, DateTimeOffset.UnixEpoch);
        for (int i = 1; i <= count; i++) run.Append(make?.Invoke(i) ?? At(i));
        return run;
    }

    private async Task<StudioAppViewModel> Open(SimulationRun run)
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        var app = new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "p.json")), Path.Combine(_home, "none", "Hydronom.Runtime.dll"), a => a(),
            _ => throw new InvalidOperationException(), Path.Combine(at.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        app.OpenRecording(SimulationRunArchive.Save(run, _home));
        await Task.Yield();
        app.Document = StudioDocument.Twin;
        return app;
    }

    // ---- Digital twin workspace -------------------------------------------------------------------------------
    [Fact]
    public async Task TwinLayers_SwitchAlone_AndNeverInventAForecast()
    {
        await using var app = await Open(Run(40));
        app.TimelineSeconds = 1;
        var twin = app.Twin;
        Assert.Equal((false, true, false), (twin.IsOff, twin.IsShadow, twin.IsAdvisory));
        Assert.Equal([TwinLayerKind.Forecast], twin.Rows.Where(r => !r.IsAvailable).Select(r => r.Kind));
        Assert.Equal(("1.050", "0.000", "0.200"), (twin.Compare[1].Estimate, twin.Compare[2].Truth, twin.Compare[2].Twin) is var c ? ("1.050", c.Truth, c.Twin) : default);
        Assert.Equal(("0.100", "0.200"), (twin.Compare[6].Estimate, twin.Compare[6].Twin));
        Assert.DoesNotContain("\"forecast\":[", System.Text.Encoding.UTF8.GetString(app.NextFrame()!.SceneUtf8));
        Assert.Equal("PENDING_RUNTIME_DATA", Assert.Single(twin.Forecast).Value);
        var all = twin.Layers;
        var expected = new Dictionary<TwinLayerKind, ViewportLayers>
        {
            [TwinLayerKind.Truth] = ViewportLayers.HideTruth, [TwinLayerKind.Estimate] = ViewportLayers.Estimate, [TwinLayerKind.Twin] = ViewportLayers.Twin,
            [TwinLayerKind.Uncertainty] = ViewportLayers.Uncertainty, [TwinLayerKind.Forecast] = ViewportLayers.Forecast, [TwinLayerKind.Planned] = ViewportLayers.Route, [TwinLayerKind.Executed] = ViewportLayers.Trail
        };
        foreach (var row in twin.Rows)
        {
            row.IsOn = false;
            Assert.Equal(expected[row.Kind], all ^ twin.Layers);
            row.IsOn = true;
        }
    }

    [Theory]
    [InlineData("Disabled", true)]
    [InlineData("PredictiveAdvisory", false)]
    public async Task TwinWithoutData_IsUnavailable_AndTheModeIsShown(string mode, bool off)
    {
        await using var app = await Open(Run(10, mode, i => At(i, twin: false, estimate: false)));
        Assert.Equal((off, !off), (app.Twin.IsOff, app.Twin.IsAdvisory));
        foreach (var kind in new[] { TwinLayerKind.Estimate, TwinLayerKind.Twin, TwinLayerKind.Uncertainty })
            Assert.StartsWith("Unavailable", app.Twin.Rows[(int)kind].State);
        Assert.True(app.Twin.Rows[(int)TwinLayerKind.Truth].IsAvailable);
        Assert.Equal("—", app.Twin.Compare[1].Twin);
        Assert.DoesNotContain("\"twin\":{", System.Text.Encoding.UTF8.GetString(app.NextFrame()!.SceneUtf8));
    }

    [Fact]
    public void Scene_KeepsEstimateAndTwinApart()
    {
        var run = Run(100);
        var overlay = SimulationScene.Build(run[99], run.Mission, VizSceneDomainV1.SurfaceSea, 1, twinPath: run.TwinPath(99, 20)).Overlay!;
        Assert.Equal((0d, 0.15), (overlay.Estimate!.PositionStdM, overlay.Twin!.PositionStdM));
        Assert.InRange(overlay.TwinPath!.Count, 18, 21);
        Assert.Equal(overlay.Twin.Position, overlay.TwinPath[^1]);
    }

    // ---- Telemetry --------------------------------------------------------------------------------------------
    [Fact]
    public async Task Charts_ReadOnlyWhatTheRuntimeReported_AndAreExported()
    {
        var run = Run(20, make: i => At(i, waypoint: i > 10 ? 1 : 0, y: 0.5));
        await using var app = await Open(run);
        double? Read(string chart, int line, int index) => app.Charts.First(c => c.TitleKey == chart).Series[line].Read(run, index);
        Assert.Equal(37.5, Read("chart.effort", 0, 0));
        Assert.Equal(40, Read("chart.effort", 1, 0));
        Assert.Equal(80, Read("chart.confidence", 0, 0));
        Assert.Null(Read("chart.rudder", 0, 0));
        Assert.Equal((12, 20), (Read("chart.targetXy", 0, 0), Read("chart.targetXy", 0, 15)));
        Assert.Equal(0.2, Read("chart.twinError", 0, 5)!.Value, 6);
        // The second leg runs from (12, 0) to (20, 8). The vehicle at (0.8, 0.5) lies on its left.
        Assert.Equal((0.5 + 11.2) / Math.Sqrt(2), TelemetryChartModel.CrossTrack(run, 15)!.Value, 6);
        app.ExportCsvCommand.Execute();
        string[] lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(Path.Combine(_home, "Exports"))));
        string[] names = lines[0].Split(',');
        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.All(lines, l => Assert.Equal(names.Length, l.Split(',').Length));
        string Cell(string name) => lines[16].Split(',')[Array.IndexOf(names, name)];
        Assert.Equal(("20", "80", ""), (Cell("target_x_m"), Cell("observability_confidence_pct"), Cell("rudder_deg")));
        Assert.StartsWith("8.27", Cell("cross_track_m"));

        Assert.Equal(TelemetryChartModel.DefaultKeys.Order(), app.VisibleCharts.Select(c => c.TitleKey).Order());
        app.ShowChart("chart.energy", true);
        app.ShowChart("chart.speed", false);
        Assert.Contains(app.VisibleCharts, c => c.TitleKey == "chart.energy");
        Assert.DoesNotContain(app.VisibleCharts, c => c.TitleKey == "chart.speed");
    }

    [Fact]
    public void ChartWindow_ZoomsAroundATime_AndStaysInsideTheRun()
    {
        var w = new ChartWindow();
        Assert.Equal((0, 100), w.Within(100));
        w.Zoom(50, 0.2, 100);
        Assert.Equal((40, 60), w.Within(100));
        w.Pan(-90, 100);
        Assert.Equal((0, 20), w.Within(100));
        w.Pan(500, 100);
        Assert.Equal((80, 100), w.Within(100));
        w.Zoom(90, 0.0001, 100);
        Assert.Equal(0.5, w.Within(100).To - w.Within(100).From, 9);
        w.Zoom(90, 1000, 100);
        Assert.Null(w.To);
    }

    // ---- Cameras ----------------------------------------------------------------------------------------------
    private static (double X, double Y, double Z) Eye(VizNativeView v)
    {
        double yaw = v.YawDeg * Math.PI / 180, pitch = v.PitchDeg * Math.PI / 180;
        return (v.TargetX + v.DistanceM * Math.Cos(pitch) * Math.Cos(yaw), v.TargetY + v.DistanceM * Math.Cos(pitch) * Math.Sin(yaw), v.TargetZ + v.DistanceM * Math.Sin(pitch));
    }

    private static VizNativeView View(ViewportCamera c) => c.ToNative(ViewportLayers.None, new(), 0);

    [Fact]
    public void EveryCamera_StandsWhereItsNameSays()
    {
        VizNativeView Settled(ViewportCameraKind kind)
        {
            var c = new ViewportCamera();
            c.Select(kind, 1.35);
            for (int i = 0; i < 200; i++) c.Advance(1 / 60.0, new(10, 5, 0, 90, 1)); // Heading north.
            Assert.False(c.InTransition);
            return View(c);
        }
        var follow = Eye(Settled(ViewportCameraKind.Follow));
        var chase = Eye(Settled(ViewportCameraKind.Chase));
        var side = Eye(Settled(ViewportCameraKind.Side));
        Assert.True(follow.Y < 0 && Math.Abs(follow.X - 10) < 1e-6 && follow.Z > 1);
        Assert.True(chase.Y > follow.Y && chase.Y < 4 && chase.Z < follow.Z);
        Assert.True(side.X > 14 && Math.Abs(side.Y - 5) < 1e-6); // Starboard of a vehicle that heads north is east.
        Assert.True(Eye(Settled(ViewportCameraKind.Underwater)).Z < -1);
        Assert.Equal((uint)ViewportCameraKind.Onboard, Settled(ViewportCameraKind.Onboard).Camera);
        Assert.Equal((uint)ViewportCameraKind.Top, Settled(ViewportCameraKind.Top).Camera);
    }

    [Fact]
    public void CameraChange_MovesWithoutAJump_AndCinematicKeepsTurning()
    {
        var c = new ViewportCamera();
        c.Select(ViewportCameraKind.Orbit, 1.35);
        var subject = new CameraSubject(0, 0, 0, 0, 0);
        for (int i = 0; i < 60; i++) c.Advance(1 / 60.0, subject);
        foreach (var kind in new[] { ViewportCameraKind.Follow, ViewportCameraKind.Top, ViewportCameraKind.Cinematic, ViewportCameraKind.Side, ViewportCameraKind.Underwater })
        {
            var last = View(c);
            var from = last;
            c.Select(kind, 1.35, 5, 5, 10);
            for (int i = 0; i < 40; i++)
            {
                c.Advance(1 / 60.0, subject);
                if (!c.InTransition) break;
                var now = View(c);
                if (last.Camera == 0 || i > 0) Assert.True(Math.Abs(Math.IEEERemainder(now.YawDeg - last.YawDeg, 360)) < 12 && now.DistanceM / last.DistanceM is > 0.8 and < 1.25, $"{kind} {i}");
                last = now;
            }
            Assert.False(c.InTransition);
        }
        c.Select(ViewportCameraKind.Cinematic, 1);
        for (int i = 0; i < 60; i++) c.Advance(1 / 60.0, subject);
        double before = View(c).YawDeg;
        for (int i = 0; i < 60; i++) c.Advance(1 / 60.0, subject);
        Assert.InRange(View(c).YawDeg - before, 6, 8);
    }

    [Fact]
    public void Follow_RemovesShake_KeepsUpInAFastReplay_AndTakesASeekAtOnce()
    {
        var noise = new Random(5);
        double shakeIn = 0, shakeOut = 0, lastIn = 0, lastOut = 0;
        var c = new ViewportCamera();
        c.Select(ViewportCameraKind.Follow, 1.35);
        for (int i = 0; i < 1200; i++)
        {
            double t = i / 60.0, heading = (noise.NextDouble() - 0.5) * 4;
            c.Advance(1 / 60.0, new(t, 0, (noise.NextDouble() - 0.5) * 0.1, heading, t));
            double eye = View(c).YawDeg;
            if (i > 200) { shakeIn += Math.Abs(heading - lastIn); shakeOut += Math.Abs(eye - lastOut); }
            (lastIn, lastOut) = (heading, eye);
        }
        Assert.True(shakeOut < shakeIn / 10, $"{shakeOut} of {shakeIn}");
        Assert.InRange(19.98 - View(c).TargetX, 0, 0.2);

        for (int i = 1; i < 60; i++) c.Advance(1 / 60.0, new(20 + i * 8 / 60.0, 0, 0, 0, 20 + i * 8 / 60.0)); // Eight times real speed.
        Assert.InRange(20 + 59 * 8 / 60.0 - View(c).TargetX, 0, 0.3);
        c.Advance(1 / 60.0, new(3, 0, 0, 0, 3));
        Assert.Equal(3, View(c).TargetX, 9);
    }
}
