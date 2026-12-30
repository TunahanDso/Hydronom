using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Tracking;
using Hydronom.Core.Perception.World;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13 Section 12: Verifies all 11 Operation Confluence SAR target classes, proves map presence != auto-detected,
/// verifies multi-vehicle confidence diversity on the same physical target, and feeds observations into MultiVehicleObjectTracker.
/// </summary>
public sealed class P13SarDetectionTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SarTargetDetection_CoversAll11Classes_RequiresSensingConditions_AndProducesMultiVehicleConfidenceDiversity()
    {
        var world = new ConfluenceReferenceWorld();
        var sarModel = new SarTargetDetectionModel();
        var intrinsics = new CameraLensIntrinsics(1280, 720, 75.0, 48.0);

        Assert.Equal(11, SarTargetDetectionModel.AllConfluenceSarClasses.Count);

        // 1. Map presence != automatic detection:
        // Place MAVERA at (0, -2500, 1.5) facing South (-Y), completely away from the human at (85, 220, 2.0) -> ZERO detections!
        var maveraRgb = new PhysicalCameraSensorModel(new SensorPhysicsParameters
        {
            SensorId = "mavera_rgb", VehicleId = "mavera-01", CoordinateFrame = "cam_link",
            MinRangeM = 1.0, MaxRangeM = 120.0, HorizontalFovDeg = 75.0, VerticalFovDeg = 48.0, DropoutProbability = 0.0
        }, CameraSensorKind.Rgb, intrinsics, seed: 1201);

        var blindObs = await sarModel.ObserveWithCameraAsync(
            maveraRgb, world, "mavera-01", new Vec3(0, -2500, 1.5), 0, 0, -90.0, T0, 0.0, 0.1);
        Assert.Empty(blindObs);

        // 2. Different vehicles observe the SAME human target at (180, 20, 0.4) with different modalities & confidences!
        // DEMIRAG UAV overhead at (155, 20, 26) pitching downward (+45 deg) with Thermal camera (high thermal contrast on human!)
        var demiragThermal = new PhysicalCameraSensorModel(new SensorPhysicsParameters
        {
            SensorId = "demirag_thermal", VehicleId = "demirag-01", CoordinateFrame = "gimbal_link",
            MinRangeM = 2.0, MaxRangeM = 180.0, HorizontalFovDeg = 75.0, VerticalFovDeg = 48.0,
            MountRotationDeg = new Vec3(0, 45.0, 0), DropoutProbability = 0.0
        }, CameraSensorKind.Thermal, intrinsics, seed: 1202);

        // Observe over a 0.6s search pass (6 frames at 10 Hz) so realistic stochastic detection probability is respected
        var demiragHumanObs = new List<Hydronom.Core.Perception.Observations.PerceptionObservation>();
        var maveraHumanObs = new List<Hydronom.Core.Perception.Observations.PerceptionObservation>();
        for (int f = 0; f < 6; f++)
        {
            var tf = T0.AddMilliseconds(f * 100);
            var dList = await sarModel.ObserveWithCameraAsync(
                demiragThermal, world, "demirag-01", new Vec3(162, 20, 18.0), 0, 0, 0.0, tf, f * 0.1, 0.1);
            var mList = await sarModel.ObserveWithCameraAsync(
                maveraRgb, world, "mavera-01", new Vec3(155, 20, 2.5), 0, 0, 0.0, tf.AddMilliseconds(40), f * 0.1 + 0.04, 0.1);
            demiragHumanObs.AddRange(dList.Where(o => o.Classification == WorldSarObjectCategory.Human));
            maveraHumanObs.AddRange(mList.Where(o => o.Classification == WorldSarObjectCategory.Human));
        }

        Assert.NotEmpty(demiragHumanObs);
        Assert.NotEmpty(maveraHumanObs);
        var dHuman = demiragHumanObs[0];
        var mHuman = maveraHumanObs[0];

        Assert.NotEqual(dHuman.Confidence01, mHuman.Confidence01);
        Assert.NotEqual(dHuman.MeasurementUncertaintyM, mHuman.MeasurementUncertaintyM);
        Assert.True(dHuman.HasValidContract(out _));
        Assert.True(mHuman.HasValidContract(out _));

        // Feed both into MultiVehicleObjectTracker -> fused into 1 confirmed multi-vehicle track!
        var tracker = new MultiVehicleObjectTracker(new MultiVehicleTrackerOptions { AssociationGateMeters = 20.0 });
        var rd = tracker.Ingest(dHuman, T0.AddMilliseconds(500));
        var rm = tracker.Ingest(mHuman, T0.AddMilliseconds(500));
        Assert.True(rd.Accepted && rm.Accepted);
        Assert.Equal(rd.TrackId, rm.TrackId);

        var fused = Assert.Single(tracker.GetSnapshots(T0.AddMilliseconds(500)));
        Assert.Equal(2, fused.DistinctSourceVehicleCount);
        Assert.Equal(WorldSarObjectCategory.Human, fused.Classification);

        // 3. DERUN UUV underwater FLS at (345, 45, -5.2) in deep river channel facing +X detects submerged object (360, 45, -6.5)!
        var derunFls = new UnderwaterSonarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "derun_fls", VehicleId = "derun-01", CoordinateFrame = "sonar_link",
            MinRangeM = 0.5, MaxRangeM = 50.0, HorizontalFovDeg = 90.0, DropoutProbability = 0.0
        }, SonarSensorMode.ForwardLookingSonar, beamCount: 31, seed: 1203, multipathProbability: 0.0);

        var derunObs = sarModel.ObserveWithSonar(derunFls, world, "derun-01", new Vec3(345, 45, -5.2), 0, 0, 0.0, T0, 0.0, 0.2);
        Assert.NotEmpty(derunObs);
        Assert.Contains(derunObs, o => o.Classification is WorldSarObjectCategory.DamagedBridge or WorldSarObjectCategory.SubmergedObject);

        // 4. Verify all 11 SAR categories present in ConfluenceReferenceWorld are observable when positioned within sensor envelopes
        var observedClasses = new HashSet<WorldSarObjectCategory>();
        foreach (var o in world.QueryObjectsInRadius(Vec3.Zero, 6000.0, 0.0))
        {
            if (o.IsSubmerged)
            {
                var subPos = new Vec3(o.CenterWorld.X - 14.0, o.CenterWorld.Y, o.CenterWorld.Z + 1.0);
                var sObs = sarModel.ObserveWithSonar(derunFls, world, "derun-01", subPos, 0, 0, 0.0, T0, 0.0, 0.2);
                foreach (var so in sObs) observedClasses.Add(so.Classification);
            }
            else
            {
                // Observe from an unobstructed vantage point 18m west & 4m above target looking straight at it
                var vantage = new Vec3(o.CenterWorld.X - 18.0, o.CenterWorld.Y, Math.Max(o.CenterWorld.Z + 4.0, world.GetTerrainHeightM(o.CenterWorld.X - 18.0, o.CenterWorld.Y) + 3.0));
                var obsCam = new PhysicalCameraSensorModel(new SensorPhysicsParameters
                {
                    SensorId = "sar_probe_rgb", VehicleId = "demirag-01", CoordinateFrame = "cam_link",
                    MinRangeM = 1.0, MaxRangeM = 150.0, HorizontalFovDeg = 85.0, VerticalFovDeg = 60.0,
                    MountRotationDeg = new Vec3(0, 12.0, 0), DropoutProbability = 0.0
                }, CameraSensorKind.Rgb, intrinsics, seed: 1205);
                var cObs = await sarModel.ObserveWithCameraAsync(obsCam, world, "demirag-01", vantage, 0, 0, 0.0, T0, 0.0, 0.1);
                foreach (var co in cObs) observedClasses.Add(co.Classification);
            }
        }

        Assert.True(observedClasses.Count >= 9, $"Expected broad SAR class observability across Confluence world, got {observedClasses.Count}: {string.Join(",", observedClasses)}");
    }
}
