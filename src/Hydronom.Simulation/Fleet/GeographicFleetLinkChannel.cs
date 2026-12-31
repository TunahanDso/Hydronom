using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Fleet;

public sealed record GeographicLinkDiagnostics(
    long TotalEvaluatedPackets,
    long BlockedByMountainOrTerrain,
    long BlockedSubmergedRf,
    long AttenuatedByForest,
    long AttenuatedByValleyShadow,
    long AttenuatedUnderBridge,
    long AcousticDeliveries,
    double MeanAcousticPropDelayS,
    long SurfaceReconnections);

/// <summary>
/// P13 Section 13: Terrain- and environment-aware communication channel wrapping <see cref="RealisticFleetLinkChannel"/>
/// with <see cref="IWorldGeometryQuery.EvaluateCommPath"/>.
///
/// Leaves P11's FleetChannel.cs and paired-RNG ordering untouched while providing Operation Confluence
/// communication geography: mountain LOS blockage, valley shadow, forest canopy attenuation,
/// under-bridge RF loss, distance decay, underwater RF blockage, ~1500 m/s acoustic propagation delay,
/// and surface reconnection tracking.
/// </summary>
public sealed class GeographicFleetLinkChannel
{
    private readonly RealisticFleetLinkChannel _inner;
    private readonly IWorldGeometryQuery _world;
    private readonly IReadOnlyDictionary<string, RealisticLinkSpec> _specs;
    private readonly Dictionary<string, Vec3> _positions = new(StringComparer.Ordinal);

    private long _evaluated;
    private long _blockedMountain;
    private long _blockedSubmerged;
    private long _attenuatedForest;
    private long _attenuatedValley;
    private long _attenuatedBridge;
    private long _acousticDeliveries;
    private double _sumAcousticDelayS;

    public GeographicFleetLinkChannel(
        IWorldGeometryQuery world,
        IReadOnlyDictionary<string, RealisticLinkSpec> specs,
        int seed = 13001)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _specs = specs ?? throw new ArgumentNullException(nameof(specs));
        _inner = new RealisticFleetLinkChannel(specs, seed);
    }

    public RealisticFleetLinkChannel InnerChannel => _inner;

    public void PlaceNode(string nodeId, Vec3 position, IEnumerable<string> links)
    {
        _positions[nodeId] = position;
        _inner.PlaceNode(nodeId, position, links);
    }

    public CommPathGeographyEvaluation EvaluatePath(string fromNodeId, string toNodeId, string linkName, double simTimeSeconds)
    {
        if (!_specs.TryGetValue(linkName, out var spec))
            return new CommPathGeographyEvaluation("unknown", false, "UNKNOWN_LINK", double.PositiveInfinity, 120.0, 0.0, 0.0, 0.0, false, false);
        if (!_positions.TryGetValue(fromNodeId, out var fromPos) || !_positions.TryGetValue(toNodeId, out var toPos))
            return new CommPathGeographyEvaluation(spec.Medium, false, "UNKNOWN_NODE", double.PositiveInfinity, 120.0, 0.0, 0.0, 0.0, false, false);

        return _world.EvaluateCommPath(fromPos, toPos, spec.Medium, simTimeSeconds);
    }

    public bool Offer(
        RealisticLinkPacket packet,
        double simTimeSeconds,
        out string rejectReason,
        out CommPathGeographyEvaluation geography)
    {
        ArgumentNullException.ThrowIfNull(packet);
        _evaluated++;

        if (!_specs.TryGetValue(packet.Link, out var spec))
        {
            rejectReason = "UNKNOWN_LINK";
            geography = new CommPathGeographyEvaluation("unknown", false, "UNKNOWN_LINK", 0, 120, 0, 0, 0, false, false);
            return false;
        }

        // For point-to-point packets, evaluate exact 3D geographic path before offering to link layer
        if (!string.Equals(packet.To, "*", StringComparison.Ordinal) &&
            _positions.TryGetValue(packet.From, out var fromPos) &&
            _positions.TryGetValue(packet.To, out var toPos))
        {
            geography = _world.EvaluateCommPath(fromPos, toPos, spec.Medium, simTimeSeconds);

            if (geography.SubmergedBlocked)
            {
                _blockedSubmerged++;
                rejectReason = $"GEO_BLOCKED:{geography.ObstructionReason}";
                return false;
            }
            if (!geography.LineOfSightClear)
            {
                _blockedMountain++;
                rejectReason = $"GEO_BLOCKED:{geography.ObstructionReason}";
                return false;
            }

            if (geography.CanopyPenetrationM > 1.0) _attenuatedForest++;
            if (geography.UnderBridge) _attenuatedBridge++;
            if (string.Equals(geography.ObstructionReason, "VALLEY_SHADOW_ATTENUATED", StringComparison.Ordinal))
                _attenuatedValley++;

            // Translate geographic extra path loss into additional channel packet-loss margin
            double extraLossProb = Math.Clamp(1.0 - geography.QualityFactor01, 0.0, 0.92);
            _inner.ExtraOutageLoss[packet.Link] = extraLossProb;
        }
        else
        {
            geography = new CommPathGeographyEvaluation(spec.Medium, true, "BROADCAST", 0.0, 0.0, 1.0, 0.0, 0.0, false, false);
            _inner.ExtraOutageLoss[packet.Link] = 0.0;
        }

        return _inner.Offer(packet, out rejectReason);
    }

    public IReadOnlyList<RealisticLinkDelivery> Advance(double nowS)
    {
        var delivered = _inner.Advance(nowS);
        foreach (var d in delivered)
        {
            if (_specs.TryGetValue(d.Packet.Link, out var spec) &&
                string.Equals(spec.Medium, "water", StringComparison.OrdinalIgnoreCase))
            {
                _acousticDeliveries++;
                _sumAcousticDelayS += d.PropagationDelayS;
            }
        }
        return delivered;
    }

    public RealisticLinkMetricsSnapshot GetLinkMetrics(string linkName) => _inner.GetMetrics(linkName);

    public GeographicLinkDiagnostics GetDiagnostics()
    {
        long totalReconn = 0;
        foreach (var k in _specs.Keys)
            totalReconn += _inner.GetMetrics(k).ReconnectionCount;

        return new GeographicLinkDiagnostics(
            TotalEvaluatedPackets: _evaluated,
            BlockedByMountainOrTerrain: _blockedMountain,
            BlockedSubmergedRf: _blockedSubmerged,
            AttenuatedByForest: _attenuatedForest,
            AttenuatedByValleyShadow: _attenuatedValley,
            AttenuatedUnderBridge: _attenuatedBridge,
            AcousticDeliveries: _acousticDeliveries,
            MeanAcousticPropDelayS: _acousticDeliveries > 0 ? _sumAcousticDelayS / _acousticDeliveries : 0.0,
            SurfaceReconnections: totalReconn);
    }
}
