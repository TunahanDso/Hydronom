using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class MissionContractTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-mission-{Guid.NewGuid():N}");
    public void Dispose() { if (Directory.Exists(_home)) Directory.Delete(_home, true); }

    private static SilMissionV2 Mission(params SilLegV2[] legs) => new(2, "p", 20, -10, 15, legs);

    [Fact]
    public void V1_StaysPlanar_AndReadsAsTheSameV2Mission()
    {
        var v1 = new SilRouteV1(1, "p", 20, [new(8, 1, 0)], new(0.1, 0), [new("b", 3, 3, 0.4)], 7, "Shadow");
        Assert.True(v1.IsValid());
        Assert.False((v1 with { Points = [new(8, 1, -2)] }).IsValid());
        Assert.False((v1 with { Version = 2 }).IsValid());
        SilMissionV2 v2 = v1;
        Assert.True(v2.IsValid() && v2.IsPlanar);
        Assert.Equal(new SilLegV2(SilLegKindV2.Waypoint, 8, 1, 0), Assert.Single(v2.Legs));
        Assert.Equal((v1.Environment, v1.Obstacles, 7, "Shadow"), (v2.Environment, v2.Obstacles, v2.Seed, v2.TwinMode));
        Assert.Equal(SilObstacleV1.Obstacle, JsonSerializer.Deserialize<SilObstacleV1>("""{"Id":"old","X":1,"Y":2,"RadiusM":1}""")!.Kind);
    }

    [Fact]
    public void V2_ChecksHeightRadiusHoldsAndObjectKinds()
    {
        Assert.True(Mission(new(SilLegKindV2.Takeoff, 0, 0, 10), new(SilLegKindV2.Waypoint, 5, 5, 10, 3), new(SilLegKindV2.Land, 0, 0, 0)).IsValid());
        Assert.False(Mission().IsValid());
        Assert.False(Mission(new SilLegV2(SilLegKindV2.Vertical, 0, 0, -11)).IsValid());
        Assert.False(Mission(new SilLegV2(SilLegKindV2.Waypoint, 21, 0, 0)).IsValid());
        Assert.True(Mission(new SilLegV2(SilLegKindV2.Vertical, 99, 0, -5)).IsValid()); // X and Y of a vertical leg are not a target.
        Assert.False(Mission(new SilLegV2(SilLegKindV2.Waypoint, 1, 0, 0, -1)).IsValid());
        Assert.False(Mission(new SilLegV2((SilLegKindV2)9, 1, 0, 0)).IsValid());
        var one = Mission(new SilLegV2(SilLegKindV2.Waypoint, 1, 0, 0));
        Assert.True((one with { Obstacles = [new("z", 5, 5, 2, SilObstacleV1.NoGoZone)] }).IsValid());
        Assert.False((one with { Obstacles = [new("z", 5, 5, 2, "gate")] }).IsValid());
        Assert.False((one with { MinZ = 1 }).IsValid());
    }

    [Fact]
    public void Project_ReadsVersion1Files_AndKeepsHeightsInVersion2()
    {
        Directory.CreateDirectory(_home);
        string old = Path.Combine(_home, "old.json");
        File.WriteAllText(old, """{"version":1,"name":"a","profileId":"p","geofenceRadiusM":20,"waypoints":[{"x":3,"y":4}],"obstacles":[],"environment":{"currentEastMps":0,"currentNorthMps":0},"atmosphere":{}}""");
        var loaded = StudioProject.Load(old);
        Assert.Equal(new MissionPoint(3, 4), Assert.Single(loaded.Waypoints));
        Assert.True(loaded.ToMission().IsPlanar);
        var spatial = loaded with { Waypoints = [new(0, 0, -5, SilLegKindV2.Vertical, 4), new(3, 4, -2)] };
        spatial.Save(old);
        Assert.Equal(spatial.Waypoints, StudioProject.Load(old).Waypoints);
        Assert.Contains("problem.waypointHeight", (spatial with { MinZ = -3 }).Problems());
        Assert.Contains("problem.verticalLimits", (spatial with { MinZ = 2 }).Problems());
    }

    [Theory]
    [InlineData(VizSceneDomainV1.SurfaceSea)]
    [InlineData(VizSceneDomainV1.Underwater)]
    [InlineData(VizSceneDomainV1.GroundTerrain)]
    [InlineData(VizSceneDomainV1.AerialSky)]
    public void Starter_IsAValidRequestForEveryMedium(VizSceneDomainV1 domain) => Assert.Empty(StudioProject.StarterFor("p", "n", domain).Problems());

    [Fact]
    public void Path_KeepsVerticalLegsOverTheLastPoint()
    {
        var path = MissionGeometry.Path(Mission(new(SilLegKindV2.Takeoff, 9, 9, 10), new(SilLegKindV2.Waypoint, 5, 0, 10), new(SilLegKindV2.Land, 9, 9, 0)).Legs);
        Assert.Equal([new(0, 0, 10), new(5, 0, 10), new(5, 0, 0)], path);
        Assert.Equal(25, MissionGeometry.Length(Mission(new(SilLegKindV2.Takeoff, 0, 0, 10), new(SilLegKindV2.Waypoint, 5, 0, 10), new(SilLegKindV2.Land, 0, 0, 0)).Legs));
    }

    [Fact]
    public void Archive_StillOpensVersion1Recordings()
    {
        SilMissionV2 mission = new SilRouteV1(1, "p", 20, [new(1, 0, 0)]);
        var run = new SimulationRun(mission, 0.5, DateTimeOffset.UnixEpoch);
        run.Append(new(1, "p", "v", 1, 0.05, new(0, 0, 0), 0, 0, 0, "AUTO"));
        string directory = SimulationRunArchive.Save(run, _home), manifest = Path.Combine(directory, SimulationRunArchive.ManifestName);
        Assert.True(SimulationRunArchive.Load(directory).Mission.IsPlanar);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        json["Version"] = 1;
        json.Remove("Mission");
        json["Route"] = JsonSerializer.SerializeToNode(new SilRouteV1(1, "p", 20, [new(1, 0, 0)]));
        File.WriteAllText(manifest, json.ToJsonString());
        Assert.Equal(new SilLegV2(SilLegKindV2.Waypoint, 1, 0, 0), SimulationRunArchive.Load(directory).Mission.Legs[0]);
    }

    [Fact]
    public async Task App_WarnsAboutLegsThatTheRuntimeRefuses()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Hydronom.sln"))) root = Path.GetDirectoryName(root)!;
        await using var app = new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "p.json")), "none.dll", action => { lock (_home) action(); },
            _ => throw new InvalidOperationException(), Path.Combine(root, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        app.InspectProfile = (id, _, _) => Task.FromResult(new SilProfileReportV2(2, id, true, [], [],
            [new(SilLegKindV2.Waypoint, false, "NO_HORIZONTAL_POSITION_SENSOR"), new(SilLegKindV2.Vertical, true, "Z")]));
        app.SelectedVehicle = app.Vehicles.Single(v => v.ProfileId == "hydronom_uuv_main_2026");
        Assert.Equal(2, app.LegSupport.Count);
        Assert.False(app.HasMissionWarning); // The underwater starter uses vertical legs only.
        app.AddWaypoint(new PlanarPoint(3, 3));
        Assert.Contains(Localizer.Instance["leg.Waypoint"], app.MissionWarning);
        Assert.False(app.HasMissionProblem); // A refused leg is a warning; the Runtime shows the refusal itself.
    }

    [Fact]
    public void SupportReasons_AreTranslated()
    {
        var english = Localizer.ReadResource("en");
        foreach (var kind in Enum.GetNames<SilLegKindV2>()) Assert.Contains($"leg.{kind}", english.Keys);
        foreach (var reason in new[] { "XYZ", "XY_ONLY", "Z", "NO_IMU", "NO_YAW_AUTHORITY", "NO_HORIZONTAL_POSITION_SENSOR", "NO_FORWARD_THRUST", "NO_DEPTH_OR_PRESSURE_SENSOR", "NO_VERTICAL_THRUST", "ONLY_FOR_AIRCRAFT", "VERTICAL_LEG_NO_DEDICATED_SEQUENCE" })
            Assert.Contains($"support.{reason}", english.Keys);
    }
}
