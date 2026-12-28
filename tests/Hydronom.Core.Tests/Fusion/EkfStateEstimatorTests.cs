using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Xunit;

namespace Hydronom.Core.Tests.Fusion;

public sealed class EkfStateEstimatorTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 4, 12, 0, 0, DateTimeKind.Utc);

    private static double NextGaussian(Random rng, double std)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2) * std;
    }

    [Fact]
    public void HydF05_02_EkfTurningTrajectory_BeatsRawGpsRmse_RejectsOutlierSpike_AndKeepsPsdCovariance()
    {
        var rng = new Random(20260904);
        const double gpsNoiseStd = 1.0;
        const double dt = 0.1;
        const int steps = 200; // 20 s curved circular trajectory
        const double radius = 15.0;
        const double omega = 0.15; // rad/s

        var ekf = new EkfStateEstimator(new EkfOptions(
            ProcessNoisePosM2PerSec: 0.01,
            ProcessNoiseVelMps2PerSec: 0.35,
            GpsPositionNoiseStdM: gpsNoiseStd,
            GpsMahalanobisGate2D: 13.816));

        ekf.InitializeState(
            positionM: new Vec3(radius, 0.0, -1.5),
            velocityMps: new Vec3(0.0, radius * omega, 0.0),
            attitudeRad: new Vec3(0.0, 0.0, Math.PI * 0.5),
            timestampUtc: EpochUtc);

        double sumRawSq = 0.0;
        double sumEkfSq = 0.0;
        double sumNees = 0.0;
        int validSteps = 0;

        for (int i = 1; i <= steps; i++)
        {
            double t = i * dt;
            double theta = omega * t;
            double trueX = radius * Math.Cos(theta);
            double trueY = radius * Math.Sin(theta);
            double trueZ = -1.5;
            double trueYaw = theta + Math.PI * 0.5;

            ekf.Predict(dt, angularRateRadPerSec: new Vec3(0, 0, omega));

            // Inject a deliberate 45 m GPS multipath spike at step 100!
            if (i == 100)
            {
                var spikeRes = ekf.UpdateGpsHorizontalPosition(trueX + 45.0, trueY - 35.0, gpsNoiseStd);
                Assert.False(spikeRes.Accepted, "45m GPS outlier jump MUST be rejected by Mahalanobis gate.");
                Assert.True(spikeRes.MahalanobisDistanceSq > 13.816);
                Assert.True(ekf.RejectedOutlierCount >= 1);
            }
            else
            {
                double measX = trueX + NextGaussian(rng, gpsNoiseStd);
                double measY = trueY + NextGaussian(rng, gpsNoiseStd);
                var upd = ekf.UpdateGpsHorizontalPosition(measX, measY, gpsNoiseStd);
                Assert.True(upd.Accepted);

                ekf.UpdateDepth(1.5 + NextGaussian(rng, 0.08), 0.10);
                ekf.UpdateImuAttitude(0.0, 0.0, trueYaw + NextGaussian(rng, 0.02), 0.03);

                if (i > 15)
                {
                    double rawErrSq = Math.Pow(measX - trueX, 2) + Math.Pow(measY - trueY, 2);
                    double ekfErrSq = Math.Pow(ekf.EstimatedPositionM.X - trueX, 2) + Math.Pow(ekf.EstimatedPositionM.Y - trueY, 2);
                    sumRawSq += rawErrSq;
                    sumEkfSq += ekfErrSq;
                    sumNees += ekf.CurrentCovariance.ComputePositionNees(ekf.EstimatedPositionM - new Vec3(trueX, trueY, trueZ));
                    validSteps++;
                }
            }

            var cov = ekf.CurrentCovariance;
            Assert.True(cov.IsSymmetric(), $"Covariance lost symmetry at step {i}.");
            Assert.True(cov.IsPositiveSemiDefinite(), $"Covariance lost PSD at step {i}.");
        }

        double rawRmse = Math.Sqrt(sumRawSq / validSteps);
        double ekfRmse = Math.Sqrt(sumEkfSq / validSteps);
        double meanPosNees = sumNees / validSteps;

        Assert.True(ekfRmse < rawRmse * 0.80, $"EKF RMSE ({ekfRmse:F3} m) must significantly improve over raw GPS RMSE ({rawRmse:F3} m).");
        Assert.InRange(meanPosNees, 0.2, 12.0);
        Assert.Equal(1, ekf.RejectedOutlierCount);
    }

    [Fact]
    public void HydF05_02_EkfImplementsStateEstimatorInterface_AndRejectsInvalidCovarianceOrNegativeDt()
    {
        var ekf = new EkfStateEstimator();
        var t1 = EpochUtc.AddMilliseconds(100);

        var imuIdentity = SensorIdentity.Create("imu0", "sim_imu", SensorDataKind.Imu, "base_link", "IMU");
        var gpsIdentity = SensorIdentity.Create("gps0", "sim_gps", SensorDataKind.Gps, "map", "GPS");
        var depthIdentity = SensorIdentity.Create("depth0", "sim_depth", SensorDataKind.Depth, "depth_link", "Depth");

        var timing = SensorTiming.FromCapture(t1, t1, t1, 10.0, 10.0);
        var q = SensorQuality.Good(SensorBackendKind.Sim, "sim", simulated: true, confidence: 0.92);
        var src = SensorSourceInfo.Sim("sim_ekf");

        var samples = new List<SensorSample>
        {
            SensorSample.Create(imuIdentity, src, 1, SensorDataKind.Imu,
                new ImuSampleData(0, 0, 9.81, 0, 0, 0.05, null, null, null, null, 0.5, -0.3, 15.0), q, timing, "cal-1", "t-imu"),
            SensorSample.Create(gpsIdentity, src, 1, SensorDataKind.Gps,
                new GpsSampleData(41.0, 29.0, 0.0, 3.0, 4.0, 0.0, 0.8, 15.0, 0.9, 3, 12), q, timing, "cal-1", "t-gps"),
            SensorSample.Create(depthIdentity, src, 1, SensorDataKind.Depth,
                new DepthSampleData(1.2, 113_000.0, 18.0, null, true), q, timing, "cal-1", "t-depth")
        };

        var ctx = FusionContext.Create("mavera-01", "map") with { TimestampUtc = t1 };
        var candidate = ekf.Estimate(samples, ctx);
        Assert.NotNull(candidate);
        Assert.True(candidate!.Value.IsFinite);
        Assert.NotNull(candidate.Value.TemporalEvidence);
        Assert.True(ekf.CurrentCovariance.IsPositiveSemiDefinite());

        // Negative checks: non-PSD covariance and negative dt fail closed
        Assert.Throws<ArgumentOutOfRangeException>(() => ekf.Predict(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StateCovariance.Diagonal(-1, 1, 1, 1, 1, 1, 1, 1, 1));
        var badMat = new double[9, 9];
        for (int i = 0; i < 9; i++) badMat[i, i] = 1.0;
        badMat[0, 1] = 2.0; badMat[1, 0] = 2.0; // eigenvalue = -1 -> indefinite!
        Assert.Throws<ArgumentException>(() => StateCovariance.FromMatrix(badMat));
    }
}
