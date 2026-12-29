using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>Obstacles that move or appear late, in the production <c>--sil-session</c> with a separate hydrust-host process.</summary>
[Collection("RuntimeAutonomyHost")]
public sealed class MovingObstacleSessionTests
{
    private sealed record Obstacle(double X, double Y, double RadiusM, double VelocityXMps = 0, double VelocityYMps = 0, double AppearsAtSec = 0);

    [Theory]
    [InlineData("hydronom_usv_mavera_2026", "cross")]
    [InlineData("hydronom_surface_mk1", "cross")]     // no reverse thrust: it was hit when it tried to pass in front
    [InlineData("hydronom_ugv_arazi_ref", "cross")]
    [InlineData("hydronom_usv_mavera_2026", "overtake")]
    [InlineData("hydronom_surface_mk1", "overtake")]  // the route changed its side 14 times
    [InlineData("hydronom_surface_mk1", "head-on")]
    [InlineData("hydronom_ugv_arazi_ref", "pop-up")]  // 1.9 m ahead at 1.5 m/s: it braked with 24 N of the 380 N that its wheels have
    [InlineData("hydronom_surface_mk1", "pop-up")]
    public async Task Obstacle_IsAvoided_AndTheMissionIsCompleted(string profileId, string situation)
    {
        var obstacle = situation switch
        {
            "cross" => new Obstacle(12, -10, 1, VelocityYMps: 0.6),
            "overtake" => new Obstacle(6, 0, 1, VelocityXMps: 0.25),
            "head-on" => new Obstacle(24, 0.2, 1, VelocityXMps: -0.4),
            _ => new Obstacle(12, 0.2, 1.2, AppearsAtSec: 8)
        };
        var s = await RunAsync(profileId, obstacle);
        string outcome = $"{s.GetProperty("terminalStatus")} {s.GetProperty("terminalReason")}, route changes {s.GetProperty("replanCount")}";
        Assert.True(s.GetProperty("collisionCount").GetInt32() == 0, outcome);
        Assert.True(s.GetProperty("terminalStatus").GetString() == "MissionCompleted", outcome);
        // One way around, one change when the vehicle passes behind instead, and a last one when the way is free again.
        Assert.True(s.GetProperty("replanCount").GetInt32() is >= 1 and <= 4, outcome);
    }

    private static async Task<JsonElement> RunAsync(string profileId, Obstacle obstacle)
    {
        string repo = Repo(), runtime = Path.Combine(repo, "src", "Hydronom.Runtime", "bin", "Release", "net8.0"), profiles = Path.Combine(runtime, "Vehicles", "Profiles");
        using var identity = JsonDocument.Parse(File.ReadAllText(Path.Combine(profiles, profileId, "identity.json")));
        string vehicleId = identity.RootElement.GetProperty("vehicleId").GetString()!;
        string file = Path.Combine(Path.GetTempPath(), $"hydronom-moving-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new
        {
            Simulation = new { Mode = "Sim", AllowExternalPoseOverride = false, CurrentEastMps = 0, CurrentNorthMps = 0, WindNorthMps = 0 },
            SensorSource = new { Type = "None" },
            VehicleProfile = new { Enabled = true, ProfilesRoot = profiles, ProfileId = profileId, VehicleId = vehicleId, SensorSource = "Profile" },
            Execution = new { HydRustHost = new { Enabled = true, ExecutablePath = HydRustHostBinaryResolver.ResolveOrBuild(repo), ExecutorId = "hydrust-mov-01", LocalVirtualArm = true, StepBudgetUs = 4000, ReadTimeoutMs = 1500, SessionId = 8437, SessionEpoch = 1 } },
            ActiveDigitalTwin = new { Mode = "Disabled" },
            ScenarioRuntime = new { Enabled = false },
            MotorController = new { Type = "Mock" },
            AI = new { Provider = "disabled" },
            SilSession = new { LongMission = true, TaskName = "GoToPoint", Waypoints = new[] { new { X = 22.0, Y = 0.0, Z = 0.0 } }, MaxSimSeconds = 90, EmitPerTick = false, Arm = true,
                Obstacles = new[] { new { Id = "m", obstacle.X, obstacle.Y, obstacle.RadiusM, obstacle.VelocityXMps, obstacle.VelocityYMps, obstacle.AppearsAtSec } } },
            Runtime = new { TickMs = 50, DecisionStateMode = "EstimatedOnly", EnforceMissionObservability = true, UseSyntheticStateWhenNoExternal = true, Cognition = new { Enabled = false },
                TelemetrySummary = new { Enabled = true, VehicleId = vehicleId, Every = 1, RandomSeed = 1337, EnableDefaultSimSensors = true, EnableCamera = false } }
        }), Encoding.UTF8);
        try
        {
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = runtime, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (string a in new[] { Path.Combine(runtime, "Hydronom.Runtime.dll"), "--sil-session", file }) start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            if (!await Task.Run(() => process.WaitForExit(120_000)))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("The session did not end");
            }
            Assert.True(process.ExitCode == 0, await error);
            string last = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Last(l => l.StartsWith('{') && l.Contains("terminalStatus", StringComparison.Ordinal));
            return JsonDocument.Parse(last).RootElement.Clone();
        }
        finally { File.Delete(file); }
    }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Hydronom.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("Repository root");
    }
}
