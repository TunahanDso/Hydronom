using System;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.Tracking;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Hardware;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// P13.3 Section 6: Verifies track merge, track split, static vs moving classification,
/// cross-vehicle occlusion handoff (DEMIRAG loses target -> MAVERA sustains same TrackId),
/// and unknown-object tracking without forcing false SAR labels.
/// </summary>
public sealed class P13_3SharedTrackingTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    private static PerceptionObservation MakeObs(string id, string veh, string sen, DateTime ts, Vec3 pos, WorldSarObjectCategory cls, Vec3? vel = null, double conf = 0.75) =>
        new(id, veh, sen, "Cam", ts, ts.AddMilliseconds(30), "map", pos, vel, 1.2, conf, cls,
            HardwareEvidenceSource.SyntheticFixture, true, ts.AddSeconds(25));

    [Fact]
    public void SharedTracker_SupportsTrackMerge_TrackSplit_StaticVsMoving_UnknownObjects_AndOcclusionHandoff()
    {
        var tracker = new MultiVehicleObjectTracker(new MultiVehicleTrackerOptions { AssociationGateMeters = 8.0 });

        // 1. Two initially separated observations of same moving boat converge -> MergeConvergentTracks merges them cleanly!
        var t1 = tracker.Ingest(MakeObs("m1", "demirag-01", "cam_rgb", T0, new Vec3(100, 20, 1), WorldSarObjectCategory.CivilBoat, new Vec3(1.5, 0, 0)), T0.AddMilliseconds(50));
        var t2 = tracker.Ingest(MakeObs("m2", "mavera-01", "lidar_3d", T0, new Vec3(114, 20, 1), WorldSarObjectCategory.CivilBoat, new Vec3(-1.5, 0, 0)), T0.AddMilliseconds(50));
        Assert.NotEqual(t1.TrackId, t2.TrackId);

        // At t+4s both predicted tracks meet near x=106..108 -> Merge!
        int merged = tracker.MergeConvergentTracks(T0.AddSeconds(4.0), mergeGateMeters: 5.0);
        Assert.Equal(1, merged);
        var mergedSnap = Assert.Single(tracker.GetSnapshots(T0.AddSeconds(4.0)));
        Assert.Equal(2, mergedSnap.DistinctSourceVehicleCount);
        Assert.Equal(TrackMotionState.Moving, mergedSnap.MotionState);

        // 2. Track Split when a second distinct target separates beyond split threshold
        var splitObs = MakeObs("sp-1", "mavera-01", "cam_rgb", T0.AddSeconds(5.0), new Vec3(118, 28, 1), WorldSarObjectCategory.FloatingDebris);
        string? childTrackId = tracker.TrySplitTrack(mergedSnap.TrackId, splitObs, T0.AddSeconds(5.1), splitThresholdMeters: 7.0);
        Assert.NotNull(childTrackId);
        Assert.NotEqual(mergedSnap.TrackId, childTrackId);

        // 3. Static vs Moving separation + Unknown object tracking
        var staticTracker = new MultiVehicleObjectTracker();
        staticTracker.Ingest(MakeObs("u1", "arazi-01", "lidar_2d", T0, new Vec3(50, -40, 2), WorldSarObjectCategory.Unknown), T0.AddMilliseconds(50));
        staticTracker.Ingest(MakeObs("u2", "arazi-01", "lidar_2d", T0.AddSeconds(2.0), new Vec3(50.1, -40.0, 2), WorldSarObjectCategory.Unknown), T0.AddSeconds(2.1));
        var staticSnap = Assert.Single(staticTracker.GetSnapshots(T0.AddSeconds(2.1)));
        Assert.Equal(WorldSarObjectCategory.Unknown, staticSnap.Classification);
        Assert.Equal(TrackMotionState.Static, staticSnap.MotionState);

        // 4. Cross-vehicle occlusion handoff: DEMIRAG tracks moving human t=0..2s, then loses sight behind bridge;
        //    MAVERA picks up target at t=4s..6s -> SAME TrackId preserved with zero drop!
        var handoffTracker = new MultiVehicleObjectTracker(new MultiVehicleTrackerOptions { AssociationGateMeters = 10.0, CoastingAfterSeconds = 3.0, LostAfterSeconds = 12.0 });
        var h1 = handoffTracker.Ingest(MakeObs("h1", "demirag-01", "cam_thermal", T0, new Vec3(200, 10, 0.5), WorldSarObjectCategory.Human, new Vec3(1.0, 0, 0)), T0.AddMilliseconds(40));
        var h2 = handoffTracker.Ingest(MakeObs("h2", "demirag-01", "cam_thermal", T0.AddSeconds(2), new Vec3(202, 10, 0.5), WorldSarObjectCategory.Human, new Vec3(1.0, 0, 0)), T0.AddSeconds(2.05));
        // DEMIRAG occluded after t=2s; MAVERA observes at t=4.5s near predicted (204.5, 10)
        var h3 = handoffTracker.Ingest(MakeObs("h3", "mavera-01", "cam_rgb", T0.AddSeconds(4.5), new Vec3(204.6, 10.1, 0.5), WorldSarObjectCategory.Human, new Vec3(1.0, 0, 0)), T0.AddSeconds(4.55));
        Assert.Equal(h1.TrackId, h2.TrackId);
        Assert.Equal(h1.TrackId, h3.TrackId);
        var finalHandoff = Assert.Single(handoffTracker.GetSnapshots(T0.AddSeconds(4.6)));
        Assert.Equal(TrackLifecycleState.Confirmed, finalHandoff.TrackState);
        Assert.Equal(2, finalHandoff.DistinctSourceVehicleCount);
    }
}
