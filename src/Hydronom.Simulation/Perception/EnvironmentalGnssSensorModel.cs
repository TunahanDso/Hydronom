using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Gps.Models;

namespace Hydronom.Simulation.Perception;

/// <summary>
/// P13 Section 5: Output of environmentally coupled GNSS physical/phenomenological simulation.
/// Explicitly separates physical-geometric degradation from phenomenological multipath/atmospheric error.
/// </summary>
public sealed record GnssSensorOutput(
    string SensorId,
    string VehicleId,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    bool HasFix,
    int FixType,
    int VisibleSatellites,
    double Hdop,
    Vec3? MeasuredPositionWorld,
    Vec3? MeasuredVelocityWorld,
    double EstimatedHorizontalUncertaintyM,
    double PhysicalGeometricErrorM,
    double PhenomenologicalErrorM,
    double TotalPositionErrorM,
    double LatencyMs,
    bool IsReacquiring,
    double ReacquisitionRemainingS,
    string EnvironmentRegime,
    string? OutageReason,
    SensorModelFidelity PrimaryFidelity,
    double CumulativeEnergyWh,
    long Sequence,
    bool HadSuddenMultipathJump = false);

/// <summary>
/// P13 Section 5: Realistic GNSS simulation coupled to IWorldGeometryQuery.
/// Models:
/// - Physical-Geometric: horizon elevation masking (mountains/valleys), sky view factor satellite count,
///   under-bridge structural blockage, tunnel blockage, underwater RF attenuation (&lt; -0.15 m),
///   dense forest canopy blockage, and geometric HDOP inflation.
/// - Phenomenological: multipath position offset correlated with valley/bridge/canopy environment,
///   atmospheric/receiver thermal noise floor, stochastic dropout, latency, and cold/warm re-acquisition time.
/// </summary>
public sealed class EnvironmentalGnssSensorModel
{
    private readonly SensorPhysicsParameters _cfg;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly double _reacquisitionTimeS;

    private bool _wasInOutage;
    private double _reacquisitionRemainingS;
    private Vec3 _multipathBiasM = Vec3.Zero;
    private long _sequence;

    public EnvironmentalGnssSensorModel(
        SensorPhysicsParameters config,
        int seed = 5101,
        double reacquisitionTimeS = 3.5)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
        _reacquisitionTimeS = Math.Max(0.5, reacquisitionTimeS);
    }

    public SensorEnergyLedger Energy => _energy;

    public GnssSensorOutput Sample(
        IWorldGeometryQuery world,
        Vec3 trueVehiclePosWorld,
        Vec3 trueVehicleVelWorld,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        bool forcedOutage = false,
        double gradualDegradationMultiplier = 1.0,
        double suddenMultipathJumpMeters = 0.0)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        var antennaWorld = SensorGeometryMath.BodyToWorldPoint(
            trueVehiclePosWorld, rollDeg, pitchDeg, yawDeg, _cfg.MountOffsetBody);

        if (_cfg.IdealReferenceMode)
        {
            return new GnssSensorOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, simCaptureUtc,
                HasFix: true, FixType: 3, VisibleSatellites: 14, Hdop: 0.7,
                MeasuredPositionWorld: antennaWorld,
                MeasuredVelocityWorld: trueVehicleVelWorld,
                EstimatedHorizontalUncertaintyM: 0.01,
                PhysicalGeometricErrorM: 0.0,
                PhenomenologicalErrorM: 0.0,
                TotalPositionErrorM: 0.0,
                LatencyMs: 0.0,
                IsReacquiring: false,
                ReacquisitionRemainingS: 0.0,
                EnvironmentRegime: "ideal_reference",
                OutageReason: null,
                PrimaryFidelity: SensorModelFidelity.IdealReferenceOnly,
                CumulativeEnergyWh: _energy.TotalEnergyWh,
                Sequence: _sequence);
        }

        var sky = world.GetSkyVisibility(antennaWorld);
        var weather = world.GetLocalWeather(antennaWorld, simTimeSeconds);

        // Determine dominant physical-geometric environment regime
        string regime = ClassifyRegime(sky);
        string? outageReason = null;

        if (forcedOutage)
            outageReason = "FORCED_GNSS_OUTAGE";
        else if (sky.SubmergedDepthM > 0.15)
            outageReason = "UNDERWATER_RF_ATTENUATION";
        else if (sky.InTunnel)
            outageReason = "TUNNEL_TOTAL_OCCLUSION";
        else if (sky.UnderBridge)
            outageReason = "UNDER_BRIDGE_ROOF_OCCLUSION";

        // Physical-geometric visible satellite model (max 14 above 10 deg elevation in open sky).
        // Note: sky.SkyViewFactor01 already integrates terrain horizon elevation mask and forest canopy attenuation.
        int visibleSats = 0;
        if (outageReason is null)
        {
            double effectiveSky = SensorGeometryMath.Clamp(sky.SkyViewFactor01, 0.0, 1.0);
            visibleSats = (int)Math.Round(14.0 * effectiveSky);
            if (visibleSats < 4)
            {
                outageReason = "INSUFFICIENT_SATELLITES_TERRAIN_MASK";
            }
        }

        // Stochastic receiver dropout (phenomenological)
        double rainPenalty = Math.Min(0.08, weather.RainRateMmPerHr * 0.0015);
        if (outageReason is null && _rng.NextBernoulli(_cfg.DropoutProbability + rainPenalty))
        {
            outageReason = "STOCHASTIC_RECEIVER_DROPOUT";
        }

        double latencyMs = _cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs +
                           Math.Max(0.0, _rng.NextGaussian(0.0, 4.0)) +
                           (sky.ForestCanopyDensity01 > 0.4 ? 18.0 : 0.0);
        var deliveryUtc = simCaptureUtc.AddMilliseconds(latencyMs);

        // Handle outage & re-acquisition lock timer
        if (outageReason is not null)
        {
            _wasInOutage = true;
            _reacquisitionRemainingS = _reacquisitionTimeS;
            return new GnssSensorOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
                HasFix: false, FixType: 0, VisibleSatellites: visibleSats, Hdop: 99.9,
                MeasuredPositionWorld: null,
                MeasuredVelocityWorld: null,
                EstimatedHorizontalUncertaintyM: double.PositiveInfinity,
                PhysicalGeometricErrorM: double.NaN,
                PhenomenologicalErrorM: double.NaN,
                TotalPositionErrorM: double.NaN,
                LatencyMs: latencyMs,
                IsReacquiring: false,
                ReacquisitionRemainingS: _reacquisitionRemainingS,
                EnvironmentRegime: regime,
                OutageReason: outageReason,
                PrimaryFidelity: SensorModelFidelity.PhysicalGeometricModel,
                CumulativeEnergyWh: _energy.TotalEnergyWh,
                Sequence: _sequence);
        }

        if (_wasInOutage)
        {
            _reacquisitionRemainingS = Math.Max(0.0, _reacquisitionRemainingS - Math.Max(0.0, dtSeconds));
            if (_reacquisitionRemainingS > 1e-6)
            {
                return new GnssSensorOutput(
                    _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
                    HasFix: false, FixType: 0, VisibleSatellites: visibleSats, Hdop: 50.0,
                    MeasuredPositionWorld: null,
                    MeasuredVelocityWorld: null,
                    EstimatedHorizontalUncertaintyM: double.PositiveInfinity,
                    PhysicalGeometricErrorM: double.NaN,
                    PhenomenologicalErrorM: double.NaN,
                    TotalPositionErrorM: double.NaN,
                    LatencyMs: latencyMs,
                    IsReacquiring: true,
                    ReacquisitionRemainingS: _reacquisitionRemainingS,
                    EnvironmentRegime: regime,
                    OutageReason: "REACQUIRING_SATELLITE_LOCK",
                    PrimaryFidelity: SensorModelFidelity.PhenomenologicalModel,
                    CumulativeEnergyWh: _energy.TotalEnergyWh,
                    Sequence: _sequence);
            }
            _wasInOutage = false;
        }

        // Physical-geometric DOP inflation from sky geometry + optional gradual environmental degradation ramp
        double hdop = SensorGeometryMath.Clamp((0.75 / Math.Max(0.12, sky.SkyViewFactor01)) * Math.Max(1.0, gradualDegradationMultiplier), 0.75, 16.0);
        double geomSigmaM = _cfg.BaseUncertainty * hdop;
        var geomErr = new Vec3(
            _rng.NextGaussian(0.0, geomSigmaM),
            _rng.NextGaussian(0.0, geomSigmaM),
            _rng.NextGaussian(0.0, geomSigmaM * 1.6));

        // Phenomenological multipath random walk + optional sudden canyon/bridge multipath step jump
        double multipathScale =
            (sky.HorizonElevationMaskDeg > 20.0 ? (sky.HorizonElevationMaskDeg - 20.0) * 0.08 : 0.0) +
            sky.ForestCanopyDensity01 * 2.8 +
            (weather.RainRateMmPerHr > 5.0 ? 0.35 : 0.0);

        double decay = Math.Exp(-Math.Max(0.01, dtSeconds) / 12.0);
        double drive = Math.Sqrt(Math.Max(0.0, 1.0 - decay * decay)) * multipathScale;
        _multipathBiasM = new Vec3(
            _multipathBiasM.X * decay + _rng.NextGaussian(0.0, drive),
            _multipathBiasM.Y * decay + _rng.NextGaussian(0.0, drive),
            _multipathBiasM.Z * decay + _rng.NextGaussian(0.0, drive * 1.3));

        bool hadJump = Math.Abs(suddenMultipathJumpMeters) > 1e-3;
        var phenomErr = new Vec3(
            _multipathBiasM.X + _rng.NextGaussian(0.0, _cfg.NoiseStd) + suddenMultipathJumpMeters,
            _multipathBiasM.Y + _rng.NextGaussian(0.0, _cfg.NoiseStd) + (hadJump ? suddenMultipathJumpMeters * 0.4 : 0.0),
            _multipathBiasM.Z + _rng.NextGaussian(0.0, _cfg.NoiseStd * 1.4));

        var totalErr = new Vec3(
            geomErr.X + phenomErr.X,
            geomErr.Y + phenomErr.Y,
            geomErr.Z + phenomErr.Z);

        var measuredPos = new Vec3(
            antennaWorld.X + totalErr.X,
            antennaWorld.Y + totalErr.Y,
            antennaWorld.Z + totalErr.Z);

        double velSigma = 0.08 * hdop;
        var measuredVel = new Vec3(
            trueVehicleVelWorld.X + _rng.NextGaussian(0.0, velSigma),
            trueVehicleVelWorld.Y + _rng.NextGaussian(0.0, velSigma),
            trueVehicleVelWorld.Z + _rng.NextGaussian(0.0, velSigma * 1.5));

        double geomMag = Math.Sqrt(geomErr.X * geomErr.X + geomErr.Y * geomErr.Y);
        double phenomMag = Math.Sqrt(phenomErr.X * phenomErr.X + phenomErr.Y * phenomErr.Y);
        double totalMag = Math.Sqrt(totalErr.X * totalErr.X + totalErr.Y * totalErr.Y);
        double estUncM = Math.Sqrt(geomSigmaM * geomSigmaM + multipathScale * multipathScale + _cfg.NoiseStd * _cfg.NoiseStd);

        return new GnssSensorOutput(
            _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
            HasFix: true,
            FixType: visibleSats >= 6 ? 3 : 2,
            VisibleSatellites: visibleSats,
            Hdop: hdop,
            MeasuredPositionWorld: measuredPos,
            MeasuredVelocityWorld: measuredVel,
            EstimatedHorizontalUncertaintyM: estUncM,
            PhysicalGeometricErrorM: geomMag,
            PhenomenologicalErrorM: phenomMag,
            TotalPositionErrorM: totalMag,
            LatencyMs: latencyMs,
            IsReacquiring: false,
            ReacquisitionRemainingS: 0.0,
            EnvironmentRegime: regime,
            OutageReason: null,
            PrimaryFidelity: SensorModelFidelity.PhysicalGeometricModel,
            CumulativeEnergyWh: _energy.TotalEnergyWh,
            Sequence: _sequence,
            HadSuddenMultipathJump: hadJump);
    }

    /// <summary>
    /// Converts a valid GNSS output into a production Hydronom.Core SensorSample for GpsImuStateEstimator &amp; StateAuthorityManager.
    /// Returns null when GNSS has no fix (never fabricates position!).
    /// </summary>
    public SensorSample? ToCoreSensorSample(GnssSensorOutput output, DateTime? publishUtcOverride = null)
    {
        if (!output.HasFix || !output.MeasuredPositionWorld.HasValue)
            return null;

        var pos = output.MeasuredPositionWorld.Value;
        var vel = output.MeasuredVelocityWorld ?? Vec3.Zero;
        double speed = Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y);
        double courseDeg = speed > 0.05 ? Math.Atan2(vel.Y, vel.X) * 180.0 / Math.PI : 0.0;

        var gpsData = new GpsSampleData(
            Latitude: null,
            Longitude: null,
            AltitudeMeters: pos.Z,
            X: pos.X,
            Y: pos.Y,
            Z: pos.Z,
            SpeedMps: speed,
            CourseDeg: courseDeg,
            Hdop: output.Hdop,
            FixType: output.FixType,
            Satellites: output.VisibleSatellites);

        var capture = DateTime.SpecifyKind(output.CaptureTimestampUtc, DateTimeKind.Utc);
        var publish = DateTime.SpecifyKind(publishUtcOverride ?? output.DeliveryTimestampUtc, DateTimeKind.Utc);
        if (publish < capture) publish = capture;

        var identity = SensorIdentity.Create(
            _cfg.SensorId,
            "p13_environmental_gnss",
            SensorDataKind.Gps,
            _cfg.CoordinateFrame,
            "P13 Environmental GNSS Model");
        var source = SensorSourceInfo.Sim("p13_environmental_gnss");
        double conf = SensorGeometryMath.Clamp(1.0 / (1.0 + output.Hdop * 0.25), 0.1, 0.98);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "p13_environmental_gnss", simulated: true, confidence: conf)
            .WithTiming((publish - capture).TotalMilliseconds, output.LatencyMs, _cfg.RateHz, _cfg.RateHz);
        var timing = SensorTiming.FromCapture(capture, publish, publish, _cfg.RateHz, _cfg.RateHz);

        return SensorSample.Create(identity, source, output.Sequence, SensorDataKind.Gps, gpsData, quality, timing);
    }

    private static string ClassifyRegime(SkyVisibilitySample sky)
    {
        if (sky.SubmergedDepthM > 0.15) return "underwater";
        if (sky.InTunnel) return "tunnel";
        if (sky.UnderBridge) return "under_bridge";
        if (sky.ForestCanopyDensity01 >= 0.45) return "dense_forest";
        if (sky.HorizonElevationMaskDeg >= 30.0) return "mountain_valley";
        return "open_sky";
    }
}
