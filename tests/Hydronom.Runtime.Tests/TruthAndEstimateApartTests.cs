using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// Closed-loop SIL runs in which the satellite receiver is wrong by 6 m and does not know it. Truth and estimate are therefore never at the same place, and
/// each part of the decision chain shows by its result which of the two it used. A counter of truth reads alone could not show that.
/// </summary>
public sealed class TruthAndEstimateApartTests
{
    private const double OffsetNorthM = 6;

    private static async Task<RuntimeAutonomyHost> StartAsync()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Hydronom.sln"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("repository");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VehicleProfile:Enabled"] = "true", ["VehicleProfile:ProfilesRoot"] = Path.Combine(root, "src", "Hydronom.Runtime", "Vehicles", "Profiles"),
            ["VehicleProfile:ProfileId"] = "hydronom_surface_mk1", ["VehicleProfile:VehicleId"] = "hydronom-surface-mk1", ["VehicleProfile:SensorSource"] = "Profile",
            ["Simulation:Mode"] = "Sim", ["Simulation:AllowExternalPoseOverride"] = "false", ["SensorSource:Type"] = "None", ["ScenarioRuntime:Enabled"] = "false",
            ["MotorController:Type"] = "Mock", ["AI:Provider"] = "disabled", ["Runtime:TickMs"] = "50", ["Runtime:DecisionStateMode"] = "EstimatedOnly",
            ["Runtime:EnforceMissionObservability"] = "true", ["Runtime:TelemetrySummary:Enabled"] = "true", ["Runtime:TelemetrySummary:Every"] = "1",
            ["Runtime:TelemetrySummary:RandomSeed"] = "7", ["Runtime:TelemetrySummary:VehicleId"] = "hydronom-surface-mk1", ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true"
        }).Build();
        var host = new RuntimeAutonomyHost(config, new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50)), AppContext.BaseDirectory, startNetworkServers: false);
        await host.InitializeAsync();
        host.SimulatedSurroundings.GnssOffsetM = new(0, OffsetNorthM, 0);
        Assert.True(host.CommandServer.TryArmDirect());
        return host;
    }

    private static double Flat(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private static Vec3 Estimate(RuntimeAutonomyHost host) => host.TelemetryPipeline!.StateStore.Current.Pose is var p ? new(p.X, p.Y, p.Z) : default;
    private static TaskDefinition To(Vec3 target)
    {
        var task = TaskDefinition.Route("apart", [target], false);
        task.Completion = task.Completion with { AcceptanceRadiusM = 1.0 };
        return task;
    }

    [Fact]
    public async Task Task_ends_where_the_estimate_is_and_the_truth_never_gets_there()
    {
        await using var host = await StartAsync();
        var target = new Vec3(14, 6, 0);
        host.Tasks.SetTask(To(target));
        double truthNearest = double.PositiveInfinity;
        for (int i = 0; i < 1600 && host.Tasks.LastReport.CompletedTaskCount == 0; i++) truthNearest = Math.Min(truthNearest, Flat((await host.StepOnceAsync()).State.Position, target));
        Assert.Equal(1, host.Tasks.LastReport.CompletedTaskCount);
        Assert.InRange(Flat(Estimate(host), target), 0, 1.5);
        Assert.True(truthNearest > 3.5, $"the truth came within {truthNearest:F1} m"); // Read from the truth, the task would still be open.
        Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount);
    }

    [Fact]
    public async Task Truth_on_the_target_completes_nothing()
    {
        await using var host = await StartAsync();
        var target = new Vec3(0, 0, 0); // The hull really is there from the start; the vehicle believes that it is 6 m north of it.
        host.Tasks.SetTask(To(target));
        int inside = 0;
        for (int i = 0; i < 60; i++)
        {
            var step = await host.StepOnceAsync();
            if (Flat(step.State.Position, target) > 1.0) break;
            inside++;
            Assert.Equal(0, host.Tasks.LastReport.CompletedTaskCount);
        }
        Assert.True(inside > 20, $"only {inside} steps with the truth on the target");
    }

    [Theory]
    [InlineData(true)]  // An obstacle in front of the place where the vehicle believes to be.
    [InlineData(false)] // The same obstacle in front of the place where it really is.
    public async Task Geometry_and_plan_start_at_the_estimate(bool nearEstimate)
    {
        await using var host = await StartAsync();
        for (int i = 0; i < 40; i++) await host.StepOnceAsync();
        double y = nearEstimate ? OffsetNorthM : 0;
        host.WorldModel.Upsert(new HydronomWorldObject { Id = "post", Kind = "buoy", Name = "post", Layer = "mission", X = 1.7, Y = y, Radius = 0.8, Width = 1.6, Height = 1.6, IsActive = true, IsBlocking = true });
        host.Tasks.SetTask(To(new(20, OffsetNorthM, 0)));
        var reasons = new List<string>();
        for (int i = 0; i < 20; i++)
        {
            await host.StepOnceAsync();
            reasons.Add(host.LastConsumedIntent?.Reason ?? "");
        }
        Assert.Equal(nearEstimate, reasons.Any(r => r.Contains("GEOMETRY_", StringComparison.Ordinal) && r.Contains("ESCAPE", StringComparison.Ordinal)));
        var path = host.PlanningSnapshot.GlobalPath.Points;
        Assert.True(path.Count > 0);
        Assert.InRange(path[0].Position.Y, OffsetNorthM - 2, OffsetNorthM + 2);
    }
}
