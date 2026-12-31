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

    /// <summary>
    /// A 60 m wall appears when the vehicle is under way. The way around is about 82 m, so 90 s are enough at the planned 1.2 m/s. The boats
    /// used to time out: they went 0.53 m/s along the wall, although their route kept clear of it.
    /// </summary>
    [Theory]
    [InlineData("hydronom_usv_mavera_2026")]
    [InlineData("hydronom_surface_mk1")]
    [InlineData("hydronom_ugv_arazi_ref")]
    public async Task LongWall_IsPassedInTime(string profileId)
    {
        var s = await RunAsync(profileId, [.. Enumerable.Range(0, 21).Select(i => new Obstacle(12, -30 + 3 * i, 2, AppearsAtSec: 6))]);
        string outcome = $"{s.GetProperty("terminalStatus")} {s.GetProperty("terminalReason")}, {s.GetProperty("totalPathLengthM")} m in {s.GetProperty("missionDurationSec")} s";
        Assert.True(s.GetProperty("collisionCount").GetInt32() == 0, outcome);
        Assert.True(s.GetProperty("terminalStatus").GetString() == "MissionCompleted", outcome);
        Assert.True(s.GetProperty("replanCount").GetInt32() <= 2, outcome);
    }

    /// <summary>
    /// Obstacles stand behind and beside the first waypoint, where the way turns by 90 degrees. The boat without reverse thrust drove straight in,
    /// turned there and passed the obstacle at 0.3 m, and at 0.04 m without the estimator noise. There is room for 0.75 m when it comes from another side.
    /// </summary>
    [Theory]
    [InlineData("hydronom_surface_mk1", 0.70)]
    [InlineData("hydronom_usv_mavera_2026", 0.78)]
    [InlineData("hydronom_ugv_arazi_ref", 0.68)]
    public async Task TurnBesideAnObstacle_KeepsItsDistance(string profileId, double hullRadiusM)
    {
        Obstacle[] obstacles = [new(16, 3.2, 1), new(19, 0, 1)];
        var (s, track) = await RunRouteAsync(profileId, [(16, 0), (16, 8)], obstacles);
        double least = track.Min(p => obstacles.Min(o => Math.Sqrt((p.X - o.X) * (p.X - o.X) + (p.Y - o.Y) * (p.Y - o.Y)) - o.RadiusM - hullRadiusM));
        string outcome = $"{s.GetProperty("terminalStatus")} {s.GetProperty("terminalReason")}, least distance {least:F2} m";
        Assert.True(s.GetProperty("terminalStatus").GetString() == "MissionCompleted", outcome);
        Assert.True(least >= 0.6, outcome);
    }

    private static async Task<JsonElement> RunAsync(string profileId, params Obstacle[] obstacles) => (await RunRouteAsync(profileId, [(22, 0)], obstacles)).Summary;

    private static async Task<(JsonElement Summary, (double X, double Y)[] Track)> RunRouteAsync(string profileId, (double X, double Y)[] waypoints, Obstacle[] obstacles)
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
            SilSession = new { LongMission = true, TaskName = "GoToPoint", Waypoints = waypoints.Select(w => new { w.X, w.Y, Z = 0.0 }), MaxSimSeconds = 90, EmitPerTick = waypoints.Length > 1, Arm = true,
                Obstacles = obstacles.Select((o, i) => new { Id = $"m{i}", o.X, o.Y, o.RadiusM, o.VelocityXMps, o.VelocityYMps, o.AppearsAtSec }) },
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
            var lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.StartsWith('{'))
                .Select(l => { using var d = JsonDocument.Parse(l); return d.RootElement.Clone(); }).ToArray();
            return (lines.Last(l => l.TryGetProperty("terminalStatus", out _)),
                [.. lines.Where(l => l.TryGetProperty("posX", out _)).Select(l => (l.GetProperty("posX").GetDouble(), l.GetProperty("posY").GetDouble()))]);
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
