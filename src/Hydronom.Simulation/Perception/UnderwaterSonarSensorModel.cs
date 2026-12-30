using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Perception;

public enum SonarSensorMode
{
    ForwardLookingSonar = 0,
    SingleBeamEchoSounder = 1,
    MultiBeamBathymetry = 2
}

public readonly record struct SonarBeamReturn(
    double AzimuthDeg,
    double ElevationDeg,
    double MeasuredRangeM,
    Vec3 EstimatedHitPointWorld,
    double SignalToNoiseDb,
    double Confidence01,
    WorldSurfaceMaterial SurfaceMaterial,
    bool IsMultipathFalseEcho);

public sealed record SonarPingOutput(
    string SensorId,
    string VehicleId,
    SonarSensorMode Mode,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    bool TransducerSubmerged,
    double? MeasuredWaterDepthBelowSensorM,
    int BeamsEmitted,
    int RealReturns,
    int MultipathFalseReturns,
    IReadOnlyList<SonarBeamReturn> Returns,
    SensorModelFidelity Fidelity,
    string ModelBoundaryNote,
    double CumulativeEnergyWh,
    long Sequence);

/// <summary>
/// P13 Section 9: Underwater sonar sensor suite for DERUN (FLS, Single-Beam, Multi-Beam).
///
/// EXPLICIT MODEL BOUNDARY:
/// This is a Geometric-Statistical Acoustic Approximation (ray-traced occlusion against underwater geometry +
/// range/turbidity SNR decay + stochastic multipath ghost echoes). It is NOT a full underwater acoustic
/// wave-equation / parabolic-equation solver.
/// </summary>
public sealed class UnderwaterSonarSensorModel
{
    public const string ExplicitModelBoundaryNote =
        "Geometric-Statistical Acoustic Approximation (ray occlusion + sonar-equation SNR + statistical multipath); NOT full wave-equation acoustics.";

    private readonly SensorPhysicsParameters _cfg;
    private readonly SonarSensorMode _mode;
    private readonly int _beamCount;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly double _multipathProbability;
    private long _sequence;

    public UnderwaterSonarSensorModel(
        SensorPhysicsParameters config,
        SonarSensorMode mode,
        int beamCount = 32,
        int seed = 9101,
        double multipathProbability = 0.04)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        _mode = mode;
        _beamCount = mode == SonarSensorMode.SingleBeamEchoSounder ? 1 : Math.Max(4, beamCount);
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
        _multipathProbability = SensorGeometryMath.Clamp(multipathProbability, 0.0, 0.5);
    }

    public SensorEnergyLedger Energy => _energy;
    public SonarSensorMode Mode => _mode;

    public SonarPingOutput Ping(
        IWorldGeometryQuery world,
        Vec3 vehicleWorldPos,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        var originWorld = SensorGeometryMath.BodyToWorldPoint(
            vehicleWorldPos, rollDeg, pitchDeg, yawDeg, _cfg.MountOffsetBody);
        var water = world.GetWaterColumn(originWorld.X, originWorld.Y);

        // Acoustic transducer MUST be in water to couple energy
        bool submerged = water.IsInWater && originWorld.Z <= water.WaterSurfaceZ + 0.05;
        if (!submerged)
        {
            return new SonarPingOutput(
                _cfg.SensorId, _cfg.VehicleId, _mode, simCaptureUtc, simCaptureUtc.AddMilliseconds(_cfg.TransmissionLatencyMs),
                TransducerSubmerged: false,
                MeasuredWaterDepthBelowSensorM: null,
                BeamsEmitted: 0, RealReturns: 0, MultipathFalseReturns: 0,
                Returns: Array.Empty<SonarBeamReturn>(),
                Fidelity: SensorModelFidelity.GeometricStatisticalApproximation,
                ModelBoundaryNote: ExplicitModelBoundaryNote,
                CumulativeEnergyWh: _energy.TotalEnergyWh,
                Sequence: _sequence);
        }

        // Two-way acoustic travel time (~1500 m/s in freshwater/river)
        double maxAcousticLatencyMs = (_cfg.MaxRangeM * 2.0 / 1500.0) * 1000.0;
        double latencyMs = _cfg.IdealReferenceMode ? 0.0 : (_cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs + maxAcousticLatencyMs * 0.4);
        var deliveryUtc = simCaptureUtc.AddMilliseconds(latencyMs);

        var returns = new List<SonarBeamReturn>();
        int realCount = 0;
        int multipathCount = 0;
        double? depthBelowM = null;

        // Downward bathymetry measurement for Single-Beam or auxiliary depth
        var downHit = world.RayCast(originWorld, new Vec3(0, 0, -1), _cfg.MaxRangeM, includeWaterSurface: false, includeUnderwaterOnly: true);
        if (downHit.Hit)
        {
            double noise = _cfg.IdealReferenceMode ? 0.0 : _rng.NextGaussian(0.0, _cfg.NoiseStd + downHit.DistanceM * 0.008);
            depthBelowM = Math.Max(0.1, downHit.DistanceM + noise);
        }

        for (int i = 0; i < _beamCount; i++)
        {
            if (!_cfg.IdealReferenceMode && _rng.NextBernoulli(_cfg.DropoutProbability))
                continue;

            double azDeg, elDeg;
            if (_mode == SonarSensorMode.SingleBeamEchoSounder)
            {
                azDeg = 0.0;
                elDeg = -90.0;
            }
            else if (_mode == SonarSensorMode.MultiBeamBathymetry)
            {
                double t = _beamCount > 1 ? (double)i / (_beamCount - 1) - 0.5 : 0.0;
                azDeg = t * _cfg.HorizontalFovDeg;
                elDeg = -60.0; // Swath fan angled toward river bed
            }
            else
            {
                // Forward-Looking Sonar (FLS)
                double t = _beamCount > 1 ? (double)i / (_beamCount - 1) - 0.5 : 0.0;
                azDeg = t * _cfg.HorizontalFovDeg;
                elDeg = -5.0; // Slightly downward forward scan
            }

            double azRad = azDeg * Math.PI / 180.0;
            double elRad = elDeg * Math.PI / 180.0;
            var dirSensor = new Vec3(Math.Cos(elRad) * Math.Cos(azRad), Math.Cos(elRad) * Math.Sin(azRad), Math.Sin(elRad));
            var dirBody = SensorGeometryMath.RotateEulerDeg(
                dirSensor, _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);
            var dirWorld = SensorGeometryMath.NormalizeOrDefault(
                SensorGeometryMath.RotateEulerDeg(dirBody, rollDeg, pitchDeg, yawDeg),
                new Vec3(1, 0, 0));

            var hit = world.RayCast(originWorld, dirWorld, _cfg.MaxRangeM, includeWaterSurface: false, includeUnderwaterOnly: true);
            if (!hit.Hit || hit.DistanceM < _cfg.MinRangeM || hit.DistanceM > _cfg.MaxRangeM)
                continue;

            // P13.3 Section 3: Acoustic propagation is INDEPENDENT of optical water turbidity (NTU)!
            // Uses freshwater/brackish acoustic absorption (~0.09 dB/m at ~300 kHz FLS) + grazing aspect angle
            // (normal incidence returns stronger echoes than grazing hits) + spherical spreading (40 log10 R).
            double spreadingLossDb = 40.0 * Math.Log10(Math.Max(1.0, hit.DistanceM));
            double acousticAbsorptionDb = 0.09 * hit.DistanceM;
            double aspectCos = Math.Clamp(Math.Abs(
                dirWorld.X * hit.SurfaceNormalWorld.X +
                dirWorld.Y * hit.SurfaceNormalWorld.Y +
                dirWorld.Z * hit.SurfaceNormalWorld.Z), 0.15, 1.0);
            double aspectBonusDb = 10.0 * Math.Log10(aspectCos);
            double targetStrengthDb = hit.Material switch
            {
                WorldSurfaceMaterial.SubmergedStructure => 18.0,
                WorldSurfaceMaterial.ConcreteBridge => 20.0,
                WorldSurfaceMaterial.MetalHull => 22.0,
                _ => 8.0
            };
            double snrDb = 65.0 + targetStrengthDb + aspectBonusDb - spreadingLossDb - acousticAbsorptionDb;
            if (!_cfg.IdealReferenceMode && snrDb < 4.0)
                continue;

            // Current & vehicle motion introduces slight acoustic range/bearing broadening during ping travel time
            double currentSpeed = Math.Sqrt(
                water.CurrentVelocityWorldMps.X * water.CurrentVelocityWorldMps.X +
                water.CurrentVelocityWorldMps.Y * water.CurrentVelocityWorldMps.Y);
            double rangeSigma = _cfg.NoiseStd + hit.DistanceM * 0.012 + currentSpeed * 0.02 + (snrDb < 12.0 ? 0.35 : 0.0);
            double measuredRange = _cfg.IdealReferenceMode
                ? hit.DistanceM
                : SensorGeometryMath.Clamp(hit.DistanceM + _rng.NextGaussian(0.0, rangeSigma), _cfg.MinRangeM, _cfg.MaxRangeM);
            var estPt = new Vec3(
                originWorld.X + dirWorld.X * measuredRange,
                originWorld.Y + dirWorld.Y * measuredRange,
                originWorld.Z + dirWorld.Z * measuredRange);
            double conf = SensorGeometryMath.Clamp((snrDb - 3.0) / 35.0, 0.15, 0.96);

            returns.Add(new SonarBeamReturn(
                azDeg, elDeg, measuredRange, estPt, snrDb, conf, hit.Material, IsMultipathFalseEcho: false));
            realCount++;

            // Statistical multipath false return (surface-bed bounce appears farther behind real hit)
            if (!_cfg.IdealReferenceMode && _rng.NextBernoulli(_multipathProbability))
            {
                double ghostRange = Math.Min(_cfg.MaxRangeM, measuredRange * _rng.NextRange(1.25, 1.85));
                var ghostPt = new Vec3(
                    originWorld.X + dirWorld.X * ghostRange,
                    originWorld.Y + dirWorld.Y * ghostRange,
                    originWorld.Z + dirWorld.Z * ghostRange);
                returns.Add(new SonarBeamReturn(
                    azDeg, elDeg, ghostRange, ghostPt, Math.Max(4.5, snrDb - 14.0),
                    Math.Max(0.12, conf * 0.45), WorldSurfaceMaterial.Unknown, IsMultipathFalseEcho: true));
                multipathCount++;
            }
        }

        return new SonarPingOutput(
            _cfg.SensorId, _cfg.VehicleId, _mode, simCaptureUtc, deliveryUtc,
            TransducerSubmerged: true,
            MeasuredWaterDepthBelowSensorM: depthBelowM,
            BeamsEmitted: _beamCount,
            RealReturns: realCount,
            MultipathFalseReturns: multipathCount,
            Returns: returns,
            Fidelity: _cfg.IdealReferenceMode ? SensorModelFidelity.IdealReferenceOnly : SensorModelFidelity.GeometricStatisticalApproximation,
            ModelBoundaryNote: ExplicitModelBoundaryNote,
            CumulativeEnergyWh: _energy.TotalEnergyWh,
            Sequence: _sequence);
    }
}
