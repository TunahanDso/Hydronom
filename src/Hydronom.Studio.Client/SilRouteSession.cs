using System.Diagnostics;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client;

public sealed class SilRouteSession : Simulation.ISimulationSession
{
    private readonly Process _runtime;
    private readonly SilMissionV2 _route;
    private long _sequence;
    private string? _vehicle;
    private string? _lastError;

    public SilRouteSession(string runtimeDll, SilMissionV2 route)
    {
        if (!route.IsValid()) throw new InvalidDataException("Invalid SIL mission");
        if (!File.Exists(runtimeDll)) throw new FileNotFoundException("Build the Runtime in the same configuration as Studio.");
        _route = route;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { runtimeDll, "--sil-route" }
        };
        _runtime = Process.Start(start) ?? throw new IOException("Could not start Runtime");
        _runtime.ErrorDataReceived += (_, args) => { if (args.Data != null) _lastError = args.Data; };
        _runtime.BeginErrorReadLine();
    }

    public async Task<SilObservationV1> StepAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        if (_sequence == 0)
            await _runtime.StandardInput.WriteLineAsync(JsonSerializer.Serialize(_route).AsMemory(), timeout.Token);
        await _runtime.StandardInput.WriteLineAsync("step".AsMemory(), timeout.Token);
        var json = await _runtime.StandardOutput.ReadLineAsync(timeout.Token);
        if (json == null) throw new IOException(_lastError ?? "Runtime exited before returning a sample");
        var step = JsonSerializer.Deserialize<SilObservationV1>(json);
        if (step is not { Version: 1 } || step.ProfileId != _route.ProfileId || step.Sequence != _sequence + 1 ||
            string.IsNullOrWhiteSpace(step.VehicleId) || (_vehicle != null && _vehicle != step.VehicleId) ||
            !double.IsFinite(step.Seconds) || Math.Abs(step.Seconds - step.Sequence * .05) > .000001 ||
            step.Position?.IsFinite() != true || !double.IsFinite(step.RollDeg) ||
            !double.IsFinite(step.PitchDeg) || !double.IsFinite(step.YawDeg))
            throw new InvalidDataException("Inconsistent Runtime observation");
        _sequence = step.Sequence;
        _vehicle = step.VehicleId;
        return step;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _runtime.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _runtime.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!_runtime.HasExited) _runtime.Kill(true);
                await _runtime.WaitForExitAsync();
            }
        }
        finally { _runtime.Dispose(); }
    }
}
