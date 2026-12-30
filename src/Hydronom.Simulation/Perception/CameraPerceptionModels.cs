using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Perception;

public enum CameraSensorKind
{
    Rgb = 0,
    Stereo = 1,
    Depth = 2,
    Thermal = 3
}

public sealed record CameraLensIntrinsics(
    int WidthPx,
    int HeightPx,
    double HorizontalFovDeg,
    double VerticalFovDeg,
    double RadialDistortionK1 = 0.0,
    double RadialDistortionK2 = 0.0)
{
    public double FocalLengthPx => (WidthPx * 0.5) / Math.Tan((HorizontalFovDeg * Math.PI / 180.0) * 0.5);
    public double PrincipalPointX => WidthPx * 0.5;
    public double PrincipalPointY => HeightPx * 0.5;
}

/// <summary>
/// Runtime-safe camera detection record (NEVER contains hidden SimulationTruthId!).
/// </summary>
public sealed record CameraObjectDetection(
    string DetectionId,
    WorldSarObjectCategory Classification,
    Vec3 EstimatedWorldPosition,
    double EstimatedRangeM,
    double PositionUncertaintyM,
    double Confidence01,
    double PixelU,
    double PixelV,
    double ApparentAngularSizeDeg,
    SensorDetectionLevel DetectionLevel,
    double VisibleFraction01 = 1.0,
    bool IsFalseClutterDetection = false);

public sealed record CameraFrameOutput(
    string SensorId,
    string VehicleId,
    CameraSensorKind Kind,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    double LatencyMs,
    SensorDetectionLevel DetectionLevel,
    SensorModelFidelity Fidelity,
    CameraLensIntrinsics Intrinsics,
    bool HasRenderedPixels,
    int RenderedPayloadBytes,
    IReadOnlyList<CameraObjectDetection> Detections,
    double CumulativeEnergyWh,
    long Sequence);

/// <summary>
/// P13 Section 8: Multi-modal camera abstraction (RGB, Stereo, Depth, Thermal) decoupled from Rust/wgpu renderer.
/// Strictly enforces:
/// - Frustum FOV projection with pinhole + radial distortion intrinsics
/// - Raycast occlusion against IWorldGeometryQuery (cannot see through mountains, buildings, or dense canopy!)
/// - Lighting (lux) for RGB/Stereo, thermal contrast (delta-C) for Thermal, weather/fog extinction
/// - Explicit separation of GeometryBasedDetection vs RenderedImage vs TrainedModelInference (NEVER fakes ML!)
/// </summary>
public sealed class PhysicalCameraSensorModel
{
    private readonly SensorPhysicsParameters _cfg;
    private readonly CameraSensorKind _kind;
    private readonly CameraLensIntrinsics _intrinsics;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly ICameraImageProvider? _imageProvider;
    private long _sequence;

    public PhysicalCameraSensorModel(
        SensorPhysicsParameters config,
        CameraSensorKind kind,
        CameraLensIntrinsics intrinsics,
        int seed = 8101,
        ICameraImageProvider? imageProvider = null)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        _kind = kind;
        _intrinsics = intrinsics ?? throw new ArgumentNullException(nameof(intrinsics));
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
        _imageProvider = imageProvider;
    }

    public SensorEnergyLedger Energy => _energy;
    public CameraSensorKind Kind => _kind;

    public async ValueTask<CameraFrameOutput> CaptureAsync(
        IWorldGeometryQuery world,
        Vec3 vehicleWorldPos,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        CancellationToken ct = default)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        var camPos = SensorGeometryMath.BodyToWorldPoint(
            vehicleWorldPos, rollDeg, pitchDeg, yawDeg, _cfg.MountOffsetBody);
        var forwardBody = SensorGeometryMath.RotateEulerDeg(
            new Vec3(1, 0, 0), _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);
        var leftBody = SensorGeometryMath.RotateEulerDeg(
            new Vec3(0, 1, 0), _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);
        var upBody = SensorGeometryMath.RotateEulerDeg(
            new Vec3(0, 0, 1), _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);

        var camFwd = SensorGeometryMath.NormalizeOrDefault(
            SensorGeometryMath.RotateEulerDeg(forwardBody, rollDeg, pitchDeg, yawDeg), new Vec3(1, 0, 0));
        var camLeft = SensorGeometryMath.NormalizeOrDefault(
            SensorGeometryMath.RotateEulerDeg(leftBody, rollDeg, pitchDeg, yawDeg), new Vec3(0, 1, 0));
        var camUp = SensorGeometryMath.NormalizeOrDefault(
            SensorGeometryMath.RotateEulerDeg(upBody, rollDeg, pitchDeg, yawDeg), new Vec3(0, 0, 1));

        double latencyMs = _cfg.IdealReferenceMode ? 0.0 : (_cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs + Math.Max(0.0, _rng.NextGaussian(0.0, 5.0)));
        var deliveryUtc = simCaptureUtc.AddMilliseconds(latencyMs);

        // Optional decoupled pixel provider (e.g. Claude's renderer when attached)
        CameraRenderedFrame? rendered = null;
        if (_imageProvider is not null && _imageProvider.SupportsRenderedPixels)
        {
            rendered = await _imageProvider.TryCaptureFrameAsync(new CameraCaptureRequest(
                _cfg.VehicleId, _cfg.SensorId, _kind.ToString(), camPos, camFwd, camUp,
                _intrinsics.WidthPx, _intrinsics.HeightPx, _intrinsics.HorizontalFovDeg,
                new DateTimeOffset(DateTime.SpecifyKind(simCaptureUtc, DateTimeKind.Utc))), ct).ConfigureAwait(false);
        }

        // Strict detection level honesty: geometric detection NEVER pretends to be ML inference
        var detectionLevel = rendered is not null
            ? SensorDetectionLevel.RenderedImage
            : SensorDetectionLevel.GeometryBasedDetection;

        var weather = world.GetLocalWeather(camPos, simTimeSeconds);
        var candidates = world.QueryObjectsInRadius(camPos, _cfg.MaxRangeM, simTimeSeconds);
        var detections = new List<CameraObjectDetection>();

        double halfHFovRad = (_intrinsics.HorizontalFovDeg * 0.5) * Math.PI / 180.0;
        double halfVFovRad = (_intrinsics.VerticalFovDeg * 0.5) * Math.PI / 180.0;

        foreach (var obj in candidates)
        {
            // Air cameras cannot see deeply submerged objects in turbid water
            if (obj.IsSubmerged && camPos.Z >= 0.0 && (obj.CenterWorld.Z < -1.0 || weather.WaterTurbidityNtu > 12.0))
                continue;

            var delta = new Vec3(
                obj.CenterWorld.X - camPos.X,
                obj.CenterWorld.Y - camPos.Y,
                obj.CenterWorld.Z - camPos.Z);
            double dist = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
            if (dist < _cfg.MinRangeM || dist > _cfg.MaxRangeM)
                continue;

            var dir = new Vec3(delta.X / dist, delta.Y / dist, delta.Z / dist);
            double zCam = dir.X * camFwd.X + dir.Y * camFwd.Y + dir.Z * camFwd.Z;
            if (zCam <= 0.05) continue; // Behind camera

            double xCam = -(dir.X * camLeft.X + dir.Y * camLeft.Y + dir.Z * camLeft.Z); // Right
            double yCam = -(dir.X * camUp.X + dir.Y * camUp.Y + dir.Z * camUp.Z);       // Down

            double az = Math.Atan2(xCam, zCam);
            double el = Math.Atan2(yCam, zCam);
            if (Math.Abs(az) > halfHFovRad || Math.Abs(el) > halfVFovRad)
                continue;

            // STRICT MULTI-RAY OCCLUSION + PARTIAL VISIBILITY CHECK (P13.2 Section 5):
            // Probe target center, upper edge, and lower edge to measure real partial visibility (0..1).
            double halfH = Math.Max(0.25, obj.HeightM * 0.42);
            var probeOffsets = new[] { 0.0, halfH, -halfH * 0.8 };
            int visibleProbes = 0;
            foreach (double dzOff in probeOffsets)
            {
                var probePt = new Vec3(obj.CenterWorld.X, obj.CenterWorld.Y, obj.CenterWorld.Z + dzOff);
                var pDelta = new Vec3(probePt.X - camPos.X, probePt.Y - camPos.Y, probePt.Z - camPos.Z);
                double pDist = Math.Sqrt(pDelta.X * pDelta.X + pDelta.Y * pDelta.Y + pDelta.Z * pDelta.Z);
                if (pDist < 1e-3) continue;
                var pDir = new Vec3(pDelta.X / pDist, pDelta.Y / pDist, pDelta.Z / pDist);
                var hit = world.RayCast(camPos, pDir, pDist + obj.BoundingRadiusM + 1.0, includeWaterSurface: false, includeUnderwaterOnly: false);
                bool occluded = hit.Hit && hit.DistanceM < pDist - obj.BoundingRadiusM - 0.6 &&
                                !string.Equals(hit.SimulationInternalObjectId, obj.SimulationTruthId, StringComparison.Ordinal);
                if (!occluded) visibleProbes++;
            }
            if (visibleProbes == 0)
            {
                continue; // Fully occluded!
            }
            double visibleFraction01 = visibleProbes / (double)probeOffsets.Length;

            // Compute modality-specific physical detectability
            double apparentAngularDeg = 2.0 * Math.Atan2(Math.Max(0.4, obj.BoundingRadiusM), dist) * 180.0 / Math.PI;
            double pixelDiameter = (apparentAngularDeg / _intrinsics.HorizontalFovDeg) * _intrinsics.WidthPx;
            if (!_cfg.IdealReferenceMode && pixelDiameter < 2.2)
                continue; // Too small in image plane to resolve

            double weatherFactor = ComputeWeatherFactor(weather, dist, _kind);
            double modalityFactor = ComputeModalityDetectability(obj, weather, _kind);
            double sizeFactor = SensorGeometryMath.Clamp((pixelDiameter - 1.5) / 14.0, 0.0, 1.0);
            double rangeFactor = SensorGeometryMath.Clamp(1.0 - (dist / _cfg.MaxRangeM) * 0.65, 0.15, 1.0);
            double partialVisFactor = 0.45 + 0.55 * visibleFraction01;

            double detectProb = _cfg.IdealReferenceMode
                ? 1.0
                : SensorGeometryMath.Clamp(weatherFactor * modalityFactor * sizeFactor * rangeFactor * partialVisFactor, 0.0, 0.98);

            if (detectProb < 0.12 || (!_cfg.IdealReferenceMode && !_rng.NextBernoulli(detectProb)))
                continue;

            // Project to image plane with Brown-Conrady radial distortion
            double nx = xCam / zCam;
            double ny = yCam / zCam;
            double r2 = nx * nx + ny * ny;
            double distort = 1.0 + _intrinsics.RadialDistortionK1 * r2 + _intrinsics.RadialDistortionK2 * r2 * r2;
            double u = _intrinsics.PrincipalPointX + _intrinsics.FocalLengthPx * nx * distort;
            double v = _intrinsics.PrincipalPointY + _intrinsics.FocalLengthPx * ny * distort;

            // Range & position uncertainty increases with distance & partial occlusion
            double partialUncScale = 1.0 / Math.Max(0.35, visibleFraction01);
            double rangeUncM = (_kind switch
            {
                CameraSensorKind.Depth => Math.Max(0.08, 0.015 * dist * dist / 10.0),
                CameraSensorKind.Stereo => Math.Max(0.12, 0.025 * dist * dist / 15.0),
                CameraSensorKind.Thermal => Math.Max(0.8, dist * 0.09),
                _ => Math.Max(0.6, dist * 0.075)
            }) * partialUncScale;

            double errDist = _cfg.IdealReferenceMode ? 0.0 : _rng.NextGaussian(0.0, rangeUncM);
            double errLat = _cfg.IdealReferenceMode ? 0.0 : _rng.NextGaussian(0.0, Math.Max(0.15, dist * 0.015 * partialUncScale));
            double measuredDist = Math.Max(_cfg.MinRangeM, dist + errDist);
            var estPos = new Vec3(
                camPos.X + dir.X * measuredDist + camLeft.X * errLat,
                camPos.Y + dir.Y * measuredDist + camLeft.Y * errLat,
                camPos.Z + dir.Z * measuredDist);

            double conf = SensorGeometryMath.Clamp(detectProb * (0.82 + 0.18 * rangeFactor), 0.1, 0.96);

            // Physically realistic class confusion at low confidence / heavy fog / partial occlusion
            var predictedClass = obj.Category;
            if (!_cfg.IdealReferenceMode && conf < 0.65)
            {
                double confuseProb = (0.65 - conf) * 0.35;
                if (_rng.NextBernoulli(confuseProb))
                    predictedClass = SampleConfusableClass(obj.Category);
            }

            // NOTE: DetectionId is freshly generated; SimulationTruthId is NEVER exposed!
            detections.Add(new CameraObjectDetection(
                DetectionId: $"{_cfg.SensorId}_{_sequence}_{detections.Count}",
                Classification: predictedClass,
                EstimatedWorldPosition: estPos,
                EstimatedRangeM: measuredDist,
                PositionUncertaintyM: Math.Sqrt(rangeUncM * rangeUncM + (dist * 0.015 * partialUncScale) * (dist * 0.015 * partialUncScale)),
                Confidence01: conf,
                PixelU: u,
                PixelV: v,
                ApparentAngularSizeDeg: apparentAngularDeg,
                DetectionLevel: detectionLevel,
                VisibleFraction01: visibleFraction01,
                IsFalseClutterDetection: false));
        }

        // Stochastic environmental false alarm (clutter/glare/fog patch) — NEVER in IdealReferenceMode
        if (!_cfg.IdealReferenceMode)
        {
            double clutterProb = Math.Clamp(
                (weather.FogVisibilityM < 80.0 ? 0.05 : 0.004) +
                (weather.RainRateMmPerHr > 10.0 ? 0.03 : 0.0), 0.0, 0.12);
            if (_kind == CameraSensorKind.Thermal) clutterProb *= 0.4; // LWIR less susceptible to optical glare
            if (_rng.NextBernoulli(clutterProb))
            {
                double falseDist = _rng.NextRange(Math.Max(8.0, _cfg.MinRangeM), Math.Min(65.0, _cfg.MaxRangeM * 0.5));
                double azOff = _rng.NextRange(-halfHFovRad * 0.6, halfHFovRad * 0.6);
                var falseDir = SensorGeometryMath.NormalizeOrDefault(
                    new Vec3(camFwd.X + camLeft.X * Math.Sin(azOff), camFwd.Y + camLeft.Y * Math.Sin(azOff), camFwd.Z),
                    camFwd);
                var falsePos = new Vec3(
                    camPos.X + falseDir.X * falseDist,
                    camPos.Y + falseDir.Y * falseDist,
                    Math.Max(0.0, camPos.Z + falseDir.Z * falseDist));
                detections.Add(new CameraObjectDetection(
                    DetectionId: $"{_cfg.SensorId}_{_sequence}_clutter_{detections.Count}",
                    Classification: _kind == CameraSensorKind.Thermal ? WorldSarObjectCategory.Human : WorldSarObjectCategory.FloatingDebris,
                    EstimatedWorldPosition: falsePos,
                    EstimatedRangeM: falseDist,
                    PositionUncertaintyM: Math.Max(3.5, falseDist * 0.14),
                    Confidence01: _rng.NextRange(0.22, 0.46),
                    PixelU: _intrinsics.PrincipalPointX,
                    PixelV: _intrinsics.PrincipalPointY,
                    ApparentAngularSizeDeg: 1.5,
                    DetectionLevel: detectionLevel,
                    VisibleFraction01: 0.5,
                    IsFalseClutterDetection: true));
            }
        }

        return new CameraFrameOutput(
            _cfg.SensorId, _cfg.VehicleId, _kind, simCaptureUtc, deliveryUtc, latencyMs,
            detectionLevel,
            _cfg.IdealReferenceMode ? SensorModelFidelity.IdealReferenceOnly : SensorModelFidelity.PhysicalGeometricModel,
            _intrinsics,
            HasRenderedPixels: rendered is not null,
            RenderedPayloadBytes: rendered?.PixelData.Length ?? 0,
            Detections: detections,
            CumulativeEnergyWh: _energy.TotalEnergyWh,
            Sequence: _sequence);
    }

    private static WorldSarObjectCategory SampleConfusableClass(WorldSarObjectCategory truth) => truth switch
    {
        WorldSarObjectCategory.Human => WorldSarObjectCategory.FloatingDebris,
        WorldSarObjectCategory.Lifebuoy => WorldSarObjectCategory.FloatingDebris,
        WorldSarObjectCategory.FloatingDebris => WorldSarObjectCategory.Lifebuoy,
        WorldSarObjectCategory.CivilBoat => WorldSarObjectCategory.FloatingDebris,
        WorldSarObjectCategory.BlockedRoad => WorldSarObjectCategory.LandslideZone,
        WorldSarObjectCategory.LandslideZone => WorldSarObjectCategory.BlockedRoad,
        WorldSarObjectCategory.SafeShore => WorldSarObjectCategory.TraversableTerrain,
        WorldSarObjectCategory.TraversableTerrain => WorldSarObjectCategory.SafeShore,
        WorldSarObjectCategory.SubmergedObject => WorldSarObjectCategory.DamagedBridge,
        _ => truth
    };

    private static double ComputeWeatherFactor(LocalWeatherSample weather, double distM, CameraSensorKind kind)
    {
        // LWIR Thermal penetrates fog/light rain substantially better than visible-spectrum RGB/Stereo
        double effectiveVis = kind == CameraSensorKind.Thermal
            ? weather.FogVisibilityM * 2.4
            : weather.FogVisibilityM;
        double fogLoss = Math.Exp(-distM / Math.Max(12.0, effectiveVis * 0.75));
        double rainLoss = Math.Exp(-weather.RainRateMmPerHr * (kind == CameraSensorKind.Thermal ? 0.008 : 0.018) * (distM / 50.0));
        return SensorGeometryMath.Clamp(fogLoss * rainLoss, 0.02, 1.0);
    }

    private static double ComputeModalityDetectability(WorldDetectableObject obj, LocalWeatherSample weather, CameraSensorKind kind)
    {
        if (kind == CameraSensorKind.Thermal)
        {
            // Thermal relies on temperature delta above ambient; humans & active distress signals shine at night/fog!
            double absDelta = Math.Abs(obj.ThermalDeltaC);
            return SensorGeometryMath.Clamp(absDelta / 12.0, 0.08, 0.99);
        }

        // Visible-light RGB / Stereo / Depth depend on ambient illumination and optical contrast
        double lightFactor = SensorGeometryMath.Clamp(Math.Log10(Math.Max(1.0, weather.AmbientLightLux)) / 4.0, 0.05, 1.0);
        if (kind == CameraSensorKind.Depth)
            return SensorGeometryMath.Clamp(0.45 + 0.50 * obj.OpticalContrast01, 0.20, 0.95);
        return SensorGeometryMath.Clamp(lightFactor * (0.35 + 0.65 * obj.OpticalContrast01), 0.05, 0.98);
    }
}
