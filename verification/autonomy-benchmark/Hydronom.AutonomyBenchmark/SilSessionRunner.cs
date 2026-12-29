using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hydronom.AutonomyBenchmark;

public sealed class TargetBuild
{
    public string CheckoutRoot { get; init; } = "";
    public string RuntimeDll { get; init; } = "";
    public string HydRustHost { get; init; } = "";
    public string ProfilesRoot { get; init; } = "";
    public string CommitSha { get; init; } = "";
}

public static class SilSessionRunner
{
    public static TargetBuild ResolveTarget(string? checkout, string? runtimeDll, string? hydrust, string? profiles)
    {
        string root = Path.GetFullPath(checkout ?? FindDefaultCheckout());
        string dll = Path.GetFullPath(runtimeDll ?? Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll"));
        string host = Path.GetFullPath(hydrust ?? Path.Combine(root, "hydrust", "target", "release", "hydrust-host"));
        string profileRoot = Path.GetFullPath(profiles ?? Path.Combine(root, "src", "Hydronom.Runtime", "Vehicles", "Profiles"));
        if (!File.Exists(dll))
            throw new FileNotFoundException("Runtime DLL not found. Build the target checkout first.", dll);
        if (!File.Exists(host))
            throw new FileNotFoundException("hydrust-host not found. Build hydrust-host in the target checkout first.", host);
        if (!Directory.Exists(profileRoot))
            throw new DirectoryNotFoundException($"Vehicle profiles not found: {profileRoot}");

        return new TargetBuild
        {
            CheckoutRoot = root,
            RuntimeDll = dll,
            HydRustHost = host,
            ProfilesRoot = profileRoot,
            CommitSha = ReadCommit(root)
        };
    }

    public static string FindDefaultCheckout()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    public static string ReadCommit(string checkoutRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git", "rev-parse HEAD")
            {
                WorkingDirectory = checkoutRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null) return "unknown";
            string sha = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            return string.IsNullOrWhiteSpace(sha) ? "unknown" : sha;
        }
        catch
        {
            return "unknown";
        }
    }

    public static Dictionary<string, object?> BuildConfig(
        ScenarioDefinition scenario,
        VehicleCapability vehicle,
        TargetBuild target,
        int seed)
    {
        var waypoints = MetricsCalculator.ResolveWaypoints(scenario, vehicle)
            .Select(w => new Dictionary<string, object?> { ["X"] = w.X, ["Y"] = w.Y, ["Z"] = w.Z })
            .ToList();

        var obstacles = new List<Dictionary<string, object?>>();
        foreach (var o in scenario.Mission.Obstacles)
        {
            var item = new Dictionary<string, object?>
            {
                ["Id"] = o.Id,
                ["X"] = o.X,
                ["Y"] = o.Y,
                ["Z"] = o.Z,
                ["RadiusM"] = o.RadiusM
            };
            if (o.VelocityXMps is not null) item["VelocityXMps"] = o.VelocityXMps;
            if (o.VelocityYMps is not null) item["VelocityYMps"] = o.VelocityYMps;
            obstacles.Add(item);
        }

        bool gpsLoss = scenario.Faults?.GpsStaticLoss == true;
        var telemetry = new Dictionary<string, object?>
        {
            ["Enabled"] = true,
            ["VehicleId"] = vehicle.VehicleId,
            ["Every"] = 1,
            ["RandomSeed"] = seed,
            ["EnableDefaultSimSensors"] = true
        };
        if (gpsLoss)
        {
            telemetry["EnableGps"] = false;
            telemetry["EnableImu"] = true;
            telemetry["EnableDepth"] = vehicle.HasDepth;
            telemetry["EnableLidar"] = vehicle.HasLidar;
        }

        string taskName = scenario.Mission.TaskName;
        if (scenario.Family == 17 && vehicle.HasVertical)
            taskName = "StudioDepth";

        var sil = new Dictionary<string, object?>
        {
            ["LongMission"] = true,
            ["MaxSimSeconds"] = scenario.Mission.MaxSimSeconds,
            ["TaskName"] = taskName,
            ["Arm"] = true,
            ["EmitPerTick"] = true,
            ["ArrivalRadiusM"] = scenario.Mission.ArrivalRadiusM,
            ["VerticalArrivalRadiusM"] = scenario.Mission.VerticalArrivalRadiusM,
            ["StationHoldSeconds"] = scenario.Mission.StationHoldSeconds,
            ["Waypoints"] = waypoints,
            ["Obstacles"] = obstacles
        };
        if (scenario.Mission.AbortAtTick >= 0)
            sil["AbortAtTick"] = scenario.Mission.AbortAtTick;
        if (Math.Abs(scenario.Environment.CurrentOscillationAmpMps) > 0)
            sil["CurrentOscillationAmpMps"] = scenario.Environment.CurrentOscillationAmpMps;
        if (Math.Abs(scenario.Environment.WindOscillationAmpMps) > 0)
            sil["WindOscillationAmpMps"] = scenario.Environment.WindOscillationAmpMps;
        if (scenario.Energy is not null)
        {
            sil["InitialBatteryWh"] = scenario.Energy.InitialBatteryWh;
            sil["MinReserveBatteryWh"] = scenario.Energy.MinReserveBatteryWh;
        }

        var config = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false,
                ["CurrentEastMps"] = scenario.Environment.CurrentEastMps,
                ["CurrentNorthMps"] = scenario.Environment.CurrentNorthMps,
                ["WindNorthMps"] = scenario.Environment.WindNorthMps
            },
            ["SensorSource"] = new Dictionary<string, object?> { ["Type"] = "None" },
            ["VehicleProfile"] = new Dictionary<string, object?>
            {
                ["Enabled"] = true,
                ["ProfilesRoot"] = target.ProfilesRoot,
                ["ProfileId"] = vehicle.ProfileId,
                ["VehicleId"] = vehicle.VehicleId,
                ["SensorSource"] = gpsLoss ? "Config" : "Profile"
            },
            ["Execution"] = new Dictionary<string, object?>
            {
                ["HydRustHost"] = new Dictionary<string, object?>
                {
                    ["Enabled"] = true,
                    ["ExecutablePath"] = target.HydRustHost,
                    ["ExecutorId"] = "hydra-benchmark",
                    ["LocalVirtualArm"] = true,
                    ["StepBudgetUs"] = 4000,
                    ["ReadTimeoutMs"] = 2000,
                    ["SessionId"] = 1,
                    ["SessionEpoch"] = 1
                }
            },
            ["ActiveDigitalTwin"] = new Dictionary<string, object?> { ["Mode"] = "Shadow" },
            ["SilSession"] = sil,
            ["ScenarioRuntime"] = new Dictionary<string, object?> { ["Enabled"] = false },
            ["MotorController"] = new Dictionary<string, object?> { ["Type"] = "Mock" },
            ["AI"] = new Dictionary<string, object?> { ["Provider"] = "disabled" },
            ["Runtime"] = new Dictionary<string, object?>
            {
                ["TickMs"] = 50,
                ["UseSyntheticStateWhenNoExternal"] = true,
                ["Cognition"] = new Dictionary<string, object?> { ["Enabled"] = false },
                ["TelemetrySummary"] = telemetry,
                ["DecisionStateMode"] = "EstimatedOnly",
                ["EnforceMissionObservability"] = scenario.Faults?.EnforceObservability ?? true
            }
        };

        if (scenario.Environment.VisibilityMeters is { } vis)
        {
            config["World"] = new Dictionary<string, object?>
            {
                ["VisibilityMeters"] = vis,
                ["FloorZ"] = -2,
                ["SurfaceZ"] = 0
            };
        }

        return config;
    }

    public static async Task<(int ExitCode, string Stdout, string Stderr, double WallSeconds)> RunAsync(
        TargetBuild target,
        Dictionary<string, object?> config,
        string workDir,
        TimeSpan timeout)
    {
        Directory.CreateDirectory(workDir);
        string configPath = Path.Combine(workDir, "sil-session.json");
        string json = JsonSerializer.Serialize(config, ScenarioCatalog.JsonOptions);
        await File.WriteAllTextAsync(configPath, json);

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(target.RuntimeDll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add(target.RuntimeDll);
        psi.ArgumentList.Add("--sil-session");
        psi.ArgumentList.Add(configPath);
        psi.Environment["DOTNET_ROLL_FORWARD"] = "LatestMajor";

        var sw = Stopwatch.StartNew();
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Runtime process.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            sw.Stop();
            return (-1, await stdoutTask, "TIMEOUT\n" + await stderrTask, sw.Elapsed.TotalSeconds);
        }
        sw.Stop();
        return (proc.ExitCode, await stdoutTask, await stderrTask, sw.Elapsed.TotalSeconds);
    }

    public static string Digest(Dictionary<string, object?> config)
    {
        string json = JsonSerializer.Serialize(config, ScenarioCatalog.JsonOptions);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
