using System.Diagnostics;
using System.Text.Json;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>
/// What the vehicles and the station do must not depend on what nobody can know yet. The same mission is flown twice with real processes. The second world has
/// other people at other places far from every sensor, other events in the future and other truths behind the calls. Until something of that can be sensed, every
/// position, order and message has to be the same to the last digit.
/// </summary>
public sealed class HiddenTruthTests
{
    private const double Seconds = 45;

    private static async Task<(string[] Frames, string[] Messages, string[] Nodes)> Fly(FleetScenario scenario, string name)
    {
        string folder = Path.Combine(Path.GetTempPath(), "hydronom-fleet-tests", $"{name}-{Guid.NewGuid():N}"), configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "given.json"), run = Path.Combine(folder, "run");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(scenario));
        string executor = new[] { "release/hydrust-host.exe", "release/hydrust-host", "debug/hydrust-host.exe", "debug/hydrust-host" }.Select(p => Path.Combine(ChannelAndWorldTests.Repo, "hydrust/target", p)).First(File.Exists);
        string Program(string project) => Path.Combine(ChannelAndWorldTests.Repo, "src", project, "bin", configuration, "net8.0", project + ".dll");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string a in new[] { Program("Hydronom.FleetSim"), "run", "--runtime", Program("Hydronom.Runtime"), "--hydrust", executor, "--out", run, "--stop-at", $"{Seconds}", "--run-id", "same", "--scenario", file, "--seed", "5",
            "--relief", "Energy" }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var (output, errors) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        await p.WaitForExitAsync(limit.Token);
        Assert.True(File.Exists(Path.Combine(run, "summary.json")), await output + await errors);
        string[] frames = [.. File.ReadLines(Path.Combine(run, "frames.jsonl")).Select(Known)];
        // The number of a message is random, and nobody decides by it.
        string[] messages = [.. File.ReadLines(Path.Combine(run, "messages.jsonl")).Select(l => JsonDocument.Parse(l).RootElement).Select(m => $"{m.GetProperty("t")} {m.GetProperty("what")} {m.GetProperty("From")} {m.GetProperty("To")} {m.GetProperty("Type")} {m.GetProperty("Bytes")}")];
        string[] nodes = [.. Directory.GetFiles(run, "node-*.json").Order(StringComparer.Ordinal).Select(File.ReadAllText)];
        Directory.Delete(folder, true);
        return (frames, messages, nodes);
    }

    /// <summary>Of a frame, what the vehicles did and what they and the station believe. Load and times of the computer are none of it.</summary>
    private static string Known(string line)
    {
        var f = JsonDocument.Parse(line).RootElement;
        var vehicles = f.GetProperty("Vehicles").EnumerateArray().Select(v => string.Join(' ', new[] { "Id", "Position", "Velocity", "YawDeg", "GroundZ" }.Select(k => v.GetProperty(k).GetRawText())) + " " +
            (v.TryGetProperty("Detail", out var d) && d.ValueKind == JsonValueKind.Object ? d.GetProperty("Activity").GetRawText() + (d.TryGetProperty("Relief", out var r) ? r.GetRawText() : "") : ""));
        string Of(string name) => f.TryGetProperty(name, out var x) ? x.GetRawText() : "";
        return $"{f.GetProperty("T")} {string.Join('|', vehicles)} {Of("Tasks")} {Of("Candidates")} {Of("Supports")}";
    }

    [Fact]
    public async Task Nobody_acts_on_people_events_and_lies_that_cannot_be_known_yet()
    {
        var a = ConfluenceScenario.Build(5, "normal");
        // The first call reaches the station while both missions are the same. What is behind it is not.
        var call = new FleetCall("ihbar-ilk", 12, 380, 210, 30, "Biri yardım istiyor.", 1, 0.8, a.Sites.First(q => q.Person).Id);
        a = a with { Calls = [call, .. a.Calls.Where(c => c.AtS > Seconds + 5)], Events = [.. a.Events.Where(e => e is { Trigger: "time", DelayS: 0 } || e.DelayS > Seconds + 5)] };
        var home = a.Vehicles[0];
        bool Far(double x, double y) => Math.Sqrt(Math.Pow(x - home.X, 2) + Math.Pow(y - home.Y, 2)) > 450;
        // Somebody whom the aircraft may see on its first way stays the same in both.
        var b = a with
        {
            Sites = [.. a.Sites.Select(q => Far(q.X, q.Y) ? q with { X = -q.X * 0.8, Y = -q.Y * 0.8 } : q).Select(q => Far(q.X, q.Y) || a.Sites.Any(o => o.Id == q.Id && o.X == q.X) ? q : a.Sites.First(o => o.Id == q.Id))],
            Calls = [call with { SiteId = null }, .. a.Calls.Skip(1).Select(c => c with { X = c.X + 40, AtS = c.AtS + 30 })],
            Events = [.. a.Events.Where(e => e is { Trigger: "time", DelayS: 0 })]
        };
        Assert.NotEqual(JsonSerializer.Serialize(a.Sites), JsonSerializer.Serialize(b.Sites));
        Assert.NotEqual(a.Events.Length, b.Events.Length);
        var (one, other) = (await Fly(a, "truth-a"), await Fly(b, "truth-b"));
        Assert.True(one.Frames.Length > 80);
        for (int i = 0; i < one.Frames.Length; i++) Assert.Equal(one.Frames[i], other.Frames[i]);
        Assert.Equal(one.Messages, other.Messages);
        // No name of a person, an event or a place of the truth is in the hands of a vehicle.
        string[] secret = [.. a.Sites.Select(q => q.Id), .. a.Events.Where(e => e is not { Trigger: "time", DelayS: 0 }).Select(e => e.Id)];
        Assert.All(one.Nodes, n => Assert.All(secret, x => Assert.DoesNotContain($"\"{x}\"", n, StringComparison.Ordinal)));
    }
}
