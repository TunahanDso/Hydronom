using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

/// <summary>
/// P10.2 Section 9: Layer-clean link telemetry snapshot produced by <see cref="FleetChannelBridgeAdapter"/>
/// carrying all 9 required communication metrics without adding a Contracts dependency to Simulation.
/// </summary>
public sealed record FleetLinkTelemetrySnapshot(
    string LinkName,
    string Medium,
    string SupportStatus,
    bool IsActive,
    bool IsDegraded,
    double LatencyMs,
    double PacketLossRate,
    double BandwidthBps,
    double EffectiveGoodputBps,
    double JitterMs,
    int QueueDepth,
    long ReconnectCount,
    string HealthState,
    double EnergyConsumedWh,
    DateTimeOffset? LastSuccessUtc,
    string? LastError = null);

/// <summary>
/// P10.2 Section 9: Unified communication medium support inventory entry (10 required media).
/// </summary>
public sealed record CommunicationMediumSupportEntry(
    string MediumName,
    string SupportLevel,
    string CodePath,
    string VerificationBasis,
    bool SupportsPhysicalHardwareToday);

/// <summary>
/// P10.2 Section 9: Clean adapter bridging existing FleetSim <see cref="FleetLinkSpec"/> / <see cref="FleetFrame"/>
/// contracts with <see cref="RealisticFleetLinkChannel"/> WITHOUT modifying P11's <see cref="FleetChannel"/> file.
/// Prevents two disconnected communication simulations while preserving P11's paired experimental methodology.
/// </summary>
public sealed class FleetChannelBridgeAdapter
{
    private readonly RealisticFleetLinkChannel _realistic;
    private readonly IReadOnlyDictionary<string, RealisticLinkSpec> _specs;
    private readonly Dictionary<string, DateTimeOffset> _lastSuccessByLink = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _lastErrorByLink = new(StringComparer.Ordinal);

    public FleetChannelBridgeAdapter(IReadOnlyDictionary<string, FleetLinkSpec> fleetLinkSpecs, int seed = 1337)
    {
        ArgumentNullException.ThrowIfNull(fleetLinkSpecs);
        var converted = new Dictionary<string, RealisticLinkSpec>(StringComparer.Ordinal);
        foreach (var (name, spec) in fleetLinkSpecs)
            converted[name] = ConvertFromFleetLinkSpec(name, spec);

        _specs = converted;
        _realistic = new RealisticFleetLinkChannel(converted, seed);
    }

    public RealisticFleetLinkChannel InnerChannel => _realistic;

    public static RealisticLinkSpec ConvertFromFleetLinkSpec(string name, FleetLinkSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        bool isAcoustic = string.Equals(spec.Medium, "water", StringComparison.OrdinalIgnoreCase);
        return new RealisticLinkSpec(
            Name: name,
            Medium: spec.Medium,
            RangeM: spec.RangeM,
            BaudRateBps: spec.BitsPerSecond,
            PropagationSpeedMps: spec.PropagationMps,
            FramingOverheadBytes: isAcoustic ? 18 : 24,
            BaseLatencyS: spec.BaseLatencyS,
            JitterS: spec.JitterS,
            BaseLossProb: spec.BaseLoss,
            BurstEnterProb: isAcoustic ? 0.08 : 0.04,
            BurstStayProb: isAcoustic ? 0.45 : 0.35,
            BurstLossProb: isAcoustic ? 0.85 : 0.80,
            DuplicateProb: spec.DuplicateShare,
            JoulesPerByte: spec.JoulesPerByte,
            IsHalfDuplex: true,
            AckTimeoutS: isAcoustic ? 3.0 : 0.45,
            MaxRetries: 2,
            MaxQueueDepth: 40);
    }

    public void Place(string nodeId, Vec3 position, IEnumerable<string> links) =>
        _realistic.PlaceNode(nodeId, position, links);

    public bool SendFleetFrame(FleetFrame frame, bool requiresAck = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var pkt = new RealisticLinkPacket(
            MessageId: frame.MessageId,
            From: frame.From,
            To: frame.To,
            Link: frame.Link,
            Priority: frame.Priority,
            PayloadBytes: frame.Bytes,
            PayloadText: frame.Text,
            OfferedAtS: frame.SentS,
            RequiresAck: requiresAck);

        bool ok = _realistic.Offer(pkt, out var reason);
        if (!ok)
            _lastErrorByLink[frame.Link] = reason;
        return ok;
    }

    public IReadOnlyList<FleetDelivery> AdvanceAsFleetDeliveries(double nowS, DateTimeOffset wallUtc)
    {
        var deliveries = _realistic.Advance(nowS);
        var result = new List<FleetDelivery>(deliveries.Count);
        foreach (var d in deliveries)
        {
            if (d.Packet.IsAckFrame)
                continue;
            _lastSuccessByLink[d.Packet.Link] = wallUtc;
            _lastErrorByLink[d.Packet.Link] = null;
            var frame = new FleetFrame(
                From: d.Packet.From,
                To: d.Packet.To,
                Link: d.Packet.Link,
                Priority: d.Packet.Priority,
                Bytes: d.Packet.PayloadBytes,
                Text: d.Packet.PayloadText,
                SentS: d.Packet.OfferedAtS,
                MessageId: d.Packet.MessageId,
                Type: "BridgedFrame");
            result.Add(new FleetDelivery(frame, d.Receiver, d.DeliveredAtS, d.IsDuplicate));
        }
        return result;
    }

    /// <summary>
    /// Projects all active simulated links into <see cref="FleetLinkTelemetrySnapshot"/> records
    /// with all 9 required P10.2 Section 9 metrics (mappable 1-to-1 into HardwareCommLinkTelemetryV1).
    /// </summary>
    public IReadOnlyList<FleetLinkTelemetrySnapshot> ProjectLinkTelemetry()
    {
        var list = new List<FleetLinkTelemetrySnapshot>(_specs.Count);
        foreach (var (name, spec) in _specs)
        {
            var m = _realistic.GetMetrics(name);
            long totalLoss = m.LostIndependent + m.LostBurst + m.LostHalfDuplexBusy + m.LostOutOfMediumOrRange + m.QueueDropsLowPriorityShed;
            long denom = Math.Max(1, m.PacketsOffered);
            double lossRate = Math.Clamp((double)totalLoss / denom, 0.0, 1.0);
            double latencyMs = (m.MeanQueueDelayS + m.MeanPropagationDelayS + spec.BaseLatencyS) * 1000.0;
            bool degraded = lossRate >= 0.15 || m.LinkQuality01 < 0.70 || m.QueueDropsLowPriorityShed > 0;
            bool active = m.PacketsDelivered > 0 || m.PacketsTransmitted > 0;
            string health = !active ? "Idle" : degraded ? "Degraded" : "Healthy";

            list.Add(new FleetLinkTelemetrySnapshot(
                LinkName: name,
                Medium: spec.Medium,
                SupportStatus: "SIMULATION",
                IsActive: active,
                IsDegraded: degraded,
                LatencyMs: Math.Max(0.0, latencyMs),
                PacketLossRate: lossRate,
                BandwidthBps: spec.BaudRateBps,
                EffectiveGoodputBps: Math.Max(0.0, m.EffectiveGoodputBps),
                JitterMs: Math.Max(0.0, spec.JitterS * 1000.0),
                QueueDepth: (int)Math.Min(int.MaxValue, m.QueueDropsLowPriorityShed),
                ReconnectCount: m.ReconnectionCount,
                HealthState: health,
                EnergyConsumedWh: Math.Max(0.0, m.TotalTransmissionEnergyWh),
                LastSuccessUtc: _lastSuccessByLink.TryGetValue(name, out var ts) ? ts : null,
                LastError: _lastErrorByLink.TryGetValue(name, out var err) ? err : null));
        }

        return list;
    }

    public static IReadOnlyList<CommunicationMediumSupportEntry> GetCommunicationMediumMatrix() => new[]
    {
        new CommunicationMediumSupportEntry("UART", "BENCH_VERIFIED (L2/L3); L4 NOT_VERIFIED", "src/Hydronom.Core/Sensors/Hardware/ByteStreamTransports.cs", "P10/P10.2 virtual serial + recorded file replay", false),
        new CommunicationMediumSupportEntry("USB", "BENCH_VERIFIED (L2/L3); L4 NOT_VERIFIED", "src/Hydronom.Core/Sensors/Hardware/Discovery/MultiBusHardwareDiscoveryManager.cs", "USB VID/PID catalog + bridge disambiguation + L3 reconnect", false),
        new CommunicationMediumSupportEntry("Ethernet", "IMPLEMENTED_UNVERIFIED", "src/Hydronom.Runtime/TcpJsonServer.cs;src/HydronomOps.Gateway", "OS loopback TCP/HTTP/WS verified; physical NIC/VLAN untested", false),
        new CommunicationMediumSupportEntry("Wi-Fi", "IMPLEMENTED_UNVERIFIED", "src/HydronomOps.Gateway;src/Hydronom.Runtime/TcpJsonServer.cs", "IP/TCP/WS works over Wi-Fi; physical wireless range/roaming untested", false),
        new CommunicationMediumSupportEntry("Serial RF", "IMPLEMENTED_UNVERIFIED", "src/Hydronom.Core/Communication/Transports/SerialRf/SerialRfHydronomPacketTransport.cs", "Binary CRC/HMAC pipeline verified; physical 2-radio COM test not run", false),
        new CommunicationMediumSupportEntry("LoRa", "SIMULATION", "src/Hydronom.Simulation/Fleet/RealisticFleetLinkChannel.cs", "Realistic low-rate RF framing/burst/energy verified in software", false),
        new CommunicationMediumSupportEntry("LTE/5G", "NOT_IMPLEMENTED", "None (relies on host OS IP routing only)", "No cellular modem AT/QMI signal-quality or failover driver implemented", false),
        new CommunicationMediumSupportEntry("Acoustic modem", "SIMULATION", "src/Hydronom.Simulation/Fleet/RealisticFleetLinkChannel.cs;FleetChannelBridgeAdapter.cs", "1200 bps / 1500 m/s underwater propagation + Mavera relay verified", false),
        new CommunicationMediumSupportEntry("Satellite communication", "NOT_IMPLEMENTED", "None", "No Iridium SBD / Starlink telemetry transport implemented", false),
        new CommunicationMediumSupportEntry("CAN", "CONTRACT_ONLY", "src/Hydronom.Core/Sensors/Hardware/Discovery/MultiBusHardwareDiscoveryManager.cs", "Bus class & discovery schema defined; physical SocketCAN/FDCAN owned by HydRust", false)
    };
}
