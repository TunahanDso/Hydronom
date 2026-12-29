using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Hydronom.Contracts;

public enum HydroLinkChannelPriority : byte
{
    ControlAndSafety = 0, // Health, Heartbeat, Cancel/E-Stop, MotionTargetAck
    BulkTelemetry = 1     // High-rate measurements, large scan chunks
}

public sealed record HydroLinkDecodedFrameV2(
    HydroLinkV2Kind Kind,
    uint Sequence,
    byte[] Payload);

public sealed record HydroLinkTransportCounters(
    long CompletedFrames,
    long OversizeRejections,
    long BadCrcRejections,
    long ResyncBytesDiscarded,
    long ControlDropped,
    long BulkDropped);

/// <summary>
/// HYD-L06 bounded stream-oriented HR/2 frame extractor.
/// Handles 1-byte-at-a-time fragments, coalesced back-to-back frames, corrupt magic resync,
/// oversize payload rejection, and clean disconnect reset without ever exceeding its fixed memory budget.
/// An incomplete frame/target is NEVER emitted.
/// </summary>
public sealed class HydroLinkBoundedStreamFramerV2
{
    private readonly byte[] _buffer;
    private readonly int _maxPayloadBytes;
    private int _bufferedLen;

    private long _completedFrames;
    private long _oversizeRejections;
    private long _badCrcRejections;
    private long _resyncBytesDiscarded;

    public HydroLinkBoundedStreamFramerV2(int maxPayloadBytes = HydroLinkHandshakeV2.MaxPayloadBytes)
    {
        if (maxPayloadBytes <= 0 || maxPayloadBytes > HydroLinkHandshakeV2.MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));

        _maxPayloadBytes = maxPayloadBytes;
        // Fixed bounded buffer: exactly 2x max frame size so memory budget is strictly capped.
        _buffer = new byte[(HydroLinkHandshakeV2.HeaderLength + maxPayloadBytes + 2) * 2];
    }

    public int MaxBufferCapacityBytes => _buffer.Length;
    public int CurrentBufferedBytes => _bufferedLen;
    public long CompletedFrames => _completedFrames;
    public long OversizeRejections => _oversizeRejections;
    public long BadCrcRejections => _badCrcRejections;
    public long ResyncBytesDiscarded => _resyncBytesDiscarded;

    public void ResetOnDisconnect()
    {
        _bufferedLen = 0;
    }

    /// <summary>
    /// Feeds arbitrary stream bytes (from 1 byte to multiple coalesced frames) and appends all
    /// completely validated CRC-checked HR/2 frames to <paramref name="output"/>.
    /// </summary>
    public void Feed(ReadOnlySpan<byte> incoming, List<HydroLinkDecodedFrameV2> output)
    {
        ArgumentNullException.ThrowIfNull(output);

        int inputOffset = 0;
        while (inputOffset < incoming.Length)
        {
            int freeSpace = _buffer.Length - _bufferedLen;
            if (freeSpace == 0)
            {
                // Bounded buffer full without forming a valid frame -> discard oldest byte to resync
                ConsumePrefix(1);
                _resyncBytesDiscarded++;
                freeSpace = _buffer.Length - _bufferedLen;
            }

            int copyLen = Math.Min(freeSpace, incoming.Length - inputOffset);
            incoming.Slice(inputOffset, copyLen).CopyTo(_buffer.AsSpan(_bufferedLen, copyLen));
            _bufferedLen += copyLen;
            inputOffset += copyLen;

            DrainCompleteFrames(output);
        }
    }

    private void DrainCompleteFrames(List<HydroLinkDecodedFrameV2> output)
    {
        while (_bufferedLen > 0)
        {
            // Align to "HR" magic
            if (_buffer[0] != (byte)'H')
            {
                int nextH = Array.IndexOf(_buffer, (byte)'H', 1, _bufferedLen - 1);
                int drop = nextH < 0 ? _bufferedLen : nextH;
                ConsumePrefix(drop);
                _resyncBytesDiscarded += drop;
                continue;
            }

            if (_bufferedLen < 2)
                return;

            if (_buffer[1] != (byte)'R')
            {
                ConsumePrefix(1);
                _resyncBytesDiscarded++;
                continue;
            }

            if (_bufferedLen < HydroLinkHandshakeV2.HeaderLength)
                return;

            byte version = _buffer[2];
            byte rawKind = _buffer[3];
            int declaredLen = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(8, 2));

            if (version != (byte)HydroLinkProtocolVersion.Hr2HydroLink ||
                !Enum.IsDefined(typeof(HydroLinkV2Kind), rawKind))
            {
                ConsumePrefix(2);
                _resyncBytesDiscarded += 2;
                continue;
            }

            if (declaredLen > _maxPayloadBytes)
            {
                _oversizeRejections++;
                ConsumePrefix(2);
                _resyncBytesDiscarded += 2;
                continue;
            }

            int totalFrameLen = HydroLinkHandshakeV2.HeaderLength + declaredLen + 2;
            if (_bufferedLen < totalFrameLen)
                return; // Incomplete frame -> wait for remaining bytes, NEVER emit partial!

            var frameSpan = _buffer.AsSpan(0, totalFrameLen);
            if (HydroLinkHandshakeV2.TryDecodeFrame(frameSpan, out var kind, out var seq, out var payload, out var status) &&
                status == HydroLinkFrameStatus.Complete)
            {
                output.Add(new HydroLinkDecodedFrameV2(kind, seq, payload.ToArray()));
                _completedFrames++;
                ConsumePrefix(totalFrameLen);
            }
            else
            {
                if (status == HydroLinkFrameStatus.BadCrc)
                    _badCrcRejections++;
                ConsumePrefix(2);
                _resyncBytesDiscarded += 2;
            }
        }
    }

    private void ConsumePrefix(int count)
    {
        if (count >= _bufferedLen)
        {
            _bufferedLen = 0;
            return;
        }
        int remaining = _bufferedLen - count;
        Buffer.BlockCopy(_buffer, count, _buffer, 0, remaining);
        _bufferedLen = remaining;
    }
}

/// <summary>
/// HYD-L06 bounded dual-priority queue isolating safety/health/cancel frames from high-volume
/// bulk telemetry so bulk floods can never starve or evict critical control/health signals.
/// </summary>
public sealed class HydroLinkDualPriorityQueueV2
{
    private readonly Queue<HydroLinkDecodedFrameV2> _controlQueue;
    private readonly Queue<HydroLinkDecodedFrameV2> _bulkQueue;
    private readonly int _controlCapacity;
    private readonly int _bulkCapacity;

    private long _controlDropped;
    private long _bulkDropped;

    public HydroLinkDualPriorityQueueV2(int controlCapacity = 32, int bulkCapacity = 64)
    {
        if (controlCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(controlCapacity));
        if (bulkCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(bulkCapacity));

        _controlCapacity = controlCapacity;
        _bulkCapacity = bulkCapacity;
        _controlQueue = new Queue<HydroLinkDecodedFrameV2>(controlCapacity);
        _bulkQueue = new Queue<HydroLinkDecodedFrameV2>(bulkCapacity);
    }

    public int ControlCount => _controlQueue.Count;
    public int BulkCount => _bulkQueue.Count;
    public long ControlDropped => _controlDropped;
    public long BulkDropped => _bulkDropped;

    public static HydroLinkChannelPriority Classify(HydroLinkV2Kind kind) => kind switch
    {
        HydroLinkV2Kind.SessionHello or
        HydroLinkV2Kind.SessionAck or
        HydroLinkV2Kind.SensorHealth or
        HydroLinkV2Kind.ActuatorHealth or
        HydroLinkV2Kind.MotionTarget or
        HydroLinkV2Kind.MotionTargetAck => HydroLinkChannelPriority.ControlAndSafety,
        _ => HydroLinkChannelPriority.BulkTelemetry
    };

    public bool TryEnqueue(HydroLinkDecodedFrameV2 frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var priority = Classify(frame.Kind);
        if (priority == HydroLinkChannelPriority.ControlAndSafety)
        {
            if (_controlQueue.Count >= _controlCapacity)
            {
                _controlDropped++;
                return false;
            }
            _controlQueue.Enqueue(frame);
            return true;
        }

        if (_bulkQueue.Count >= _bulkCapacity)
        {
            _bulkDropped++;
            return false;
        }
        _bulkQueue.Enqueue(frame);
        return true;
    }

    /// <summary>
    /// Always drains Control/Safety priority before Bulk telemetry.
    /// </summary>
    public bool TryDequeue(out HydroLinkDecodedFrameV2? frame)
    {
        if (_controlQueue.Count > 0)
        {
            frame = _controlQueue.Dequeue();
            return true;
        }
        if (_bulkQueue.Count > 0)
        {
            frame = _bulkQueue.Dequeue();
            return true;
        }
        frame = null;
        return false;
    }
}
