using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>Three real Runtime processes, each with its own hydrust-host. Nothing here is a stand-in.</summary>
public class LiveFleetTests
{
    private static string? Executor() => new[] { "release/hydrust-host.exe", "release/hydrust-host", "debug/hydrust-host.exe", "debug/hydrust-host" }
        .Select(p => Path.Combine(ChannelAndWorldTests.Repo, "hydrust/target", p)).FirstOrDefault(File.Exists);

    private static async Task<(JsonElement Summary, string[] Events, string Folder)> RunAsync(string name, double seconds, params string[] more)
    {
        // The repository's build makes the executor. A run without it would prove nothing, so its absence is a failure.
        string executor = Executor() ?? throw new FileNotFoundException("hydrust-host is not built: cargo build --manifest-path hydrust/Cargo.toml -p hydrust-host --release --locked");
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, folder = Path.Combine(Path.GetTempPath(), "hydronom-fleet-tests", $"{name}-{Guid.NewGuid():N}");
        string Program(string project) => Path.Combine(ChannelAndWorldTests.Repo, "src", project, "bin", configuration, "net8.0", project + ".dll");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string a in new[] { Program("Hydronom.FleetSim"), "run", "--runtime", Program("Hydronom.Runtime"), "--hydrust", executor, "--out", folder, "--stop-at", $"{seconds}", "--run-id", name, "--record-hz", "1" }.Concat(more)) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var (output, errors) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await p.WaitForExitAsync(limit.Token);
        Assert.True(File.Exists(Path.Combine(folder, "summary.json")), await output + await errors);
        return (JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "summary.json"))).RootElement, File.ReadAllLines(Path.Combine(folder, "events.jsonl")), folder);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    [InlineData("C")]
    public async Task Lifeline_emits_mode_specific_runtime_evidence(string mode)
    {
        var map = Path.Combine(ChannelAndWorldTests.Repo, "src", "Hydronom.FleetSim", "Scenarios", "operation_lifeline_v1.json");
        var args = new List<string> { "--scenario", map, "--seed", "1" };
        if (mode == "A") args.Add("--independent");
        if (mode == "C") args.Add("--advanced");
        var (s, events, _) = await RunAsync("lifeline-" + mode, 35, args.ToArray());
        Assert.Equal(3, s.GetProperty("Vehicles").GetArrayLength());
        foreach (var v in s.GetProperty("Vehicles").EnumerateArray())
        {
            Assert.Equal(0L, v.GetProperty("PhysicalOutputCount").GetInt64());
            Assert.Equal(0L, v.GetProperty("DecisionTruthReadCount").GetInt64());
            Assert.True(v.GetProperty("HydRustSucceeded").GetInt64() > 0);
        }
        var counts = s.GetProperty("RuntimeMessages");
        Assert.True(counts.GetProperty("VehicleTrack").GetInt32() > 0);
        var tasks = s.GetProperty("Tasks").EnumerateArray().Select(t => t.GetProperty("Id").GetString()).ToArray();
        if (mode == "A")
        {
            Assert.Contains("inspect:A", tasks);
            Assert.DoesNotContain(counts.EnumerateObject(), p => p.Name is "SharedObservation" or "AidRequest" or "NavigationFix" or "HazardNotice");
        }
        else Assert.DoesNotContain("inspect:A", tasks);
        Assert.Equal(mode == "C", s.GetProperty("WindowedExecutionSteps").GetInt64() > 0);
        Assert.NotEmpty(events);
    }

    private static bool Gone(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.WaitForExit(5000); }
        catch (ArgumentException) { return true; }
    }

    [Fact]
    public async Task Three_runtimes_and_three_executors_share_one_world_without_mixing()
    {
        var (s, events, folder) = await RunAsync("live", 150, "--skip-events", "*");
        var vehicles = s.GetProperty("Vehicles").EnumerateArray().ToArray();
        Assert.Equal(3, vehicles.Length);
        Assert.Equal(6, vehicles.SelectMany(v => new[] { v.GetProperty("RuntimePid").GetInt32(), v.GetProperty("HydRustPid").GetInt32() }).Distinct().Count());
        foreach (var v in vehicles)
        {
            string id = v.GetProperty("VehicleId").GetString()!;
            Assert.Equal((0, 0, 0), (v.GetProperty("DecisionTruthReadCount").GetInt64(), v.GetProperty("PhysicalOutputCount").GetInt64(), v.GetProperty("CSharpAllocationCount").GetInt64()));
            Assert.True(v.GetProperty("HydRustSucceeded").GetInt64() > 100, id);
            Assert.Equal(v.GetProperty("HydRustCommands").GetInt64(), v.GetProperty("HydRustSucceeded").GetInt64() + v.GetProperty("HydRustFailed").GetInt64());
            Assert.True(v.GetProperty("DistanceM").GetDouble() > 5, id);
            Assert.True(v.GetProperty("Energy").GetProperty("PropulsionWh").GetDouble() > 0, id);
            Assert.True(Gone(v.GetProperty("RuntimePid").GetInt32()) && Gone(v.GetProperty("HydRustPid").GetInt32()), $"a process of {id} is still there");
            Assert.DoesNotContain(Path.GetPathRoot(Path.GetFullPath(folder))!.Replace("\\", "\\\\"), await File.ReadAllTextAsync(Path.Combine(folder, $"node-{id}.json")), StringComparison.OrdinalIgnoreCase); // No place of this computer.
        }
        Assert.Equal(0, s.GetProperty("Fleet").GetProperty("Collisions").GetInt32());
        Assert.Equal(0, s.GetProperty("Fleet").GetProperty("DuplicateOwnershipCount").GetInt32());
        Assert.Contains(events, e => e.Contains("\"candidate\"", StringComparison.Ordinal)); // The aircraft found something and told it.
        Assert.Equal("Stopped", s.GetProperty("TerminalStatus").GetString()); // A test that ends early is no mission.
        // Each record names one vehicle, and the estimate is not the truth.
        var frame = JsonDocument.Parse(File.ReadLines(Path.Combine(folder, "frames.jsonl")).Skip(60).First()).RootElement;
        foreach (var v in frame.GetProperty("Vehicles").EnumerateArray()) Assert.InRange(v.GetProperty("EstimateErrorM").GetDouble(), 1e-4, 5);
        Directory.Delete(folder, true);
    }

    /// <summary>The aircraft used to lose all thrust with its satellites and fell from 40 m. Height and attitude do not come from a satellite.</summary>
    [Fact]
    public async Task Aircraft_that_loses_its_position_keeps_its_height_and_goes_on_afterwards()
    {
        string events = Path.Combine(Path.GetTempPath(), $"hydronom-gnss-{Guid.NewGuid():N}.json");
        File.WriteAllText(events, """[{"Id":"dark","Kind":"GnssLost","Trigger":"time","DelayS":70,"DurationS":12,"Target":"bh-demirag"}]""");
        var (s, _, folder) = await RunAsync("gnss", 130, "--skip-events", "*", "--events", events);
        var seen = File.ReadLines(Path.Combine(folder, "frames.jsonl")).Select(l => JsonDocument.Parse(l).RootElement)
            .Select(f => (T: f.GetProperty("T").GetDouble(), P: f.GetProperty("Vehicles").EnumerateArray().Single(v => v.GetProperty("Id").GetString() == "bh-demirag"))).ToArray();
        double before = seen.Last(f => f.T < 70).P.GetProperty("Position").GetProperty("Z").GetDouble();
        Assert.True(before > 15, $"it flew at {before} m");
        foreach (var f in seen.Where(f => f.T is > 70 and < 84)) Assert.InRange(f.P.GetProperty("Position").GetProperty("Z").GetDouble(), before - 3, before + 8);
        Assert.InRange(seen[^1].P.GetProperty("EstimateErrorM").GetDouble(), 0, 5);
        Assert.True(seen.Where(f => f.T > 90).Max(f => Math.Abs(f.P.GetProperty("Velocity").GetProperty("X").GetDouble())) > 2, "it does not go on");
        Assert.Equal(0, s.GetProperty("Fleet").GetProperty("Collisions").GetInt32());
        File.Delete(events);
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task One_dead_runtime_does_not_stop_the_others()
    {
        string events = Path.Combine(Path.GetTempPath(), $"hydronom-crash-{Guid.NewGuid():N}.json");
        File.WriteAllText(events, """[{"Id":"crash","Kind":"RuntimeCrash","Trigger":"time","DelayS":40,"DurationS":0,"Target":"bh-derun"}]""");
        var (s, log, folder) = await RunAsync("crash", 150, "--skip-events", "*", "--events", events);
        Assert.Contains(log, e => e.Contains("runtime-lost", StringComparison.Ordinal));
        Assert.Contains(log, e => e.Contains("\"lost\"", StringComparison.Ordinal) && e.Contains("bh-derun", StringComparison.Ordinal));
        Assert.Equal(150, s.GetProperty("SimSeconds").GetDouble(), 1);
        Assert.Equal("Stopped", s.GetProperty("TerminalStatus").GetString());
        // The two others went on: they answered every step after the end of the third.
        var last = JsonDocument.Parse(File.ReadLines(Path.Combine(folder, "frames.jsonl")).Last()).RootElement.GetProperty("Vehicles").EnumerateArray().ToArray();
        Assert.Equal([true, false, true], last.Select(v => v.GetProperty("Online").GetBoolean()));
        Assert.True(Gone(s.GetProperty("Vehicles")[1].GetProperty("HydRustPid").GetInt32()));
        File.Delete(events);
        Directory.Delete(folder, true);
    }
}
