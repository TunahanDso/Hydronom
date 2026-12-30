using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Hardware.Health;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13 Sections 4, 5, 6, 7, 8, 9:
/// Physical sensor models, strict occlusion regression tests, GNSS outage -> Fusion/StateAuthority,
/// IMU dead-reckoning drift + SensorHealthMonitor detection, Camera detection-level honesty, and DERUN Sonar.
/// </summary>
public sealed class P13SensorPhysicsAndModelsTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SensorPhysicsParameters_RejectsUntaggedIdealReferenceMode_AndTracksEnergy()
    {
        var untagged = new SensorPhysicsParameters
        {
            SensorId = "gnss_bad",
            VehicleId = "mavera-01",
            IdealReferenceMode = true,
            IdealReferenceReasonTag = null
        };
        Assert.Throws<InvalidOperationException>(() => untagged.Validate());

        var tagged = untagged with { IdealReferenceReasonTag = "unit-test-reference-only", PowerConsumptionWatts = 3.6 };
        tagged.Validate();

        var ledger = new SensorEnergyLedger(3.6);
        for (int i = 0; i < 100; i++)
            ledger.RecordStep(1.0); // 100 s at 3.6 W = 0.1 Wh
        Assert.Equal(0.1, ledger.TotalEnergyWh, 6);
        Assert.Equal(100, ledger.SampleCount);
    }

    [Fact]
    public void EnvironmentalGnss_ModelsAllRegimes_Reacquisition_AndFusionStateAuthorityDuringOutage()
    {
        var world = new ConfluenceReferenceWorld();
        var gnssCfg = new SensorPhysicsParameters
        {
            SensorId = "gnss_main",
            VehicleId = "mavera-01",
            CoordinateFrame = "map",
            RateHz = 5.0,
            BaseUncertainty = 0.6,
            NoiseStd = 0.25,
            DropoutProbability = 0.0,
            PowerConsumptionWatts = 1.8
        };
        var gnss = new EnvironmentalGnssSensorModel(gnssCfg, seed: 5001, reacquisitionTimeS: 2.0);
        var imu = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = "imu_main",
            VehicleId = "mavera-01",
            CoordinateFrame = "base_link",
            RateHz = 50.0,
            DropoutProbability = 0.0,
            PowerConsumptionWatts = 0.8
        }, seed: 6001);

        // 1. Open sky on river -> valid fix, low HDOP
        var openSample = gnss.Sample(world, new Vec3(0, 0, 1.0), new Vec3(1.5, 0, 0), 0, 0, 0, T0, 0.0, 0.2);
        Assert.True(openSample.HasFix);
        Assert.Equal("open_sky", openSample.EnvironmentRegime);
        Assert.True(openSample.VisibleSatellites >= 10);
        Assert.True(openSample.Hdop < 1.5);
        Assert.True(double.IsFinite(openSample.PhysicalGeometricErrorM));
        Assert.True(double.IsFinite(openSample.PhenomenologicalErrorM));

        // Feed valid GNSS + IMU into real GpsImuStateEstimator & StateAuthorityManager
        var estimator = new GpsImuStateEstimator();
        var authority = new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary);
        var currentState = VehicleOperationalState.CreateInitial("mavera-01", StateAuthorityMode.CSharpPrimary)
            with { TimestampUtc = T0.AddSeconds(-1), FrameId = "map" };

        var imuOut = imu.Sample(new Vec3(0, 0, 9.81), Vec3.Zero, 0, 0, 0, 18.0, T0, 0.0, 0.2);
        var coreGps = gnss.ToCoreSensorSample(openSample, T0);
        var coreImu = imu.ToCoreSensorSample(imuOut, T0);
        Assert.NotNull(coreGps);
        Assert.NotNull(coreImu);

        var fusedOk = estimator.Fuse(
            new[] { coreGps!.Value, coreImu!.Value },
            new FusionContext("mavera-01", T0, "map", 1500.0, "p13-gnss-ok"));
        Assert.NotNull(fusedOk);
        Assert.True(fusedOk!.Value.IsValid);

        var candidate = fusedOk.Value.ToCandidate(VehicleStateSourceKind.CSharpFusion, "p13_gnss_imu_fusion");
        var authOk = authority.Evaluate(currentState, candidate, T0);
        Assert.Equal(StateUpdateDecision.Accepted, authOk.Decision);

        // 2. Under bridge (x=410, y=0, z=1.5) -> immediate loss of fix; Fusion MUST NOT fabricate position!
        var bridgeOut = gnss.Sample(world, new Vec3(410, 0, 1.5), new Vec3(1.5, 0, 0), 0, 0, 0, T0.AddSeconds(1), 1.0, 0.2);
        Assert.False(bridgeOut.HasFix);
        Assert.Equal("UNDER_BRIDGE_ROOF_OCCLUSION", bridgeOut.OutageReason);
        Assert.Null(gnss.ToCoreSensorSample(bridgeOut));

        var imuBridge = imu.Sample(new Vec3(0, 0, 9.81), Vec3.Zero, 0, 0, 0, 18.0, T0.AddSeconds(1), 1.0, 0.2);
        var fusedOutage = estimator.Fuse(
            new[] { imu.ToCoreSensorSample(imuBridge, T0.AddSeconds(1))!.Value },
            new FusionContext("mavera-01", T0.AddSeconds(1), "map", 1500.0, "p13-gnss-outage"));
        Assert.Null(fusedOutage); // Strictly refuses to synthesize GPS pose during outage!

        // 3. Underwater -> total RF attenuation
        var subOut = gnss.Sample(world, new Vec3(0, 0, -4.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(2), 2.0, 0.2);
        Assert.False(subOut.HasFix);
        Assert.Equal("UNDERWATER_RF_ATTENUATION", subOut.OutageReason);

        // 4. Tunnel (x=-750, y=-250, z=8.0) -> total occlusion
        var tunnelOut = gnss.Sample(world, new Vec3(-750, -250, 8.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(3), 3.0, 0.2);
        Assert.False(tunnelOut.HasFix);
        Assert.Equal("TUNNEL_TOTAL_OCCLUSION", tunnelOut.OutageReason);

        // 5. Return to open sky -> enters re-acquisition timer before restoring fix!
        var reAcq1 = gnss.Sample(world, new Vec3(0, 0, 1.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(4), 4.0, 1.0);
        Assert.False(reAcq1.HasFix);
        Assert.True(reAcq1.IsReacquiring);
        Assert.Equal("REACQUIRING_SATELLITE_LOCK", reAcq1.OutageReason);

        var reAcqDone = gnss.Sample(world, new Vec3(0, 0, 1.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(5.5), 5.5, 1.5);
        Assert.True(reAcqDone.HasFix);
        Assert.False(reAcqDone.IsReacquiring);

        // 6. Dense forest (-300, 260) degrades HDOP relative to open sky
        var forestSample = gnss.Sample(world, new Vec3(-300, 260, 25.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(7), 7.0, 0.2);
        Assert.Equal("dense_forest", forestSample.EnvironmentRegime);
        Assert.True(forestSample.Hdop > openSample.Hdop);
    }

    [Fact]
    public void PhysicalImu_AccumulatesDeadReckoningDrift_AndHealthMonitorDetectsStuckFault()
    {
        var imu = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = "imu_nav",
            VehicleId = "arazi-01",
            CoordinateFrame = "base_link",
            RateHz = 20.0,
            InitialBias = 0.08,
            DriftRatePerSec = 0.005,
            DropoutProbability = 0.0,
            MountRotationDeg = new Vec3(0.5, -0.3, 1.2),
            PowerConsumptionWatts = 0.9
        }, seed: 6202);

        // 1. Dead-reckoning drift during 20s GNSS outage at constant velocity (true accel = 0)
        var dr = new InertialDeadReckoningState(Vec3.Zero, new Vec3(2.0, 0.0, 0.0), 0.0);
        double dt = 0.05;
        for (int k = 0; k < 400; k++)
        {
            double t = k * dt;
            var sample = imu.Sample(Vec3.Zero, Vec3.Zero, 0, 0, 0, 42.0, T0.AddSeconds(t), t, dt);
            dr.IntegrateImuStep(sample, dt);
        }
        double trueX = 2.0 * (400 * dt); // 40.0 m
        double driftM = Math.Sqrt(
            Math.Pow(dr.EstimatedPositionWorld.X - trueX, 2) +
            Math.Pow(dr.EstimatedPositionWorld.Y, 2));
        Assert.True(driftM > 1.0, $"Expected realistic dead-reckoning drift > 1.0 m over 20s, got {driftM:F3} m");

        // 2. Saturation clipping check
        var satSample = imu.Sample(new Vec3(120.0, 0, 0), new Vec3(0, 0, 20.0), 0, 0, 0, 25.0, T0.AddSeconds(21), 21.0, dt);
        Assert.True(satSample.Saturated);
        Assert.True(Math.Abs(satSample.AccelBodyMps2.X) <= 40.0 + 1e-9);
        Assert.True(Math.Abs(satSample.GyroBodyRadSec.Z) <= 8.0 + 1e-9);

        // 3. SensorHealthMonitor detects stuck IMU measurement with measured detection latency
        var healthMonitor = new SensorHealthMonitor(new SensorHealthMonitorOptions
        {
            SensorId = "imu_nav",
            ExpectedRateHz = 20.0,
            StuckRunThreshold = 5
        });

        double faultInjectedAtS = 25.0;
        double? faultDetectedAtS = null;
        for (int k = 0; k < 20; k++)
        {
            double t = faultInjectedAtS + k * dt;
            bool injectStuck = k >= 2;
            var s = imu.Sample(Vec3.Zero, Vec3.Zero, 0, 0, 0, 25.0, T0.AddSeconds(t), t, dt,
                new ImuFaultInjectionOptions(StuckMeasurement: injectStuck));
            var eval = healthMonitor.EvaluateObservation(
                s.Sequence, s.CaptureTimestampUtc, s.CaptureTimestampUtc, s.AccelBodyMps2.X);
            if (injectStuck && eval.ActiveFaults.Contains(SensorFaultKind.StuckMeasurement) && faultDetectedAtS is null)
            {
                faultDetectedAtS = t;
            }
        }

        Assert.NotNull(faultDetectedAtS);
        double detectLatencyS = faultDetectedAtS!.Value - (faultInjectedAtS + 2 * dt);
        Assert.True(detectLatencyS >= 0.0 && detectLatencyS < 1.0, $"Stuck IMU detection latency={detectLatencyS:F3}s");
    }

    [Fact]
    public void PhysicalLidar_StrictlyRespectsOcclusion_Supports2DAnd3D_AndDegradesInFog()
    {
        // Strict occlusion test with wall at x=20m blocking target at x=45m
        var occluderWorld = new WallOcclusionTestWorld(wallX: 20.0, targetX: 45.0, fogVisibilityM: 5000.0, rainMmHr: 0.0);
        var lidar2D = new PhysicalLidarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "lidar_2d",
            VehicleId = "arazi-01",
            CoordinateFrame = "lidar_link",
            MinRangeM = 0.3,
            MaxRangeM = 80.0,
            HorizontalFovDeg = 60.0,
            RateHz = 10.0,
            NoiseStd = 0.03,
            DropoutProbability = 0.0,
            PowerConsumptionWatts = 8.0
        }, horizontalBeams: 31, verticalRingAnglesDeg: new[] { 0.0 }, seed: 7001);

        var scan2D = lidar2D.Scan(occluderWorld, new Vec3(0, 0, 1.5), 0, 0, 0, T0, 0.0, 0.1);
        Assert.False(scan2D.Is3D);
        Assert.True(scan2D.ValidReturns > 20);
        // CRITICAL OCCLUSION ASSERTION: NO beam may penetrate past the wall at x=20m to see target at x=45m!
        Assert.All(scan2D.Points, pt => Assert.True(pt.PointWorld.X < 21.5, $"LiDAR penetrated occluder wall! Hit X={pt.PointWorld.X:F2}m"));

        // 3D multi-ring LiDAR in Confluence world vs heavy fog/rain
        var confluence = new ConfluenceReferenceWorld();
        var lidar3D = new PhysicalLidarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "lidar_3d",
            VehicleId = "mavera-01",
            CoordinateFrame = "lidar_3d_link",
            MinRangeM = 0.5,
            MaxRangeM = 120.0,
            HorizontalFovDeg = 180.0,
            RateHz = 10.0,
            NoiseStd = 0.04,
            DropoutProbability = 0.0,
            PowerConsumptionWatts = 14.0
        }, horizontalBeams: 36, verticalRingAnglesDeg: new[] { -10.0, -3.0, 0.0, 5.0 }, seed: 7002);

        var clearScan = lidar3D.Scan(confluence, new Vec3(380, 0, 2.0), 0, 0, 0.0, T0, 0.0, 0.1);
        Assert.True(clearScan.Is3D);
        Assert.True(clearScan.ValidReturns > 0);

        // Foggy river zone (y around 1100) introduces backscatter spurious returns
        var fogWorld = new WallOcclusionTestWorld(wallX: 55.0, targetX: 70.0, fogVisibilityM: 22.0, rainMmHr: 25.0);
        var fogScan = lidar3D.Scan(fogWorld, new Vec3(0, 0, 1.5), 0, 0, 0, T0, 1.0, 0.1);
        Assert.True(fogScan.SpuriousWeatherReturns > 0, "Heavy rain/fog must produce spurious backscatter returns.");
    }

    [Fact]
    public async Task PhysicalCamera_StrictlyBlocksOccludedTargets_DistinguishesThermalVsRgb_AndHonorsDetectionLevel()
    {
        var intrinsics = new CameraLensIntrinsics(1280, 720, HorizontalFovDeg: 70.0, VerticalFovDeg: 43.0, RadialDistortionK1: -0.08);
        var baseCfg = new SensorPhysicsParameters
        {
            SensorId = "cam_01",
            VehicleId = "demirag-01",
            CoordinateFrame = "camera_link",
            MinRangeM = 1.0,
            MaxRangeM = 150.0,
            HorizontalFovDeg = 70.0,
            VerticalFovDeg = 43.0,
            RateHz = 15.0,
            DropoutProbability = 0.0,
            PowerConsumptionWatts = 4.5
        };

        // 1. STRICT OCCLUSION: Wall at x=20m hides Human target at x=45m -> ZERO detections!
        var occludedWorld = new WallOcclusionTestWorld(wallX: 20.0, targetX: 45.0, fogVisibilityM: 2000.0, rainMmHr: 0.0);
        var rgbCam = new PhysicalCameraSensorModel(baseCfg, CameraSensorKind.Rgb, intrinsics, seed: 8001);
        var occludedFrame = await rgbCam.CaptureAsync(occludedWorld, new Vec3(0, 0, 1.5), 0, 0, 0, T0, 0.0, 0.1);
        Assert.Empty(occludedFrame.Detections);
        Assert.Equal(SensorDetectionLevel.GeometryBasedDetection, occludedFrame.DetectionLevel);
        Assert.NotEqual(SensorDetectionLevel.TrainedModelInference, occludedFrame.DetectionLevel);

        // 2. Foggy low-light scenario (no wall): Thermal detects warm human far more reliably than RGB!
        var foggyNightWorld = new WallOcclusionTestWorld(wallX: 999.0, targetX: 40.0, fogVisibilityM: 25.0, rainMmHr: 12.0, ambientLux: 3.0);
        var thermalCam = new PhysicalCameraSensorModel(baseCfg with { SensorId = "cam_thermal" }, CameraSensorKind.Thermal, intrinsics, seed: 8002);
        var rgbNightCam = new PhysicalCameraSensorModel(baseCfg with { SensorId = "cam_rgb" }, CameraSensorKind.Rgb, intrinsics, seed: 8002);

        int thermalHits = 0, rgbHits = 0;
        for (int i = 0; i < 20; i++)
        {
            var tf = await thermalCam.CaptureAsync(foggyNightWorld, new Vec3(0, 0, 1.5), 0, 0, 0, T0.AddSeconds(i * 0.1), i * 0.1, 0.1);
            var rf = await rgbNightCam.CaptureAsync(foggyNightWorld, new Vec3(0, 0, 1.5), 0, 0, 0, T0.AddSeconds(i * 0.1), i * 0.1, 0.1);
            thermalHits += tf.Detections.Count;
            rgbHits += rf.Detections.Count;
        }
        Assert.True(thermalHits > rgbHits, $"Expected Thermal ({thermalHits}) > RGB ({rgbHits}) in foggy night conditions.");

        // 3. Decoupled ICameraImageProvider hook upgrades level to RenderedImage without coupling to wgpu
        var stubProvider = new StubRenderedImageProvider();
        var renderedCam = new PhysicalCameraSensorModel(baseCfg with { SensorId = "cam_rendered" }, CameraSensorKind.Stereo, intrinsics, seed: 8003, imageProvider: stubProvider);
        var renderedFrame = await renderedCam.CaptureAsync(foggyNightWorld, new Vec3(0, 0, 1.5), 0, 0, 0, T0, 0.0, 0.1);
        Assert.True(renderedFrame.HasRenderedPixels);
        Assert.Equal(64, renderedFrame.RenderedPayloadBytes);
        Assert.Equal(SensorDetectionLevel.RenderedImage, renderedFrame.DetectionLevel);
    }

    [Fact]
    public void UnderwaterSonar_RequiresSubmersion_DetectsRiverBedAndSubmergedObjects_AndTagsApproximation()
    {
        var world = new ConfluenceReferenceWorld();
        var sonarCfg = new SensorPhysicsParameters
        {
            SensorId = "fls_derun",
            VehicleId = "derun-01",
            CoordinateFrame = "sonar_link",
            MinRangeM = 0.5,
            MaxRangeM = 60.0,
            HorizontalFovDeg = 90.0,
            RateHz = 5.0,
            NoiseStd = 0.08,
            DropoutProbability = 0.0,
            PowerConsumptionWatts = 12.0
        };

        var fls = new UnderwaterSonarSensorModel(sonarCfg, SonarSensorMode.ForwardLookingSonar, beamCount: 25, seed: 9001, multipathProbability: 0.15);
        var singleBeam = new UnderwaterSonarSensorModel(sonarCfg with { SensorId = "sbes_derun" }, SonarSensorMode.SingleBeamEchoSounder, beamCount: 1, seed: 9002);
        var multiBeam = new UnderwaterSonarSensorModel(sonarCfg with { SensorId = "mbes_derun" }, SonarSensorMode.MultiBeamBathymetry, beamCount: 21, seed: 9003);

        // 1. Out of water -> transducer cannot ping
        var dryPing = fls.Ping(world, new Vec3(0, 0, 5.0), 0, 0, 0, T0, 0.0, 0.2);
        Assert.False(dryPing.TransducerSubmerged);
        Assert.Empty(dryPing.Returns);

        // 2. Submerged DERUN at (345, 0, -5.0) facing +X toward submerged object (360, 0, -6.5) & bridge piers (x=405)
        var flsPing = fls.Ping(world, new Vec3(345, 0, -5.0), 0, 0, 0.0, T0, 0.0, 0.2);
        Assert.True(flsPing.TransducerSubmerged);
        Assert.NotNull(flsPing.MeasuredWaterDepthBelowSensorM);
        Assert.True(flsPing.RealReturns > 0);
        Assert.Equal(SensorModelFidelity.GeometricStatisticalApproximation, flsPing.Fidelity);
        Assert.Contains("NOT full wave-equation", flsPing.ModelBoundaryNote);

        // 3. Single-beam & Multi-beam bathymetry inside main river channel (x=100, y=13)
        var sbPing = singleBeam.Ping(world, new Vec3(100, 13, -2.0), 0, 0, 0, T0, 0.0, 0.2);
        var mbPing = multiBeam.Ping(world, new Vec3(100, 13, -2.0), 0, 0, 0, T0, 0.0, 0.2);
        Assert.True(sbPing.TransducerSubmerged && sbPing.RealReturns == 1);
        Assert.True(mbPing.TransducerSubmerged && mbPing.RealReturns >= 10);

        // 4. Statistical multipath ghosts occur over multiple pings
        int totalGhosts = 0;
        for (int i = 0; i < 10; i++)
            totalGhosts += fls.Ping(world, new Vec3(345, 0, -5.0), 0, 0, 0.0, T0.AddSeconds(i * 0.2), i * 0.2, 0.2).MultipathFalseReturns;
        Assert.True(totalGhosts > 0, "Expected statistical multipath false echoes over 10 FLS pings.");
    }

    private sealed class WallOcclusionTestWorld : IWorldGeometryQuery
    {
        private readonly double _wallX;
        private readonly double _targetX;
        private readonly double _fogVisM;
        private readonly double _rainMmHr;
        private readonly double _ambientLux;

        public WallOcclusionTestWorld(double wallX, double targetX, double fogVisibilityM, double rainMmHr, double ambientLux = 25000.0)
        {
            _wallX = wallX;
            _targetX = targetX;
            _fogVisM = fogVisibilityM;
            _rainMmHr = rainMmHr;
            _ambientLux = ambientLux;
        }

        public string WorldId => "wall_occlusion_test_world";
        public double WorldSpanMetersX => 500.0;
        public double WorldSpanMetersY => 500.0;
        public double GetTerrainHeightM(double x, double y) => 0.0;
        public WaterColumnSample GetWaterColumn(double x, double y) => new(false, 0, 0, 0, Vec3.Zero);
        public SkyVisibilitySample GetSkyVisibility(Vec3 p) => new(1.0, 5.0, false, false, 0.0, 0.0);
        public LocalWeatherSample GetLocalWeather(Vec3 p, double t) => new(_rainMmHr, _fogVisM, _ambientLux, 2.0, 0.0, 14.0);

        public WorldRayHit RayCast(Vec3 origin, Vec3 dir, double maxRangeM, bool includeWaterSurface = false, bool includeUnderwaterOnly = false)
        {
            double bestDist = double.PositiveInfinity;
            WorldRayHit best = WorldRayHit.Miss;

            // Vertical opaque concrete wall at x = _wallX, y in [-50, 50], z in [0, 12]
            if (Math.Abs(dir.X) > 1e-6)
            {
                double t = (_wallX - origin.X) / dir.X;
                if (t > 0.1 && t <= maxRangeM)
                {
                    double hy = origin.Y + dir.Y * t;
                    double hz = origin.Z + dir.Z * t;
                    if (Math.Abs(hy) <= 50.0 && hz >= 0.0 && hz <= 12.0)
                    {
                        bestDist = t;
                        best = new WorldRayHit(true, t, new Vec3(_wallX, hy, hz), new Vec3(-Math.Sign(dir.X), 0, 0), WorldSurfaceMaterial.Building, 0.75, "wall_occluder");
                    }
                }
            }

            // Target sphere at (_targetX, 0, 1.5), radius 1.2 m (only hit if wall didn't occlude it!)
            var oc = new Vec3(origin.X - _targetX, origin.Y, origin.Z - 1.5);
            double b = oc.X * dir.X + oc.Y * dir.Y + oc.Z * dir.Z;
            double c = oc.X * oc.X + oc.Y * oc.Y + oc.Z * oc.Z - 1.2 * 1.2;
            double disc = b * b - c;
            if (disc >= 0)
            {
                double tHit = -b - Math.Sqrt(disc);
                if (tHit > 0.1 && tHit <= maxRangeM && tHit < bestDist)
                {
                    var hp = new Vec3(origin.X + dir.X * tHit, origin.Y + dir.Y * tHit, origin.Z + dir.Z * tHit);
                    best = new WorldRayHit(true, tHit, hp, new Vec3(-1, 0, 0), WorldSurfaceMaterial.HumanTarget, 0.65, "hidden_human_truth_id");
                }
            }

            return best;
        }

        public IReadOnlyList<WorldDetectableObject> QueryObjectsInRadius(Vec3 center, double radiusM, double simTimeSeconds) =>
            new[]
            {
                new WorldDetectableObject(
                    "hidden_human_truth_id",
                    WorldSarObjectCategory.Human,
                    new Vec3(_targetX, 0, 1.5),
                    Vec3.Zero,
                    BoundingRadiusM: 1.2,
                    HeightM: 1.75,
                    WorldSurfaceMaterial.HumanTarget,
                    OpticalContrast01: 0.75,
                    ThermalDeltaC: 21.0,
                    AcousticTargetStrengthDb: -10.0,
                    IsSubmerged: false)
            };

        public CommPathGeographyEvaluation EvaluateCommPath(Vec3 a, Vec3 b, string m, double t) =>
            new(m, true, "NONE", 10.0, 0.0, 1.0, 0.0, 0.0, false, false);
    }

    private sealed class StubRenderedImageProvider : ICameraImageProvider
    {
        public string ProviderName => "test_stub_renderer";
        public bool SupportsRenderedPixels => true;

        public ValueTask<CameraRenderedFrame?> TryCaptureFrameAsync(CameraCaptureRequest request, CancellationToken ct = default)
        {
            var pixels = new byte[64];
            return ValueTask.FromResult<CameraRenderedFrame?>(new CameraRenderedFrame(
                request.SensorId, request.CaptureTimestampUtc, request.WidthPx, request.HeightPx, "RGB8", pixels, "RenderedImage"));
        }
    }
}
