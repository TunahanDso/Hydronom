using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Dvl.Models;

namespace Hydronom.Simulation.Perception;

public enum DvlTrackingMode
{
    Invalid = 0,
    BottomLock = 1,
    WaterTrack = 2
}

public sealed record DvlSensorOutput(
    string SensorId,
    string VehicleId,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    bool Valid,
    DvlTrackingMode TrackingMode,
    bool BottomLock,
    Vec3 MeasuredBodyVelocityMps,
    double? AltitudeAboveBottomM,
    Vec3 LocalWaterCurrentWorldMps,
    double EstimatedVelocityStdMps,
    string? InvalidReason,
    double CumulativeEnergyWh,
    long Sequence);

/// <summary>
/// P13.2 Section 4: Underwater Doppler Velocity Log (DVL) simulation model for DERUN (and submerged UUVs).
/// Models bottom-lock vs water-track regime, altitude over river/sea bed, local current velocity effect
/// during water-track, turbidity-dependent noise, measurement loss, and direct Core SensorSample output.
/// </summary>
public sealed class UnderwaterDvlSensorModel
{
    private readonly SensorPhysicsParameters _cfg;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly double _minBottomLockAltitudeM;
    private readonly double _maxBottomLockAltitudeM;
    private long _sequence;

    public UnderwaterDvlSensorModel(
        SensorPhysicsParameters config,
        int seed = 14101,
        double minBottomLockAltitudeM = 0.4,
        double maxBottomLockAltitudeM = 28.0)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
        _minBottomLockAltitudeM = Math.Max(0.1, minBottomLockAltitudeM);
        _maxBottomLockAltitudeM = Math.Max(_minBottomLockAltitudeM + 1.0, maxBottomLockAltitudeM);
    }

    public SensorEnergyLedger Energy => _energy;

    public DvlSensorOutput Sample(
        IWorldGeometryQuery world,
        Vec3 trueVehiclePosWorld,
        Vec3 trueVehicleVelWorld,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        bool forceBottomLockLoss = false,
        bool forceCompleteDropout = false)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        var transducerWorld = SensorGeometryMath.BodyToWorldPoint(
            trueVehiclePosWorld, rollDeg, pitchDeg, yawDeg, _cfg.MountOffsetBody);
        var water = world.GetWaterColumn(transducerWorld.X, transducerWorld.Y);
        var weather = world.GetLocalWeather(transducerWorld, simTimeSeconds);

        double latencyMs = _cfg.IdealReferenceMode ? 0.0 : (_cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs);
        var deliveryUtc = simCaptureUtc.AddMilliseconds(latencyMs);

        if (forceCompleteDropout || (!water.IsInWater || transducerWorld.Z > water.WaterSurfaceZ + 0.02))
        {
            return new DvlSensorOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
                Valid: false, DvlTrackingMode.Invalid, BottomLock: false,
                MeasuredBodyVelocityMps: Vec3.Zero, AltitudeAboveBottomM: null,
                LocalWaterCurrentWorldMps: water.CurrentVelocityWorldMps,
                EstimatedVelocityStdMps: double.PositiveInfinity,
                InvalidReason: forceCompleteDropout ? "FORCED_DVL_DROPOUT" : "DVL_OUT_OF_WATER",
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
        }

        if (!_cfg.IdealReferenceMode && _rng.NextBernoulli(_cfg.DropoutProbability))
        {
            return new DvlSensorOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
                Valid: false, DvlTrackingMode.Invalid, BottomLock: false,
                MeasuredBodyVelocityMps: Vec3.Zero, AltitudeAboveBottomM: null,
                LocalWaterCurrentWorldMps: water.CurrentVelocityWorldMps,
                EstimatedVelocityStdMps: double.PositiveInfinity,
                InvalidReason: "STOCHASTIC_ACOUSTIC_DROPOUT",
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
        }

        double trueAltM = Math.Max(0.0, transducerWorld.Z - water.BedElevationZ);
        bool hasBottomLock = !forceBottomLockLoss &&
                             trueAltM >= _minBottomLockAltitudeM &&
                             trueAltM <= _maxBottomLockAltitudeM;

        // World -> Body velocity (inverse of Body->World rotation)
        Vec3 trueVelToMeasureWorld = hasBottomLock
            ? trueVehicleVelWorld
            : new Vec3(
                trueVehicleVelWorld.X - water.CurrentVelocityWorldMps.X,
                trueVehicleVelWorld.Y - water.CurrentVelocityWorldMps.Y,
                trueVehicleVelWorld.Z - water.CurrentVelocityWorldMps.Z);

        // Rotate world velocity into body frame using inverse yaw/pitch/roll
        var trueBodyVel = SensorGeometryMath.RotateEulerDeg(trueVelToMeasureWorld, -rollDeg, -pitchDeg, -yawDeg);

        double turbidityScale = 1.0 + Math.Max(0.0, weather.WaterTurbidityNtu - 4.0) * 0.04;
        double velStd = _cfg.IdealReferenceMode
            ? 0.0
            : (_cfg.NoiseStd * turbidityScale * (hasBottomLock ? 1.0 : 2.8) + trueAltM * 0.002);

        var measVel = new Vec3(
            trueBodyVel.X + _rng.NextGaussian(_cfg.InitialBias, velStd),
            trueBodyVel.Y + _rng.NextGaussian(0.0, velStd),
            trueBodyVel.Z + _rng.NextGaussian(0.0, velStd * 1.2));

        double? measAlt = hasBottomLock
            ? Math.Max(0.1, trueAltM + (_cfg.IdealReferenceMode ? 0.0 : _rng.NextGaussian(0.0, 0.06 + trueAltM * 0.005)))
            : null;

        return new DvlSensorOutput(
            _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
            Valid: true,
            TrackingMode: hasBottomLock ? DvlTrackingMode.BottomLock : DvlTrackingMode.WaterTrack,
            BottomLock: hasBottomLock,
            MeasuredBodyVelocityMps: measVel,
            AltitudeAboveBottomM: measAlt,
            LocalWaterCurrentWorldMps: water.CurrentVelocityWorldMps,
            EstimatedVelocityStdMps: Math.Max(0.01, velStd),
            InvalidReason: hasBottomLock ? null : "WATER_TRACK_ONLY_NO_BOTTOM_LOCK",
            CumulativeEnergyWh: _energy.TotalEnergyWh,
            Sequence: _sequence);
    }

    public SensorSample? ToCoreSensorSample(DvlSensorOutput output, DateTime? publishUtcOverride = null)
    {
        if (!output.Valid) return null;

        var dvlData = new DvlSampleData(
            ForwardMps: output.MeasuredBodyVelocityMps.X,
            LeftMps: output.MeasuredBodyVelocityMps.Y,
            UpMps: output.MeasuredBodyVelocityMps.Z,
            AltitudeM: output.AltitudeAboveBottomM,
            BottomLock: output.BottomLock);

        var capture = DateTime.SpecifyKind(output.CaptureTimestampUtc, DateTimeKind.Utc);
        var publish = DateTime.SpecifyKind(publishUtcOverride ?? output.DeliveryTimestampUtc, DateTimeKind.Utc);
        if (publish < capture) publish = capture;

        var identity = SensorIdentity.Create(
            _cfg.SensorId, "p13_underwater_dvl", SensorDataKind.Dvl, _cfg.CoordinateFrame, "P13 Underwater DVL");
        var source = SensorSourceInfo.Sim("p13_underwater_dvl");
        double conf = output.BottomLock ? 0.92 : 0.35;
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "p13_underwater_dvl", simulated: true, confidence: conf)
            .WithTiming((publish - capture).TotalMilliseconds, Math.Max(0.0, _cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs), _cfg.RateHz, _cfg.RateHz);
        var timing = SensorTiming.FromCapture(capture, publish, publish, _cfg.RateHz, _cfg.RateHz);

        return SensorSample.Create(identity, source, output.Sequence, SensorDataKind.Dvl, dvlData, quality, timing);
    }
}
