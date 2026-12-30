using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.FleetSim;

/// <summary>One Hydronom.Runtime process with its own hydrust-host behind it. The simulation talks to it over its standard streams only.</summary>
internal sealed class VehicleProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _in;
    private readonly StreamReader _out;
    private readonly StringBuilder _errors = new();
    private readonly string _configPath;

    public FleetNodeConfigV1 Config { get; }
    public int Pid => _process.Id;
    public int? HydRustPid { get; private set; }
    public Process Process => _process;

    public VehicleProcess(FleetNodeConfigV1 config, string runtime, string folder)
    {
        Config = config;
        _configPath = Path.Combine(folder, $"node-{config.VehicleId}.json");
        Write(config);
        bool dll = runtime.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(dll ? "dotnet" : runtime)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false), WorkingDirectory = folder
        };
        if (dll) start.ArgumentList.Add(runtime);
        start.ArgumentList.Add("--fleet-node");
        start.ArgumentList.Add(_configPath);
        // Three Runtimes share the computer. One busy garbage collector per process is enough.
        start.Environment["DOTNET_gcServer"] = "0";
        start.Environment["DOTNET_gcConcurrent"] = "0";
        start.Environment["DOTNET_TieredPGO"] = "1";
        _process = Process.Start(start) ?? throw new InvalidOperationException($"Runtime of {config.VehicleId} did not start");
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (_errors)
            {
                if (_errors.Length > 60000) _errors.Remove(0, 30000);
                _errors.AppendLine(e.Data);
            }
        };
        _process.BeginErrorReadLine();
        (_in, _out) = (_process.StandardInput, _process.StandardOutput);
    }

    private void Write(FleetNodeConfigV1 config) => File.WriteAllText(_configPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));

    public string LastErrors { get { lock (_errors) return _errors.ToString(); } }

    public void Send(FleetNodeStepV1 step)
    {
        _in.WriteLine(JsonSerializer.Serialize(step));
        _in.Flush();
    }

    public async Task<FleetNodeReportV1> ReadAsync(TimeSpan timeout)
    {
        string? line;
        try { line = await _out.ReadLineAsync().WaitAsync(timeout); }
        catch (TimeoutException) { throw new InvalidOperationException($"Runtime of {Config.VehicleId} gave no answer for {timeout.TotalSeconds:F0} s"); }
        if (line is null) throw new InvalidOperationException($"Runtime of {Config.VehicleId} ended: {Tail()}");
        var report = JsonSerializer.Deserialize<FleetNodeReportV1>(line) ?? throw new InvalidDataException("Empty report");
        if (report.Error is { } error) throw new InvalidOperationException($"Runtime of {Config.VehicleId}: {error}");
        if (report.Detail?.HydRustPid is { } pid) HydRustPid = pid;
        return report;
    }

    private string Tail()
    {
        string all = LastErrors;
        return all.Length > 700 ? all[^700..] : all;
    }

    public async ValueTask DisposeAsync()
    {
        try { if (!_process.HasExited) Send(new(-1, 0, 0, new(0, 0, 0), 0) { Stop = true }); } catch (IOException) { }
        try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (TimeoutException) { _process.Kill(entireProcessTree: true); }
        _process.Dispose();
        // The record goes to others. Where the programs of this computer lie does not belong in it.
        try { Write(Config with { ProfilesRoot = Path.GetFileName(Path.TrimEndingDirectorySeparator(Config.ProfilesRoot)), HydRustHostPath = Path.GetFileName(Config.HydRustHostPath) }); } catch (IOException) { }
    }
}
