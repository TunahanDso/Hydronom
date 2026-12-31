using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class P10RealisticLinkPhysicsTests
{
    private static Dictionary<string, RealisticLinkSpec> CreateThreeVehicleSpecs() => new(StringComparer.Ordinal)
    {
        ["rf_air"] = new RealisticLinkSpec(
            Name: "rf_air",
            Medium: "air",
            RangeM: 4000.0,
            BaudRateBps: 57_600.0,
            PropagationSpeedMps: 299_792_458.0,
            FramingOverheadBytes: 24,
            BaseLatencyS: 0.015,
            JitterS: 0.004,
            BaseLossProb: 0.01,
            BurstEnterProb: 0.05,
            BurstStayProb: 0.40,
            BurstLossProb: 0.85,
            DuplicateProb: 0.02,
            JoulesPerByte: 0.00018,
            IsHalfDuplex: true,
            AckTimeoutS: 0.40,
            MaxRetries: 3,
            MaxQueueDepth: 8),

        ["acoustic_water"] = new RealisticLinkSpec(
            Name: "acoustic_water",
            Medium: "water",
            RangeM: 1500.0,
            BaudRateBps: 1_200.0,          // Realistic low-rate underwater acoustic modem
            PropagationSpeedMps: 1500.0,   // ~1500 m/s speed of sound in water!
            FramingOverheadBytes: 18,
            BaseLatencyS: 0.05,
            JitterS: 0.01,
            BaseLossProb: 0.03,
            BurstEnterProb: 0.08,
            BurstStayProb: 0.50,
            BurstLossProb: 0.90,
            DuplicateProb: 0.01,
            JoulesPerByte: 0.012,          // Underwater acoustic transmission costs substantially more energy per byte
            IsHalfDuplex: true,
            AckTimeoutS: 3.0,
            MaxRetries: 3,
            MaxQueueDepth: 4)
    };

    [Fact]
    public void ThreeVehicleScenario_SubmergedDerunCannotUseRf_RelaysViaMaveraAcousticToDemirag_AndReconnectsOnSurface()
    {
        var specs = CreateThreeVehicleSpecs();
        var channel = new RealisticFleetLinkChannel(specs, seed: 4242);

        // Demirağ VTOL at 35 m altitude (air RF only)
        channel.PlaceNode("demirag", new Vec3(120, 40, 35.0), new[] { "rf_air" });
        // Mavera USV at surface z = 0.0 m (dual RF + underwater acoustic relay)
        channel.PlaceNode("mavera", new Vec3(0, 0, 0.0), new[] { "rf_air", "acoustic_water" });
        // Derun UUV submerged at depth z = -12.0 m (has RF antenna + acoustic transducer, but RF is physically blocked underwater!)
        channel.PlaceNode("derun", new Vec3(300, 0, -12.0), new[] { "rf_air", "acoustic_water" });

        // 1. Submerged Derun CANNOT use RF air link
        Assert.False(channel.CanUseLink("derun", "rf_air", out var blockReason));
        Assert.Equal("RF_BLOCKED_SUBMERGED", blockReason);
        Assert.False(channel.Offer(new RealisticLinkPacket("derun-rf-fail", "derun", "demirag", "rf_air", Priority: 3, PayloadBytes: 64, PayloadText: "SOS", OfferedAtS: 0.0), out var offerRej));
        Assert.Equal("RF_BLOCKED_SUBMERGED", offerRej);

        // Airborne Demirağ has no underwater acoustic transducer installed
        Assert.False(channel.CanUseLink("demirag", "acoustic_water", out var airBlock));
        Assert.Equal("LINK_NOT_INSTALLED_ON_VEHICLE", airBlock);

        // Even a node carrying an acoustic transducer CANNOT use underwater acoustic when lifted out of water
        channel.PlaceNode("lifted_uuv", new Vec3(10, 0, 5.0), new[] { "acoustic_water" });
        Assert.False(channel.CanUseLink("lifted_uuv", "acoustic_water", out var outOfWaterBlock));
        Assert.Equal("ACOUSTIC_BLOCKED_IN_AIR", outOfWaterBlock);

        // 2. Submerged Derun sends underwater acoustic packet to Mavera (distance ~300.24 m -> propagation ~0.200 s!)
        Assert.True(channel.CanUseLink("derun", "acoustic_water", out _));
        Assert.True(channel.Offer(new RealisticLinkPacket(
            "derun-ac-1", "derun", "mavera", "acoustic_water",
            Priority: 3, PayloadBytes: 48, PayloadText: "TARGET_FOUND:300,0,-12",
            OfferedAtS: 0.10, RequiresAck: true), out _));

        RealisticLinkDelivery? acousticDelivery = null;
        for (double t = 0.10; t <= 6.0; t += 0.05)
        {
            var deliveries = channel.Advance(t);
            foreach (var d in deliveries)
            {
                if (d.Packet.MessageId == "derun-ac-1" && d.Receiver == "mavera" && !d.Packet.IsAckFrame)
                    acousticDelivery = d;
            }
        }

        Assert.NotNull(acousticDelivery);
        // Acoustic speed ~1500 m/s over ~300.24 m => ~0.200 s propagation delay (far larger than RF!)
        Assert.True(acousticDelivery!.PropagationDelayS >= 0.19 && acousticDelivery.PropagationDelayS <= 0.22,
            $"Expected ~0.20s acoustic propagation delay at 300m, got {acousticDelivery.PropagationDelayS:F4}s.");
        // Serialization at 1200 bps for (48 + 18) bytes = 528 bits = 0.44 s!
        Assert.True(acousticDelivery.TransmissionDurationS >= 0.40,
            $"Expected ~0.44s acoustic tx serialization time at 1200 bps, got {acousticDelivery.TransmissionDurationS:F4}s.");

        // 3. Mavera relays Derun's message over RF to Demirağ
        Assert.True(channel.Offer(new RealisticLinkPacket(
            "mavera-relay-1", "mavera", "demirag", "rf_air",
            Priority: 3, PayloadBytes: 64, PayloadText: "RELAY[derun]:TARGET_FOUND:300,0,-12",
            OfferedAtS: 6.10, RequiresAck: true), out _));

        RealisticLinkDelivery? rfRelayDelivery = null;
        for (double t = 6.10; t <= 8.0; t += 0.02)
        {
            foreach (var d in channel.Advance(t))
            {
                if (d.Packet.MessageId == "mavera-relay-1" && d.Receiver == "demirag" && !d.Packet.IsAckFrame)
                    rfRelayDelivery = d;
            }
        }

        Assert.NotNull(rfRelayDelivery);
        Assert.True(rfRelayDelivery!.PropagationDelayS < 0.001, "RF propagation over ~130 m should be microseconds.");

        // 4. Derun surfaces (z = 0.0 m) -> RF link reconnects and works directly to Demirağ!
        channel.PlaceNode("derun", new Vec3(300, 0, 0.0), new[] { "rf_air", "acoustic_water" });
        Assert.True(channel.CanUseLink("derun", "rf_air", out _));
        Assert.True(channel.Offer(new RealisticLinkPacket(
            "derun-surface-rf", "derun", "demirag", "rf_air",
            Priority: 2, PayloadBytes: 50, PayloadText: "SURFACED_OK",
            OfferedAtS: 8.10, RequiresAck: true), out _));

        bool surfacedDelivered = false;
        for (double t = 8.10; t <= 10.0; t += 0.02)
        {
            if (channel.Advance(t).Any(d => d.Packet.MessageId == "derun-surface-rf" && d.Receiver == "demirag"))
                surfacedDelivered = true;
        }
        Assert.True(surfacedDelivered, "Surfaced Derun must be able to communicate directly over RF.");

        // 5. Verify physical telemetry metrics: wire bytes > payload bytes, energy accounting, reconnection count
        var acMetrics = channel.GetMetrics("acoustic_water");
        var rfMetrics = channel.GetMetrics("rf_air");
        Assert.True(acMetrics.ActualWireBytesTransmitted > acMetrics.PayloadBytesDelivered);
        Assert.True(acMetrics.TotalTransmissionEnergyJoules > 0.0);
        Assert.True(acMetrics.TotalTransmissionEnergyWh > 0.0);
        Assert.True(rfMetrics.ReconnectionCount >= 1, "Surfacing Derun must increment RF reconnection count.");
        Assert.True(channel.GetNodeTransmissionEnergyJoules("derun") > 0.0);
    }

    [Fact]
    public void LowBandwidthAcousticLink_PrioritySheddingDropsVerboseTelemetry_WhilePreservingCriticalSafety()
    {
        var specs = CreateThreeVehicleSpecs();
        var channel = new RealisticFleetLinkChannel(specs, seed: 99);
        channel.PlaceNode("derun", new Vec3(0, 0, -5.0), new[] { "acoustic_water" });
        channel.PlaceNode("mavera", new Vec3(100, 0, 0.0), new[] { "acoustic_water" });

        // Flood the 4-slot queue with 10 low-priority telemetry packets and 2 critical safety packets at t=0
        for (int i = 0; i < 6; i++)
            channel.Offer(new RealisticLinkPacket($"low-{i}", "derun", "mavera", "acoustic_water", Priority: 0, PayloadBytes: 60, PayloadText: "VERBOSE", OfferedAtS: 0.0), out _);

        Assert.True(channel.Offer(new RealisticLinkPacket("crit-1", "derun", "mavera", "acoustic_water", Priority: 3, PayloadBytes: 32, PayloadText: "SAFETY_ABORT", OfferedAtS: 0.0), out _));
        Assert.True(channel.Offer(new RealisticLinkPacket("crit-2", "derun", "mavera", "acoustic_water", Priority: 3, PayloadBytes: 32, PayloadText: "WATER_INGRESS", OfferedAtS: 0.0), out _));

        for (int i = 6; i < 10; i++)
            channel.Offer(new RealisticLinkPacket($"low-{i}", "derun", "mavera", "acoustic_water", Priority: 0, PayloadBytes: 60, PayloadText: "VERBOSE", OfferedAtS: 0.0), out _);

        var deliveredIds = new HashSet<string>();
        for (double t = 0.0; t <= 12.0; t += 0.05)
        {
            foreach (var d in channel.Advance(t))
                if (!d.Packet.IsAckFrame) deliveredIds.Add(d.Packet.MessageId);
        }

        var metrics = channel.GetMetrics("acoustic_water");
        Assert.True(metrics.QueueDropsLowPriorityShed > 0, "Overflowing low-bandwidth queue must shed low-priority packets.");
        Assert.True(deliveredIds.Contains("crit-1") || deliveredIds.Contains("crit-2"),
            "Critical safety messages must survive low-priority queue shedding.");
    }

    [Fact]
    public void BurstLossAndRetries_ProducesMeasurableBurstLossesAndAckRetries()
    {
        var specs = new Dictionary<string, RealisticLinkSpec>
        {
            ["noisy_rf"] = new RealisticLinkSpec(
                Name: "noisy_rf",
                Medium: "air",
                RangeM: 1000.0,
                BaudRateBps: 38_400.0,
                PropagationSpeedMps: 299_792_458.0,
                FramingOverheadBytes: 16,
                BaseLatencyS: 0.01,
                JitterS: 0.02,
                BaseLossProb: 0.10,
                BurstEnterProb: 0.35,
                BurstStayProb: 0.65,
                BurstLossProb: 0.90,
                DuplicateProb: 0.15,
                JoulesPerByte: 0.0002,
                IsHalfDuplex: true,
                AckTimeoutS: 0.25,
                MaxRetries: 3,
                MaxQueueDepth: 64)
        };

        var channel = new RealisticFleetLinkChannel(specs, seed: 777);
        channel.PlaceNode("mavera", new Vec3(0, 0, 0), new[] { "noisy_rf" });
        channel.PlaceNode("demirag", new Vec3(200, 0, 20), new[] { "noisy_rf" });

        for (int i = 0; i < 40; i++)
        {
            channel.Offer(new RealisticLinkPacket(
                $"pkt-{i}", "mavera", "demirag", "noisy_rf",
                Priority: 2, PayloadBytes: 40, PayloadText: $"DATA-{i}",
                OfferedAtS: i * 0.15, RequiresAck: true), out _);
        }

        for (double t = 0.0; t <= 12.0; t += 0.02)
            _ = channel.Advance(t);

        var m = channel.GetMetrics("noisy_rf");
        Assert.True(m.LostBurst > 0 || m.LostIndependent > 0, "Noisy link must experience measurable packet loss.");
        Assert.True(m.RetriesScheduled > 0, "Lost ACK-required packets must trigger bounded retries.");
        Assert.True(m.AcksReceived > 0, "Delivered ACK-required packets must yield ACKs.");
        Assert.True(m.DuplicatesDelivered > 0, "Configured duplicate probability must generate detectable duplicates.");
        Assert.True(m.EffectiveGoodputBps > 0.0 && m.EffectiveGoodputBps < m.BaudRateBps);
    }
}
