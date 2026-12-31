using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Tasks;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests.Planning;

/// <summary>Navigation through the whole production Runtime: sensors, estimate, plan, decision, control and simulated vehicle.</summary>
public sealed class NavigationHostTests
{
    private const string Boat = "hydronom_usv_mavera_2026", NoReverse = "hydronom_surface_mk1", Ground = "hydronom_ugv_arazi_ref", Sail = "hydronom_sailboat_yelkin_2026";

    [Theory]
    [InlineData(Boat)]
    [InlineData(NoReverse)]
    [InlineData(Ground)]
    public async Task Wall_IsPassedWithoutContact(string profile)
    {
        await using var run = await Run.StartAsync(profile);
        var wall = Enumerable.Range(0, 7).Select(i => (X: 10.0, Y: -4.5 + i * 1.5, R: 1.0)).ToArray();
        foreach (var (x, y, r) in wall) run.AddObstacle($"w{y}", x, y, r);
        run.Host.Tasks.SetTask(TaskDefinition.GoTo("behind", new Vec3(20, 0, 0)));
        double least = double.PositiveInfinity;
        bool done = await run.Until(() => run.Completed, 70, p => least = Math.Min(least, wall.Min(w => Math.Sqrt((p.X - w.X) * (p.X - w.X) + (p.Y - w.Y) * (p.Y - w.Y)) - w.R)));
        Assert.True(done, $"{run.Host.Tasks.LastReport.Reason} at {run.Position}");
        Assert.True(least > run.HullRadiusM, $"Distance to the wall was {least:F2} m, hull {run.HullRadiusM:F2} m");
    }

    [Fact]
    public async Task OccupiedTarget_EndsWithTheReason_AndTheVehicleStays()
    {
        await using var run = await Run.StartAsync(Boat);
        run.AddObstacle("z", 15, 0, 3);
        run.Host.Tasks.SetTask(TaskDefinition.GoTo("inside", new Vec3(15, 0, 0)));
        Assert.True(await run.Until(() => run.Host.Tasks.CurrentTask is null || run.Host.Tasks.Phase == TaskPhase.Aborted, 20));
        Assert.Equal("TARGET_UNREACHABLE:TARGET_OCCUPIED:z", run.Host.Tasks.LastReport.Reason);
        Assert.Equal(0, run.Host.Tasks.LastReport.CompletedTaskCount);
        Assert.True(Math.Abs(run.Position.X) < 1.0, $"The vehicle moved to {run.Position}");
    }

    [Fact]
    public async Task HeldMission_Waits_ThenGoesOnAtTheSameWaypoint()
    {
        await using var run = await Run.StartAsync(Boat);
        var tasks = run.Host.Tasks;
        tasks.SetTask(TaskDefinition.Route("route", [new Vec3(6, 0, 0), new Vec3(16, 0, 0)]));
        Assert.True(await run.Until(() => tasks.LastReport.CurrentWaypointIndex == 1 && run.Position.X > 8, 40));

        Assert.Equal((true, "MISSION_HELD"), run.Host.CommandServer.ControlMissionDirect("HoldMission"));
        Assert.Equal((false, "ALREADY_HELD"), run.Host.CommandServer.ControlMissionDirect("HoldMission"));
        var held = run.Position;
        await run.Until(() => false, 20);
        double turned = 0, heading = run.HeadingDeg;
        await run.Until(() => { turned += Math.Abs(Math.IEEERemainder(run.HeadingDeg - heading, 360)); heading = run.HeadingDeg; return false; }, 20);
        Assert.True(turned < 90, $"Turned {turned:F0} deg while holding");
        double moved = Math.Sqrt(Math.Pow(run.Position.X - held.X, 2) + Math.Pow(run.Position.Y - held.Y, 2));
        Assert.True(moved < 2.0 && run.Speed < 0.3, $"Moved {moved:F2} m, {run.Speed:F2} m/s");
        Assert.Equal(TaskKind.HoldStation, tasks.CurrentTask!.Kind);

        Assert.Equal((true, "MISSION_RESUMED"), run.Host.CommandServer.ControlMissionDirect("ResumeMission"));
        Assert.Equal("route", tasks.CurrentTask!.Name);
        Assert.Equal(1, tasks.Snapshot().WaypointIndex);
        Assert.True(await run.Until(() => run.Completed, 40));
        Assert.Equal((false, "NO_HELD_MISSION"), run.Host.CommandServer.ControlMissionDirect("ResumeMission"));
    }

    [Fact]
    public async Task ReturnHome_GoesAroundAnObstacle_ToTheStart()
    {
        await using var run = await Run.StartAsync(Boat);
        Assert.Equal((false, "HOME_OR_POSITION_UNKNOWN"), run.Host.CommandServer.ControlMissionDirect("ReturnHome"));
        run.Host.Tasks.SetTask(TaskDefinition.GoTo("out", new Vec3(12, 0, 0)));
        Assert.True(await run.Until(() => run.Position.X > 9, 30));
        run.AddObstacle("new", 4, 0, 1);
        Assert.Equal((true, "RETURNING_HOME"), run.Host.CommandServer.ControlMissionDirect("ReturnHome"));
        double least = double.PositiveInfinity;
        Assert.True(await run.Until(() => run.Completed, 70, p => least = Math.Min(least, Math.Sqrt((p.X - 4) * (p.X - 4) + p.Y * p.Y) - 1)));
        Assert.Equal(RuntimeTaskAuthority.ReturnHomeTaskName, run.Host.Tasks.LastReport.TaskName);
        Assert.True(Math.Sqrt(run.Position.X * run.Position.X + run.Position.Y * run.Position.Y) < 1.5, $"Ended at {run.Position}");
        Assert.True(least > run.HullRadiusM);
    }

    /// <summary>The network commands stop a scenario first. Without a scenario that emptied the world, and the vehicle drove through known obstacles.</summary>
    [Fact]
    public async Task StoppingNoScenario_KeepsKnownObstacles()
    {
        await using var run = await Run.StartAsync(Boat);
        run.AddObstacle("o", 10, 0, 1);
        run.Host.ScenarioController.StopScenario("GoToPoint overrides scenario");
        Assert.Contains(run.Host.WorldModel.ActiveObjects(), o => o.Id == "o");
    }

    /// <summary>A sailing boat cannot stand still. It keeps its mission instead of drifting without one.</summary>
    [Fact]
    public async Task VehicleThatCannotStop_RefusesAHold_AndKeepsItsMission()
    {
        await using var run = await Run.StartAsync(Sail, windNorthMps: 5);
        run.Host.Tasks.SetTask(TaskDefinition.GoTo("east", new Vec3(20, 0, 0)));
        await run.Until(() => run.Position.X > 2, 20);
        Assert.Equal((false, "VEHICLE_CANNOT_HOLD_POSITION"), run.Host.CommandServer.ControlMissionDirect("HoldMission"));
        Assert.Equal("east", run.Host.Tasks.CurrentTask!.Name);
    }

    [Fact]
    public async Task EmergencyStop_DropsAHeldMission()
    {
        await using var run = await Run.StartAsync(Boat);
        run.Host.Tasks.SetTask(TaskDefinition.GoTo("east", new Vec3(20, 0, 0)));
        await run.Until(() => run.Position.X > 2, 20);
        Assert.True(run.Host.CommandServer.ControlMissionDirect("HoldMission").Ok);
        run.Host.CommandServer.TriggerEmergencyStopDirect();
        run.Host.CommandServer.ClearEmergencyStopDirect();
        Assert.Equal((false, "NO_HELD_MISSION"), run.Host.CommandServer.ControlMissionDirect("ResumeMission"));
        Assert.Null(run.Host.Tasks.CurrentTask);
    }

    private sealed class Run : IAsyncDisposable
    {
        public required RuntimeAutonomyHost Host { get; init; }
        public required double HullRadiusM { get; init; }
        public Vec3 Position { get; private set; }
        public double Speed { get; private set; }
        public double HeadingDeg { get; private set; }
        public bool Completed => Host.Tasks.LastReport.CompletedTaskCount > 0;

        public static async Task<Run> StartAsync(string profileId, double windNorthMps = 0)
        {
            string profiles = Path.Combine(Repo(), "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            var profile = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profiles, failOnInvalid: true).Single(p => p.Identity.ProfileId == profileId);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VehicleProfile:Enabled"] = "true", ["VehicleProfile:ProfilesRoot"] = profiles, ["VehicleProfile:ProfileId"] = profileId,
                ["VehicleProfile:VehicleId"] = profile.Identity.VehicleId, ["VehicleProfile:SensorSource"] = "Profile",
                ["Simulation:Mode"] = "Sim", ["Simulation:AllowExternalPoseOverride"] = "false", ["Simulation:CurrentEastMps"] = "0",
                ["Simulation:CurrentNorthMps"] = "0", ["Simulation:WindNorthMps"] = windNorthMps.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["SensorSource:Type"] = "None", ["ScenarioRuntime:Enabled"] = "false", ["MotorController:Type"] = "Mock", ["AI:Provider"] = "disabled",
                ["Runtime:TickMs"] = "50", ["Runtime:DecisionStateMode"] = "EstimatedOnly", ["Runtime:EnforceMissionObservability"] = "true",
                ["Runtime:TelemetrySummary:Enabled"] = "true", ["Runtime:TelemetrySummary:Every"] = "1", ["Runtime:TelemetrySummary:RandomSeed"] = "1337",
                ["Runtime:TelemetrySummary:VehicleId"] = profile.Identity.VehicleId, ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
                ["Runtime:TelemetrySummary:LogEvery"] = "10000", ["Logging:LoopEvery"] = "10000", ["Logging:HeartbeatEvery"] = "10000",
                ["ActiveDigitalTwin:Mode"] = "Disabled"
            }).Build();
            var clock = new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50));
            var host = new RuntimeAutonomyHost(config, clock, Repo(), startNetworkServers: false);
            await host.InitializeAsync();
            Assert.True(host.CommandServer.TryArmDirect());
            return new Run { Host = host, HullRadiusM = profile.Physical.CollisionRadiusM };
        }

        public void AddObstacle(string id, double x, double y, double radiusM) => Host.WorldModel.Upsert(new HydronomWorldObject
        {
            Id = id, Kind = "obstacle", Name = id, X = x, Y = y, Radius = radiusM, Width = radiusM * 2, Height = radiusM * 2, IsBlocking = true
        });

        public async Task<bool> Until(Func<bool> done, double seconds, Action<Vec3>? seen = null)
        {
            for (int i = 0; i < seconds * 20; i++)
            {
                var step = await Host.StepOnceAsync();
                Position = step.State.Position;
                HeadingDeg = step.State.Orientation.YawDeg;
                Speed = step.State.LinearVelocity.Length;
                seen?.Invoke(Position);
                if (done()) return true;
            }
            return false;
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();

        private static string Repo()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Hydronom.sln"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Repository root");
        }
    }
}
