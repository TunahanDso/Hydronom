using System.Net.Sockets;
using System.Threading.Channels;

namespace Hydronom.Runtime.Networking;

internal enum TcpPeerStopReason { Closed, Overflow, WriteTimeout, WriteError, InvalidInbound }

/// <summary>One owned writer and a bounded mailbox; overflow closes only this peer.</summary>
internal sealed class TcpEgressPeer : IDisposable
{
    private readonly object _gate = new();
    private readonly TcpClient _client;
    private readonly TcpJsonTransportLimits _limits;
    private readonly Action<TcpPeerStopReason> _onStop;
    private readonly Action _onWritten;
    private readonly CancellationTokenSource _stop;
    private readonly Channel<ReadOnlyMemory<byte>> _queue;
    private bool _closed;
    private int _pendingFrames;
    private int _pendingBytes;

    public TcpEgressPeer(TcpClient client, TcpJsonTransportLimits limits, CancellationToken token,
        Action<TcpPeerStopReason> onStop, Action onWritten)
    {
        _client = client;
        _limits = limits;
        _onStop = onStop;
        _onWritten = onWritten;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = _stop.Token;
        _queue = Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(limits.MaxPendingFrames)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
    }

    public CancellationToken Token { get; }

    // The memory is immutable by ownership: the server creates it once and never modifies it.
    public bool TryEnqueue(ReadOnlyMemory<byte> frame)
    {
        lock (_gate)
        {
            if (_closed || Token.IsCancellationRequested) return false;
            if (_pendingFrames >= _limits.MaxPendingFrames ||
                frame.Length > _limits.MaxPendingBytes - _pendingBytes ||
                !_queue.Writer.TryWrite(frame))
            {
                Stop(TcpPeerStopReason.Overflow);
                return false;
            }
            _pendingFrames++;
            _pendingBytes += frame.Length;
            return true;
        }
    }

    public async Task RunWriterAsync(NetworkStream stream)
    {
        try
        {
            await foreach (var frame in _queue.Reader.ReadAllAsync(Token).ConfigureAwait(false))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
                deadline.CancelAfter(_limits.WriteTimeoutMs);
                try
                {
                    await stream.WriteAsync(frame, deadline.Token).ConfigureAwait(false);
                    _onWritten();
                }
                catch (OperationCanceledException) when (!Token.IsCancellationRequested && deadline.IsCancellationRequested)
                {
                    Stop(TcpPeerStopReason.WriteTimeout);
                    return;
                }
                finally
                {
                    lock (_gate)
                    {
                        _pendingFrames--;
                        _pendingBytes -= frame.Length;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            Stop(TcpPeerStopReason.WriteError);
        }
        finally { Stop(TcpPeerStopReason.Closed); }
    }

    public void Stop(TcpPeerStopReason reason = TcpPeerStopReason.Closed)
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _queue.Writer.TryComplete();
            // Stop is serialized with Dispose and enqueuers, including stale broadcast snapshots.
            try { _stop.Cancel(); }
            finally
            {
                try { _client.Dispose(); }
                finally { _onStop(reason); }
            }
        }
    }

    // The session owner calls Dispose only after both reader and writer have finished.
    public void Dispose()
    {
        Stop();
        while (_queue.Reader.TryRead(out _)) { }
        _stop.Dispose();
    }
}
