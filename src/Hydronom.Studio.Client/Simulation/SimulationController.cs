using System.Diagnostics;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>Coarse state for commands and colours. <see cref="SessionState"/> has the exact one.</summary>
public enum SimulationState { Idle, Starting, Running, Paused, Finished, Failed }

public interface ISimulationSession : IAsyncDisposable
{
    /// <summary>The next observation, or null when the Runtime ended the session by itself.</summary>
    Task<SilObservationV1?> StepAsync(CancellationToken ct);
    /// <summary>False when the Runtime computes on its own and can neither pause nor advance one tick.</summary>
    bool Interactive => true;
    SessionState Phase => SessionState.Running;
    event Action? PhaseChanged { add { } remove { } }
    SessionTerminal? Terminal => null;
    /// <summary>Adds what Studio saw itself to the evidence in the Runtime output.</summary>
    IntegratedEvidence? Complete(IntegratedEvidence? evidence) => evidence;
}

public sealed record SessionRequest(SilMissionV2 Mission, double CollisionRadiusM)
{
    public SimulationMode Mode { get; init; }
    public double MaxSimulatedSeconds { get; init; } = 600;
    /// <summary>A batch that is still running after this time has hung.</summary>
    public double MaxWallSeconds { get; init; } = 1200;
    public bool StartPaused { get; init; }
    public IReadOnlyList<WorldObject> World { get; init; } = [];
    public string? VehicleId { get; init; }
    public string ScenarioName { get; init; } = "";
    public string? RuntimeVersion { get; init; }
    public string? RustHostVersion { get; init; }
    /// <summary>Folder for recordings. Null records nothing on disk.</summary>
    public string? RecordingRoot { get; init; }
}

/// <summary>
/// Drives one session at a time. It asks for ticks, or follows a batch, and records what comes back; dynamics, sensing and
/// decisions stay in the Runtime.
/// </summary>
public sealed class SimulationController : IAsyncDisposable
{
    public const double MaximumSpeed = 0; // no pacing

    private readonly Func<SessionRequest, string?, ISimulationSession> _open;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly object _sync = new();
    private readonly Stopwatch _wall = new();
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private SessionRecord? _record;
    private bool _interactive = true;
    private int _pendingSteps;
    private bool _disposed;
    private double _speed = 1;

    public SimulationController(Func<SessionRequest, string?, ISimulationSession> open) => _open = open ?? throw new ArgumentNullException(nameof(open));
    public SimulationController(Func<SilMissionV2, ISimulationSession> open) : this((request, _) => open(request.Mission)) => ArgumentNullException.ThrowIfNull(open);
    public SimulationController(string runtimeDll) : this(mission => new SilRouteSession(runtimeDll, mission)) { }

    /// <summary>Raised on a worker thread after every change of <see cref="SessionState"/>. A final state is raised once, after the recording was closed.</summary>
    public event Action<SimulationState>? StateChanged;

    public SimulationRun? Run { get; private set; }
    /// <summary>Folder of the finished recording.</summary>
    public string? RecordingDirectory { get; private set; }
    public SimulationState State { get { lock (_sync) return Coarse(_record?.State); } }
    public bool IsActive { get { lock (_sync) return _record is { Ended: false }; } }
    public bool IsInteractive { get { lock (_sync) return _interactive; } }
    /// <summary>Simulated seconds per wall second achieved recently.</summary>
    public double MeasuredSpeed { get; private set; }

    public SessionRecord? Record
    {
        get
        {
            lock (_sync)
                return _record is null || _record.Ended ? _record : _record with { SimulatedSeconds = Run?.EndSeconds ?? 0, WallSeconds = _wall.Elapsed.TotalSeconds };
        }
    }

    /// <summary>Simulated seconds per wall second; <see cref="MaximumSpeed"/> removes pacing.</summary>
    public double Speed
    {
        get { lock (_sync) return _speed; }
        set
        {
            if (!double.IsFinite(value) || value is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_sync) _speed = value;
            Wake();
        }
    }

    public static SimulationState Coarse(SessionState? s) => s switch
    {
        null => SimulationState.Idle,
        SessionState.Running or SessionState.Stopping => SimulationState.Running,
        SessionState.Paused => SimulationState.Paused,
        SessionState.Completed or SessionState.Aborted or SessionState.TimedOut => SimulationState.Finished,
        SessionState.Failed or SessionState.Disconnected => SimulationState.Failed,
        _ => SimulationState.Starting
    };

    public void Start(SilMissionV2 mission, double collisionRadiusM, double maxSimulatedSeconds = 600, bool startPaused = false, IReadOnlyList<WorldObject>? world = null) =>
        Start(new SessionRequest(mission, collisionRadiusM) { MaxSimulatedSeconds = maxSimulatedSeconds, StartPaused = startPaused, World = world ?? [] });

    public void Start(SessionRequest request)
    {
        var mission = request.Mission;
        if (!mission.IsValid()) throw new InvalidDataException("Invalid SIL mission");
        if (request is { Mode: SimulationMode.HydRustIntegratedSil, StartPaused: true }) throw new InvalidOperationException("An integrated session cannot start paused");
        lock (_sync)
        {
            if (_record is { Ended: false }) throw new InvalidOperationException("A simulation is already active");
            _pendingSteps = 0;
            _interactive = request.Mode == SimulationMode.StandaloneSil;
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            var now = DateTimeOffset.UtcNow;
            string id = Guid.NewGuid().ToString("N")[..8];
            _record = new()
            {
                SessionId = id, RunId = $"{now:yyyyMMdd-HHmmss-fff}-{id}", ProfileId = mission.ProfileId, VehicleId = request.VehicleId, ScenarioId = SessionRecord.ScenarioOf(mission),
                ScenarioName = request.ScenarioName, Seed = mission.Seed ?? 1337, Mode = request.Mode, TwinMode = mission.TwinMode ?? "Shadow",
                RuntimeVersion = request.RuntimeVersion, RustHostVersion = request.RustHostVersion, StartedUtc = now, State = SessionState.Created
            };
            RecordingDirectory = null;
            Run = new SimulationRun(mission, request.CollisionRadiusM, now) { World = request.World, Session = _record };
            _wall.Restart();
            var (run, stop) = (Run, _stop.Token);
            _loop = Task.Run(() => LifeAsync(request, run, stop));
        }
        StateChanged?.Invoke(SimulationState.Starting);
    }

    public void Pause() { if (_interactive) Exchange(SessionState.Running, SessionState.Paused); }

    public void Resume() { if (Exchange(SessionState.Paused, SessionState.Running)) Wake(); }

    /// <summary>Advances exactly one tick. A running simulation is paused first.</summary>
    public void Step()
    {
        Pause();
        lock (_sync)
        {
            if (_record?.State != SessionState.Paused) return;
            _pendingSteps++;
        }
        Wake();
    }

    public async Task StopAsync()
    {
        Task loop;
        bool stopping;
        lock (_sync)
        {
            stopping = _record is { Ended: false } and { State: not SessionState.Stopping };
            if (stopping) _record = _record! with { State = SessionState.Stopping };
            _stop?.Cancel();
            loop = _loop;
        }
        if (stopping) StateChanged?.Invoke(State);
        await loop.ConfigureAwait(false);
    }

    private async Task LifeAsync(SessionRequest request, SimulationRun run, CancellationToken stop)
    {
        var (final, reason) = (SessionState.Failed, "");
        RunRecorder? recorder = null;
        try
        {
            Advance(SessionState.Validating);
            if (request.Mode == SimulationMode.HydRustIntegratedSil && IntegratedSilRequest.Problems(request.Mission) is { Count: > 0 } problems)
                throw new InvalidDataException(string.Join(", ", problems));
            Advance(SessionState.Initializing);
            if (request.RecordingRoot is { } root) recorder = RunRecorder.Begin(run, root);
            using var wall = CancellationTokenSource.CreateLinkedTokenSource(stop);
            if (request.Mode == SimulationMode.HydRustIntegratedSil) wall.CancelAfter(TimeSpan.FromSeconds(request.MaxWallSeconds));
            Advance(SessionState.WaitingForRuntime);
            try { (final, reason) = await DriveAsync(request, run, recorder, wall.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested && wall.IsCancellationRequested) { throw new TimeoutException($"The session was still running after {request.MaxWallSeconds:0} s"); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { (run.Outcome, final, reason) = (SimulationOutcome.StoppedByOperator, SessionState.Aborted, "STOPPED_BY_OPERATOR"); }
        catch (Exception e)
        {
            run.Outcome = e is TimeoutException ? SimulationOutcome.TimeLimit : SimulationOutcome.RuntimeFailure;
            run.Error = reason = e.Message;
            final = e switch { TimeoutException => SessionState.TimedOut, RuntimeDisconnectedException => SessionState.Disconnected, _ => SessionState.Failed };
        }
        MeasuredSpeed = 0;
        _wall.Stop();
        lock (_sync)
            run.Session = _record! with
            {
                State = final, TerminalReason = reason, SimulatedSeconds = run.EndSeconds, WallSeconds = _wall.Elapsed.TotalSeconds,
                VehicleId = run.Last?.VehicleId ?? _record.VehicleId, Evidence = run.Terminal?.Evidence ?? run.Session?.Evidence
            };
        try { RecordingDirectory = recorder?.Complete(run); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { run.Error = run.Error is null ? e.Message : $"{run.Error} — {e.Message}"; }
        lock (_sync) _record = run.Session;
        StateChanged?.Invoke(Coarse(final));
    }

    private async Task<(SessionState, string)> DriveAsync(SessionRequest request, SimulationRun run, RunRecorder? recorder, CancellationToken stop)
    {
        await using var session = _open(request, recorder?.Folder);
        void Follow() => Advance(session.Phase);
        session.PhaseChanged += Follow;
        try
        {
            Follow();
            var clock = Stopwatch.StartNew();
            double due = 0, windowStart = 0;
            int windowTicks = 0;
            bool first = true;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                bool paused, stepping;
                double speed;
                lock (_sync)
                {
                    paused = _record!.State == SessionState.Paused;
                    stepping = paused && _pendingSteps > 0;
                    if (stepping) _pendingSteps--;
                    speed = session.Interactive && !first ? _speed : MaximumSpeed;
                }
                if (paused && !stepping)
                {
                    MeasuredSpeed = 0;
                    await _wake.WaitAsync(stop).ConfigureAwait(false);
                    due = windowStart = clock.Elapsed.TotalSeconds;
                    windowTicks = 0;
                    continue;
                }
                double now = clock.Elapsed.TotalSeconds;
                if (!stepping && speed > 0)
                {
                    // Debt is capped so that a stalled machine slows down instead of bursting afterwards.
                    due = Math.Max(due, now - 0.25) + SimulationRun.TickSeconds / speed;
                    if (due - now > 0.001) await Task.Delay(TimeSpan.FromSeconds(due - now), stop).ConfigureAwait(false);
                }
                var sample = await session.StepAsync(stop).ConfigureAwait(false);
                if (sample is null)
                {
                    run.Terminal = session.Terminal ?? throw new InvalidDataException("The session ended without a closing record");
                    return Judge(run);
                }
                run.Append(sample);
                recorder?.Append(sample);
                if (sample.Detail?.Integrated is { } i) run.Session = run.Session! with { Evidence = session.Complete(SilSessionTrace.EvidenceOf(i)) };
                if (first)
                {
                    first = false;
                    if (session.Interactive) Advance(request.StartPaused ? SessionState.Paused : SessionState.Running);
                    (clock, due, windowStart) = (Stopwatch.StartNew(), 0, 0);
                    windowTicks = 0;
                }
                windowTicks++;
                now = clock.Elapsed.TotalSeconds;
                if (now - windowStart >= 0.5)
                {
                    MeasuredSpeed = windowTicks * SimulationRun.TickSeconds / (now - windowStart);
                    (windowStart, windowTicks) = (now, 0);
                }
                if (!session.Interactive) continue; // The Runtime decides when a batch ends.
                if (sample.Detail?.Task.Completed == true) { run.Outcome = SimulationOutcome.MissionCompleted; return (SessionState.Completed, "MISSION_COMPLETED"); }
                if (sample.Seconds >= Math.Clamp(request.MaxSimulatedSeconds, 1, SimulationRun.MaxObservations * SimulationRun.TickSeconds) - 1e-9)
                {
                    run.Outcome = SimulationOutcome.TimeLimit;
                    return (SessionState.TimedOut, "SIMULATED_TIME_LIMIT");
                }
            }
        }
        finally { session.PhaseChanged -= Follow; }
    }

    /// <summary>Repeats the verdict of the Runtime. An unknown one is not a success.</summary>
    private static (SessionState, string) Judge(SimulationRun run)
    {
        string status = run.Terminal!.Status;
        (run.Outcome, var state) = status switch
        {
            "MissionCompleted" => (SimulationOutcome.MissionCompleted, SessionState.Completed),
            "MissionTimeout" => (SimulationOutcome.TimeLimit, SessionState.TimedOut),
            "MissionAborted" => (SimulationOutcome.MissionAborted, SessionState.Aborted),
            "EnergyReserveReached" => (SimulationOutcome.MissionAborted, SessionState.Aborted),
            _ => (SimulationOutcome.MissionFailed, SessionState.Failed)
        };
        return (state, status);
    }

    /// <summary>Moves forward through the start of a session. It never leaves a stopping, paused or ended one.</summary>
    private void Advance(SessionState next)
    {
        lock (_sync)
        {
            if (_record is null || _record.State >= next || _record.State > SessionState.Running) return;
            _record = _record with { State = next };
        }
        StateChanged?.Invoke(Coarse(next));
    }

    private bool Exchange(SessionState from, SessionState to)
    {
        lock (_sync)
        {
            if (_record?.State != from) return false;
            _record = _record with { State = to };
        }
        StateChanged?.Invoke(Coarse(to));
        return true;
    }

    private void Wake() { if (_wake.CurrentCount == 0) _wake.Release(); }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        await StopAsync().ConfigureAwait(false);
        _stop?.Dispose();
        _wake.Dispose();
    }
}
