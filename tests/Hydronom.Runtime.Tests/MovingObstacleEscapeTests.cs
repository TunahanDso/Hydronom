using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>A boat that runs into the safety circle of the vehicle does not wait there. The guard that backs away slowly from a buoy is not enough for it.</summary>
public sealed class MovingObstacleEscapeTests
{
    [Theory]
    [InlineData(0.0, false)] // A buoy: the guard for fixed objects stays as it was.
    [InlineData(0.8, true)]
    public async Task Vehicle_leaves_the_way_of_a_boat_at_cruise_speed_and_not_that_of_a_buoy(double boatSpeed, bool escapes)
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Hydronom.sln"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("repository");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VehicleProfile:Enabled"] = "true", ["VehicleProfile:ProfilesRoot"] = Path.Combine(root, "src", "Hydronom.Runtime", "Vehicles", "Profiles"),
            ["VehicleProfile:ProfileId"] = "hydronom_surface_mk1", ["VehicleProfile:VehicleId"] = "hydronom-surface-mk1",
            ["Simulation:Mode"] = "Sim", ["Simulation:AllowExternalPoseOverride"] = "false", ["SensorSource:Type"] = "None", ["ScenarioRuntime:Enabled"] = "false",
            ["MotorController:Type"] = "Mock", ["AI:Provider"] = "disabled", ["Runtime:TickMs"] = "50", ["Runtime:DecisionStateMode"] = "EstimatedOnly"
        }).Build();
        var clock = new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50));
        await using var host = new RuntimeAutonomyHost(config, clock, AppContext.BaseDirectory, startNetworkServers: false);
        await host.InitializeAsync();
        Assert.True(host.CommandServer.TryArmDirect());
        host.Tasks.SetTask(TaskDefinition.Route("way", [new(0, 40, 0)], false));
        bool escaped = false;
        double nearest = double.PositiveInfinity;
        const double radius = 2.0, startX = 10.0;
        for (int i = 0; i < 400; i++)
        {
            double x = boatSpeed > 0 ? startX - boatSpeed * 0.05 * i : 2.8;
            host.WorldModel.Upsert(new HydronomWorldObject
            {
                Id = "other", Kind = "boat", Name = "other", Layer = "mission", X = x, Y = 0, Radius = radius, Width = 2 * radius, Height = 2 * radius, VelocityX = -boatSpeed, IsActive = true, IsBlocking = true
            });
            var step = await host.StepOnceAsync();
            escaped |= host.LastConsumedIntent?.Reason?.Contains("GEOMETRY_MOVING_OBSTACLE_ESCAPE", StringComparison.Ordinal) == true;
            var p = step.State.Position;
            nearest = Math.Min(nearest, Math.Sqrt((p.X - x) * (p.X - x) + p.Y * p.Y) - radius);
        }
        Assert.Equal(escapes, escaped);
        Assert.True(nearest > 0.3, $"came within {nearest:F2} m of the hull centre");
    }
}
