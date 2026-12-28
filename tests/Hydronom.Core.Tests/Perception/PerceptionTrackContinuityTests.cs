using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception;
using Xunit;

namespace Hydronom.Core.Tests.Perception;

public sealed class PerceptionTrackContinuityTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 8, 11, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void HydP03_CrossingTracks_TemporaryOcclusion_AndGhostRejection_MaintainIdentityAndUnknownSpaceInvariant()
    {
        var tracker = new PerceptionTrackContinuityEngine(
            associationGateM: 2.0,
            minHitsToConfirm: 2,
            maxOcclusionCoastSec: 2.0,
            maxVisibleMissesBeforeLost: 2);

        // Occluding pillar at (10, 0, 0) with radius 1.2m creates a shadow behind x > 11.2, y ~ 0
        var occluders = new[] { new OccluderSphere("pillar_1", new Vec3(10.0, 0.0, 0.0), 1.2) };
        var scanBase = new SensorFovScan(Vec3.Zero, SensorYawRad: 0.0, HorizontalHalfFovRad: Math.PI / 3.0, MaxRangeM: 30.0, EpochUtc);

        // 1. Visibility invariant: out-of-FOV & occluded shadow are NEVER classified as ObservedFree!
        Assert.Equal(SpaceVisibilityState.OutOfFovUnknown,
            PerceptionTrackContinuityEngine.ClassifySpacePoint(new Vec3(-5.0, 0.0, 0.0), scanBase, occluders));
        Assert.Equal(SpaceVisibilityState.OccludedUnknown,
            PerceptionTrackContinuityEngine.ClassifySpacePoint(new Vec3(14.0, 0.0, 0.0), scanBase, occluders));
        Assert.Equal(SpaceVisibilityState.ObservedFree,
            PerceptionTrackContinuityEngine.ClassifySpacePoint(new Vec3(6.0, 3.0, 0.0), scanBase, occluders));

        // 2. Two targets crossing each other at x=15m; target A also passes briefly behind pillar shadow around steps 6..7!
        //    Plus inject a single-scan ghost target at step 4!
        var truthHistory = new List<IReadOnlyDictionary<string, Vec3>>();
        var outputHistory = new List<IReadOnlyList<TrackedObjectState>>();
        bool observedCoasting = false;

        for (int step = 0; step < 14; step++)
        {
            double t = step * 0.25;
            var ts = EpochUtc.AddSeconds(t);
            var scan = scanBase with { CaptureUtc = ts };

            // Target A moves along y = -3.0 + 2.0*t at x = 15.0 (crosses y=0 shadow around t=1.5s, steps 5..7)
            var posA = new Vec3(15.0, -3.0 + 2.0 * t, 0.0);
            // Target B moves diagonally in opposite Y direction at x = 15.0 + 0.8*(t-1.5), y = +3.0 - 2.0*t
            var posB = new Vec3(15.5, 3.0 - 2.0 * t, 0.0);

            var truth = new Dictionary<string, Vec3> { ["target_A"] = posA, ["target_B"] = posB };
            var dets = new List<RawTargetDetection>();

            if (PerceptionTrackContinuityEngine.ClassifySpacePoint(posA, scan, occluders) != SpaceVisibilityState.OccludedUnknown)
                dets.Add(new RawTargetDetection($"detA-{step}", posA, 0.95, ts));
            if (PerceptionTrackContinuityEngine.ClassifySpacePoint(posB, scan, occluders) != SpaceVisibilityState.OccludedUnknown)
                dets.Add(new RawTargetDetection($"detB-{step}", posB, 0.95, ts));

            // Inject single-frame ghost false target at step 4 -> MUST remain Tentative and NEVER confirm!
            if (step == 4)
                dets.Add(new RawTargetDetection("ghost-1", new Vec3(8.0, 4.0, 0.0), 0.70, ts));

            var tracks = tracker.UpdateScan(scan, dets, occluders);
            if (tracks.Any(tr => tr.State == TrackLifecycleState.OccludedCoasting && tr.ObservationAgeSeconds > 0.0))
                observedCoasting = true;

            if (step >= 1) // after 2-hit confirmation warm-up
            {
                truthHistory.Add(truth);
                outputHistory.Add(tracks);
            }
        }

        Assert.True(observedCoasting, "Target passing behind pillar shadow MUST enter OccludedCoasting with aged LastReliableObservationUtc.");

        var metrics = PerceptionTrackContinuityEngine.EvaluateAgainstLabeledWorld(truthHistory, outputHistory, matchThresholdM: 1.5);
        Assert.Equal(0, metrics.IdSwitchCount);
        Assert.Equal(0, metrics.ConfirmedFalseAlarmCount);
        Assert.True(metrics.MatchedTruthSteps >= 22, $"Expected continuous tracking across crossing + occlusion, matched={metrics.MatchedTruthSteps}");
    }
}
