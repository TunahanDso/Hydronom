using System;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Perception.Localization;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// P13.3 Sections 4 &amp; 5: Verifies Covariance Intersection cooperative localization, all 8 safety/risk
/// rejection guards (duplicate, circular rumour loop, stale, frame mismatch, clock skew, target mismatch,
/// outlier, non-collapsing covariance), and 19-state ESKF slip-scale &amp; water-current estimation.
/// </summary>
public sealed class P13_3CooperativeLocalizationTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CooperativeLocalization_DemiragAssistsMavera_AndBlocksAll7RiskVectors()
    {
        // MAVERA drifted 7.5 m off truth during GNSS outage with large horizontal std (8.0 m)
        var maveraEskf = new GnssDeniedErrorStateKalmanEstimator();
        maveraEskf.InitializeState("mavera-01", "map", new Vec3(417.5, 2.0, 1.5), Vec3.Zero, Vec3.Zero, T0, initialPosStdM: 6.0);
        var maveraCoop = new CooperativeLocalizationEngine("mavera-01", maveraEskf);

        var trueMaveraPos = new Vec3(410.0, 0.0, 1.5);
        double errBefore = Math.Sqrt(Math.Pow(maveraEskf.EstimatedPositionWorld.X - trueMaveraPos.X, 2) +
                                     Math.Pow(maveraEskf.EstimatedPositionWorld.Y - trueMaveraPos.Y, 2));

        // 1. Valid visual relative pose aid from DEMIRAG (true position + 0.4m noise, std 1.4m)
        var validAid = new CooperativeAidMessage(
            "aid-dm-1", "demirag-01", "mavera-01", "demirag_rgb", "VisualRelativePose",
            T0.AddSeconds(1.0), T0.AddSeconds(1.05), "map",
            new Vec3(410.4, -0.2, 1.5), new Vec3(1.4, 1.4, 1.8), 0.88,
            new[] { "demirag-01" });

        var resOk = maveraCoop.EvaluateAndApply(validAid, T0.AddSeconds(1.2));
        Assert.True(resOk.Accepted);
        Assert.Equal(CooperativeRejectionReason.None, resOk.RejectionReason);
        Assert.True(resOk.PositionStdAfterM < resOk.PositionStdBeforeM);
        Assert.True(resOk.CovarianceIntersectionOmega is >= 0.05 and <= 0.95);

        double errAfter = Math.Sqrt(Math.Pow(maveraEskf.EstimatedPositionWorld.X - trueMaveraPos.X, 2) +
                                    Math.Pow(maveraEskf.EstimatedPositionWorld.Y - trueMaveraPos.Y, 2));
        Assert.True(errAfter < errBefore * 0.4, $"Expected cooperative aid to slash MAVERA error ({errBefore:F2}m -> {errAfter:F2}m).");

        // MAVERA's outgoing lineage now contains BOTH mavera-01 and demirag-01!
        var maveraLineage = maveraCoop.GetOutgoingDependencyChain();
        Assert.Contains("demirag-01", maveraLineage);

        // 2. Duplicate observation MUST be rejected!
        var resDup = maveraCoop.EvaluateAndApply(validAid, T0.AddSeconds(1.3));
        Assert.False(resDup.Accepted);
        Assert.Equal(CooperativeRejectionReason.DuplicateObservation, resDup.RejectionReason);

        // 3. Circular rumour loop: ARAZI sends aid whose dependency chain already includes mavera-01 -> REJECTED!
        var circular = validAid with
        {
            ObservationId = "aid-loop-1",
            ObservingVehicleId = "arazi-01",
            CaptureTimestampUtc = T0.AddSeconds(1.4),
            SentTimestampUtc = T0.AddSeconds(1.45),
            DependencyVehicleChain = new[] { "arazi-01", "mavera-01" }
        };
        var resCirc = maveraCoop.EvaluateAndApply(circular, T0.AddSeconds(1.5));
        Assert.False(resCirc.Accepted);
        Assert.Equal(CooperativeRejectionReason.CircularDependency, resCirc.RejectionReason);

        // 4. Stale observation -> REJECTED!
        var stale = validAid with
        {
            ObservationId = "aid-stale-1",
            CaptureTimestampUtc = T0.AddSeconds(-10.0),
            SentTimestampUtc = T0.AddSeconds(-9.9)
        };
        Assert.Equal(CooperativeRejectionReason.StaleObservation, maveraCoop.EvaluateAndApply(stale, T0.AddSeconds(1.5)).RejectionReason);

        // 5. Coordinate frame mismatch -> REJECTED!
        var badFrame = validAid with { ObservationId = "aid-frame-1", CoordinateFrame = "ned_local", CaptureTimestampUtc = T0.AddSeconds(1.4) };
        Assert.Equal(CooperativeRejectionReason.CoordinateFrameMismatch, maveraCoop.EvaluateAndApply(badFrame, T0.AddSeconds(1.5)).RejectionReason);

        // 6. Future clock skew -> REJECTED!
        var futureSkew = validAid with { ObservationId = "aid-future-1", CaptureTimestampUtc = T0.AddSeconds(5.0), SentTimestampUtc = T0.AddSeconds(5.0) };
        Assert.Equal(CooperativeRejectionReason.ClockSkewOrFutureTimestamp, maveraCoop.EvaluateAndApply(futureSkew, T0.AddSeconds(1.5)).RejectionReason);

        // 7. Target vehicle mismatch -> REJECTED!
        var wrongTarget = validAid with { ObservationId = "aid-wrong-1", TargetVehicleId = "derun-01", CaptureTimestampUtc = T0.AddSeconds(1.4) };
        Assert.Equal(CooperativeRejectionReason.TargetVehicleMismatch, maveraCoop.EvaluateAndApply(wrongTarget, T0.AddSeconds(1.5)).RejectionReason);

        // 8. Extreme outlier -> REJECTED!
        var outlier = validAid with
        {
            ObservationId = "aid-outlier-1",
            CaptureTimestampUtc = T0.AddSeconds(1.4),
            EstimatedTargetWorldPosition = new Vec3(950.0, 950.0, 1.5)
        };
        Assert.Equal(CooperativeRejectionReason.MahalanobisOutlierRejected, maveraCoop.EvaluateAndApply(outlier, T0.AddSeconds(1.5)).RejectionReason);

        // 9. Covariance Intersection NEVER collapses covariance below the tightest input when repeated correlated updates arrive
        double stdTrack = resOk.PositionStdAfterM;
        for (int k = 0; k < 10; k++)
        {
            var repeated = validAid with
            {
                ObservationId = $"aid-corr-{k}",
                CaptureTimestampUtc = T0.AddSeconds(2.0 + k * 0.2),
                SentTimestampUtc = T0.AddSeconds(2.05 + k * 0.2)
            };
            var r = maveraCoop.EvaluateAndApply(repeated, T0.AddSeconds(2.1 + k * 0.2));
            if (r.Accepted) stdTrack = r.PositionStdAfterM;
        }
        // Under CI with input std sqrt(1.4^2 + 1.4^2) = 1.98m, fused horizontal std MUST remain bounded above 1.2m (no artificial collapse to ~0.3m!)
        Assert.True(stdTrack >= 1.20, $"Covariance Intersection must prevent artificial covariance collapse (got {stdTrack:F3}m).");
    }

    [Fact]
    public void Eskf19State_SupportsAcousticReference_ShorelineCorrection_AndWaterCurrentEstimation()
    {
        var eskf = new GnssDeniedErrorStateKalmanEstimator();
        eskf.InitializeState("derun-01", "map", new Vec3(100, 10, -5.0), new Vec3(1.5, 0, 0), Vec3.Zero, T0, initialPosStdM: 5.0);

        // 1. Observe river current (+0.85 m/s along +X) and fuse water-track velocity
        eskf.ObserveWaterCurrent(new Vec3(0.85, 0.10, 0.0), 0.12);
        Assert.True(eskf.EstimatedWaterCurrentWorld.X > 0.5);
        Assert.True(eskf.ApplyWaterTrackVelocity(new Vec3(0.65, -0.10, 0.0), 0.15));
        Assert.True(Math.Abs(eskf.EstimatedVelocityWorld.X - 1.5) < 0.35);

        // 2. Acoustic position reference from MAVERA pulls drifted DERUN estimate toward (106, 10, -5)
        Assert.True(eskf.ApplyAcousticPositionReference(new Vec3(106.0, 10.0, -5.0), horizStdM: 1.5, vertStdM: 0.5, T0.AddSeconds(1)));
        Assert.True(eskf.EstimatedPositionWorld.X > 103.5);

        // 3. Shoreline lateral Y correction pulls Y estimate
        Assert.True(eskf.ApplyShorelineLateralCorrection(12.0, stdM: 0.8));
        Assert.True(eskf.EstimatedPositionWorld.Y > 11.0);
        Assert.NotNull(eskf.MeanNis);
    }
}
