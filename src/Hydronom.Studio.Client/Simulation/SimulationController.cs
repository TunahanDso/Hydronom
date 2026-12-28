using System.Diagnostics;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Simulation;

public enum SimulationState { Idle, Starting, Running, Paused, Finished, Failed }

public interface ISimulationSession : IAsyncDisposable
{
    Task<SilObservationV1> StepAsync(CancellationToken ct);
}

/// <summary>
/// Drives one isolated Runtime process at a chosen real-time factor. It only asks for ticks and records what comes
/// back; dynamics, sensing and decisions stay in the Runtime.
/// </summary>
public sealed class SimulationController : IAsyncDisposable
{
    public const double MaximumSpeed = 0; // no pacing

    private readonly Func<SilMissionV2, ISimulationSession> _open;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly object _sync = new();
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private SimulationState _state;
    private int _pendingSteps;
    private double _speed = 1;

    public SimulationController(Func<SilMissionV2, ISimulationSession> open) => _open = open ?? throw new ArgumentNullException(nameof(open));

    public SimulationController(string runtimeDll) : this(mission => new SilRouteSession(runtimeDll, mission)) { }

    /// <summary>Raised on a worker thread.</summary>
    public event Action<SimulationState>? StateChanged;

    public SimulationRun? Run { get; private set; }
    public SimulationState State { get { lock (_sync) return _state; } }
    public bool IsActive => State is SimulationState.Starting or SimulationState.Running or SimulationState.Paused;
    /// <summary>Ticks per wall second achieved recently, multiplied by the tick length.</summary>
    public double MeasuredSpeed { get; private set; }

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

    public void Start(SilMissionV2 mission, double collisionRadiusM, double maxSimulatedSeconds = 600, bool startPaused = false, IReadOnlyList<WorldObject>? world = null)
    {
        if (!mission.IsValid()) throw new InvalidDataException("Invalid SIL mission");
        lock (_sync)
        {
            if (_state is SimulationState.Starting or SimulationState.Running or SimulationState.Paused) throw new InvalidOperationException("A simulation is already active");
            _pendingSteps = 0;
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            Run = new SimulationRun(mission, collisionRadiusM, DateTimeOffset.UtcNow) { World = world ?? [] };
            _state = SimulationState.Starting;
            var (run, stop) = (Run, _stop.Token);
            _loop = Task.Run(() => LoopAsync(run, Math.Clamp(maxSimulatedSeconds, 1, SimulationRun.MaxObservations * SimulationRun.TickSeconds), startPaused, stop));
        }
        StateChanged?.Invoke(SimulationState.Starting);
    }

    public void Pause() { if (Exchange(SimulationState.Running, SimulationState.Paused)) StateChanged?.Invoke(SimulationState.Paused); }

    public void Resume()
    {
        if (!Exchange(SimulationState.Paused, SimulationState.Running)) return;
        Wake();
        StateChanged?.Invoke(SimulationState.Running);
    }

    /// <summary>Advances exactly one tick. A running simulation is paused first.</summary>
    public void Step()
    {
        Pause();
        lock (_sync)
        {
            if (_state != SimulationState.Paused) return;
            _pendingSteps++;
        }
        Wake();
    }

    public async Task StopAsync()
    {
        Task loop;
        lock (_sync) { _stop?.Cancel(); loop = _loop; }
        await loop.ConfigureAwait(false);
    }

    private async Task LoopAsync(SimulationRun run, double limit, bool startPaused, CancellationToken stop)
    {
        var final = SimulationState.Finished;
        try
        {
            await using var session = _open(run.Mission);
            run.Append(await session.StepAsync(stop).ConfigureAwait(false));
            if (Exchange(SimulationState.Starting, startPaused ? SimulationState.Paused : SimulationState.Running))
                StateChanged?.Invoke(State);
            var clock = Stopwatch.StartNew();
            double due = 0, windowStart = 0;
            int windowTicks = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                bool paused, stepping;
                double speed;
                lock (_sync)
                {
                    paused = _state == SimulationState.Paused;
                    stepping = paused && _pendingSteps > 0;
                    if (stepping) _pendingSteps--;
                    speed = _speed;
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
                run.Append(sample);
                windowTicks++;
                now = clock.Elapsed.TotalSeconds;
                if (now - windowStart >= 0.5)
                {
                    MeasuredSpeed = windowTicks * SimulationRun.TickSeconds / (now - windowStart);
                    (windowStart, windowTicks) = (now, 0);
                }
                if (sample.Detail?.Task.Completed == true) { run.Outcome = SimulationOutcome.MissionCompleted; break; }
                if (sample.Seconds >= limit - 1e-9) { run.Outcome = SimulationOutcome.TimeLimit; break; }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { run.Outcome = SimulationOutcome.StoppedByOperator; }
        catch (Exception e)
        {
            run.Outcome = SimulationOutcome.RuntimeFailure;
            run.Error = e.Message;
            final = SimulationState.Failed;
        }
        MeasuredSpeed = 0;
        lock (_sync) _state = final;
        StateChanged?.Invoke(final);
    }

    private bool Exchange(SimulationState from, SimulationState to)
    {
        lock (_sync)
        {
            if (_state != from) return false;
            _state = to;
            return true;
        }
    }

    private void Wake() { if (_wake.CurrentCount == 0) _wake.Release(); }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop?.Dispose();
        _wake.Dispose();
    }
}
