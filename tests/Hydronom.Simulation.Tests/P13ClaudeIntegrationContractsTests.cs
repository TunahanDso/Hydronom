using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13 Section 16: Minimal working integration tests verifying Claude P12 world-query contracts,
/// 12x12 km Operation Confluence reference world geometry, occlusion raycasts, and comm LOS queries.
/// </summary>
public sealed class P13ClaudeIntegrationContractsTests
{
    [Fact]
    public void ConfluenceReferenceWorld_ImplementsWorldGeometryQuery_WithRiverBridgeTunnelMountainAndSarObjects()
    {
        IWorldGeometryQuery world = new ConfluenceReferenceWorld();

        Assert.Equal(12_000.0, world.WorldSpanMetersX);
        Assert.Equal(12_000.0, world.WorldSpanMetersY);

        // River center is underwater with negative bed elevation
        var riverWater = world.GetWaterColumn(0.0, 0.0);
        Assert.True(riverWater.IsInWater);
        Assert.True(riverWater.WaterDepthM > 8.0);

        // Under bridge deck -> severely reduced sky visibility & UnderBridge=true
        var underBridge = world.GetSkyVisibility(new Vec3(410.0, 0.0, 2.0));
        Assert.True(underBridge.UnderBridge);
        Assert.True(underBridge.SkyViewFactor01 <= 0.15);

        // Inside tunnel -> zero sky visibility
        var inTunnel = world.GetSkyVisibility(new Vec3(-750.0, -250.0, 6.0));
        Assert.True(inTunnel.InTunnel);
        Assert.Equal(0.0, inTunnel.SkyViewFactor01);

        // Dense forest zone -> canopy density & fog
        var forestSky = world.GetSkyVisibility(new Vec3(-300.0, 260.0, 10.0));
        Assert.True(forestSky.ForestCanopyDensity01 >= 0.8);

        // RayCast hits bridge pier cleanly
        var hitPier = world.RayCast(new Vec3(380.0, -20.0, 2.0), new Vec3(1, 0, 0), maxRangeM: 60.0);
        Assert.True(hitPier.Hit);
        Assert.Equal(WorldSurfaceMaterial.ConcreteBridge, hitPier.Material);
        Assert.InRange(hitPier.DistanceM, 24.0, 26.0);

        // Mountain peak at (1200, 900) (~590 m) blocks air RF line-of-sight between two elevated stations at z=240 m
        var mountainComm = world.EvaluateCommPath(new Vec3(600, 900, 240), new Vec3(1800, 900, 240), "air", 0.0);
        Assert.False(mountainComm.LineOfSightClear);
        Assert.True(mountainComm.ExtraPathLossDb >= 40.0);

        // Submerged node blocked on air RF
        var subComm = world.EvaluateCommPath(new Vec3(360, 0, -5.0), new Vec3(360, 50, 20.0), "air", 0.0);
        Assert.True(subComm.SubmergedBlocked);
        Assert.Equal(0.0, subComm.QualityFactor01);

        // All 11 Operation Confluence SAR categories represented in reference world
        var allObjs = world.QueryObjectsInRadius(Vec3.Zero, 2000.0, simTimeSeconds: 0.0);
        Assert.True(allObjs.Count >= 11);
    }
}
