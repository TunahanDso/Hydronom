using System;
using System.Collections.Generic;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L06 bounded stream framing (1-byte fragments, coalesced frames, oversize rejection,
/// disconnect reset, incomplete target never emitted) and dual-priority queue isolation tests.
/// </summary>
public sealed class HydroLinkBoundedTransportTests
{
    [Fact]
    public void BoundedStreamFramer_HandlesSingleByteFragmentsCoalescedFramesOversizeAndDisconnect()
    {
        var framer = new HydroLinkBoundedStreamFramerV2(maxPayloadBytes: 128);
        var frames = new List<HydroLinkDecodedFrameV2>();

        byte[] f1 = new byte[64];
        int n1 = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.SensorHealth, 1u, "health-ok"u8, f1);

        byte[] f2 = new byte[64];
        int n2 = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.MotionTargetAck, 2u, "ack-2"u8, f2);

        // 1. Corrupt garbage + 1-byte-at-a-time stream for f1
        framer.Feed(new byte[] { 0xFF, 0x00, 0x42 }, frames);
        for (int i = 0; i < n1 - 1; i++)
        {
            framer.Feed(f1.AsSpan(i, 1), frames);
            Assert.Empty(frames); // Incomplete frame NEVER emitted
        }
        framer.Feed(f1.AsSpan(n1 - 1, 1), frames);
        Assert.Single(frames);
        Assert.Equal(HydroLinkV2Kind.SensorHealth, frames[0].Kind);
        Assert.Equal(1u, frames[0].Sequence);

        // 2. Coalesced back-to-back f1 + f2 in a single chunk
        frames.Clear();
        byte[] coalesced = new byte[n1 + n2];
        Buffer.BlockCopy(f1, 0, coalesced, 0, n1);
        Buffer.BlockCopy(f2, 0, coalesced, n1, n2);
        framer.Feed(coalesced, frames);
        Assert.Equal(2, frames.Count);
        Assert.Equal(1u, frames[0].Sequence);
        Assert.Equal(2u, frames[1].Sequence);

        // 3. Oversize declared payload (999 > 128) rejected without exceeding fixed memory budget
        frames.Clear();
        byte[] oversize = { (byte)'H', (byte)'R', 2, (byte)HydroLinkV2Kind.Measurement, 3, 0, 0, 0, 0xE7, 0x03 };
        framer.Feed(oversize, frames);
        Assert.Empty(frames);
        Assert.Equal(1, framer.OversizeRejections);
        Assert.True(framer.CurrentBufferedBytes <= framer.MaxBufferCapacityBytes);

        // 4. Incomplete motion target followed by disconnect -> reset cleanly, NEVER emitted!
        byte[] partialTarget = new byte[n2 - 2];
        Buffer.BlockCopy(f2, 0, partialTarget, 0, partialTarget.Length);
        framer.Feed(partialTarget, frames);
        Assert.Empty(frames);
        framer.ResetOnDisconnect();
        Assert.Equal(0, framer.CurrentBufferedBytes);
    }

    [Fact]
    public void DualPriorityQueue_BulkTelemetryFloodNeverStarvesOrDropsSafetyAndHealth()
    {
        var queue = new HydroLinkDualPriorityQueueV2(controlCapacity: 4, bulkCapacity: 3);

        // Flood bulk telemetry beyond capacity -> bulk drops counted, memory bounded
        for (uint i = 0; i < 10; i++)
            queue.TryEnqueue(new HydroLinkDecodedFrameV2(HydroLinkV2Kind.Measurement, i, new byte[] { 1 }));

        Assert.Equal(3, queue.BulkCount);
        Assert.Equal(7, queue.BulkDropped);
        Assert.Equal(0, queue.ControlDropped);

        // High-priority health / cancel / ACK still admitted cleanly and dequeued FIRST
        Assert.True(queue.TryEnqueue(new HydroLinkDecodedFrameV2(HydroLinkV2Kind.SensorHealth, 900, new byte[] { 2 })));
        Assert.True(queue.TryEnqueue(new HydroLinkDecodedFrameV2(HydroLinkV2Kind.MotionTargetAck, 901, new byte[] { 3 })));

        Assert.True(queue.TryDequeue(out var first));
        Assert.Equal(HydroLinkV2Kind.SensorHealth, first!.Kind);
        Assert.True(queue.TryDequeue(out var second));
        Assert.Equal(HydroLinkV2Kind.MotionTargetAck, second!.Kind);
        Assert.True(queue.TryDequeue(out var third));
        Assert.Equal(HydroLinkV2Kind.Measurement, third!.Kind);
    }
}
