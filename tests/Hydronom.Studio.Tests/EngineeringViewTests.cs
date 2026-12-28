using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>Sensor and force layers, forecasts and the inspector. All of them may show reported data only.</summary>
public sealed class EngineeringViewTests : IDisposable
{
    private static readonly Vector3SiV1 Zero = new(0, 0, 0);
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-eng-{Guid.NewGuid():N}");
    public EngineeringViewTests() { Localizer.Instance.Use("en"); Directory.CreateDirectory(_home); }
    public void Dispose() => Directory.Delete(_home, true);

    /// <summary>The plant moves east with 1 m/s along x = t.</summary>
    private static SilObservationV1 At(int i, Func<SilDetailV1, SilDetailV1>? with = null)
    {
        double t = i * 0.1;
        var detail = new SilDetailV1(new(1, 0, 0), Zero, new(3, 0, 0), new(0, 0, 0.5), null, new("GOTO", "", 0, 4, 1, false),
            [new("port", 1, 8, true), new("starboard", 0.2, 2, false)], null, "Go", "GOTO", 0, 1);
        return new(1, StudioProject.MaveraSample.ProfileId, "v", i, t, new(t, 0, 0), 0, 0, 0, "AUTO", with?.Invoke(detail) ?? detail);
    }

    private static SimulationRun Run(int count, Func<int, SilObservationV1> make, SilEnvironmentV1? environment = null)
    {
        var run = new SimulationRun(StudioProject.MaveraSample.ToMission() with { Environment = environment }, 0.78, DateTimeOffset.UnixEpoch);
        for (int i = 1; i <= count; i++) run.Append(make(i));
        return run;
    }

    private static VizOverlayV1 Overlay(SimulationRun run, int index) =>
        SimulationScene.Build(run[index], run.Mission, VizSceneDomainV1.SurfaceSea, 1, run: run).Overlay!;

    [Fact]
    public void Scene_WithoutReportedData_DrawsNoMeasurementForecastOrRequest()
    {
        var run = Run(2, i => At(i));
        var o = Overlay(run, 1);
        Assert.Empty(o.Fixes!);
        Assert.Empty(o.Scans!);
        Assert.Null(o.Forecast);
        Assert.Null(o.Sensors);
        Assert.Null(o.RequestedForceBodyN);
        Assert.Null(o.WindWorldMps);
        Assert.Null(o.ApparentWindWorldMps);
        var legend = SceneLegend.Build(run, 1, ViewportLayers.Wrench | ViewportLayers.Measurements | ViewportLayers.Forecast);
        Assert.Equal(["Requested force", "Requested torque", "Measurements", "Forecast"], legend.Where(r => r.IsMissing).Select(r => r.Name));
        Assert.All(legend.Where(r => r.IsMissing), r => Assert.Equal("PENDING_RUNTIME_DATA", r.Value));
        Assert.All(legend.Where(r => !r.IsMissing), r => Assert.True(r.Unit.Length > 0 && r.Frame.Length > 0));
        Assert.Empty(SceneLegend.Build(null, 0, ViewportLayers.Wrench));
    }

    [Fact]
    public void Scene_MarksSaturationFailureAndDerivedWind()
    {
        var run = Run(1, i => At(i, d => d with { Requested = new(5, 0, null, 0, 0, 1) }), new SilEnvironmentV1(0.5, 0, 4));
        var o = Overlay(run, 0);
        Assert.Equal([(true, false), (false, true)], o.Thrusters!.Select(t => (t.Saturated, t.Failed)));
        Assert.Null(o.RequestedForceBodyN); // One axis is unknown, so there is no vector.
        Assert.Equal(new(0, 0, 1), o.RequestedTorqueBodyNm);
        Assert.Equal((new VizPointV1(0, 4, 0), new VizPointV1(-1, 4, 0), new VizPointV1(0.5, 0, 0)), (o.WindWorldMps, o.ApparentWindWorldMps, o.CurrentWorldMps));
    }

    [Fact]
    public void Measurements_KeepTheirOwnTimeAndPose()
    {
        var run = Run(20, i => At(i, d => d with
        {
            Sensors =
            [
                new("gps", "Gps", "Healthy", 1.5, 10, 0, null, true) { Measurement = new(1.5, "map") { PositionM = new(1.6, 0.1, 0) } },
                new("lidar", "Lidar", "Stale", 1.0, 10, 0, null, false) { Measurement = new(1.0, "base_link") { Scan = new(-90, 45, 0.1, 20, [4, null, 6]) } },
                new("imu", "Imu", "Healthy", 2.0, 100, 0, null, true)
            ]
        }));
        var o = Overlay(run, 19);
        Assert.Equal(0.5, Assert.Single(o.Fixes!).AgeSeconds, 9);
        var scan = Assert.Single(o.Scans!);
        Assert.Equal(1.0, scan.Position.X, 9); // Where the vehicle was at 1 s, not where it is at 2 s.
        Assert.Equal(1.0, scan.AgeSeconds, 9);
        Assert.Null(scan.RangesM[1]);
        Assert.Equal([0, 1, 0], o.Sensors!.Select(s => s.Level));
    }

    [Fact]
    public void Forecast_IsComparedAtItsTargetTimeOnly()
    {
        // Made at 10 s for 12 s. The plant is at x = 12 then; the forecast says 12.5.
        var run = Run(130, i => At(i, i == 100 ? d => d with { Forecasts = [new(10, 12, new(12.5, 0, 0), 5, new(1.2, 0, 0), 0.3, "ctrv", "1", 0.7)] } : null));
        Assert.True(run.HasForecasts);
        Assert.Empty(ForecastEvaluation.Of(run, 10));
        Assert.Empty(ForecastEvaluation.Of(run, 11.9)); // The recording already has the later truth. It stays unused.
        var error = Assert.Single(ForecastEvaluation.Of(run, 12));
        Assert.Equal((0.5, 5, 0.2, 2.0), (Math.Round(error.PositionErrorM, 9), error.YawErrorDeg, Math.Round(error.SpeedErrorMps!.Value, 9), error.HorizonSeconds));
        Assert.Empty(ForecastEvaluation.Of(Run(110, i => At(i, i == 100 ? d => d with { Forecasts = [new(10, 12, Zero, null, null, null, "m", null, null)] } : null)), 99));
    }

    [Fact]
    public void Inspector_FindsTheNextDecision()
    {
        var run = Run(30, i => At(i, d => i is >= 10 and < 20 ? d with { IntentKind = "AvoidObstacle" } : d));
        Assert.Equal((9, 19, 29), (EngineeringInspectorViewModel.NextChange(run, 0, 1), EngineeringInspectorViewModel.NextChange(run, 9, 1), EngineeringInspectorViewModel.NextChange(run, 19, 1)));
        Assert.Equal((9, 0), (EngineeringInspectorViewModel.NextChange(run, 19, -1), EngineeringInspectorViewModel.NextChange(run, 9, -1)));
    }

    [Fact]
    public async Task Inspector_FollowsTheShownTick_AndNamesMissingLinks()
    {
        var run = Run(20, i => At(i, d => i < 10 ? d : d with
        {
            Chain = new(false, "REVISION_MISMATCH", ["plan"], 1, 2, 3, 4, 5, "Estimate", "OK", 0),
            Allocation = new(true, "OK", new(3, 0, 0, 0, 0, 0.5), new(2, 0, 0, 0, 0, 0), 0.4, 2, 1, true, false, 0)
        }));
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        await using var app = new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "p.json")), Path.Combine(_home, "none", "Hydronom.Runtime.dll"), a => a(),
            _ => throw new InvalidOperationException(), Path.Combine(at.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        app.OpenRecording(SimulationRunArchive.Save(run, _home));
        app.BottomIndex = StudioAppViewModel.InspectorPanel;
        app.TimelineSeconds = 0.5;
        var e = app.Engineering;
        Assert.Equal(LinkState.Pending, e[InspectLink.Safety].State);
        Assert.Equal("PENDING_RUNTIME_DATA", e[InspectLink.Estimate].StateText);
        Assert.Equal(LinkState.NotInThisMode, e[InspectLink.Execution].State);
        Assert.Equal(LinkState.Reported, e[InspectLink.Result].State);
        app.TimelineSeconds = 1.5;
        Assert.Contains("plan 3", e.Correlation);
        Assert.Contains(e[InspectLink.Safety].Rows, r => r.IsWarning && r.Value.Contains("REVISION_MISMATCH"));
        Assert.Contains(e[InspectLink.Wrench].Rows, r => r.Label.StartsWith("Residual") && r.Value.StartsWith("2.0"));
        e.ShowChart(e[InspectLink.Wrench]);
        Assert.Equal(0, app.BottomIndex);
        Assert.Contains(app.VisibleCharts, c => c.TitleKey == "chart.wrenchX");
        Assert.DoesNotContain(e.Cards, c => c.Title.StartsWith("inspect.") || c.Rows.Any(r => r.Label.StartsWith("inspect.")));
    }
}
