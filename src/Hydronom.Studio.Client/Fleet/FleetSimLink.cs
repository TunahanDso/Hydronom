using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Fleet;

public sealed record FleetRunRequest(int Seed, string TwinMode, string LearningMode, double Speed, string OutFolder, double RecordHz = 20, string? Scenario = null, string? Events = null, string? RunId = null, bool AuthorizeNext = false)
{
    public bool Advanced { get; init; }
    /// <summary>How the vehicles of a rescue work together: Independent, Sharing, Support or Energy. Null for an operation at sea.</summary>
    public string? Relief { get; init; }
}

/// <summary>
/// Runs the shared world with its Runtime and HydRust processes and reads the frames that it reports.
/// Studio only sends start, pause, step, speed and stop; it never sends a command to a vehicle.
/// </summary>
public sealed class FleetSimLink : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Action<FleetStreamLineV1> _received;
    private readonly StringBuilder _problems = new();
    private readonly Task _reading;
    private int _disposed;

    private FleetSimLink(Process process, Action<FleetStreamLineV1> received, Action<int> ended)
    {
        (_process, _received) = (process, received);
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) lock (_problems) if (_problems.Length < 8000) _problems.AppendLine(line); };
        process.BeginErrorReadLine();
        _reading = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                FleetStreamLineV1? item;
                try { item = JsonSerializer.Deserialize<FleetStreamLineV1>(line); }
                catch (JsonException e) { item = new("error") { Error = e.Message }; }
                if (item is not null) _received(item);
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            ended(process.ExitCode);
        });
    }

    public int ProcessId => _process.Id;
    public string Problems { get { lock (_problems) return _problems.ToString().Trim(); } }

    /// <summary>Finds the fleet simulator beside Studio, or in a source checkout built with the same configuration. Null when there is none.</summary>
    public static string? Locate(string baseDirectory)
    {
        foreach (string name in new[] { "Hydronom.FleetSim.exe", "Hydronom.FleetSim.dll" })
            if (Path.Combine(baseDirectory, "fleet", name) is var packaged && File.Exists(packaged)) return packaged;
        var bin = new DirectoryInfo(baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        foreach (string configuration in new[] { bin.Parent?.Name ?? "Release", "Release", "Debug" })
            if (Path.GetFullPath(Path.Combine(bin.FullName, "../../../../Hydronom.FleetSim/bin", configuration, "net8.0", "Hydronom.FleetSim.dll")) is var built && File.Exists(built)) return built;
        return null;
    }

    /// <param name="received">Called on a reader thread for every line.</param>
    /// <param name="ended">Called once with the exit code.</param>
    public static FleetSimLink Start(string program, FleetRunRequest request, Action<FleetStreamLineV1> received, Action<int> ended)
    {
        bool managed = program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(managed ? "dotnet" : program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(program)!
        };
        if (managed) info.ArgumentList.Add(program);
        string Number(double v) => v.ToString(CultureInfo.InvariantCulture);
        string?[] options =
        [
            "serve", "--seed", Number(request.Seed), "--twin", request.TwinMode, "--learning", request.LearningMode, "--speed", Number(request.Speed),
            "--out", request.OutFolder, "--record-hz", Number(request.RecordHz),
            .. request.Scenario is { } s ? Map(s, request.Seed) : [], .. request.Relief is { } mode ? new[] { "--relief", mode } : [], .. request.Events is { } e ? new[] { "--events", e } : [], .. request.RunId is { } r ? new[] { "--run-id", r } : [], .. request.Advanced ? new[] { "--advanced" } : [], .. request.AuthorizeNext ? new[] { "--authorize-next" } : []
        ];
        foreach (string? option in options) info.ArgumentList.Add(option!);
        var process = Process.Start(info) ?? throw new InvalidOperationException("The fleet simulator did not start");
        return new(process, received, ended);
    }

    /// <summary>A basin has no file: the simulator makes it from its seed and its weather.</summary>
    public const string Made = "variant:";
    private static string[] Map(string scenario, int seed) => scenario.StartsWith(Made, StringComparison.Ordinal)
        ? ["--variant", scenario[Made.Length..], "--basin", seed.ToString(CultureInfo.InvariantCulture)] : ["--scenario", scenario];

    /// <summary>The map of a scenario, without a run. Null when the simulator does not give it.</summary>
    public static async Task<FleetStreamLineV1?> PreviewAsync(string program, string scenario, int seed, CancellationToken stop)
    {
        bool managed = program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(managed ? "dotnet" : program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(program)!
        };
        foreach (string a in (string[])[.. managed ? new[] { program } : [], "scene", .. Map(scenario, seed), "--seed", seed.ToString(CultureInfo.InvariantCulture), "--run-id", "studio-preview"]) info.ArgumentList.Add(a);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("The fleet simulator did not start");
        var problems = process.StandardError.ReadToEndAsync(stop);
        try
        {
            string line = await process.StandardOutput.ReadToEndAsync(stop).ConfigureAwait(false);
            await process.WaitForExitAsync(stop).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException((await problems.ConfigureAwait(false)).Trim());
            return JsonSerializer.Deserialize<FleetStreamLineV1>(line);
        }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); throw; }
    }

    public void Send(string command)
    {
        try
        {
            _process.StandardInput.WriteLine(command);
            _process.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { } // The end of the process is reported by itself.
    }

    /// <summary>Asks the simulator to stop, which ends its vehicle processes, and ends the tree only when it does not answer.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Send("stop");
        try { _process.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await _process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { _process.Kill(entireProcessTree: true); }
        await _reading.ConfigureAwait(false);
        _process.Dispose();
    }
}
