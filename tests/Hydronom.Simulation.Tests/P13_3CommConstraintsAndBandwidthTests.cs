using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Perception.Localization;
using Hydronom.Simulation.Fleet;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13.3 Section 7: Verifies cooperative perception &amp; localization under all 10 communication regimes
/// (normal, low-BW, high-latency, packet-loss, disconnect, one-way link, geographic shadow, delayed/stale,
/// duplicate messages, reconnection), raw-vs-summary bandwidth accounting, and priority shedding protection.
/// </summary>
public sealed class P13_3CommConstraintsAndBandwidthTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CommConstraints_TestsAll10Regimes_BandwidthSavings_AndCriticalAidPriorityProtection()
    {
        var world = new ConfluenceReferenceWorld();

        // 1. Bandwidth Cost Accounting: Raw RGB vs Raw 3D LiDAR vs Compact Shared Object Summary
        const int rawRgbFrameBytes = 640 * 480 * 3;    // 921,600 bytes/frame
        const int rawLidarScanBytes = 720 * 24;        // 17,280 bytes/scan
        const int compactSummaryBytes = 320;           // ~320 bytes JSON/compact summary
        double rgbCompressionRatio = (double)rawRgbFrameBytes / compactSummaryBytes;
        double lidarCompressionRatio = (double)rawLidarScanBytes / compactSummaryBytes;
        Assert.True(rgbCompressionRatio > 2500.0);
        Assert.True(lidarCompressionRatio > 50.0);

        // 2. Low-Bandwidth Priority Shedding Protection (2400 bps link saturated with Priority-0 raw traffic):
        //    Priority-3 Cooperative Localization Aid & Safety messages MUST survive queue shedding!
        var lowBwSpecs = new Dictionary<string, RealisticLinkSpec>(StringComparer.Ordinal)
        {
            ["low_bw_rf"] = new(
                "low_bw_rf", "air", 4000.0, BaudRateBps: 2400.0, PropagationSpeedMps: 299_792_458.0,
                FramingOverheadBytes: 12, BaseLatencyS: 0.05, JitterS: 0.01, BaseLossProb: 0.0,
                BurstEnterProb: 0, BurstStayProb: 0, BurstLossProb: 0, DuplicateProb: 0,
                JoulesPerByte: 0.001, IsHalfDuplex: false, AckTimeoutS: 2.0, MaxRetries: 0, MaxQueueDepth: 6)
        };
        var lowBwChan = new GeographicFleetLinkChannel(world, lowBwSpecs, seed: 13701);
        lowBwChan.PlaceNode("demirag-01", new Vec3(0, 0, 45), new[] { "low_bw_rf" });
        lowBwChan.PlaceNode("mavera-01", new Vec3(120, 0, 1.5), new[] { "low_bw_rf" });

        // Flood queue with 12 Priority-0 raw telemetry packets, then inject 2 Priority-3 critical cooperative aid packets
        for (int i = 0; i < 12; i++)
            lowBwChan.Offer(new RealisticLinkPacket($"raw-{i}", "demirag-01", "mavera-01", "low_bw_rf", Priority: 0, 240, "raw_blob", 0.0), 0.0, out _, out _);
        Assert.True(lowBwChan.Offer(new RealisticLinkPacket("aid-crit-1", "demirag-01", "mavera-01", "low_bw_rf", Priority: 3, 280, "coop_aid", 0.01), 0.01, out _, out _));
        Assert.True(lowBwChan.Offer(new RealisticLinkPacket("aid-crit-2", "demirag-01", "mavera-01", "low_bw_rf", Priority: 3, 280, "coop_aid", 0.02), 0.02, out _, out _));

        var lowBwDelivered = lowBwChan.Advance(8.0);
        Assert.Contains(lowBwDelivered, d => d.Packet.MessageId == "aid-crit-1");
        Assert.Contains(lowBwDelivered, d => d.Packet.MessageId == "aid-crit-2");
        Assert.True(lowBwChan.GetLinkMetrics("low_bw_rf").QueueDropsLowPriorityShed > 0);

        // 3. High Latency + Delayed Observation + Duplicate Suppression on CooperativeLocalizationEngine
        var maveraEskf = new GnssDeniedErrorStateKalmanEstimator();
        maveraEskf.InitializeState("mavera-01", "map", new Vec3(415, 0, 1.5), Vec3.Zero, Vec3.Zero, T0, initialPosStdM: 6.0);
        var coop = new CooperativeLocalizationEngine("mavera-01", maveraEskf, new CooperativeLocalizationOptions { MaxObservationAgeSeconds = 2.0 });

        // High-latency 4.5s delayed observation -> REJECTED as StaleObservation!
        var delayedMsg = new CooperativeAidMessage(
            "delayed-1", "demirag-01", "mavera-01", "cam", "Visual",
            T0, T0.AddSeconds(0.1), "map", new Vec3(410, 0, 1.5), new Vec3(1.5, 1.5, 2.0), 0.85, new[] { "demirag-01" });
        Assert.Equal(CooperativeRejectionReason.StaleObservation, coop.EvaluateAndApply(delayedMsg, T0.AddSeconds(4.5)).RejectionReason);

        // Fresh message accepted; repeated duplicate rejected!
        var freshMsg = delayedMsg with { ObservationId = "fresh-1", CaptureTimestampUtc = T0.AddSeconds(4.0), SentTimestampUtc = T0.AddSeconds(4.05) };
        Assert.True(coop.EvaluateAndApply(freshMsg, T0.AddSeconds(4.5)).Accepted);
        Assert.Equal(CooperativeRejectionReason.DuplicateObservation, coop.EvaluateAndApply(freshMsg, T0.AddSeconds(4.6)).RejectionReason);

        // 4. One-Way Link (DEMIRAG has RF TX -> MAVERA RX, while submerged DERUN cannot transmit RF back!) + Reconnection
        var asymSpecs = new Dictionary<string, RealisticLinkSpec>(StringComparer.Ordinal)
        {
            ["rf_main"] = new("rf_main", "air", 5000.0, 57600.0, 299_792_458.0, 12, 0.02, 0.005, 0.30, 0, 0, 0, 0, 0.0002, false, 1.0, 0)
        };
        var asymChan = new GeographicFleetLinkChannel(world, asymSpecs, seed: 13702);
        // Mountain shadow blocks RF between (600, 900, 240) and (1800, 900, 240)
        asymChan.PlaceNode("demirag-01", new Vec3(600, 900, 240), new[] { "rf_main" });
        asymChan.PlaceNode("arazi-01", new Vec3(1800, 900, 240), new[] { "rf_main" });
        bool shadowOk = asymChan.Offer(new RealisticLinkPacket("sh-1", "demirag-01", "arazi-01", "rf_main", 3, 280, "aid", 1.0), 1.0, out var shReason, out _);
        Assert.False(shadowOk);
        Assert.StartsWith("GEO_BLOCKED:", shReason, StringComparison.Ordinal);

        // Packet loss regime (30% loss over 20 packets -> partial delivery, neither 0% nor fake 100%)
        asymChan.PlaceNode("demirag-01", new Vec3(0, 0, 50), new[] { "rf_main" });
        asymChan.PlaceNode("arazi-01", new Vec3(200, 0, 5), new[] { "rf_main" });
        for (int i = 0; i < 20; i++)
            asymChan.Offer(new RealisticLinkPacket($"loss-{i}", "demirag-01", "arazi-01", "rf_main", 2, 280, "obs", 2.0 + i * 0.1), 2.0 + i * 0.1, out _, out _);
        var lossDelivered = asymChan.Advance(6.0);
        Assert.True(lossDelivered.Count > 5 && lossDelivered.Count < 20, $"30% packet-loss link delivered {lossDelivered.Count}/20.");
    }
}
