using System.Diagnostics;
using System.Text;

namespace Hydronom.FleetAcceptance;

public sealed record FleetLaunch(
    string RunId,
    string OutFolder,
    int Seed,
    double? StopAtS,
    string[] ExtraArgs,
    string ExperimentId,
    TimeSpan Timeout);

public sealed record FleetLaunchResult(int ExitCode, string StdOut, string StdErr, string Folder, TimeSpan Wall, bool TimedOut);

/// <summary>Starts the real Hydronom.FleetSim process, which starts three Runtime and three hydrust-host processes.</summary>
public sealed class FleetSimDriver
{
    private readonly RepoPaths _paths;

    public FleetSimDriver(RepoPaths paths) => _paths = paths;

    public async Task<FleetLaunchResult> RunAsync(FleetLaunch launch, CancellationToken cancellation = default)
    {
        _paths.EnsureBuilt();
        Directory.CreateDirectory(launch.OutFolder);
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = _paths.Root
        };
        start.ArgumentList.Add(_paths.FleetSimDll);
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("--runtime"); start.ArgumentList.Add(_paths.RuntimeDll);
        start.ArgumentList.Add("--hydrust"); start.ArgumentList.Add(_paths.HydRustHost);
        start.ArgumentList.Add("--scenario"); start.ArgumentList.Add(_paths.Scenario);
        start.ArgumentList.Add("--out"); start.ArgumentList.Add(launch.OutFolder);
        start.ArgumentList.Add("--run-id"); start.ArgumentList.Add(launch.RunId);
        start.ArgumentList.Add("--experiment"); start.ArgumentList.Add(launch.ExperimentId);
        start.ArgumentList.Add("--seed"); start.ArgumentList.Add(launch.Seed.ToString());
        start.ArgumentList.Add("--record-hz"); start.ArgumentList.Add("1");
        start.ArgumentList.Add("--twin"); start.ArgumentList.Add("Shadow");
        start.ArgumentList.Add("--learning"); start.ArgumentList.Add("Fixed");
        if (launch.StopAtS is { } stop)
        {
            start.ArgumentList.Add("--stop-at");
            start.ArgumentList.Add(stop.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        foreach (string a in launch.ExtraArgs) start.ArgumentList.Add(a);

        var wall = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("FleetSim did not start");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(launch.Timeout);
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            TryKill(process);
        }
        wall.Stop();
        string output = await stdout;
        string errors = await stderr;
        return new FleetLaunchResult(timedOut ? -1 : process.ExitCode, output, errors, launch.OutFolder, wall.Elapsed, timedOut);
    }

    public async Task<int> EvaluateFolderAsync(string folder, string outCsv, CancellationToken cancellation = default)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(_paths.FleetSimDll);
        start.ArgumentList.Add("evaluate");
        start.ArgumentList.Add(folder);
        start.ArgumentList.Add("--scenario");
        start.ArgumentList.Add(_paths.Scenario);
        start.ArgumentList.Add("--out");
        start.ArgumentList.Add(outCsv);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("FleetSim evaluate did not start");
        await process.WaitForExitAsync(cancellation);
        return process.ExitCode;
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }
}

public static class RunFolders
{
    public static string New(string root, string name)
    {
        string folder = Path.Combine(root, $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static void WriteProvenance(string folder, string commit, int seed, string experiment, object config)
    {
        var payload = new Dictionary<string, object?>
        {
            ["Commit"] = commit,
            ["Seed"] = seed,
            ["Experiment"] = experiment,
            ["RecordedUtc"] = DateTime.UtcNow.ToString("o"),
            ["Configuration"] = config
        };
        File.WriteAllText(Path.Combine(folder, "orion-provenance.json"), System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
