using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class EditorToolsTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-tools-{Guid.NewGuid():N}");
    private readonly string _shipped;

    public EditorToolsTests()
    {
        Localizer.Instance.Use("en");
        Directory.CreateDirectory(_home);
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        _shipped = Path.Combine(at.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
    }

    public void Dispose() => Directory.Delete(_home, true);

    private StudioAppViewModel App()
    {
        var app = new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "p.json")), Path.Combine(_home, "none", "Hydronom.Runtime.dll"), a => a(),
            _ => throw new InvalidOperationException(), _shipped);
        app.OpenSample();
        return app;
    }

    // ---- Mathematics -----------------------------------------------------------------------------------------
    private static void Near(Vector3SiV1 a, Vector3SiV1 b, double tolerance = 1e-9) => Assert.True(GizmoMath.Length(GizmoMath.Add(a, b, -1)) < tolerance, $"{a} is not {b}");

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(20, -35, 140)]
    [InlineData(-170, 60, -10)]
    [InlineData(0, 90, 30)]
    [InlineData(0, -90, -75)]
    public void RollPitchYaw_AndFrame_AreInverse(double roll, double pitch, double yaw)
    {
        var frame = GizmoMath.Frame(new(roll, pitch, yaw));
        var back = GizmoMath.Frame(GizmoMath.RollPitchYaw(frame));
        for (int i = 0; i < 3; i++) Near(frame[i], back[i], 1e-7);
        Near(GizmoMath.Cross(frame[0], frame[1]), frame[2]);
    }

    [Fact]
    public void Frame_FollowsTheRuntimeConvention()
    {
        // Positive yaw turns the nose to the left and positive pitch lowers it, as in the renderer and the Runtime.
        Near(GizmoMath.Frame(new(0, 0, 90))[0], new(0, 1, 0));
        Near(GizmoMath.Frame(new(0, 90, 0))[0], new(0, 0, -1));
        Near(GizmoMath.Turn(new(1, 0, 0), new(0, 0, 1), 90), new(0, 1, 0));
        var core = new Hydronom.Core.Domain.Orientation(20, -35, 140);
        var x = core.BodyToWorld(new Hydronom.Core.Domain.Vec3(1, 0, 0));
        Near(GizmoMath.Frame(new(20, -35, 140))[0], new(x.X, x.Y, x.Z), 1e-6);
    }

    [Fact]
    public void Rays_GiveThePlaceOnAnAxis_AndTheAngleOnARing()
    {
        var down = new SceneRay(new(0.7, 0.4, 5), new(0, 0, -1));
        Assert.Equal(0.7, GizmoMath.AlongAxis(down, new(0, 0, 0), new(1, 0, 0))!.Value, 9);
        Assert.Null(GizmoMath.AlongAxis(down, new(0, 0, 0), new(0, 0, 1))); // One looks along the axis.
        double a = GizmoMath.AngleAround(new(new(1, 0, 5), new(0, 0, -1)), new(0, 0, 0), new(0, 0, 1))!.Value;
        double b = GizmoMath.AngleAround(new(new(0, 1, 5), new(0, 0, -1)), new(0, 0, 0), new(0, 0, 1))!.Value;
        Assert.Equal(90, Math.IEEERemainder(b - a, 360), 6);
        Assert.Null(GizmoMath.AngleAround(down, new(0, 0, 0), new(1, 0, 0)));
    }

    [Theory]
    [InlineData("35 cm", "m", 0.35)]
    [InlineData("35cm", "m", 0.35)]
    [InlineData("1,5", "m", 1.5)]
    [InlineData("-120 mm", "m", -0.12)]
    [InlineData("2.5 kgf", "N", 24.516625)]
    [InlineData("0.2 kN", "N", 200)]
    [InlineData("36 km/h", "m/s", 10)]
    [InlineData("1 kn", "m/s", 0.514444444)]
    [InlineData("12 l", "m³", 0.012)]
    [InlineData("180 °", "°", 180)]
    [InlineData("500 g", "kg", 0.5)]
    public void UnitText_ConvertsToTheUnitOfTheField(string text, string unit, double expected) => Assert.Equal(expected, (double)UnitText.Parse(text, unit), 6);

    [Theory]
    [InlineData("3 kg", "m")]
    [InlineData("3 parsec", "m")]
    [InlineData("3 m", "kg·m²")]
    [InlineData("m", "m")]
    [InlineData("", "m")]
    public void UnitText_RefusesWhatDoesNotFit(string text, string unit) => Assert.Throws<FormatException>(() => UnitText.Parse(text, unit));

    // ---- Vehicle designer ------------------------------------------------------------------------------------
    private VehicleDesignerViewModel Designer(string profile = "hydronom_usv_mavera_2026")
    {
        var designer = new VehicleDesignerViewModel(Path.Combine(_home, "Vehicles"), _ => false, a => a(), a => a(), (_, _, _) => { });
        designer.Open(VehicleProfileCatalog.Load(Path.Combine(_shipped, profile)));
        Assert.Null(designer.Gizmo); // A shipped package cannot be changed.
        designer.CopyCommand.Execute();
        return designer;
    }

    [Fact]
    public void Gizmo_MovesAPartAlongOneAxis_AsOneUndoStep()
    {
        using var designer = Designer();
        Assert.Null(designer.Gizmo); // The whole body has no position of its own.
        ISceneSource scene = designer;
        scene.SelectHandle("thrusters:0");
        Assert.Equal("thrusters:0", designer.SelectedPart!.Id);
        var before = designer.SelectedActuator!.Device.PositionM;
        designer.MoveSnap = designer.MoveSnapSteps.Single(s => s.Value == 0.05);
        designer.DragGizmo(1, 0.112, done: false);
        Assert.Equal(before, designer.SelectedActuator.Device.PositionM);
        var preview = Assert.Single(designer.Marks);
        Assert.Contains("m", preview.Label);
        Assert.Equal(0, Math.IEEERemainder(designer.Gizmo!.Origin.Y, 0.05), 6);
        designer.DragGizmo(1, 0.112, done: true);
        var moved = designer.SelectedActuator!.Device.PositionM;
        Assert.Equal((before.X, before.Z), (moved.X, moved.Z));
        Assert.Equal(Math.Round((before.Y + 0.112) / 0.05) * 0.05, moved.Y, 6);
        Assert.Empty(designer.Marks);
        designer.UndoCommand.Execute();
        Assert.Equal(before, designer.SelectedActuator!.Device.PositionM);
        Assert.False(designer.UndoCommand.CanExecute());
    }

    [Fact]
    public void Gizmo_TurnsThrustersAndSensors_ButNotCenters()
    {
        using var designer = Designer();
        designer.TurnsPart = true;
        designer.SelectPart("thrusters:0");
        Assert.True(designer.Gizmo!.Turns);
        designer.DragGizmo(2, 88.4, done: true); // Snaps to 90 degrees.
        Near(designer.SelectedActuator!.Device.DirectionOrRotation, new(0, 1, 0), 1e-5);

        designer.SelectPart("sensors:0");
        var start = designer.SelectedSensor!.Device.DirectionOrRotation;
        designer.OwnAxes = true;
        designer.DragGizmo(1, 30, done: true);
        var expected = GizmoMath.Frame(start);
        Near(GizmoMath.Frame(designer.SelectedSensor!.Device.DirectionOrRotation)[0], GizmoMath.Turn(expected[0], expected[1], 30), 1e-4);

        designer.SelectPart("mass");
        Assert.False(designer.CanTurnPart);
        Assert.False(designer.Gizmo!.Turns);
        double z = designer.Gizmo.Origin.Z;
        designer.MoveSnap = designer.MoveSnapSteps[0];
        designer.DragGizmo(2, -0.0312, done: true);
        Assert.Equal(z - 0.0312, designer.Package!.Get("physical.json", "mass.centerOfMassM.z")!.GetValue<double>(), 6);
    }

    [Fact]
    public void MassChecks_NameWhatNoRealBodyCanHave()
    {
        using var designer = Designer();
        Assert.Empty(designer.StudioNotes);
        designer.Package!.Set("physical.json", "mass.inertiaKgM2", JsonSerializer.SerializeToNode(new { x = 0.1, y = 0.1, z = 5.0 }));
        designer.Package.Set("physical.json", "mass.centerOfMassM", JsonSerializer.SerializeToNode(new { x = 9.0, y = 0.0, z = 0.0 }));
        designer.Relabel();
        Assert.Equal(2, designer.StudioNotes.Count);
        Assert.Contains(designer.Derived, r => r.Label == Localizer.Instance["prop.boxInertia"]);
    }

    [Fact]
    public void Calibration_ScalesThePicture_AndLeavesTheDeclaredVehicle()
    {
        using var designer = Designer();
        var package = designer.Package!;
        package.SetFile(VehiclePackageDocument.VisualFile, JsonSerializer.SerializeToNode(new
        {
            schema = "hydronom.studio-visual.v1",
            mesh = new { file = "hull.glb", scale = 2.0, rotationDeg = new { x = 0.0, y = 0.0, z = 90.0 }, offsetM = new { x = 0.1, y = 0.0, z = -0.2 } }
        })!.AsObject());
        designer.Relabel();
        double length = package.Get("physical.json", "lengthM")!.GetValue<double>();
        designer.IsMeasuring = true;
        Assert.Null(designer.Gizmo);
        Assert.False(designer.CalibrateCommand.CanExecute());
        designer.Measure(new(-0.5, 0, 0));
        designer.Measure(new(0.5, 0, 0));
        Assert.StartsWith("1.000 m", designer.MeasureText);
        designer.RealLength = "150 cm";
        designer.CalibrateCommand.Execute();
        Assert.Equal(3.0, package.Get(VehiclePackageDocument.VisualFile, "mesh.scale")!.GetValue<double>(), 9);
        Assert.Equal(-0.3, package.Get(VehiclePackageDocument.VisualFile, "mesh.offsetM.z")!.GetValue<double>(), 9);
        Assert.StartsWith("1.500 m", designer.MeasureText);
        Assert.Equal(length, package.Get("physical.json", "lengthM")!.GetValue<double>());
        designer.UndoCommand.Execute();
        Assert.Equal(2.0, package.Get(VehiclePackageDocument.VisualFile, "mesh.scale")!.GetValue<double>());
    }

    // ---- World editor ----------------------------------------------------------------------------------------
    private static (double, double) At(StudioAppViewModel app, string id) => app.World.Where(o => o.Id == id).Select(o => (o.X, o.Y)).Single();

    [Fact]
    public async Task Selection_MovesAlignsAndDistributesTogether_InOneStep()
    {
        await using var app = App();
        app.EditRoute = true;
        ISceneSource scene = app;
        app.AddObject(WorldObjectKind.Buoy, new(30, 0));
        scene.SelectHandle("ob:buoy-1");
        scene.SelectHandle("wp:1", add: true);
        scene.SelectHandle("ob:buoy-2", add: true);
        Assert.Equal((3, 3), (app.SelectionCount, scene.Handles.Count(h => h.Selected)));
        scene.MoveHandle("ob:buoy-1", new(9, 6)); // One east and one north.
        Assert.Equal(((9.0, 6.0), (17.0, 13.0), (13.0, 1.0)), (At(app, "buoy-1"), At(app, "buoy-2"), (app.Waypoints[0].X, app.Waypoints[0].Y)));
        app.UndoCommand.Execute();
        Assert.Equal(((8.0, 5.0), (16.0, 12.0), (12.0, 0.0)), (At(app, "buoy-1"), At(app, "buoy-2"), (app.Waypoints[0].X, app.Waypoints[0].Y)));

        scene.SelectHandle("wp:1", add: true); // Takes it out again.
        Assert.Equal(2, app.SelectionCount);
        Assert.False(app.DistributeCommand.CanExecute());
        scene.SelectHandle("ob:buoy-3", add: true);
        app.DistributeCommand.Execute();
        Assert.Equal([8.0, 19.0, 30.0], app.World.Select(o => o.X));
        app.AlignYCommand.Execute();
        Assert.All(app.World, o => Assert.Equal(0, o.Y)); // buoy-3 was selected last.

        scene.SelectHandle("wp:4");
        Assert.Equal(1, app.SelectionCount);
        app.DeleteSelectionCommand.Execute();
        Assert.Equal((3, 0), (app.Waypoints.Count, app.SelectionCount));
    }

    [Fact]
    public async Task Groups_AndTheClipboard_KeepTheirMembersTogether()
    {
        await using var app = App();
        app.EditRoute = true;
        ISceneSource scene = app;
        scene.SelectHandle("ob:buoy-1");
        Assert.False(app.GroupCommand.CanExecute());
        scene.SelectHandle("ob:buoy-2", add: true);
        app.GroupCommand.Execute();
        scene.SelectHandle("wp:2");
        scene.SelectHandle("ob:buoy-1");
        Assert.Equal(2, app.SelectionCount);
        scene.SelectHandle("wp:2", add: true);
        app.CopySelectionCommand.Execute();
        app.PasteCommand.Execute();
        Assert.Equal((4, 5, 3), (app.World.Count, app.Waypoints.Count, app.SelectionCount));
        Assert.Equal((9.0, 6.0), At(app, "buoy-3"));
        Assert.Equal((21.0, 9.0), (app.Waypoints[4].X, app.Waypoints[4].Y));
        Assert.Equal(2, app.World.Select(o => o.Value.Group).Distinct().Count());
        Assert.Equal(app.World[2].Value.Group, app.World[3].Value.Group);
        app.PasteCommand.Execute();
        Assert.Equal((10.0, 7.0), At(app, "buoy-5"));
        app.UngroupCommand.Execute();
        Assert.Equal(["Group 1", "Group 1", "Group 2", "Group 2", "", ""], app.World.Select(o => o.Value.Group));
        Assert.Empty(app.Project!.Problems());
    }

    [Fact]
    public async Task Layers_HideAndLockInTheEditor_ButTheRuntimeKeepsEveryObstacle()
    {
        await using var app = App();
        app.EditRoute = true;
        ISceneSource scene = app;
        scene.SelectHandle("ob:buoy-1");
        app.ToLayerCommand.Execute("Harbour");
        Assert.Equal([("", "1"), ("Harbour", "1")], app.WorldLayers.Select(l => (l.Name, l.Count)));
        app.WorldLayers[1].Locked = true;
        Assert.False(scene.Handles.Single(h => h.Id == "ob:buoy-1").CanMove);
        scene.SelectHandle("ob:buoy-1");
        scene.SelectHandle("ob:buoy-2", add: true);
        app.DeleteSelectionCommand.Execute();
        Assert.Equal("buoy-1", Assert.Single(app.World).Id);
        app.UndoCommand.Execute();
        app.WorldLayers[1].Visible = false;
        Assert.DoesNotContain(scene.Handles, h => h.Id == "ob:buoy-1");
        Assert.DoesNotContain("buoy-1", System.Text.Encoding.UTF8.GetString(scene.NextFrame()!.SceneUtf8));
        Assert.Equal(["buoy-1", "buoy-2"], app.Project!.ToMission().Obstacles!.Select(o => o.Id));

        string file = Path.Combine(_home, "layers.hydronom.json");
        app.Project.Save(file);
        var loaded = StudioProject.Load(file);
        Assert.Equal(new WorldLayer("Harbour", false, true), loaded.LayerOf(loaded.World[0]));
        // A file from before layers and groups opens with everything visible.
        string old = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "\"layers\": \\[[^\\]]*\\],|,\\s*\"(group|layer)\": \"[^\"]*\"", "");
        Assert.DoesNotContain("Harbour", old);
        File.WriteAllText(file, old);
        Assert.True(StudioProject.Load(file).World.All(o => o is { Group: "", Layer: "" } && o.IsValid()));
    }

    [Fact]
    public async Task GridAndMeasure_WorkOnTheGround()
    {
        await using var app = App();
        app.EditRoute = true;
        ISceneSource scene = app;
        app.GridStep = app.GridSteps.Single(s => s.Value == 0.5);
        app.Tool = app.Tools.Single(t => t.Kind == WorldObjectKind.Obstacle);
        scene.Place(new(3.27, -4.71));
        Assert.Equal((3.5, -4.5), At(app, "obstacle-1"));
        app.Tool = app.Tools.Single(t => t.Measures);
        Assert.Equal((MeasureTarget.Ground, false), (scene.Measuring, scene.CanPlace));
        scene.Measure(new(0, 0, 0));
        scene.Measure(new(3, 4, 0));
        Assert.StartsWith("5.00 m", app.MeasureText);
        Assert.Contains("53.1°", app.MeasureText);
        Assert.Equal("5.00 m", Assert.Single(scene.Marks).Label);
        app.Tool = app.Tools[0];
        Assert.Empty(scene.Marks);
    }

    [Fact]
    public void ScenarioCheck_FindsGeometricMistakes_WithoutBlocking()
    {
        var vehicle = VehicleProfileCatalog.Load(Path.Combine(_shipped, "hydronom_usv_mavera_2026"));
        var sample = StudioProject.MaveraSample;
        Assert.DoesNotContain(ScenarioCheck.Run(sample, vehicle), f => f.Blocks);
        IEnumerable<string> Keys(StudioProject p) => ScenarioCheck.Run(p, vehicle).Select(f => f.Key);
        WorldObject Object(WorldObjectKind kind, double x, double y) => WorldObject.Create(kind, kind.ToString(), x, y);
        Assert.Contains("scenario.legCrosses", Keys(sample with { World = [Object(WorldObjectKind.Buoy, 6, 0)] }));
        Assert.Contains("scenario.pointClose", Keys(sample with { World = [Object(WorldObjectKind.Buoy, 12, -0.45)] }));
        Assert.Contains("scenario.startBlocked", Keys(sample with { World = [Object(WorldObjectKind.Obstacle, 0.5, 0)] }));
        Assert.Contains("scenario.outside", Keys(sample with { World = [Object(WorldObjectKind.MissionObject, 60, 0)] }));
        Assert.Contains("scenario.timeShort", Keys(sample with { TimeLimitSeconds = 2 }));
        // The gate is passed from west to east on the way to the first point, but not the other way round.
        var gate = Object(WorldObjectKind.Gate, 6, 0);
        Assert.DoesNotContain("scenario.gateMissed", Keys(sample with { World = [gate] }));
        Assert.Contains("scenario.gateMissed", Keys(sample with { World = [gate with { YawDeg = 180 }] }));
        Assert.Contains("scenario.gateNarrow", Keys(sample with { World = [gate with { WidthM = vehicle.WidthM }] }));
        var blocked = ScenarioCheck.Run(sample with { Waypoints = [] }, vehicle);
        Assert.Contains(blocked, f => f is { Blocks: true, Key: "problem.noWaypoints" });
    }

    [Fact]
    public void Tolerance_TravelsWithTheLeg_AndOldRequestsStayTheSame()
    {
        var project = StudioProject.MaveraSample;
        Assert.DoesNotContain("olerance", JsonSerializer.Serialize(project.ToMission()));
        Assert.True(project.ToMission().IsPlanar);
        project = project with { Waypoints = [.. project.Waypoints.Select((w, i) => i == 1 ? w with { ToleranceM = 2.5 } : w)] };
        var mission = project.ToMission();
        Assert.True(mission.IsValid() && !mission.IsPlanar);
        Assert.Equal(2.5, JsonSerializer.Deserialize<SilMissionV2>(JsonSerializer.Serialize(mission))!.Legs[1].ToleranceM);
        Assert.False((mission.Legs[0] with { ToleranceM = 0 }).IsValid());
        Assert.False((mission.Legs[0] with { ToleranceM = double.NaN }).IsValid());
        Assert.Contains("integrated.problem.tolerance", IntegratedSilRequest.Problems(mission));
        Assert.DoesNotContain("integrated.problem.tolerance", IntegratedSilRequest.Problems(mission with { Legs = [.. mission.Legs.Select(l => l with { ToleranceM = 2.5 })] }));
        // The Runtime uses a small tolerance exactly, so it is no finding.
        Assert.Equal(ScenarioCheck.Run(project, null).Select(f => f.Key),
            ScenarioCheck.Run(project with { Waypoints = [.. project.Waypoints.Select(w => w with { ToleranceM = 0.3 })] }, null).Select(f => f.Key));
        string file = Path.Combine(_home, "t.hydronom.json");
        project.Save(file);
        Assert.Equal(new double?[] { null, 2.5, null, null }, StudioProject.Load(file).Waypoints.Select(w => w.ToleranceM));
    }

    [Fact]
    public void FrameTimes_ReportTheLastFrames_AndCountMissedRefreshes()
    {
        var times = new Hydronom.Studio.Client.Visualization.FrameTimes(100);
        Assert.Null(times.Summarize());
        for (int i = 0; i < 50; i++) times.Add(900, 900); // Pushed out below.
        for (int i = 1; i <= 100; i++)
        {
            if (i % 10 == 0) { times.Miss(); times.Miss(); }
            times.Add(i, i + 100);
        }
        var report = times.Summarize()!.Value;
        Assert.Equal((100, 10), (report.Frames, report.MissedRefreshes));
        Assert.Equal(new(50, 95, 99), report.RenderMs);
        Assert.Equal(new(150, 195, 199), report.IntervalMs);
        times.Clear();
        Assert.Null(times.Summarize());
    }
}
