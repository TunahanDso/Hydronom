namespace Hydronom.Studio.Client.Simulation;

/// <summary>
/// Owns every session that this Studio started. Each one has its own Runtime process, its own recording folder and no network port,
/// so sessions do not see each other. Processes that Studio did not start are never touched.
/// </summary>
public sealed class SimulationSessionManager(Func<SessionRequest, string?, ISimulationSession> open) : IAsyncDisposable
{
    public const int MaxEnded = 50;
    /// <summary>A simulation at full speed occupies one core, and hydrust-host waits for it.</summary>
    public static readonly int MaxActive = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
    private readonly object _sync = new();
    private readonly List<SimulationController> _sessions = [];

    /// <summary>Raised on a worker thread.</summary>
    public event Action<SimulationController, SimulationState>? Changed;

    public IReadOnlyList<SimulationController> Sessions { get { lock (_sync) return [.. _sessions]; } }
    public int ActiveCount { get { lock (_sync) return _sessions.Count(s => s.IsActive); } }

    /// <summary>A controller that can start one session. It is listed once it has started.</summary>
    public SimulationController Create()
    {
        var session = new SimulationController(open);
        session.StateChanged += state => Changed?.Invoke(session, state);
        return session;
    }

    public void Start(SimulationController session, SessionRequest request)
    {
        lock (_sync)
        {
            if (_sessions.Count(s => s.IsActive) >= MaxActive) throw new InvalidOperationException(Localization.Localizer.Instance.Format("session.tooMany", MaxActive));
            session.Start(request);
            if (!_sessions.Contains(session)) _sessions.Add(session);
            while (_sessions.Count(s => !s.IsActive) > MaxEnded) _sessions.Remove(_sessions.First(s => !s.IsActive));
        }
    }

    public Task StopAllAsync() => Task.WhenAll(Sessions.Select(s => s.StopAsync()));

    public async ValueTask DisposeAsync() => await Task.WhenAll(Sessions.Select(s => s.DisposeAsync().AsTask())).ConfigureAwait(false);
}
