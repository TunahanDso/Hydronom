using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// The eight vehicle profiles with the real Runtime and the real hydrust-host. A vehicle that can do its mission must finish it without a collision.
/// One that lacks a sensor or a thrust for its mission must refuse for exactly that reason, and must not send a single command.
/// Set HYDRONOM_CAMPAIGN_OUTPUT to a folder to run three seeds and to keep campaign.csv and every tick of every run.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class EightVehicleCampaignTests(ITestOutputHelper output)
{
    private sealed record Mission(string Profile, string Name, string Task, (double X, double Y, double Z)[] Points, double Seconds, double Wind = 0, (double X, double Y, double R, double At)[]? Obstacles = null);
    private sealed record Run(Mission Mission, int Seed, JsonElement[] Ticks, JsonElement End);

    private static readonly (double, double, double)[] Route = [(10, 0, 0), (16, 6, 0), (8, 12, 0)], Behind = [(22, 0, 0)];
    private static readonly (double, double, double, double)[] ShortWall = Enumerable.Range(0, 7).Select(i => (12.0, -4.5 + 1.5 * i, 1.0, 0.0)).ToArray();
    // It appears after six seconds, so the vehicle has to plan again.
    private static readonly (double, double, double, double)[] LongWall = Enumerable.Range(0, 21).Select(i => (12.0, -30.0 + 3 * i, 2.0, 6.0)).ToArray();

    private static readonly Mission[] Possible =
    [
        .. new[] { ("hydronom_usv_mavera_2026", 0.0), ("hydronom_surface_mk1", 0), ("hydronom_ugv_arazi_ref", 0), ("hydronom_sailboat_yelkin_2026", 5) }.SelectMany(v => new Mission[]
        {
            new(v.Item1, "route", "GoToPoint", Route, 120, v.Item2),
            new(v.Item1, "wall 11 m", "GoToPoint", Behind, 120, v.Item2, ShortWall),
            new(v.Item1, "wall 60 m", "GoToPoint", Behind, 240, v.Item2, LongWall)
        }),
        new("hydronom_sailboat_yelkin_2026", "route, wind from the other side", "GoToPoint", Route, 120, -5),
        new("hydronom_uuv_main_2026", "depth", "DepthHold", [(0, 0, -5), (0, 0, -2)], 60),
        new("hydronom_uuv_main_2026", "heading", "HeadingHold", [(5, 5, -2)], 60),
        new("hydronom_mini_rov_2026", "depth", "DepthHold", [(0, 0, -3)], 60),
        new("hydronom_uav_quad_ref", "height", "DepthHold", [(0, 0, 5), (0, 0, 2)], 60),
        new("hydronom_vtol_demirag_2026", "height", "DepthHold", [(0, 0, 5), (0, 0, 2)], 60),
        new("hydronom_vtol_demirag_2026", "route", "GoToPoint", [(0, 0, 3), (8, 0, 3)], 60)
    ];

    // Their profiles make these missions impossible. They stay here as negative tests, each with what is missing.
    private static readonly (Mission Mission, string Class, string Missing)[] Impossible =
    [
        (new("hydronom_uuv_main_2026", "point", "GoToPoint", [(8, 0, -3)], 15), "OBSERVABILITY_BLOCKED", "NO_HORIZONTAL_POSITION_SENSOR"),
        (new("hydronom_mini_rov_2026", "point", "GoToPoint", [(5, 0, -2)], 15), "OBSERVABILITY_BLOCKED", "NO_HORIZONTAL_POSITION_SENSOR"),
        // It has a GPS. What it lacks is a tilt loop or a surge thrust, and a yaw moment.
        (new("hydronom_uav_quad_ref", "point", "GoToPoint", [(8, 0, 5)], 15), "UNSUPPORTED_CAPABILITY", "NO_DIRECT_SURGE_THRUST_OR_TILT_OUTER_LOOP")
    ];

    [Fact]
    public async Task EveryVehicle_FinishesWhatItCan_AndRefusesWhatItCannot()
    {
        string root = FindRepoRoot(), host = HydRustHostBinaryResolver.ResolveOrBuild(root);
        string dll = Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        string profiles = Path.Combine(root, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var vehicles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profiles, failOnInvalid: true).ToDictionary(p => p.Identity.ProfileId);
        string? folder = Environment.GetEnvironmentVariable("HYDRONOM_CAMPAIGN_OUTPUT");
        if (folder is not null) Directory.CreateDirectory(folder);

        using var slots = new SemaphoreSlim(Math.Max(1, Environment.ProcessorCount / 2));
        var runs = await Task.WhenAll(Possible.Concat(Impossible.Select(i => i.Mission)).SelectMany(m => (folder is null ? [1337] : new[] { 1337, 7, 42 }).Select(async seed =>
        {
            await slots.WaitAsync();
            try { return await Sail(m, seed, dll, profiles, host, vehicles[m.Profile].Identity.VehicleId, folder); }
            finally { slots.Release(); }
        })));

        var rows = runs.Select(r => Describe(r, vehicles[r.Mission.Profile].Physical.CollisionRadiusM)).ToArray();
        const string header = "profile,mission,seed,class,status,reason,waypoints,seconds,energyWh,pathM,arrivalErrorM,clearanceM,collisions,replans,estimateErrorMaxM,hydRustCommands,required,missing";
        if (folder is not null) await File.WriteAllLinesAsync(Path.Combine(folder, "campaign.csv"), rows.Select(r => r.Csv).Prepend(header));
        output.WriteLine(header + "\n" + string.Join('\n', rows.Select(r => r.Csv)));

        Assert.Equal(8, runs.Select(r => r.Mission.Profile).Distinct().Count());
        Assert.All(runs.Zip(rows), pair =>
        {
            var (run, row) = pair;
            Assert.Equal((0, 0, 0), (Int(run.End, "decisionTruthReadCount"), Int(run.End, "physicalOutputCount"), Int(run.End, "csharpAllocatorCallCount")));
            if (Impossible.FirstOrDefault(i => i.Mission == run.Mission) is { Mission: not null } impossible)
            {
                Assert.Equal(impossible.Class, row.Class);
                Assert.Contains(impossible.Missing, row.Csv);
                Assert.Equal(0, Int(run.End, "hydRustCommandCount"));
                return;
            }
            Assert.True(row.Class == "COMPLETED", row.Csv);
            Assert.Equal((run.Mission.Points.Length, 0), (Int(run.End, "waypointsCompleted"), Int(run.End, "collisionCount")));
            Assert.True(Int(run.End, "hydRustCommandCount") > 0);
            if (run.Mission.Obstacles is not null) Assert.True(row.Clearance > 0.9, row.Csv);
        });
    }

    private static async Task<Run> Sail(Mission m, int seed, string dll, string profiles, string host, string vehicle, string? folder)
    {
        static string S(double v) => v.ToString(CultureInfo.InvariantCulture);
        var config = new
        {
            Simulation = new { Mode = "Sim", AllowExternalPoseOverride = false, CurrentEastMps = "0", CurrentNorthMps = "0", WindNorthMps = S(m.Wind) },
            SensorSource = new { Type = "None" },
            VehicleProfile = new { Enabled = true, ProfilesRoot = profiles, ProfileId = m.Profile, VehicleId = vehicle, SensorSource = "Profile" },
            Execution = new { HydRustHost = new { Enabled = true, ExecutablePath = host, ExecutorId = "hydrust-campaign", LocalVirtualArm = true, StepBudgetUs = 4000, ReadTimeoutMs = 5000, SessionId = 8100 + seed % 1000, SessionEpoch = 1 } },
            ActiveDigitalTwin = new { Mode = "Shadow" },
            ScenarioRuntime = new { Enabled = false },
            MotorController = new { Type = "Mock" },
            AI = new { Provider = "disabled" },
            SilSession = new
            {
                LongMission = true, TaskName = m.Task, MaxSimSeconds = S(m.Seconds), EmitPerTick = true, Arm = true,
                Waypoints = m.Points.Select(p => new { X = S(p.X), Y = S(p.Y), Z = S(p.Z) }),
                Obstacles = (m.Obstacles ?? []).Select((o, i) => new { Id = $"o{i}", X = S(o.X), Y = S(o.Y), RadiusM = S(o.R), VelocityXMps = "0", VelocityYMps = "0", AppearsAtSec = S(o.At) })
            },
            Runtime = new
            {
                TickMs = 50, DecisionStateMode = "EstimatedOnly", EnforceMissionObservability = true, UseSyntheticStateWhenNoExternal = true, Cognition = new { Enabled = false },
                TelemetrySummary = new { Enabled = true, VehicleId = vehicle, Every = 1, RandomSeed = seed, EnableDefaultSimSensors = true, EnableCamera = false }
            }
        };
        string file = Path.Combine(Path.GetTempPath(), $"hydronom-campaign-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(config));
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet", [dll, "--sil-session", file]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            string[] lines;
            try
            {
                lines = (await process.StandardOutput.ReadToEndAsync(limit.Token)).Split('\n').Where(l => l.StartsWith('{')).ToArray();
                await process.WaitForExitAsync(limit.Token);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            if (folder is not null) await File.WriteAllLinesAsync(Path.Combine(folder, $"{m.Profile}-{m.Name.Replace(", ", "-").Replace(' ', '-')}-{seed}.jsonl"), lines);
            var records = lines.Select(l => JsonDocument.Parse(l).RootElement).ToArray();
            Assert.True(records.Length > 1 && records[^1].TryGetProperty("terminalStatus", out _), $"{m.Profile} {m.Name} {seed}: exit {process.ExitCode} {await errors}");
            return new(m, seed, records.Where(r => r.TryGetProperty("tick", out _)).ToArray(), records[^1]);
        }
        finally { File.Delete(file); }
    }

    private static (string Class, double Clearance, string Csv) Describe(Run run, double radius)
    {
        var (m, end) = (run.Mission, run.End);
        string status = end.GetProperty("terminalStatus").GetString()!, reason = end.GetProperty("terminalReason").GetString()!;
        var axes = run.Ticks.Select(t => t.GetProperty("detail")).Where(d => d.TryGetProperty("Gate", out var g) && g.ValueKind == JsonValueKind.Object).Select(d => d.GetProperty("Gate").GetProperty("Axes")).Last().EnumerateArray()
            .Where(a => a.GetProperty("Required").GetBoolean()).ToArray();
        string required = string.Join('+', axes.Select(a => a.GetProperty("Axis").GetString()));
        string missing = string.Join('+', axes.Where(a => !a.GetProperty("Valid").GetBoolean()).Select(a => a.GetProperty("Reason").GetString()));
        string kind = reason switch
        {
            "MISSION_COMPLETED" => "COMPLETED",
            // The gate refuses both. Without a sensor the vehicle is blind; without a thrust no sensor would help.
            "SUSTAINED_OBSERVABILITY_BLOCKED" when missing.Contains("NOT_CONTROLLABLE") => "UNSUPPORTED_CAPABILITY",
            "SUSTAINED_OBSERVABILITY_BLOCKED" => "OBSERVABILITY_BLOCKED",
            "MISSION_TIMEOUT" => "TIMEOUT",
            "HYDRUST_FAULT_LATCHED" => "HYDRUST_EXECUTION_FAILURE",
            "COLLISION_DETECTED" => "CONTROL_FAILURE",
            _ => "UNCLASSIFIED"
        };
        double clearance = (m.Obstacles ?? []).SelectMany(o => run.Ticks.Where(t => Num(t, "simTimeSec") >= o.At)
            .Select(t => Math.Sqrt(Math.Pow(Num(t, "posX") - o.X, 2) + Math.Pow(Num(t, "posY") - o.Y, 2)) - o.R - radius)).DefaultIfEmpty(double.NaN).Min();
        // Horizontal position only counts for a vehicle that measures it.
        bool horizontal = m.Task == "GoToPoint" && kind is not ("OBSERVABILITY_BLOCKED" or "UNSUPPORTED_CAPABILITY");
        double estimate = run.Ticks.Where(t => t.GetProperty("estimateAvailable").GetBoolean()).Select(t => Math.Sqrt(
            (horizontal ? Math.Pow(Num(t, "posX") - Num(t, "estX"), 2) + Math.Pow(Num(t, "posY") - Num(t, "estY"), 2) : 0) + Math.Pow(Num(t, "posZ") - Num(t, "estZ"), 2))).DefaultIfEmpty(double.NaN).Max();
        static string F(double v) => double.IsFinite(v) ? v.ToString("F2", CultureInfo.InvariantCulture) : "";
        return (kind, clearance, string.Join(',', m.Profile, m.Name.Replace(',', ';'), run.Seed, kind, status, reason, $"{Int(end, "waypointsCompleted")}/{Int(end, "waypointsTotal")}", F(Num(end, "missionDurationSec")),
            Num(end, "energyConsumedWh").ToString("F4", CultureInfo.InvariantCulture), F(Num(end, "totalPathLengthM")), F(Num(end, "refereeArrivalErrorM")), F(clearance), Int(end, "collisionCount"), Int(end, "replanCount"),
            F(estimate), Int(end, "hydRustCommandCount"), required, missing));
    }

    private static double Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
    private static int Int(JsonElement e, string name) => e.GetProperty(name).GetInt32();

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }
}
