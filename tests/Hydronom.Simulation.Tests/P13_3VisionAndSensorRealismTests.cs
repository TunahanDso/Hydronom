using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Vision;
using Hydronom.Core.Perception.World;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13.3 Sections 2 &amp; 3: Verifies real pixel-consuming RGB/Thermal/Depth/Stereo/Disk/RustAdapter/PhysicalGuard
/// image processing pipeline AND upgraded Camera, LiDAR, Sonar, and GNSS environmental realism.
/// </summary>
public sealed class P13_3VisionAndSensorRealismTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task PixelImageProcessingPipeline_ProcessesRgbThermalDepthStereoDiskAndRustAdapter_AndHonorsProvenance()
    {
        var world = new ConfluenceReferenceWorld();
        var pipeline = new PixelImageProcessingPipeline();
        Assert.False(pipeline.IsMlInferenceActive); // Honest: no bundled ONNX weights!

        var req = new CameraCaptureRequest(
            "mavera-01", "cam_main", "Rgb",
            new Vec3(165, 20, 2.2), new Vec3(1, 0, 0), new Vec3(0, 0, 1),
            160, 120, 75.0, new DateTimeOffset(T0));

        // 1. RGB8 real pixel segmentation detects visible human/distress objects
        var rgbProvider = new SyntheticPixelCameraProvider(world, "RGB8", seed: 13301);
        var rgbDet = await pipeline.CaptureAndProcessAsync(rgbProvider, req, VisionSourceProvenance.SyntheticImage);
        Assert.NotEmpty(rgbDet);
        Assert.All(rgbDet, d =>
        {
            Assert.Equal("ImageProcessing", d.DetectionLevel); // NEVER claims TrainedModelInference!
            Assert.Equal(VisionSourceProvenance.SyntheticImage, d.SourceProvenance);
            Assert.True(d.BoundingBox.AreaPx >= 6);
            Assert.True(d.PositionCovariance.HorizontalStdM > 0.0);
            Assert.True(d.ProcessingLatencyMs >= 0.0);
        });

        // 2. THERMAL8 real pixel segmentation detects warm human/distress in pitch-dark night!
        world.GlobalAmbientLightLux = 0.5;
        var thermalProvider = new SyntheticPixelCameraProvider(world, "THERMAL8", seed: 13302);
        var thermalDet = await pipeline.CaptureAndProcessAsync(thermalProvider, req with { SensorId = "cam_thermal", CameraKind = "Thermal" });
        Assert.NotEmpty(thermalDet);
        world.GlobalAmbientLightLux = 45_000.0;

        // 3. DEPTH16 extracts exact metric depth from 16-bit mm pixel buffer
        var depthProvider = new SyntheticPixelCameraProvider(world, "DEPTH16", seed: 13303);
        var depthDet = await pipeline.CaptureAndProcessAsync(depthProvider, req with { SensorId = "cam_depth", CameraKind = "Depth" });
        Assert.NotEmpty(depthDet);
        Assert.All(depthDet, d => Assert.True(d.EstimatedDepthM is >= 5.0 and <= 40.0));

        // 4. STEREO_RGB8 computes real SAD block-matching disparity depth!
        var stereoProvider = new SyntheticPixelCameraProvider(world, "STEREO_RGB8", seed: 13304, stereoBaselineM: 0.30);
        var stereoDet = await pipeline.CaptureAndProcessAsync(stereoProvider, req with { SensorId = "cam_stereo", CameraKind = "Stereo" });
        Assert.NotEmpty(stereoDet);

        // 5. RustWgpuRenderFrameAdapter bridges rendered pixel buffers cleanly without modifying Rust code
        var rawFrame = await rgbProvider.TryCaptureFrameAsync(req);
        var rustAdapter = new RustWgpuRenderFrameAdapter();
        rustAdapter.SubmitRenderedFrame("rust_cam", req.CaptureTimestampUtc, rawFrame!.WidthPx, rawFrame.HeightPx, "RGB8", rawFrame.PixelData);
        var rustDet = await pipeline.CaptureAndProcessAsync(rustAdapter, req, VisionSourceProvenance.SyntheticImage);
        Assert.NotEmpty(rustDet);

        // 6. DiskFrameSequenceImageProvider loads real binary frames from disk
        string tmpDir = Path.Combine(Path.GetTempPath(), $"hydronom_p13_3_frames_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tmpDir, "frame_0001.raw"), rawFrame.PixelData.ToArray());
            var diskProvider = new DiskFrameSequenceImageProvider(tmpDir, rawFrame.WidthPx, rawFrame.HeightPx, "RGB8");
            var diskDet = await pipeline.CaptureAndProcessAsync(diskProvider, req, VisionSourceProvenance.RealImage);
            Assert.NotEmpty(diskDet);
            Assert.All(diskDet, d => Assert.Equal(VisionSourceProvenance.RealImage, d.SourceProvenance));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }

        // 7. PhysicalCameraAdapterGuard rejects without operator approval, and returns null (NOT_VERIFIED) with approval
        var unapprovedPhys = new PhysicalCameraAdapterGuard("/dev/video0", explicitOperatorDeviceApproval: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => unapprovedPhys.TryCaptureFrameAsync(req).AsTask());

        var approvedPhys = new PhysicalCameraAdapterGuard("/dev/video0", explicitOperatorDeviceApproval: true);
        Assert.Null(await approvedPhys.TryCaptureFrameAsync(req));
    }

    [Fact]
    public async Task SensorRealism_CameraGlareBlurContamination_LidarWaterMotionSkew_SonarTurbidityIndependence_GnssStepJump()
    {
        var world = new ConfluenceReferenceWorld();

        // 1. Camera severe sun glare + lens contamination + motion blur degrades RGB pixel detection
        var clearCam = new SyntheticPixelCameraProvider(world, "RGB8", seed: 13310);
        var degradedCam = new SyntheticPixelCameraProvider(world, "RGB8", seed: 13310)
        {
            Impairments = new CameraEnvironmentalImpairmentOptions(
                SunGlareIntensity01: 0.85, MotionBlurPixels: 6.0, WaterReflectionGlint01: 0.6,
                CameraVibrationStdPx: 2.0, LensContamination01: 0.8)
        };
        var pipeline = new PixelImageProcessingPipeline();
        var req = new CameraCaptureRequest("mavera-01", "cam", "Rgb", new Vec3(165, 20, 2.2), new Vec3(1, 0, 0), new Vec3(0, 0, 1), 160, 120, 75.0, new DateTimeOffset(T0));
        var clearDet = await pipeline.CaptureAndProcessAsync(clearCam, req);
        var degDet = await pipeline.CaptureAndProcessAsync(degradedCam, req);
        Assert.True(clearDet.Count > degDet.Count, $"Severe glare/blur/lens dirt should suppress RGB detections (clear={clearDet.Count}, degraded={degDet.Count}).");

        // 2. LiDAR motion-induced point-cloud skew + shallow water-grazing dropout
        var lidar = new PhysicalLidarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "lidar_3d", VehicleId = "mavera-01", CoordinateFrame = "lidar_link",
            MinRangeM = 0.5, MaxRangeM = 100.0, HorizontalFovDeg = 90.0, NoiseStd = 0.01, DropoutProbability = 0.0
        }, horizontalBeams: 19, verticalRingAnglesDeg: new[] { -4.0, 0.0 }, seed: 13311);

        var staticScan = lidar.Scan(world, new Vec3(380, 0, 2.0), 0, 0, 0, T0, 0.0, 0.1,
            realism: new LidarMotionAndRealismOptions(Vec3.Zero, 0.0, 0.1, MinWaterGrazingAngleDeg: 20.0));
        var movingScan = lidar.Scan(world, new Vec3(380, 0, 2.0), 0, 0, 0, T0, 0.0, 0.1,
            realism: new LidarMotionAndRealismOptions(new Vec3(8.0, 0, 0), VehicleYawRateDegSec: 25.0, ScanSweepDurationSeconds: 0.1, MinWaterGrazingAngleDeg: 20.0));
        Assert.True(staticScan.ValidReturns > 0 && movingScan.ValidReturns > 0);
        // Motion skew displaces returned point coordinates relative to static scan
        double staticMeanX = staticScan.Points.Average(p => p.PointWorld.X);
        double movingMeanX = movingScan.Points.Average(p => p.PointWorld.X);
        Assert.NotEqual(staticMeanX, movingMeanX);
        // Shallow grazing rays (-4 deg < 20 deg) do NOT return spurious hits off water surface
        Assert.DoesNotContain(staticScan.Points, p => p.Material == WorldSurfaceMaterial.Water);

        // 3. Sonar acoustic SNR is INDEPENDENT of optical water turbidity (NTU = 2 vs NTU = 200 yields identical SNR!)
        var sonar1 = new UnderwaterSonarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "fls_1", VehicleId = "derun-01", CoordinateFrame = "sonar_link",
            MinRangeM = 0.5, MaxRangeM = 50.0, HorizontalFovDeg = 60.0, NoiseStd = 0.05, DropoutProbability = 0.0
        }, SonarSensorMode.ForwardLookingSonar, beamCount: 15, seed: 13312, multipathProbability: 0.0);
        var sonar2 = new UnderwaterSonarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "fls_2", VehicleId = "derun-01", CoordinateFrame = "sonar_link",
            MinRangeM = 0.5, MaxRangeM = 50.0, HorizontalFovDeg = 60.0, NoiseStd = 0.05, DropoutProbability = 0.0
        }, SonarSensorMode.ForwardLookingSonar, beamCount: 15, seed: 13312, multipathProbability: 0.0);

        world.GlobalWaterTurbidityNtu = 2.0;
        var clearWaterPing = sonar1.Ping(world, new Vec3(345, 45, -5.2), 0, 0, 0, T0, 0.0, 0.2);
        world.GlobalWaterTurbidityNtu = 200.0; // Extremely muddy water!
        var muddyWaterPing = sonar2.Ping(world, new Vec3(345, 45, -5.2), 0, 0, 0, T0, 0.0, 0.2);
        world.GlobalWaterTurbidityNtu = 4.0;
        Assert.Equal(clearWaterPing.RealReturns, muddyWaterPing.RealReturns);
        Assert.Equal(clearWaterPing.Returns[0].SignalToNoiseDb, muddyWaterPing.Returns[0].SignalToNoiseDb, 6);

        // 4. GNSS gradual degradation multiplier + sudden multipath jump
        var gnss = new EnvironmentalGnssSensorModel(new SensorPhysicsParameters
        {
            SensorId = "gnss_0", VehicleId = "arazi-01", CoordinateFrame = "map",
            BaseUncertainty = 0.5, NoiseStd = 0.1, DropoutProbability = 0.0
        }, seed: 13313);
        var nom = gnss.Sample(world, new Vec3(0, 0, 1.0), Vec3.Zero, 0, 0, 0, T0, 0.0, 0.2);
        var degraded = gnss.Sample(world, new Vec3(0, 0, 1.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(0.2), 0.2, 0.2, gradualDegradationMultiplier: 3.5);
        var jumped = gnss.Sample(world, new Vec3(0, 0, 1.0), Vec3.Zero, 0, 0, 0, T0.AddSeconds(0.4), 0.4, 0.2, suddenMultipathJumpMeters: 18.0);
        Assert.True(degraded.Hdop > nom.Hdop * 2.5);
        Assert.True(jumped.HadSuddenMultipathJump);
        Assert.True(jumped.TotalPositionErrorM > 14.0);
    }
}
