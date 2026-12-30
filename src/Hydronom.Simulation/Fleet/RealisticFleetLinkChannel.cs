using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

/// <summary>
/// P10 Section 7: Extended physically grounded link specification supporting baud rate, framing overhead,
/// Gilbert-Elliott burst loss, half-duplex transceiver contention, ACK/retry, and transmission energy.
/// </summary>
public sealed record RealisticLinkSpec(
    string Name,
    string Medium,                // "air" (RF/Wi-Fi/LoRa) or "water" (acoustic)
    double RangeM,
    double BaudRateBps,
    double PropagationSpeedMps,   // ~3e8 m/s (RF), ~1500 m/s (underwater acoustic)
    int FramingOverheadBytes,
    double BaseLatencyS,
    double JitterS,
    double BaseLossProb,
    double BurstEnterProb,        // Gilbert-Elliott Good -> Bad transition
    double BurstStayProb,         // Gilbert-Elliott Bad -> Bad persistence
    double BurstLossProb,         // Packet loss probability while in Bad burst state
    double DuplicateProb,
    double JoulesPerByte,
    bool IsHalfDuplex,
    double AckTimeoutS,
    int MaxRetries,
    int MaxQueueDepth = 32);

public sealed record RealisticLinkPacket(
    string MessageId,
    string From,
    string To,
    string Link,
    int Priority,          // 0 = Low/Verbose Telemetry, 1 = Normal, 2 = High/Control, 3 = Critical/Safety
    int PayloadBytes,
    string PayloadText,
    double OfferedAtS,
    bool RequiresAck = false,
    int Attempt = 1,
    bool IsAckFrame = false,
    string? AckForMessageId = null);

public sealed record RealisticLinkDelivery(
    RealisticLinkPacket Packet,
    string Receiver,
    double DeliveredAtS,
    double QueueDelayS,
    double TransmissionDurationS,
    double PropagationDelayS,
    bool IsDuplicate,
    bool WasOutOfOrder);

public sealed record RealisticLinkMetricsSnapshot(
    string LinkName,
    double BaudRateBps,
    long PacketsOffered,
    long PacketsTransmitted,
    long PacketsDelivered,
    long PayloadBytesDelivered,
    long ActualWireBytesTransmitted,
    double EffectiveGoodputBps,
    long LostIndependent,
    long LostBurst,
    long LostHalfDuplexBusy,
    long LostOutOfMediumOrRange,
    long QueueDropsLowPriorityShed,
    long DuplicatesDelivered,
    long OutOfOrderDeliveries,
    long AcksReceived,
    long RetriesScheduled,
    long ReconnectionCount,
    double MeanQueueDelayS,
    double MeanPropagationDelayS,
    double LinkQuality01,
    double TotalTransmissionEnergyJoules,
    double TotalTransmissionEnergyWh);

/// <summary>
/// P10 Section 7: Physically realistic multi-medium (RF + Underwater Acoustic) fleet channel.
///
/// Enforces:
/// - Strict medium physics: submerged nodes (z &lt; -0.35 m) CANNOT transmit or receive on air RF links!
///   They must use underwater acoustic links, surface to regain RF, or relay via a surface USV node.
/// - Real baud-rate serialization time, framing overhead, queue delay, and acoustic (~1500 m/s) propagation delay.
/// - Gilbert-Elliott burst loss + independent distance-dependent loss + duplicates + out-of-order arrivals.
/// - Half-duplex blocking: a node cannot receive while transmitting on the same half-duplex link.
/// - Automatic ACK &amp; bounded retry for reliable messages.
/// - Low-bandwidth priority shedding: drops low-priority verbose telemetry first while preserving critical traffic.
/// - Transmission energy accounting (Joules / Wh) and reconnection tracking.
/// </summary>
public sealed class RealisticFleetLinkChannel
{
    private readonly IReadOnlyDictionary<string, RealisticLinkSpec> _specs;
    private readonly Random _rng;
    private readonly Dictionary<string, (Vec3 Position, HashSet<string> Links, bool WasSubmerged)> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Node, string Link), QueueState> _txState = new();
    private readonly Dictionary<(string Node, string Link), double> _busyUntil = new();
    private readonly Dictionary<string, bool> _burstBadState = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingAckState> _pendingAcks = new(StringComparer.Ordinal);
    private readonly Dictionary<(string From, string To, string Link), double> _lastDeliveredSentS = new();
    private readonly List<InFlightItem> _inFlight = new();
    private readonly Dictionary<string, LinkAccumulator> _accum = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _energyJoulesByNode = new(StringComparer.Ordinal);

    private double _nowS;
    private double _startS;
    private bool _hasStarted;

    private sealed class QueueState
    {
        public double FreeAtS;
        public readonly List<RealisticLinkPacket> Queue = new();
    }

    private sealed record PendingAckState(RealisticLinkPacket Packet, double DeadlineS);

    private sealed record InFlightItem(
        RealisticLinkPacket Packet,
        string Receiver,
        double StartTxS,
        double EndTxS,
        double DeliverAtS,
        double QueueDelayS,
        double TxDurationS,
        double PropDelayS,
        bool IsDuplicate);

    private sealed class LinkAccumulator
    {
        public long Offered, Transmitted, Delivered, PayloadBytesDelivered, WireBytesTx;
        public long LostIndep, LostBurst, LostHalfDuplex, LostMediumOrRange, QueueDrops;
        public long Duplicates, OutOfOrder, Acks, Retries, Reconnections;
        public double SumQueueDelayS, SumPropDelayS, EnergyJ;
    }

    public RealisticFleetLinkChannel(IReadOnlyDictionary<string, RealisticLinkSpec> specs, int seed = 1337)
    {
        _specs = specs ?? throw new ArgumentNullException(nameof(specs));
        _rng = new Random(seed);
        foreach (var k in specs.Keys)
        {
            _accum[k] = new LinkAccumulator();
            _burstBadState[k] = false;
        }
    }

    public Dictionary<string, double> ExtraOutageLoss { get; } = new(StringComparer.Ordinal);

    public void PlaceNode(string nodeId, Vec3 position, IEnumerable<string> links)
    {
        bool nowSubmerged = position.Z < -0.35;
        var linkSet = new HashSet<string>(links, StringComparer.Ordinal);

        if (_nodes.TryGetValue(nodeId, out var prev))
        {
            // Detect surface reconnection for air links or dive reconnection for acoustic links
            if (prev.WasSubmerged && !nowSubmerged)
            {
                foreach (var l in linkSet)
                    if (_specs.TryGetValue(l, out var sp) && sp.Medium == "air")
                        _accum[l].Reconnections++;
            }
        }

        _nodes[nodeId] = (position, linkSet, nowSubmerged);
    }

    /// <summary>
    /// Strict physical medium boundary: air RF requires antenna above surface (z &gt;= -0.35 m);
    /// underwater acoustic requires transducer in water (z &lt;= 0.30 m).
    /// </summary>
    public bool CanUseLink(string nodeId, string linkName, out string blockReason)
    {
        if (!_specs.TryGetValue(linkName, out var spec))
        {
            blockReason = "UNKNOWN_LINK";
            return false;
        }
        if (!_nodes.TryGetValue(nodeId, out var node))
        {
            blockReason = "UNKNOWN_NODE";
            return false;
        }
        if (!node.Links.Contains(linkName))
        {
            blockReason = "LINK_NOT_INSTALLED_ON_VEHICLE";
            return false;
        }

        if (spec.Medium == "air" && node.Position.Z < -0.35)
        {
            blockReason = "RF_BLOCKED_SUBMERGED";
            return false;
        }
        if (spec.Medium == "water" && node.Position.Z > 0.30)
        {
            blockReason = "ACOUSTIC_BLOCKED_IN_AIR";
            return false;
        }

        blockReason = string.Empty;
        return true;
    }

    public bool Offer(RealisticLinkPacket packet, out string rejectReason)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (!_specs.TryGetValue(packet.Link, out var spec))
        {
            rejectReason = "UNKNOWN_LINK";
            return false;
        }

        if (!_hasStarted)
        {
            _startS = packet.OfferedAtS;
            _hasStarted = true;
        }

        var acc = _accum[packet.Link];
        acc.Offered++;

        if (!CanUseLink(packet.From, packet.Link, out rejectReason))
        {
            acc.LostMediumOrRange++;
            return false;
        }

        var key = (packet.From, packet.Link);
        if (!_txState.TryGetValue(key, out var qs))
            _txState[key] = qs = new QueueState { FreeAtS = _nowS };

        qs.Queue.Add(packet);
        if (qs.Queue.Count > Math.Max(1, spec.MaxQueueDepth))
        {
            // Low-bandwidth priority shedding: evict lowest priority, oldest packet first!
            var victim = qs.Queue.OrderBy(p => p.Priority).ThenBy(p => p.OfferedAtS).First();
            qs.Queue.Remove(victim);
            acc.QueueDrops++;
            if (ReferenceEquals(victim, packet))
            {
                rejectReason = "QUEUE_SHED_LOW_PRIORITY";
                return false;
            }
        }

        rejectReason = string.Empty;
        return true;
    }

    public IReadOnlyList<RealisticLinkDelivery> Advance(double nowS)
    {
        if (!_hasStarted)
        {
            _startS = nowS;
            _hasStarted = true;
        }

        // 1. Trigger retries for expired ACKs before scheduling transmissions
        foreach (var kv in _pendingAcks.ToArray())
        {
            if (nowS >= kv.Value.DeadlineS)
            {
                _pendingAcks.Remove(kv.Key);
                var pkt = kv.Value.Packet;
                var spec = _specs[pkt.Link];
                if (pkt.Attempt <= spec.MaxRetries)
                {
                    _accum[pkt.Link].Retries++;
                    var retry = pkt with { Attempt = pkt.Attempt + 1, OfferedAtS = nowS };
                    Offer(retry, out _);
                }
            }
        }

        // 2. Serialize queued packets according to real baud rate and priority order
        foreach (var key in _txState.Keys.OrderBy(k => k.Node, StringComparer.Ordinal).ThenBy(k => k.Link, StringComparer.Ordinal).ToArray())
        {
            var qs = _txState[key];
            qs.FreeAtS = Math.Max(qs.FreeAtS, _nowS);

            while (qs.Queue.Count > 0 && qs.FreeAtS <= nowS)
            {
                // Always serve highest-priority critical/safety packets first
                var next = qs.Queue.OrderByDescending(p => p.Priority).ThenBy(p => p.OfferedAtS).First();
                qs.Queue.Remove(next);
                double txStart = Math.Max(qs.FreeAtS, next.OfferedAtS);
                qs.FreeAtS = TransmitOne(next, txStart);
            }
        }

        _nowS = nowS;

        // 3. Deliver due in-flight frames
        var due = _inFlight
            .Where(x => x.DeliverAtS <= nowS)
            .OrderBy(x => x.DeliverAtS)
            .ThenBy(x => x.Packet.MessageId, StringComparer.Ordinal)
            .ToArray();

        if (due.Length == 0)
            return Array.Empty<RealisticLinkDelivery>();

        _inFlight.RemoveAll(x => x.DeliverAtS <= nowS);
        var delivered = new List<RealisticLinkDelivery>(due.Length);

        foreach (var item in due)
        {
            var spec = _specs[item.Packet.Link];
            var acc = _accum[item.Packet.Link];

            // Half-duplex check: if receiver was transmitting when this frame arrived, reception is blocked!
            if (spec.IsHalfDuplex &&
                _busyUntil.TryGetValue((item.Receiver, item.Packet.Link), out double rxBusyUntil) &&
                item.DeliverAtS < rxBusyUntil)
            {
                acc.LostHalfDuplex++;
                continue;
            }

            if (item.IsDuplicate)
            {
                acc.Duplicates++;
                delivered.Add(new RealisticLinkDelivery(item.Packet, item.Receiver, item.DeliverAtS, item.QueueDelayS, item.TxDurationS, item.PropDelayS, true, false));
                continue;
            }

            var ordKey = (item.Packet.From, item.Receiver, item.Packet.Link);
            bool outOfOrder = _lastDeliveredSentS.TryGetValue(ordKey, out double prevSent) && prevSent > item.Packet.OfferedAtS;
            if (outOfOrder) acc.OutOfOrder++;
            _lastDeliveredSentS[ordKey] = Math.Max(prevSent, item.Packet.OfferedAtS);

            acc.Delivered++;
            acc.PayloadBytesDelivered += item.Packet.PayloadBytes;
            acc.SumQueueDelayS += item.QueueDelayS;
            acc.SumPropDelayS += item.PropDelayS;

            if (item.Packet.IsAckFrame && item.Packet.AckForMessageId is { } ackedId)
            {
                acc.Acks++;
                _pendingAcks.Remove(ackedId);
            }
            else if (item.Packet.RequiresAck && string.Equals(item.Receiver, item.Packet.To, StringComparison.Ordinal))
            {
                // Auto-queue tiny half-duplex ACK back to sender
                var ackPkt = new RealisticLinkPacket(
                    MessageId: $"ack:{item.Packet.MessageId}:{item.Packet.Attempt}",
                    From: item.Receiver,
                    To: item.Packet.From,
                    Link: item.Packet.Link,
                    Priority: Math.Max(2, item.Packet.Priority),
                    PayloadBytes: 12,
                    PayloadText: $"ACK:{item.Packet.MessageId}",
                    OfferedAtS: item.DeliverAtS + 0.005,
                    RequiresAck: false,
                    IsAckFrame: true,
                    AckForMessageId: item.Packet.MessageId);
                Offer(ackPkt, out _);
            }

            delivered.Add(new RealisticLinkDelivery(item.Packet, item.Receiver, item.DeliverAtS, item.QueueDelayS, item.TxDurationS, item.PropDelayS, false, outOfOrder));
        }

        return delivered;
    }

    private double TransmitOne(RealisticLinkPacket pkt, double startTxS)
    {
        var spec = _specs[pkt.Link];
        var acc = _accum[pkt.Link];

        int wireBytes = Math.Max(1, pkt.PayloadBytes + Math.Max(0, spec.FramingOverheadBytes));
        double txDurationS = (wireBytes * 8.0) / Math.Max(1.0, spec.BaudRateBps);
        double endTxS = startTxS + txDurationS;
        double queueDelayS = Math.Max(0.0, startTxS - pkt.OfferedAtS);

        acc.Transmitted++;
        acc.WireBytesTx += wireBytes;
        double txEnergyJ = wireBytes * Math.Max(0.0, spec.JoulesPerByte);
        acc.EnergyJ += txEnergyJ;
        _energyJoulesByNode[pkt.From] = _energyJoulesByNode.GetValueOrDefault(pkt.From) + txEnergyJ;

        if (spec.IsHalfDuplex)
            _busyUntil[(pkt.From, pkt.Link)] = endTxS;

        if (pkt.RequiresAck && !pkt.IsAckFrame && !_pendingAcks.ContainsKey(pkt.MessageId))
            _pendingAcks[pkt.MessageId] = new PendingAckState(pkt, endTxS + Math.Max(0.05, spec.AckTimeoutS));

        // Update Gilbert-Elliott burst state for this link
        bool inBurst = _burstBadState[pkt.Link];
        inBurst = inBurst
            ? _rng.NextDouble() < spec.BurstStayProb
            : _rng.NextDouble() < spec.BurstEnterProb;
        _burstBadState[pkt.Link] = inBurst;

        var fromPos = _nodes[pkt.From].Position;
        foreach (var (rxId, rxNode) in _nodes.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            if (rxId == pkt.From) continue;
            if (!CanUseLink(rxId, pkt.Link, out _))
            {
                if (rxId == pkt.To) acc.LostMediumOrRange++;
                continue;
            }

            double distM = (rxNode.Position - fromPos).Length;
            if (distM > spec.RangeM)
            {
                if (rxId == pkt.To || pkt.To == "BROADCAST") acc.LostMediumOrRange++;
                continue;
            }

            double extraLoss = Math.Max(
                ExtraOutageLoss.GetValueOrDefault(pkt.Link),
                Math.Max(ExtraOutageLoss.GetValueOrDefault($"{pkt.Link}/{rxId}"),
                         ExtraOutageLoss.GetValueOrDefault($"{pkt.Link}/{pkt.From}")));

            double distLoss = Math.Min(1.0, Math.Pow(distM / Math.Max(1.0, spec.RangeM), 4.0));
            double indepLoss = 1.0 - (1.0 - spec.BaseLossProb) * (1.0 - distLoss) * (1.0 - extraLoss);

            if (inBurst && _rng.NextDouble() < spec.BurstLossProb)
            {
                if (rxId == pkt.To || pkt.To == "BROADCAST") acc.LostBurst++;
                continue;
            }

            if (_rng.NextDouble() < indepLoss)
            {
                if (rxId == pkt.To || pkt.To == "BROADCAST") acc.LostIndep++;
                continue;
            }

            double propDelayS = distM / Math.Max(1.0, spec.PropagationSpeedMps);
            double jitterS = spec.JitterS > 0.0 ? -Math.Log(Math.Max(1e-9, 1.0 - _rng.NextDouble())) * spec.JitterS : 0.0;
            double deliverAtS = endTxS + propDelayS + spec.BaseLatencyS + jitterS;

            _inFlight.Add(new InFlightItem(pkt, rxId, startTxS, endTxS, deliverAtS, queueDelayS, txDurationS, propDelayS, false));

            if (spec.DuplicateProb > 0.0 && _rng.NextDouble() < spec.DuplicateProb)
            {
                double dupOffset = 0.05 + _rng.NextDouble() * 0.25;
                _inFlight.Add(new InFlightItem(pkt, rxId, startTxS, endTxS, deliverAtS + dupOffset, queueDelayS, txDurationS, propDelayS, true));
            }
        }

        return endTxS;
    }

    public double GetNodeTransmissionEnergyJoules(string nodeId) =>
        _energyJoulesByNode.GetValueOrDefault(nodeId);

    public RealisticLinkMetricsSnapshot GetMetrics(string linkName)
    {
        var spec = _specs[linkName];
        var a = _accum[linkName];
        double elapsedS = Math.Max(1e-3, _nowS - _startS);
        double goodputBps = (a.PayloadBytesDelivered * 8.0) / elapsedS;
        long totalAttempts = a.Delivered + a.LostIndep + a.LostBurst + a.LostHalfDuplex + a.LostMediumOrRange;
        double quality = totalAttempts > 0 ? Math.Clamp((double)a.Delivered / totalAttempts, 0.0, 1.0) : 1.0;

        return new RealisticLinkMetricsSnapshot(
            LinkName: linkName,
            BaudRateBps: spec.BaudRateBps,
            PacketsOffered: a.Offered,
            PacketsTransmitted: a.Transmitted,
            PacketsDelivered: a.Delivered,
            PayloadBytesDelivered: a.PayloadBytesDelivered,
            ActualWireBytesTransmitted: a.WireBytesTx,
            EffectiveGoodputBps: goodputBps,
            LostIndependent: a.LostIndep,
            LostBurst: a.LostBurst,
            LostHalfDuplexBusy: a.LostHalfDuplex,
            LostOutOfMediumOrRange: a.LostMediumOrRange,
            QueueDropsLowPriorityShed: a.QueueDrops,
            DuplicatesDelivered: a.Duplicates,
            OutOfOrderDeliveries: a.OutOfOrder,
            AcksReceived: a.Acks,
            RetriesScheduled: a.Retries,
            ReconnectionCount: a.Reconnections,
            MeanQueueDelayS: a.Delivered > 0 ? a.SumQueueDelayS / a.Delivered : 0.0,
            MeanPropagationDelayS: a.Delivered > 0 ? a.SumPropDelayS / a.Delivered : 0.0,
            LinkQuality01: quality,
            TotalTransmissionEnergyJoules: a.EnergyJ,
            TotalTransmissionEnergyWh: a.EnergyJ / 3600.0);
    }
}
