using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Perception;

public readonly record struct LidarReturnPoint(
    Vec3 PointWorld,
    double RangeM,
    double AzimuthDeg,
    double ElevationDeg,
    double Intensity01,
    WorldSurfaceMaterial Material,
    bool IsWeatherSpuriousReturn,
    int ReturnIndex = 1);

public sealed record LidarMotionAndRealismOptions(
    Vec3? VehicleVelocityWorldMps = null,
    double VehicleYawRateDegSec = 0.0,
    double ScanSweepDurationSeconds = 0.1,
    double MinWaterGrazingAngleDeg = 18.0,
    bool EnableMultiReturn = true);

public sealed record LidarScanOutput(
    string SensorId,
    string VehicleId,
    string CoordinateFrame,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    Vec3 OriginWorld,
    bool Is3D,
    int TotalBeamsCast,
    int ValidReturns,
    int SpuriousWeatherReturns,
    IReadOnlyList<LidarReturnPoint> Points,
    SensorModelFidelity Fidelity,
    double CumulativeEnergyWh,
    long Sequence);

/// <summary>
/// P13 Section 7: 2D and 3D Physical-Geometric LiDAR raycast sensor model.
/// Enforces strict first-hit occlusion against IWorldGeometryQuery (terrain, trees, buildings, bridges, objects),
/// models range noise, surface reflectivity attenuation, and rain/fog extinction + backscatter returns.
/// </summary>
public sealed class PhysicalLidarSensorModel
{
    private readonly SensorPhysicsParameters _cfg;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly int _horizontalBeams;
    private readonly double[] _verticalRingAnglesDeg;
    private readonly double _minDetectableIntensity;
    private long _sequence;

    public PhysicalLidarSensorModel(
        SensorPhysicsParameters config,
        int horizontalBeams = 72,
        double[]? verticalRingAnglesDeg = null,
        int seed = 7101,
        double minDetectableIntensity = 0.08)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        _horizontalBeams = Math.Max(4, horizontalBeams);
        _verticalRingAnglesDeg = verticalRingAnglesDeg is { Length: > 0 } ? verticalRingAnglesDeg : new[] { 0.0 };
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
        _minDetectableIntensity = minDetectableIntensity;
    }

    public SensorEnergyLedger Energy => _energy;
    public bool Is3D => _verticalRingAnglesDeg.Length > 1;

    public LidarScanOutput Scan(
        IWorldGeometryQuery world,
        Vec3 vehicleWorldPos,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        bool forceEmptyFault = false,
        bool forcePartialDropout = false,
        LidarMotionAndRealismOptions? realism = null)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        var originWorld = SensorGeometryMath.BodyToWorldPoint(
            vehicleWorldPos, rollDeg, pitchDeg, yawDeg, _cfg.MountOffsetBody);
        double latencyMs = _cfg.IdealReferenceMode ? 0.0 : (_cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs);
        var deliveryUtc = simCaptureUtc.AddMilliseconds(latencyMs);

        if (forceEmptyFault)
        {
            return new LidarScanOutput(
                _cfg.SensorId, _cfg.VehicleId, _cfg.CoordinateFrame, simCaptureUtc, deliveryUtc,
                originWorld, Is3D, TotalBeamsCast: _horizontalBeams * _verticalRingAnglesDeg.Length,
                ValidReturns: 0, SpuriousWeatherReturns: 0, Points: Array.Empty<LidarReturnPoint>(),
                Fidelity: _cfg.IdealReferenceMode ? SensorModelFidelity.IdealReferenceOnly : SensorModelFidelity.PhysicalGeometricModel,
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
        }

        var weather = world.GetLocalWeather(originWorld, simTimeSeconds);
        // Atmospheric extinction coefficient alpha (1/m) from fog visibility & rain rate
        double fogAlpha = weather.FogVisibilityM < 5000.0 ? 3.0 / Math.Max(8.0, weather.FogVisibilityM) : 0.0;
        double rainAlpha = weather.RainRateMmPerHr * 0.0012;
        double totalAlpha = _cfg.IdealReferenceMode ? 0.0 : (fogAlpha + rainAlpha);
        double spuriousProb = _cfg.IdealReferenceMode ? 0.0 : Math.Min(0.18, weather.RainRateMmPerHr * 0.004 + (weather.FogVisibilityM < 45.0 ? 0.06 : 0.0));

        var points = new List<LidarReturnPoint>(_horizontalBeams * _verticalRingAnglesDeg.Length);
        int totalBeams = 0;
        int spuriousCount = 0;

        double startAz = -_cfg.HorizontalFovDeg * 0.5;
        double azStep = _horizontalBeams > 1
            ? (_cfg.HorizontalFovDeg >= 359.9 ? 360.0 / _horizontalBeams : _cfg.HorizontalFovDeg / (_horizontalBeams - 1))
            : 0.0;

        foreach (double elDeg in _verticalRingAnglesDeg)
        {
            double elRad = elDeg * Math.PI / 180.0;
            double cosEl = Math.Cos(elRad);
            double sinEl = Math.Sin(elRad);

            for (int i = 0; i < _horizontalBeams; i++)
            {
                totalBeams++;
                if (forcePartialDropout && (i % 2 == 0)) continue;
                if (!_cfg.IdealReferenceMode && _rng.NextBernoulli(_cfg.DropoutProbability)) continue;

                double azDeg = startAz + i * azStep;
                double azRad = azDeg * Math.PI / 180.0;

                // Motion-induced point-cloud skew over scan sweep duration (P13.3 Section 3)
                double frac = _horizontalBeams > 1 ? (double)i / (_horizontalBeams - 1) : 0.0;
                double beamTimeOffsetS = (realism?.ScanSweepDurationSeconds ?? 0.0) * frac;
                var velW = realism?.VehicleVelocityWorldMps ?? Vec3.Zero;
                var beamOrigin = new Vec3(
                    originWorld.X + velW.X * beamTimeOffsetS,
                    originWorld.Y + velW.Y * beamTimeOffsetS,
                    originWorld.Z + velW.Z * beamTimeOffsetS);
                double beamYawDeg = yawDeg + (realism?.VehicleYawRateDegSec ?? 0.0) * beamTimeOffsetS;

                // Sensor body-frame ray direction -> vehicle body -> world
                var dirSensor = new Vec3(cosEl * Math.Cos(azRad), cosEl * Math.Sin(azRad), sinEl);
                var dirBody = SensorGeometryMath.RotateEulerDeg(
                    dirSensor, _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);
                var dirWorld = SensorGeometryMath.NormalizeOrDefault(
                    SensorGeometryMath.RotateEulerDeg(dirBody, rollDeg, pitchDeg, beamYawDeg),
                    new Vec3(1, 0, 0));

                // Weather backscatter false return in front of true hit (plus multi-return behind rain droplet!)
                if (spuriousProb > 0 && _rng.NextBernoulli(spuriousProb))
                {
                    double falseRange = _rng.NextRange(Math.Max(_cfg.MinRangeM, 1.5), Math.Min(_cfg.MaxRangeM * 0.35, 18.0));
                    var fp = new Vec3(
                        beamOrigin.X + dirWorld.X * falseRange,
                        beamOrigin.Y + dirWorld.Y * falseRange,
                        beamOrigin.Z + dirWorld.Z * falseRange);
                    points.Add(new LidarReturnPoint(fp, falseRange, azDeg, elDeg, 0.14, WorldSurfaceMaterial.Unknown, IsWeatherSpuriousReturn: true, ReturnIndex: 1));
                    spuriousCount++;
                    if (!(realism?.EnableMultiReturn ?? false))
                        continue;
                }

                // Physical-geometric raycast: STOPS AT FIRST OCCLUDER!
                var hit = world.RayCast(beamOrigin, dirWorld, _cfg.MaxRangeM, includeWaterSurface: true, includeUnderwaterOnly: false);
                if (!hit.Hit || hit.DistanceM < _cfg.MinRangeM || hit.DistanceM > _cfg.MaxRangeM)
                    continue;

                // Fresnel water-surface grazing dropout: shallow incidence beams reflect specularly away from receiver!
                if (!_cfg.IdealReferenceMode && hit.Material == WorldSurfaceMaterial.Water)
                {
                    double sinGrazing = Math.Abs(dirWorld.Z);
                    double grazingDeg = Math.Asin(Math.Clamp(sinGrazing, 0.0, 1.0)) * 180.0 / Math.PI;
                    if (grazingDeg < (realism?.MinWaterGrazingAngleDeg ?? 18.0))
                        continue;
                }

                // Two-way atmospheric attenuation + 1/r^2 reflectivity drop-off
                double attenuation = Math.Exp(-2.0 * totalAlpha * hit.DistanceM);
                double rangeFactor = 1.0 / (1.0 + 0.00018 * hit.DistanceM * hit.DistanceM);
                double receivedIntensity = SensorGeometryMath.Clamp(hit.Reflectivity01 * attenuation * rangeFactor, 0.0, 1.0);
                if (!_cfg.IdealReferenceMode && receivedIntensity < _minDetectableIntensity)
                    continue;

                double rangeNoise = _cfg.IdealReferenceMode
                    ? 0.0
                    : _rng.NextGaussian(_cfg.InitialBias, _cfg.NoiseStd * (1.0 + hit.DistanceM * 0.005));
                double measuredRange = SensorGeometryMath.Clamp(hit.DistanceM + rangeNoise, _cfg.MinRangeM, _cfg.MaxRangeM);
                var measuredPt = new Vec3(
                    beamOrigin.X + dirWorld.X * measuredRange,
                    beamOrigin.Y + dirWorld.Y * measuredRange,
                    beamOrigin.Z + dirWorld.Z * measuredRange);

                points.Add(new LidarReturnPoint(
                    measuredPt, measuredRange, azDeg, elDeg, receivedIntensity, hit.Material, IsWeatherSpuriousReturn: false, ReturnIndex: 1));

                // Multi-return: translucent forest canopy permits a weaker second return from terrain/obstacle behind it
                if ((realism?.EnableMultiReturn ?? false) && hit.Material == WorldSurfaceMaterial.ForestCanopy && hit.DistanceM + 2.0 < _cfg.MaxRangeM)
                {
                    var behindOrigin = new Vec3(
                        hit.HitPointWorld.X + dirWorld.X * 1.2,
                        hit.HitPointWorld.Y + dirWorld.Y * 1.2,
                        hit.HitPointWorld.Z + dirWorld.Z * 1.2);
                    var hit2 = world.RayCast(behindOrigin, dirWorld, _cfg.MaxRangeM - hit.DistanceM - 1.2, includeWaterSurface: true, includeUnderwaterOnly: false);
                    if (hit2.Hit)
                    {
                        double r2 = hit.DistanceM + 1.2 + hit2.DistanceM;
                        var pt2 = new Vec3(beamOrigin.X + dirWorld.X * r2, beamOrigin.Y + dirWorld.Y * r2, beamOrigin.Z + dirWorld.Z * r2);
                        points.Add(new LidarReturnPoint(pt2, r2, azDeg, elDeg, receivedIntensity * 0.55, hit2.Material, false, ReturnIndex: 2));
                    }
                }
            }
        }

        return new LidarScanOutput(
            _cfg.SensorId, _cfg.VehicleId, _cfg.CoordinateFrame, simCaptureUtc, deliveryUtc,
            originWorld, Is3D, totalBeams, points.Count, spuriousCount, points,
            _cfg.IdealReferenceMode ? SensorModelFidelity.IdealReferenceOnly : SensorModelFidelity.PhysicalGeometricModel,
            _energy.TotalEnergyWh, _sequence);
    }
}
