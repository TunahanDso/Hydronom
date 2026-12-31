namespace Hydronom.FleetAcceptance;

/// <summary>Runs the real FleetSim processes once per live key and keeps the records.</summary>
public sealed class LiveCampaign
{
    private readonly RepoPaths _paths;
    private readonly FleetSimDriver _driver;
    private readonly string _commit;
    private readonly Dictionary<string, RunRecord> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunRecord> _repeat = new(StringComparer.Ordinal);

    public LiveCampaign(RepoPaths paths, string workRoot)
    {
        _paths = paths;
        _driver = new FleetSimDriver(paths);
        WorkRoot = workRoot;
        Directory.CreateDirectory(workRoot);
        _commit = RepoPaths.GitHead(paths.Root);
    }

    public string WorkRoot { get; }
    public string Commit => _commit;
    public IReadOnlyDictionary<string, RunRecord> Records => _cache;

    public async Task<RunRecord> GetAsync(string key, CancellationToken cancellation = default)
    {
        if (_cache.TryGetValue(key, out var cached)) return cached;
        var record = await LaunchAsync(key, cancellation);
        _cache[key] = record;
        return record;
    }

    public async Task<(RunRecord A, RunRecord B)> RepeatAsync(CancellationToken cancellation = default)
    {
        var a = await GetAsync("repeat-40", cancellation);
        if (_repeat.TryGetValue("repeat-40-b", out var b)) return (a, b);
        b = await LaunchAsync("repeat-40-b", cancellation, seed: 1, stopAt: 40, extra: ["--skip-events", "*"]);
        _repeat["repeat-40-b"] = b;
        return (a, b);
    }

    private async Task<RunRecord> LaunchAsync(string key, CancellationToken cancellation, int? seed = null, double? stopAt = null, string[]? extra = null)
    {
        int useSeed = seed ?? 1;
        double? useStop = stopAt;
        string[] useExtra = extra ?? [];
        TimeSpan timeout = TimeSpan.FromMinutes(4);
        switch (key)
        {
            case "nominal-90":
                useStop = 90; useExtra = ["--skip-events", "*"]; timeout = TimeSpan.FromMinutes(3); break;
            case "nominal-150":
                useStop = 150; useExtra = ["--skip-events", "*"]; timeout = TimeSpan.FromMinutes(4); break;
            case "loss-40":
                useStop = 40; useExtra = ["--skip-events", "*", "--events", Path.Combine(_paths.LabRoot, "scenarios", "packet-loss.json")]; break;
            case "outage-100":
                useStop = 100; useExtra = ["--skip-events", "*", "--events", Path.Combine(_paths.LabRoot, "scenarios", "disconnect-mavera.json")]; timeout = TimeSpan.FromMinutes(4); break;
            case "crash-90":
                useStop = 90; useExtra = ["--skip-events", "*", "--events", Path.Combine(_paths.LabRoot, "scenarios", "crash-derun.json")]; break;
            case "full-s1":
                useStop = null; useExtra = []; timeout = TimeSpan.FromMinutes(12); break;
            case "repeat-40":
                useStop = 40; useExtra = ["--skip-events", "*"]; break;
            case "stop-25":
                useStop = 25; useExtra = ["--skip-events", "*"]; break;
            case "repeat-40-b":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown live key");
        }

        string folder = Path.Combine(WorkRoot, key);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var launch = new FleetLaunch(key, folder, useSeed, useStop, useExtra, "orion-fleet-acceptance", timeout);
        var result = await _driver.RunAsync(launch, cancellation);
        RunFolders.WriteProvenance(folder, _commit, useSeed, key, new { launch.StopAtS, launch.ExtraArgs, result.ExitCode, result.TimedOut, WallSeconds = result.Wall.TotalSeconds });
        File.WriteAllText(Path.Combine(folder, "fleetsim-stdout.txt"), result.StdOut);
        if (!string.IsNullOrWhiteSpace(result.StdErr)) File.WriteAllText(Path.Combine(folder, "fleetsim-stderr.txt"), result.StdErr);
        if (result.TimedOut) throw new TimeoutException($"FleetSim run {key} exceeded {timeout}");
        if (!File.Exists(Path.Combine(folder, "summary.json")))
            throw new InvalidDataException($"FleetSim run {key} wrote no summary. exit={result.ExitCode} stderr={result.StdErr} stdout={result.StdOut}");
        return RunRecord.Read(folder);
    }
}
