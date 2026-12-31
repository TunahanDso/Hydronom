using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Perception.Localization;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Runtime.FusionRuntime;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// P13.2 Sections 3 &amp; 4: Real Hydronom.Runtime.FusionRuntime.StateEstimatorRunner + StateAuthorityManager
/// integration tests for GNSS-denied localization across DERUN (DVL+Depth+IMU), ARAZİ (WheelOdom+ZUPT+IMU),
/// DEMİRAĞ (Baro+VisualOdometry+IMU), explicit unobservable axes, confidence decay, and GNSS re-acquisition.
/// </summary>
public sealed class P13GnssDeniedRuntimeFusionTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void RuntimeFusionChain_DerunSubmergedDvlAndDepth_OutperformsInertialOnly_AndFeedsStateAuthority()
    {
        var world = new ConfluenceReferenceWorld();
        var dvlModel = new UnderwaterDvlSensorModel(new SensorPhysicsParameters
        {
            SensorId = "dvl_derun", VehicleId = "derun-01", CoordinateFrame = "base_link",
            RateHz = 5.0, NoiseStd = 0.04, DropoutProbability = 0.0, PowerConsumptionWatts = 6.0
        }, seed: 1401);
        var imuModel = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = "imu_derun", VehicleId = "derun-01", CoordinateFrame = "base_link",
            RateHz = 5.0, InitialBias = 0.06, DriftRatePerSec = 0.004, DropoutProbability = 0.0, PowerConsumptionWatts = 0.8
        }, seed: 1402);

        var aidedRunner = StateEstimatorRunner.CreateForLocalizationMode(RuntimeLocalizationMode.HealthAndCovarianceSupervised);
        var inertialRunner = StateEstimatorRunner.CreateForLocalizationMode(RuntimeLocalizationMode.InertialOnly);

        var startPos = new Vec3(100.0, 13.0, -5.0);
        var trueVel = new Vec3(1.2, 0.0, 0.0);
        ((GnssDeniedErrorStateKalmanEstimator)aidedRunner.Estimator).InitializeState("derun-01", "map", startPos, trueVel, Vec3.Zero, T0);
        ((GnssDeniedErrorStateKalmanEstimator)inertialRunner.Estimator).InitializeState("derun-01", "map", startPos, trueVel, Vec3.Zero, T0);

        var authority = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        var opState = VehicleOperationalState.CreateInitial("derun-01", StateAuthorityMode.CSharpPrimary)
            with { TimestampUtc = T0.AddSeconds(-1), FrameId = "map" };

        int acceptedByAuthority = 0;
        double dt = 0.2;
        for (int k = 1; k <= 150; k++) // 30 seconds submerged without GNSS!
        {
            double t = k * dt;
            var ts = T0.AddSeconds(t);
            var truePos = new Vec3(startPos.X + trueVel.X * t, startPos.Y, startPos.Z);

            var imuOut = imuModel.Sample(new Vec3(0, 0, 9.80665), Vec3.Zero, 0, 0, 0, 10.0, ts, t, dt);
            var dvlOut = dvlModel.Sample(world, truePos, trueVel, 0, 0, 0, ts, t, dt);
            var depthSample = CreateDepthSample("depth_derun", 5.0, null, ts, k);

            var samples = new List<SensorSample> { depthSample };
            var imuCore = imuModel.ToCoreSensorSample(imuOut, ts);
            var dvlCore = dvlModel.ToCoreSensorSample(dvlOut, ts);
            if (imuCore.HasValue) samples.Add(imuCore.Value);
            if (dvlCore.HasValue) samples.Add(dvlCore.Value);

            var ctx = new FusionContext("derun-01", ts, "map", 1500.0, $"derun-{k}");
            var candAided = aidedRunner.Run(samples, ctx);
            var candInertial = inertialRunner.Run(samples, ctx);

            Assert.NotNull(candAided);
            Assert.NotNull(candInertial);

            var authRes = authority.Evaluate(opState, candAided!.Value, ts);
            if (authRes.Decision == StateUpdateDecision.Accepted)
            {
                opState = authRes.StateAfter;
                acceptedByAuthority++;
            }
        }

        Assert.True(acceptedByAuthority >= 140, $"Expected Runtime StateAuthority to accept aided estimates, got {acceptedByAuthority}/150");

        var finalTrue = new Vec3(startPos.X + trueVel.X * 30.0, startPos.Y, startPos.Z);
        var aidedPos = ((GnssDeniedErrorStateKalmanEstimator)aidedRunner.Estimator).EstimatedPositionWorld;
        var inertialPos = ((GnssDeniedErrorStateKalmanEstimator)inertialRunner.Estimator).EstimatedPositionWorld;

        double aidedErr = Math.Sqrt(Math.Pow(aidedPos.X - finalTrue.X, 2) + Math.Pow(aidedPos.Y - finalTrue.Y, 2) + Math.Pow(aidedPos.Z - finalTrue.Z, 2));
        double inertialErr = Math.Sqrt(Math.Pow(inertialPos.X - finalTrue.X, 2) + Math.Pow(inertialPos.Y - finalTrue.Y, 2) + Math.Pow(inertialPos.Z - finalTrue.Z, 2));

        Assert.True(aidedErr < inertialErr * 0.35, $"DVL+Depth aided ESKF ({aidedErr:F2}m) must vastly outperform inertial-only ({inertialErr:F2}m)");

        var healthAided = aidedRunner.LastLocalizationHealth!;
        var healthInertial = inertialRunner.LastLocalizationHealth!;
        Assert.Equal(LocalizationHealthMode.AidedDeadReckoning, healthAided.HealthMode);
        Assert.Contains("PositionX", healthInertial.Observability.UnobservableAxes);
        Assert.Equal(AxisObservabilityStatus.Observable, healthAided.Observability.PositionZ);
        Assert.True(healthAided.Confidence01 < 0.90, "Confidence must degrade honestly without GNSS anchor.");
    }

    [Fact]
    public void RuntimeFusionChain_AraziWheelOdometryWithPatinajAndZupt_AndDemiragVoBaro_ReacquiresGnss()
    {
        var world = new ConfluenceReferenceWorld();
        var wheelModel = new WheelOdometrySensorModel(new SensorPhysicsParameters
        {
            SensorId = "wheel_arazi", VehicleId = "arazi-01", CoordinateFrame = "base_link",
            RateHz = 5.0, NoiseStd = 0.04, DropoutProbability = 0.0, PowerConsumptionWatts = 0.4
        }, wheelRadiusM: 0.22, ticksPerRevolution: 1024, baseSlipRatio: 0.02, seed: 1403);
        var imuModel = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = "imu_arazi", VehicleId = "arazi-01", CoordinateFrame = "base_link",
            RateHz = 5.0, InitialBias = 0.05, DropoutProbability = 0.0, PowerConsumptionWatts = 0.8
        }, seed: 1404);

        var runner = StateEstimatorRunner.CreateForLocalizationMode(RuntimeLocalizationMode.HealthAndCovarianceSupervised);
        var eskf = (GnssDeniedErrorStateKalmanEstimator)runner.Estimator;
        eskf.InitializeState("arazi-01", "map", new Vec3(-750, -250, 8.0), new Vec3(1.5, 0, 0), Vec3.Zero, T0);

        double dt = 0.2;
        double confEarly = 0, confLateOutage = 0;

        // 1. 15s tunnel drive: cruise k=1..45, realistic braking k=46..50 (-1.5 m/s^2), stationary k=51..75 -> ZUPT!
        double curPosX = -750.0;
        double curVelX = 1.5;
        for (int k = 1; k <= 75; k++)
        {
            double t = k * dt;
            var ts = T0.AddSeconds(t);
            double trueAx = (k >= 46 && k <= 50) ? -1.5 : 0.0;
            curVelX = Math.Max(0.0, curVelX + trueAx * dt);
            curPosX += curVelX * dt;
            var vel = new Vec3(curVelX, 0, 0);
            var pos = new Vec3(curPosX, -250, 8.0);

            var imuOut = imuModel.Sample(new Vec3(trueAx, 0, 9.80665), Vec3.Zero, 0, 0, 0, 22.0, ts, t, dt);
            var odomOut = wheelModel.Sample(world, pos, vel, 0, ts, t, dt,
                new WheelOdometryFaultOptions(WheelSpinPatinaj: k >= 20 && k <= 25));

            var samples = new List<SensorSample>();
            if (imuModel.ToCoreSensorSample(imuOut, ts) is { } im) samples.Add(im);
            if (wheelModel.ToCoreSensorSample(odomOut, ts) is { } wh) samples.Add(wh);

            var cand = runner.Run(samples, new FusionContext("arazi-01", ts, "map", 1500.0, $"arazi-{k}"));
            Assert.NotNull(cand);
            if (k == 5) confEarly = runner.LastLocalizationHealth!.Confidence01;
            if (k == 45) confLateOutage = runner.LastLocalizationHealth!.Confidence01;
        }

        // Confidence decays during outage; ZUPT activates during stationary phase; patinaj spikes rejected!
        Assert.True(confLateOutage <= confEarly, $"Expected confidence decay during outage ({confEarly:F3} -> {confLateOutage:F3})");
        Assert.Equal(LocalizationHealthMode.ZeroVelocityConstrained, runner.LastLocalizationHealth!.HealthMode);
        Assert.True(eskf.RejectedMeasurementCount > 0, "Expected Mahalanobis gating to reject wheel spin (patinaj) spikes!");

        // 2. Exit tunnel -> GNSS returns and smoothly re-anchors position!
        var gnssModel = new EnvironmentalGnssSensorModel(new SensorPhysicsParameters
        {
            SensorId = "gnss_arazi", VehicleId = "arazi-01", CoordinateFrame = "map",
            RateHz = 5.0, BaseUncertainty = 0.5, NoiseStd = 0.2, DropoutProbability = 0.0
        }, seed: 1405);
        var exitPos = new Vec3(-735.0, -250.0, 8.0);
        var tExit = T0.AddSeconds(15.2);
        var gnssOut = gnssModel.Sample(world, new Vec3(0, 0, 1.0), Vec3.Zero, 0, 0, 0, tExit, 15.2, 0.2);
        // Place valid GPS sample at exitPos
        var gnssReacq = gnssModel.ToCoreSensorSample(gnssOut with { MeasuredPositionWorld = exitPos }, tExit);
        Assert.NotNull(gnssReacq);

        var candReacq = runner.Run(new[] { gnssReacq!.Value }, new FusionContext("arazi-01", tExit, "map", 1500.0, "arazi-reacq"));
        Assert.NotNull(candReacq);
        Assert.Equal(LocalizationHealthMode.ReacquiringGnss, runner.LastLocalizationHealth!.HealthMode);
        Assert.True(eskf.LastReacquisitionTimeSeconds >= 15.0);
        double errAfterReacq = Math.Sqrt(Math.Pow(eskf.EstimatedPositionWorld.X - exitPos.X, 2) + Math.Pow(eskf.EstimatedPositionWorld.Y - exitPos.Y, 2));
        Assert.True(errAfterReacq < 2.0, $"Expected GNSS re-acquisition error < 2.0m, got {errAfterReacq:F2}m");

        // 3. DEMIRAG Visual Odometry adapter + Barometric altitude constraint
        var stubVo = new FixedDeltaVoAdapter(new Vec3(0.4, 0.0, 0.0), 0.2);
        var voRunner = StateEstimatorRunner.CreateForLocalizationMode(RuntimeLocalizationMode.HealthAndCovarianceSupervised, visualOdometry: stubVo);
        ((GnssDeniedErrorStateKalmanEstimator)voRunner.Estimator).InitializeState("demirag-01", "map", new Vec3(0, 0, 40.0), new Vec3(2.0, 0, 0), Vec3.Zero, T0);
        var baro = CreateDepthSample("baro_demirag", 0.0, altitudeM: 40.5, T0.AddSeconds(0.2), 1);
        var voCand = voRunner.Run(new[] { baro }, new FusionContext("demirag-01", T0.AddSeconds(0.2), "map", 1500.0, "vo-1"));
        Assert.NotNull(voCand);
        Assert.Contains(voRunner.LastLocalizationHealth!.ActiveAidingSensors, s => s.StartsWith("vo:", StringComparison.Ordinal));
        Assert.Equal(AxisObservabilityStatus.Observable, voRunner.LastLocalizationHealth!.Observability.PositionZ);
    }

    private static SensorSample CreateDepthSample(string sensorId, double depthM, double? altitudeM, DateTime ts, long seq)
    {
        var data = new DepthSampleData(depthM, PressureKPa: 101.3 + depthM * 9.8, AltitudeMeters: altitudeM, TemperatureC: 15.0, Valid: true);
        var id = SensorIdentity.Create(sensorId, "p13_depth_baro", SensorDataKind.Depth, "base_link", "Depth/Baro");
        var src = SensorSourceInfo.Sim("p13_depth_baro");
        var qual = SensorQuality.Good(SensorBackendKind.Sim, "p13_depth_baro", simulated: true, confidence: 0.94);
        var timing = SensorTiming.FromCapture(ts, ts, ts, 5.0, 5.0);
        return SensorSample.Create(id, src, seq, SensorDataKind.Depth, data, qual, timing);
    }

    private sealed class FixedDeltaVoAdapter : IVisualOdometryAdapter
    {
        private readonly Vec3 _deltaBody;
        private readonly double _dtS;
        public FixedDeltaVoAdapter(Vec3 deltaBody, double dtS) { _deltaBody = deltaBody; _dtS = dtS; }
        public string AdapterName => "stereo_vo_test";
        public bool IsReady => true;
        public bool TryConsumeLatestDelta(DateTime currentUtc, out VisualOdometryDelta? delta)
        {
            delta = new VisualOdometryDelta("vo0", currentUtc.AddSeconds(-_dtS), currentUtc, _deltaBody, 0.0, 0.04, 0.005, 65, true);
            return true;
        }
    }
}
