using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Hydronom.Contracts;

namespace Hydronom.FleetSim;

/// <summary>
/// Offers the state of the operation to a Gateway on this computer as JSON lines. A reader that is slow or gone gets fewer lines;
/// the simulation never waits for it.
/// </summary>
internal sealed class FleetPublisher : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<TcpClient, Channel<byte[]>> _readers = new();
    private long _last;

    public FleetPublisher(int port)
    {
        _listener = new(IPAddress.Loopback, port);
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Sends at most five states a second.</summary>
    public void Offer(FleetRun run, bool always = false)
    {
        if (_readers.IsEmpty || !always && System.Diagnostics.Stopwatch.GetElapsedTime(_last).TotalSeconds < 0.2) return;
        _last = System.Diagnostics.Stopwatch.GetTimestamp();
        byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(run.Status()) + "\n");
        foreach (var queue in _readers.Values) queue.Writer.TryWrite(line);
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2) { FullMode = BoundedChannelFullMode.DropOldest });
                _readers[client] = queue;
                _ = SendAsync(client, queue.Reader);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task SendAsync(TcpClient client, ChannelReader<byte[]> lines)
    {
        try
        {
            await foreach (byte[] line in lines.ReadAllAsync(_stop.Token)) await client.GetStream().WriteAsync(line, _stop.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        finally
        {
            _readers.TryRemove(client, out _);
            client.Dispose();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
