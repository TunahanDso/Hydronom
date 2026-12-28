using System;
using Hydronom.Core.Coordinates;
using Hydronom.Core.Domain;
using Xunit;

namespace Hydronom.Core.Tests.Coordinates;

public sealed class DynamicFrameTransformHistoryTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 7, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void HydP02_RotatingVehicleWithOffsetSensor_ResolvesFixedMapTargetWithinToleranceAtCaptureTime()
    {
        // Static mount: base_link -> lidar_link offset by (0.45, -0.18, 0.25) m and rotated +15 deg yaw
        var lidarFrame = FrameId.Parse("lidar_link");
        var mountTransform = RigidTransform3D.FromTranslationAndRpyRad(
            new Vec3(0.45, -0.18, 0.25),
            0.0, 0.0, 15.0 * Math.PI / 180.0);

        var staticTree = StaticFrameTree.Create(new[]
        {
            new FrameTransformEdge(FrameId.BaseLink, lidarFrame, mountTransform, IsStatic: true)
        });

        var history = new DynamicFrameTransformHistory(
            vehicleId: "mavera-01",
            maxHistoryRetention: TimeSpan.FromSeconds(10),
            maxInterpolationGap: TimeSpan.FromMilliseconds(150));

        // Vehicle translates smoothly along X (1.5 m/s) while rotating at 60 deg/s; record poses every 20 ms
        const double vx = 1.5;
        const double yawRateRad = 60.0 * Math.PI / 180.0;
        var mapFromOdom = RigidTransform3D.FromTranslation(new Vec3(1.0, -0.5, 0.0));

        for (int i = 0; i <= 50; i++)
        {
            double t = i * 0.02;
            var ts = EpochUtc.AddSeconds(t);
            var odomFromBase = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(vx * t, 0.0, 0.0), 0.0, 0.0, yawRateRad * t);
            history.RecordTransform(FrameId.Map, FrameId.Odom, mapFromOdom, ts, "mavera-01");
            history.RecordTransform(FrameId.Odom, FrameId.BaseLink, odomFromBase, ts, "mavera-01");
        }

        var provider = new CompositeFrameTransformProvider(staticTree, history);
        var fixedTargetInMap = new Vec3(10.0, 4.0, 0.25);

        // Sample sensor observations at non-grid intermediate capture times (e.g. t = 0.133s, 0.447s, 0.871s)
        foreach (double tCap in new[] { 0.133, 0.447, 0.871 })
        {
            var captureUtc = EpochUtc.AddSeconds(tCap);

            // Compute exact ground-truth sensor observation of fixedTargetInMap at tCap
            var exactOdomFromBase = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(vx * tCap, 0.0, 0.0), 0.0, 0.0, yawRateRad * tCap);
            var exactMapFromLidar = mapFromOdom.Compose(exactOdomFromBase).Compose(mountTransform);
            var observedInLidar = exactMapFromLidar.Inverse().TransformPoint(fixedTargetInMap);

            // Project sensor point back into Map using DynamicFrameTransformHistory at exact captureUtc
            var projectedMapPoint = provider.TransformPoint(observedInLidar, lidarFrame, FrameId.Map, captureUtc);
            double errorM = (projectedMapPoint - fixedTargetInMap).Length;

            Assert.True(errorM < 1e-3, $"Fixed map target error at t={tCap}s was {errorM:E3}m (expected < 1mm).");
        }
    }

    [Fact]
    public void HydP02_OutOfRangeOrGappedTimestamps_NeverReturnArbitraryNearest_AndWrongVehicleFrameRejected()
    {
        var history = new DynamicFrameTransformHistory(
            vehicleId: "mavera-01",
            maxHistoryRetention: TimeSpan.FromSeconds(5),
            maxInterpolationGap: TimeSpan.FromMilliseconds(100),
            requiredVehicleFramePrefix: "mavera/");

        var maveraBase = FrameId.Parse("mavera/base_link");
        var rogueBase = FrameId.Parse("derun/base_link");

        // Negative 1: Wrong vehicle ID rejected
        Assert.Throws<InvalidOperationException>(() =>
            history.RecordTransform(FrameId.Odom, maveraBase, RigidTransform3D.Identity, EpochUtc, sourceVehicleId: "derun-01"));

        // Negative 2: Wrong vehicle frame prefix rejected
        Assert.Throws<InvalidOperationException>(() =>
            history.RecordTransform(FrameId.Odom, rogueBase, RigidTransform3D.Identity, EpochUtc, sourceVehicleId: "mavera-01"));

        // Record samples at t=0ms, t=50ms, and (after a 400ms gap!) t=450ms
        history.RecordTransform(FrameId.Odom, maveraBase, RigidTransform3D.FromTranslation(new Vec3(0, 0, 0)), EpochUtc, "mavera-01");
        history.RecordTransform(FrameId.Odom, maveraBase, RigidTransform3D.FromTranslation(new Vec3(1, 0, 0)), EpochUtc.AddMilliseconds(50), "mavera-01");
        history.RecordTransform(FrameId.Odom, maveraBase, RigidTransform3D.FromTranslation(new Vec3(9, 0, 0)), EpochUtc.AddMilliseconds(450), "mavera-01");

        // Inside valid interval [0, 50ms] -> exact interpolation succeeds
        Assert.True(history.TryInterpolateEdge(FrameId.Odom, maveraBase, EpochUtc.AddMilliseconds(25), out var mid, out _));
        Assert.True(Math.Abs(mid.TranslationM.X - 0.5) < 1e-12);

        // Before window -> fails closed (no arbitrary nearest!)
        Assert.False(history.TryInterpolateEdge(FrameId.Odom, maveraBase, EpochUtc.AddMilliseconds(-10), out _, out var beforeReason));
        Assert.Equal("TIMESTAMP_BEFORE_HISTORY_WINDOW", beforeReason);

        // After window -> fails closed (no arbitrary nearest!)
        Assert.False(history.TryInterpolateEdge(FrameId.Odom, maveraBase, EpochUtc.AddMilliseconds(500), out _, out var afterReason));
        Assert.Equal("TIMESTAMP_AFTER_HISTORY_WINDOW", afterReason);

        // Inside 400ms gap (> 100ms MaxInterpolationGap) -> fails closed!
        Assert.False(history.TryInterpolateEdge(FrameId.Odom, maveraBase, EpochUtc.AddMilliseconds(250), out _, out var gapReason));
        Assert.StartsWith("INTERPOLATION_GAP_EXCEEDED", gapReason);
    }
}
