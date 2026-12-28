using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;

partial class Program
{
    private static async Task<int> RunSilRouteAsync()
    {
        var pipe = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            var line = await Console.In.ReadLineAsync();
            if (line == null || line.Length > 65536) throw new InvalidDataException("Missing or oversized route");
            var route = JsonSerializer.Deserialize<SilRouteV1>(line);
            if (route?.IsValid() != true) throw new InvalidDataException("Invalid planar SIL route");
            string root = AppContext.BaseDirectory;
            string profiles = Path.Combine(root, "Vehicles", "Profiles");
            var profile = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profiles, failOnInvalid: true)
                .Single(p => p.Identity.ProfileId == route.ProfileId);
            var settings = new Dictionary<string, string?>
            {
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfilesRoot"] = profiles,
                ["VehicleProfile:ProfileId"] = route.ProfileId,
                ["VehicleProfile:VehicleId"] = profile.Identity.VehicleId,
                ["VehicleProfile:SensorSource"] = "Profile",
                ["Simulation:Mode"] = "Sim",
                ["Simulation:AllowExternalPoseOverride"] = "false",
                ["SensorSource:Type"] = "None",
                ["ScenarioRuntime:Enabled"] = "false",
                ["MotorController:Type"] = "Mock",
                ["Runtime:TickMs"] = "50",
                ["Runtime:DecisionStateMode"] = "EstimatedOnly",
                ["Runtime:EnforceMissionObservability"] = "true",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:TelemetrySummary:RandomSeed"] = (route.Seed ?? 1337).ToString(CultureInfo.InvariantCulture),
                ["Runtime:TelemetrySummary:VehicleId"] = profile.Identity.VehicleId,
                ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
                ["ActiveDigitalTwin:Mode"] = route.TwinMode ?? "Shadow"
            };
            if (route.Environment is { } env)
            {
                settings["Simulation:CurrentEastMps"] = env.CurrentEastMps.ToString("R", CultureInfo.InvariantCulture);
                settings["Simulation:CurrentNorthMps"] = env.CurrentNorthMps.ToString("R", CultureInfo.InvariantCulture);
                settings["Simulation:WindNorthMps"] = env.WindNorthMps.ToString("R", CultureInfo.InvariantCulture);
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var clock = new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50));
            await using var host = new RuntimeAutonomyHost(config, clock, root, startNetworkServers: false);
            await host.InitializeAsync();
            if (host.ActiveVehicleContext.ProfileId != route.ProfileId || !host.CommandServer.TryArmDirect())
                throw new InvalidOperationException("SIL initialization rejected");
            foreach (var o in route.Obstacles ?? [])
                host.WorldModel.Upsert(new HydronomWorldObject
                {
                    Id = o.Id, Kind = "obstacle", Name = o.Id, Layer = "mission", X = o.X, Y = o.Y, Z = 0,
                    Radius = o.RadiusM, Width = o.RadiusM * 2, Height = o.RadiusM * 2, IsActive = true, IsBlocking = true
                });
            host.Tasks.SetTask(TaskDefinition.Route("StudioRoute", route.Points.Select(p => new Vec3(p.X,p.Y,p.Z))));
            long sequence = 0;
            while (await Console.In.ReadLineAsync() is { } command && command != "stop")
            {
                if (command != "step") throw new InvalidDataException("Only step and stop are supported");
                long started = Stopwatch.GetTimestamp();
                var result = await host.StepOnceAsync();
                double computeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (result.ExternalApplied || result.ExternalHydRustResult != null)
                    throw new InvalidOperationException("External input/output in isolated SIL");
                var pos = result.State.Position;
                var o = result.State.Orientation;
                await pipe.WriteLineAsync(JsonSerializer.Serialize(new SilObservationV1(1, result.ActiveProfileId,
                    result.VehicleId, ++sequence, clock.Elapsed.TotalSeconds, new(pos.X,pos.Y,pos.Z),
                    o.RollDeg, o.PitchDeg, o.YawDeg, result.ControlMode, DescribeStep(host, result, computeMs))));
                await pipe.FlushAsync();
            }
            return 0;
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync(e.Message);
            return 1;
        }
    }

    private static SilDetailV1 DescribeStep(RuntimeAutonomyHost host, RuntimeAutonomyStepResult result, double computeMs)
    {
        static Vector3SiV1 V(Vec3 v) => new(v.X, v.Y, v.Z);
        SilEstimateV1? estimate = null;
        if (host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } store)
        {
            var c = store.Current;
            estimate = new(new(c.Pose.X, c.Pose.Y, c.Pose.Z), c.Attitude.RollDeg, c.Attitude.PitchDeg, c.Attitude.YawDeg,
                new(c.Twist.Vx, c.Twist.Vy, c.Twist.Vz));
        }
        var task = host.Tasks.LastReport;
        SilTwinStateV1? twin = result.LastTwinSnapshot is { } t
            ? new(t.Mode.ToString(), t.SimulationTimeSeconds, new(t.PosX, t.PosY, t.PosZ), t.YawDeg,
                t.PositionUncertaintyStdM, t.VelocityUncertaintyStdMps, t.IsFresh, t.ModelHashSha256)
            : null;
        var intent = host.LastConsumedIntent;
        return new SilDetailV1(V(result.State.LinearVelocity), V(result.State.AngularVelocity), V(result.ForceBody), V(result.TorqueBody),
            estimate,
            new(task.Phase.ToString(), task.Reason, task.CurrentWaypointIndex, task.WaypointCount,
                double.IsFinite(task.DistanceToWaypointM) ? task.DistanceToWaypointM : 0, task.CompletedTaskCount > 0),
            host.ActuatorManager.Thrusters.Select(x => new SilThrusterV1(x.Id, x.Current, x.ComputeThrustN(x.Current), x.IsHealthy)).ToArray(),
            twin, intent?.Kind.ToString() ?? "None", intent?.Reason ?? "NONE", result.AllocationReport.SaturationRatio, computeMs);
    }
}
