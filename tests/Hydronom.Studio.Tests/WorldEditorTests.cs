using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class WorldEditorTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-world-{Guid.NewGuid():N}");
    public WorldEditorTests() { Localizer.Instance.Use("en"); Directory.CreateDirectory(_home); }
    public void Dispose() => Directory.Delete(_home, true);

    private StudioAppViewModel App()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        var app = new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "p.json")), Path.Combine(_home, "none", "Hydronom.Runtime.dll"), a => a(),
            _ => throw new InvalidOperationException(), Path.Combine(at.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        app.OpenSample();
        return app;
    }

    private static void Use(StudioAppViewModel app, WorldObjectKind kind) => app.Tool = app.Tools.Single(t => t.Kind == kind);

    [Fact]
    public async Task Objects_ArePlacedPickedMovedAndDeleted_WithUndo()
    {
        await using var app = App();
        ISceneSource scene = app;
        Assert.False(scene.CanPlace);
        Assert.Empty(scene.Handles);
        app.EditRoute = true;
        foreach (var kind in Enum.GetValues<WorldObjectKind>())
        {
            Use(app, kind);
            scene.Place(new(5 + (int)kind * 2, -9.004));
            Assert.Equal((kind, -9.0), (app.SelectedObject!.Kind, app.SelectedObject.Y));
        }
        Assert.Equal(9, app.Project!.World.Count);
        Assert.Equal(app.Project.World.Count, app.Project.World.Select(o => o.Id).Distinct().Count());
        // Two sample buoys and the three kinds that the Runtime knows.
        Assert.Equal(["buoy-1", "buoy-2", "buoy-3", "obstacle-1", "zone-1"], app.Project.ToMission().Obstacles!.Select(o => o.Id));
        Assert.True(app.Project.ToMission().IsValid());
        Assert.Empty(app.Project.Problems());

        app.Tool = app.Tools[0];
        Assert.False(scene.CanPlace);
        scene.SelectHandle("ob:gate-1");
        Assert.Equal("ob:gate-1", Assert.Single(scene.Handles, h => h.Selected).Id);
        scene.MoveHandle("ob:gate-1", new(3, 4));
        Assert.Equal((3.0, 4.0), (app.SelectedObject!.X, app.SelectedObject.Y));
        app.UndoCommand.Execute();
        Assert.Equal(-9, app.SelectedObject!.Y);
        app.RedoCommand.Execute();
        app.DeleteSelectionCommand.Execute();
        Assert.DoesNotContain(app.World, o => o.Id == "gate-1");
        app.UndoCommand.Execute();
        Assert.Contains(app.World, o => o is { Id: "gate-1", Y: 4 });

        scene.SelectHandle("wp:2");
        app.DeleteSelectionCommand.Execute(); // The last selection was a waypoint.
        Assert.Equal((3, 9), (app.Waypoints.Count, app.World.Count));
    }

    [Fact]
    public async Task Scenery_IsDrawn_ButNeverReachesTheRuntime()
    {
        await using var app = App();
        app.EditRoute = true;
        app.AddObject(WorldObjectKind.Gate, new(6, 0));
        app.SelectedObject!.YawDeg = 90;
        var p = app.Project!;
        var scene = SimulationScene.Build(new(1, p.ProfileId, "v", 0, 0, new(0, 0, 0), 0, 0, 0, "PREVIEW"), p.ToMission(), VizSceneDomainV1.SurfaceSea, 1, 0, p.World);
        var gate = Assert.Single(scene.Obstacles!, o => o.Kind == VizObjectKindV1.Gate);
        Assert.Equal((3.0, 90.0), (gate.WidthM, gate.YawDeg));
        Assert.Equal(3, scene.Obstacles!.Count);
        Assert.DoesNotContain(p.ToMission().Obstacles!, o => o.Id == gate.ObstacleId);
        // The picture shows an obstacle where the Runtime has it, also when the object was edited later.
        var moved = p.World.Select(o => o with { X = 99 }).ToArray();
        Assert.DoesNotContain(SimulationScene.Build(new(1, p.ProfileId, "v", 0, 0, new(0, 0, 0), 0, 0, 0, "PREVIEW"), p.ToMission(), VizSceneDomainV1.SurfaceSea, 1, 0, moved).Obstacles!,
            o => o.Kind == VizObjectKindV1.Buoy && o.X == 99);
    }

    [Fact]
    public void Project_KeepsTheWorld_AndReadsObstaclesOfOlderVersions()
    {
        string file = Path.Combine(_home, "a.json");
        var project = StudioProject.MaveraSample with { World = Enum.GetValues<WorldObjectKind>().Select((k, i) => WorldObject.Create(k, $"o{i}", 30, i) with { Note = "n" }).ToArray() };
        project.Save(file);
        Assert.Equal(project.World, StudioProject.Load(file).World);
        File.WriteAllText(file, """{"version":2,"name":"a","profileId":"p","geofenceRadiusM":20,"waypoints":[{"x":3,"y":4}],"obstacles":[{"id":"buoy-1","x":1,"y":2,"radiusM":0.4},{"id":"z","x":9,"y":2,"radiusM":2,"kind":"no_go_zone"},{"id":"rock","x":9,"y":9,"radiusM":2}],"environment":{"currentEastMps":0,"currentNorthMps":0},"atmosphere":{}}""");
        var old = StudioProject.Load(file);
        Assert.Equal([WorldObjectKind.Buoy, WorldObjectKind.NoGoZone, WorldObjectKind.Obstacle], old.World.Select(o => o.Kind));
        Assert.Equal(new SilObstacleV1("z", 9, 2, 2, SilObstacleV1.NoGoZone), old.Obstacles[1]);
        Assert.Contains("problem.obstacles", (old with { World = [old.World[0], old.World[0]] }).Problems());
        Assert.Contains("problem.obstacles", (old with { World = [WorldObject.Create(WorldObjectKind.Gate, "g", 0, 0) with { WidthM = 0 }] }).Problems());
    }

    [Fact]
    public void Evaluation_CountsGatesOnlyInTheirDirection_AndSurvivesTheArchive()
    {
        var gate = WorldObject.Create(WorldObjectKind.Gate, "g", 5, 0);
        SimulationRun Run(params WorldObject[] world)
        {
            var run = new SimulationRun(StudioProject.MaveraSample.ToMission(), 0.5, DateTimeOffset.UnixEpoch) { World = world };
            for (int i = 0; i <= 20; i++) run.Append(new(1, run.Mission.ProfileId, "v", i + 1, i * 0.05, new(i * 0.51, 1, 0), 0, 0, 0, "AUTO"));
            return run;
        }
        Assert.Equal(new WorldEvaluation(1, 3, true, false), WorldEvaluation.Of(Run(gate, gate with { Id = "back", YawDeg = 180 }, gate with { Id = "beside", Y = 5 },
            WorldObject.Create(WorldObjectKind.StartZone, "s", 0, 0), WorldObject.Create(WorldObjectKind.FinishZone, "f", 0, 0))));
        Assert.Equal(new WorldEvaluation(0, 0, null, null), WorldEvaluation.Of(Run()));
        var saved = SimulationRunArchive.Load(SimulationRunArchive.Save(Run(gate), _home));
        Assert.Equal(gate, Assert.Single(saved.World));
    }
}
