using System.Net.Sockets;

namespace Hydronom.Runtime.Lifecycle;

/// <summary>Single accept loop owns its connections until their handlers finish.</summary>
internal sealed class TcpClientSessions : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop;
    private readonly List<(TcpClient Client, Task Handler)> _sessions = new();
    private readonly string _name;

    public TcpClientSessions(string name, CancellationToken token)
    {
        _name = name;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    }

    public CancellationToken Token => _stop.Token;

    // Only the accept loop accesses this list.
    public int ActiveCount
    {
        get
        {
            _sessions.RemoveAll(session => session.Handler.IsCompleted);
            return _sessions.Count;
        }
    }

    public void Start(TcpClient client, Func<TcpClient, CancellationToken, Task> handler)
    {
        // Every completed task has already had its outcome handled in RunAsync.
        _sessions.RemoveAll(session => session.Handler.IsCompleted);
        _sessions.Add((client, RunAsync(client, handler)));
    }

    private async Task RunAsync(TcpClient client, Func<TcpClient, CancellationToken, Task> handler)
    {
        using (client)
        {
            try { await handler(client, Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
            catch (IOException) when (Token.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (Token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[{_name}] Client session failed: {ex.Message}");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _stop.Cancel();
            foreach (var session in _sessions)
                session.Client.Dispose();
            await Task.WhenAll(_sessions.Select(x => x.Handler)).ConfigureAwait(false);
        }
        finally
        {
            _sessions.Clear();
            _stop.Dispose();
        }
    }
}
