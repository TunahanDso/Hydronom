using System.Collections.Concurrent;

namespace Hydronom.Runtime.Lifecycle;

/// <summary>Owns one host run: critical services, cancellation and reverse-order resource cleanup.</summary>
/// <remarks>Registration is performed by the startup thread. Critical service tasks must honor cancellation.</remarks>
public sealed class RuntimeLifetime : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _services = new();
    private readonly List<(string Name, Func<ValueTask> Release)> _resources = new();
    private readonly ConcurrentQueue<string> _failures = new();
    private readonly object _gate = new();
    private Task? _stopTask;
    private bool _stopping;

    public RuntimeLifetime() => Token = _cts.Token;
    public CancellationToken Token { get; }
    public bool HasFailures => !_failures.IsEmpty;
    public IReadOnlyList<string> Failures => _failures.ToArray();

    public void ReportFailure(string name, Exception error)
    {
        _failures.Enqueue($"{name}: {error.GetType().Name}: {error.Message}");
    }

    public void RequestStop()
    {
        if (Token.IsCancellationRequested)
            return;
        try { _cts.Cancel(); }
        catch (Exception ex) { ReportFailure("cancellation", ex); }
    }

    public void RegisterCleanup(string name, Func<ValueTask> release)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(release);
        lock (_gate)
        {
            if (_stopping)
                throw new InvalidOperationException("Cannot register resources after shutdown begins.");
            _resources.Add((name, release));
        }
    }

    public void StartCritical(string name, Func<CancellationToken, Task> start)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(start);
        lock (_gate)
        {
            if (_stopping)
                throw new InvalidOperationException("Cannot start services after shutdown begins.");
            Token.ThrowIfCancellationRequested();
            Task service;
            try { service = start(Token); }
            catch (Exception ex)
            {
                ReportFailure(name, ex);
                RequestStop();
                throw;
            }

            _services.Add(ObserveAsync(name, service));
            // An immediate bind failure or unexpected service exit blocks startup.
            Token.ThrowIfCancellationRequested();
        }
    }

    private async Task ObserveAsync(string name, Task service)
    {
        try
        {
            await service.ConfigureAwait(false);
            if (!Token.IsCancellationRequested)
            {
                ReportFailure(name, new InvalidOperationException("Critical service stopped unexpectedly."));
                RequestStop();
            }
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ReportFailure(name, ex);
            RequestStop();
        }
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopTask is not null) return _stopTask;
            _stopping = true;
            return _stopTask = StopCoreAsync();
        }
    }

    private async Task StopCoreAsync()
    {
        RequestStop();
        try
        {
            await Task.WhenAll(_services).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportFailure("critical service shutdown", ex);
        }

        for (int i = _resources.Count - 1; i >= 0; i--)
        {
            var (name, release) = _resources[i];
            try
            {
                await release().AsTask().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReportFailure($"release {name}", ex);
            }
        }

        _cts.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
