using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Fleet;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13 Section 13: Verifies terrain- &amp; environment-aware communication geography over Operation Confluence:
/// mountain LOS blockage, valley shadow, forest canopy attenuation, under-bridge RF loss,
/// underwater RF blockage, ~1500 m/s acoustic propagation delay, and surface reconnection.
/// </summary>
public sealed class P13CommGeographyTests
{
    private static IReadOnlyDictionary<string, RealisticLinkSpec> BuildConfluenceLinks() =>
        new Dictionary<string, RealisticLinkSpec>(StringComparer.Ordinal)
        {
            ["rf_mesh"] = new RealisticLinkSpec(
                Name: "rf_mesh", Medium: "air", RangeM: 5000.0, BaudRateBps: 115200,
                PropagationSpeedMps: 299_792_458.0, FramingOverheadBytes: 12,
                BaseLatencyS: 0.015, JitterS: 0.002, BaseLossProb: 0.0,
                BurstEnterProb: 0.0, BurstStayProb: 0.0, BurstLossProb: 0.0,
                DuplicateProb: 0.0, JoulesPerByte: 0.0002, IsHalfDuplex: false,
                AckTimeoutS: 1.0, MaxRetries: 0),
            ["acoustic_modem"] = new RealisticLinkSpec(
                Name: "acoustic_modem", Medium: "water", RangeM: 1200.0, BaudRateBps: 2400,
                PropagationSpeedMps: 1500.0, FramingOverheadBytes: 16,
                BaseLatencyS: 0.05, JitterS: 0.01, BaseLossProb: 0.0,
                BurstEnterProb: 0.0, BurstStayProb: 0.0, BurstLossProb: 0.0,
                DuplicateProb: 0.0, JoulesPerByte: 0.015, IsHalfDuplex: true,
                AckTimeoutS: 3.0, MaxRetries: 0)
        };

    [Fact]
    public void GeographicFleetLinkChannel_EnforcesMountainBlock_ForestBridgeAttenuation_UnderwaterAcousticDelay_AndSurfaceReconnect()
    {
        var world = new ConfluenceReferenceWorld();
        var channel = new GeographicFleetLinkChannel(world, BuildConfluenceLinks(), seed: 1301);

        // 1. Mountain peak at (1200, 900) (~590m tall) strictly blocks RF LOS between (600, 900, 240) and (1800, 900, 240)
        channel.PlaceNode("arazi-01", new Vec3(600, 900, 240), new[] { "rf_mesh" });
        channel.PlaceNode("mavera-01", new Vec3(1800, 900, 240), new[] { "rf_mesh", "acoustic_modem" });

        bool mountainOk = channel.Offer(
            new RealisticLinkPacket("m1", "arazi-01", "mavera-01", "rf_mesh", 2, 64, "ping", 1.0),
            simTimeSeconds: 1.0, out var mReason, out var mGeo);
        Assert.False(mountainOk);
        Assert.False(mGeo.LineOfSightClear);
        Assert.StartsWith("GEO_BLOCKED:", mReason, StringComparison.Ordinal);

        // 2. Dense forest canopy at (-300, 260) attenuates RF quality & adds path loss
        channel.PlaceNode("arazi-01", new Vec3(-420, 260, 25), new[] { "rf_mesh" });
        channel.PlaceNode("mavera-01", new Vec3(-180, 260, 25), new[] { "rf_mesh", "acoustic_modem" });
        var forestEval = channel.EvaluatePath("arazi-01", "mavera-01", "rf_mesh", 2.0);
        Assert.True(forestEval.CanopyPenetrationM > 10.0);
        Assert.True(forestEval.ExtraPathLossDb > 0.0);
        Assert.True(forestEval.QualityFactor01 < 1.0);

        // 3. Under-bridge RF attenuation (x=410, y=0, z=1.5)
        channel.PlaceNode("mavera-01", new Vec3(410, 0, 1.5), new[] { "rf_mesh", "acoustic_modem" });
        channel.PlaceNode("demirag-01", new Vec3(360, 0, 4.0), new[] { "rf_mesh" });
        var bridgeEval = channel.EvaluatePath("mavera-01", "demirag-01", "rf_mesh", 3.0);
        Assert.True(bridgeEval.UnderBridge);
        Assert.True(bridgeEval.ExtraPathLossDb >= 18.0);

        // 4. Submerged DERUN at (0, 0, -5.0) CANNOT use air RF, MUST use underwater acoustic (~1500 m/s delay!)
        channel.PlaceNode("derun-01", new Vec3(0, 0, -5.0), new[] { "rf_mesh", "acoustic_modem" });
        channel.PlaceNode("mavera-01", new Vec3(300, 38, -0.2), new[] { "rf_mesh", "acoustic_modem" });

        bool subRfOk = channel.Offer(
            new RealisticLinkPacket("rf-sub", "derun-01", "mavera-01", "rf_mesh", 2, 48, "sub_rf", 4.0),
            simTimeSeconds: 4.0, out var subReason, out var subGeo);
        Assert.False(subRfOk);
        Assert.True(subGeo.SubmergedBlocked);
        Assert.Contains("SUBMERGED_RF_BLOCKED", subReason);

        // Underwater acoustic over ~302m -> propagation delay ~ 302 / 1500 = 0.201s!
        bool acousticOk = channel.Offer(
            new RealisticLinkPacket("ac-1", "derun-01", "mavera-01", "acoustic_modem", 2, 32, "sub_acoustic", 4.5),
            simTimeSeconds: 4.5, out var acReason, out var acGeo);
        Assert.True(acousticOk, $"Acoustic offer failed: {acReason}");
        Assert.True(acGeo.ExtraPropagationDelayS > 0.18 && acGeo.ExtraPropagationDelayS < 0.25);

        var deliveries = channel.Advance(6.0);
        var acDeliv = Assert.Single(deliveries, d => d.Packet.MessageId == "ac-1");
        Assert.True(acDeliv.PropagationDelayS > 0.18 && acDeliv.PropagationDelayS < 0.25);

        // 5. DERUN surfaces to z=+0.2m -> RF reconnects and increments SurfaceReconnections!
        channel.PlaceNode("derun-01", new Vec3(0, 0, 0.2), new[] { "rf_mesh", "acoustic_modem" });
        channel.PlaceNode("mavera-01", new Vec3(100, 12, 1.0), new[] { "rf_mesh", "acoustic_modem" });
        bool surfaceRfOk = channel.Offer(
            new RealisticLinkPacket("rf-surf", "derun-01", "mavera-01", "rf_mesh", 2, 48, "surfaced_ok", 7.0),
            simTimeSeconds: 7.0, out var surfReason, out _);
        Assert.True(surfaceRfOk, $"Surfaced RF failed: {surfReason}");
        var surfDeliveries = channel.Advance(8.0);
        Assert.Contains(surfDeliveries, d => d.Packet.MessageId == "rf-surf");

        var diag = channel.GetDiagnostics();
        Assert.True(diag.BlockedByMountainOrTerrain >= 1);
        Assert.True(diag.BlockedSubmergedRf >= 1);
        Assert.True(diag.AcousticDeliveries >= 1);
        Assert.True(diag.SurfaceReconnections >= 1);
    }
}
