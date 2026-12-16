namespace Hydronom.Runtime.Networking;

/// <summary>Application-level bounds for one UTF-8 NDJSON TCP listener.
/// MaxFrameBytes includes the terminating LF; PendingBytes includes the frame in flight.</summary>
public sealed record TcpJsonTransportLimits(
    int MaxPeers = 16,
    int MaxFrameBytes = 1024 * 1024,
    int MaxPendingFrames = 64,
    int MaxPendingBytes = 4 * 1024 * 1024,
    int WriteTimeoutMs = 2000)
{
    internal void Validate()
    {
        if (MaxPeers <= 0) throw new ArgumentOutOfRangeException(nameof(MaxPeers));
        if (MaxFrameBytes < 2) throw new ArgumentOutOfRangeException(nameof(MaxFrameBytes));
        if (MaxPendingFrames <= 0) throw new ArgumentOutOfRangeException(nameof(MaxPendingFrames));
        if (MaxPendingBytes < MaxFrameBytes) throw new ArgumentOutOfRangeException(nameof(MaxPendingBytes));
        if (WriteTimeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(WriteTimeoutMs));
    }
}

/// <summary>Local transport counters, not remote delivery acknowledgements.</summary>
public readonly record struct TcpJsonTransportSnapshot(
    int RegisteredPeers,
    long RejectedConnections,
    long OverflowDisconnects,
    long WriteTimeoutDisconnects,
    long InvalidInboundDisconnects,
    long RejectedOutboundFrames,
    long WrittenFrames);
