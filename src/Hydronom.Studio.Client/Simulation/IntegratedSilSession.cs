using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>Turns a mission into the configuration that <c>--sil-session</c> already understands.</summary>
public static class IntegratedSilRequest
{
    public const double ArrivalRadiusM = 1.5, VerticalArrivalRadiusM = 0.75, MaxFinalHoldSeconds = 120;

    /// <summary>Text keys of what this mode cannot run. Empty means that the mission can be sent.</summary>
    public static IReadOnlyList<string> Problems(SilMissionV2 mission)
    {
        var found = new List<string>();
        if (mission.Legs.SkipLast(1).Any(l => l.HoldSeconds > 0)) found.Add("integrated.problem.hold");
        if (mission.Legs.Length > 0 && mission.Legs[^1].HoldSeconds > MaxFinalHoldSeconds) found.Add("integrated.problem.longHold");
        // The session has one arrival radius for the whole mission.
        if (mission.Legs.Select(l => l.ToleranceM).Distinct().Count() > 1 || mission.Legs.Any(l => l.ToleranceM is < 0.25 or > 10)) found.Add("integrated.problem.tolerance");
        if (mission.Obstacles?.Any(o => o.RadiusM < 0.25) == true) found.Add("integrated.problem.radius");
        return found;
    }

    public static string TaskName(SilMissionV2 mission) => mission.Legs.All(l => l.IsVertical) ? "StudioDepth"
        : mission.Legs.Any(l => l.IsVertical || l.Z != 0) ? "StudioRoute3D" : "StudioRoute";

    public static string Build(SilMissionV2 mission, string vehicleId, string shippedProfiles, string hydRustHost, double maxSimulatedSeconds)
    {
        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        double x = 0, y = 0;
        var points = new List<object>();
        foreach (var leg in mission.Legs)
        {
            // This mode has no vertical legs. Climbing or diving in place is a point above or below the previous one.
            if (!leg.IsVertical) (x, y) = (leg.X, leg.Y);
            points.Add(new { X = N(x), Y = N(y), Z = N(leg.Z) });
        }
        var env = mission.Environment ?? new(0, 0);
        return JsonSerializer.Serialize(new
        {
            Simulation = new { Mode = "Sim", AllowExternalPoseOverride = false, CurrentEastMps = N(env.CurrentEastMps), CurrentNorthMps = N(env.CurrentNorthMps), WindNorthMps = N(env.WindNorthMps) },
            SensorSource = new { Type = "None" },
            VehicleProfile = new { Enabled = true, ProfilesRoot = mission.ProfilesRoot ?? shippedProfiles, mission.ProfileId, VehicleId = vehicleId, SensorSource = "Profile" },
            Execution = new { HydRustHost = new { Enabled = true, ExecutablePath = hydRustHost, ExecutorId = "studio-sil", LocalVirtualArm = true, StepBudgetUs = 4000, ReadTimeoutMs = 2000, SessionId = 1, SessionEpoch = 1 } },
            ActiveDigitalTwin = new { Mode = mission.TwinMode ?? "Shadow" },
            SilSession = new
            {
                LongMission = true, MaxSimSeconds = N(Math.Clamp(maxSimulatedSeconds, 5, 1800)), TaskName = TaskName(mission), Arm = true, EmitPerTick = true,
                ArrivalRadiusM = N(mission.Legs[0].ToleranceM ?? ArrivalRadiusM), VerticalArrivalRadiusM = N(VerticalArrivalRadiusM), StationHoldSeconds = N(mission.Legs[^1].HoldSeconds),
                Waypoints = points,
                Obstacles = (mission.Obstacles ?? []).Select(o => new { o.Id, X = N(o.X), Y = N(o.Y), Z = "0", RadiusM = N(o.RadiusM) }).ToArray()
            },
            ScenarioRuntime = new { Enabled = false }, MotorController = new { Type = "Mock" }, AI = new { Provider = "disabled" },
            Runtime = new
            {
                TickMs = 50, DecisionStateMode = "EstimatedOnly", EnforceMissionObservability = true, UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new { Enabled = true, VehicleId = vehicleId, Every = 1, RandomSeed = mission.Seed ?? 1337, EnableDefaultSimSensors = true }
            }
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Finds hydrust-host: <c>HYDRONOM_HYDRUST_HOST</c>, beside the Runtime, or in the source checkout.</summary>
    public static string? LocateHost(string runtimeDll)
    {
        string name = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        if (Environment.GetEnvironmentVariable("HYDRONOM_HYDRUST_HOST") is { Length: > 0 } chosen) return File.Exists(chosen) ? Path.GetFullPath(chosen) : null;
        string folder = Path.GetDirectoryName(Path.GetFullPath(runtimeDll))!;
        if (File.Exists(Path.Combine(folder, name))) return Path.Combine(folder, name);
        for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Hydronom.sln")))
                return new[] { "release", "debug" }.Select(b => Path.Combine(d.FullName, "hydrust", "target", b, name)).FirstOrDefault(File.Exists);
        return null;
    }
}

/// <summary>
/// One <c>--sil-session</c> run. The Runtime starts hydrust-host itself and computes the whole mission without waiting for Studio, which
/// only reads the trace and keeps it on disk. The protocol has no pause, no single step and no stop command, so ending early ends the processes.
/// </summary>
public sealed class IntegratedSilSession : ISimulationSession
{
    public const string TraceName = "trace.ndjson", RequestName = "session-config.json", LogName = "runtime.log";
    private readonly Process _runtime;
    private readonly SilSessionTrace _trace;
    private readonly StreamWriter _raw, _log;
    private readonly TimeSpan _silence;
    private readonly int _pid;
    private int? _announced;
    private bool _spoke;
    private string? _lastError;
    private volatile SessionState _phase = SessionState.WaitingForRuntime;

    public IntegratedSilSession(string runtimeDll, string hydRustHost, SilMissionV2 mission, string vehicleId, string directory, double maxSimulatedSeconds, TimeSpan? silence = null)
    {
        if (!mission.IsValid()) throw new InvalidDataException("Invalid SIL mission");
        if (IntegratedSilRequest.Problems(mission) is { Count: > 0 } problems) throw new InvalidDataException(string.Join(", ", problems));
        if (!File.Exists(runtimeDll)) throw new FileNotFoundException("The Runtime is missing.", runtimeDll);
        if (!File.Exists(hydRustHost)) throw new FileNotFoundException("hydrust-host is missing.", hydRustHost);
        _trace = new(mission);
        _silence = silence ?? TimeSpan.FromSeconds(30);
        Directory.CreateDirectory(directory);
        string request = Path.Combine(directory, RequestName);
        File.WriteAllText(request, IntegratedSilRequest.Build(mission, vehicleId, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runtimeDll))!, "Vehicles", "Profiles"), hydRustHost, maxSimulatedSeconds));
        _raw = new StreamWriter(new FileStream(Path.Combine(directory, TraceName), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16));
        _log = new StreamWriter(new FileStream(Path.Combine(directory, LogName), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 14));
        try
        {
            var start = RuntimeProcess.Describe(runtimeDll, "--sil-session");
            start.ArgumentList.Add(request);
            start.StandardOutputEncoding = start.StandardErrorEncoding = new System.Text.UTF8Encoding(false);
            _runtime = Process.Start(start) ?? throw new IOException("Could not start Runtime");
        }
        catch { _raw.Dispose(); _log.Dispose(); throw; }
        _pid = _runtime.Id;
        _runtime.StandardInput.Close();
        _runtime.ErrorDataReceived += OnLog;
        _runtime.BeginErrorReadLine();
    }

    public bool Interactive => false;
    public SessionState Phase => _phase;
    public event Action? PhaseChanged;
    public SessionTerminal? Terminal => _trace.Terminal is { } t ? t with { Evidence = Complete(t.Evidence)! } : null;
    public IntegratedEvidence? Complete(IntegratedEvidence? e) => e is null ? null : e with { StartedRuntimePid = _pid, AnnouncedHydRustPid = _announced };

    private void OnLog(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is not { } line) return;
        lock (_log) { if (_log.BaseStream.CanWrite) _log.WriteLine(line); }
        if (!_spoke) { _spoke = true; Enter(SessionState.WaitingForHydRust); }
        // The Runtime logs the process that it started. Studio compares it with the number in the trace.
        const string mark = "[HYDRUST-HOST] started pid=";
        int at = line.IndexOf(mark, StringComparison.Ordinal);
        if (at >= 0 && int.TryParse(line.AsSpan(at + mark.Length).ToString().Split(' ')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) _announced = pid;
        if (line.Contains("FAILED", StringComparison.Ordinal) || line.Contains("Exception", StringComparison.Ordinal)) _lastError ??= line;
    }

    private void Enter(SessionState next)
    {
        if (_phase >= next) return;
        _phase = next;
        PhaseChanged?.Invoke();
    }

    public async Task<SilObservationV1?> StepAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_silence);
        string? line;
        try { line = await _runtime.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException($"The Runtime wrote nothing for {_silence.TotalSeconds:0} s while {_phase}"); }
        if (line is null)
        {
            if (_trace.Terminal is not null) return null;
            await _runtime.WaitForExitAsync(ct).ConfigureAwait(false);
            throw new RuntimeDisconnectedException(_lastError ?? $"The Runtime ended with code {_runtime.ExitCode} before its closing record");
        }
        await _raw.WriteLineAsync(line).ConfigureAwait(false);
        var sample = _trace.Read(line);
        if (sample is null) return null;
        if (sample.Detail?.Integrated?.HydRustPid > 0) Enter(SessionState.Running);
        if (sample.Sequence % 40 == 0) await _raw.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        return sample;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_trace.Terminal is not null)
            {
                using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await _runtime.WaitForExitAsync(patience.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            // Only the tree that this session started: the Runtime and the hydrust-host that belongs to it.
            if (!_runtime.HasExited) { _runtime.Kill(entireProcessTree: true); await _runtime.WaitForExitAsync().ConfigureAwait(false); }
        }
        finally
        {
            _runtime.Dispose();
            await _raw.DisposeAsync().ConfigureAwait(false);
            lock (_log) _log.Dispose();
        }
    }
}

/// <summary>The Runtime process ended or closed its pipe although the session was not finished.</summary>
public sealed class RuntimeDisconnectedException(string message) : IOException(message);
