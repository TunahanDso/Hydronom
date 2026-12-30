using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Encoder.Models;

namespace Hydronom.Simulation.Perception;

public sealed record WheelOdometryFaultOptions(
    bool EncoderStuckFault = false,
    bool EncoderOpenCircuit = false,
    bool WheelSpinPatinaj = false,
    double MudFactor01 = 0.0);

public sealed record WheelOdometryOutput(
    string SensorId,
    string VehicleId,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    bool Valid,
    long CumulativeTicks,
    long DeltaTicks,
    double MeasuredWheelRadSec,
    double MeasuredLinearSpeedMps,
    double CumulativeDistanceMeters,
    double EffectiveSlipRatio,
    double TerrainSlopeDeg,
    bool WheelSpinDetected,
    string? FaultReason,
    double CumulativeEnergyWh,
    long Sequence);

/// <summary>
/// P13.2 Section 4: Ground vehicle wheel odometry &amp; quadrature encoder model for ARAZİ UGV.
/// Models wheel radius, discrete encoder tick quantization, longitudinal slip, mud/wet-soil slip,
/// terrain slope from IWorldGeometryQuery, wheel spin (patinaj), and encoder stuck/open-circuit faults.
/// </summary>
public sealed class WheelOdometrySensorModel
{
    private readonly SensorPhysicsParameters _cfg;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly double _wheelRadiusM;
    private readonly int _ticksPerRevolution;
    private readonly double _baseSlipRatio;

    private long _cumulativeTicks;
    private double _fractionalTicks;
    private double _cumulativeDistanceM;
    private long _sequence;

    public WheelOdometrySensorModel(
        SensorPhysicsParameters config,
        double wheelRadiusM = 0.22,
        int ticksPerRevolution = 1024,
        double baseSlipRatio = 0.03,
        int seed = 14201)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        if (!double.IsFinite(wheelRadiusM) || wheelRadiusM <= 0.01)
            throw new ArgumentOutOfRangeException(nameof(wheelRadiusM));
        if (ticksPerRevolution < 8)
            throw new ArgumentOutOfRangeException(nameof(ticksPerRevolution));

        _wheelRadiusM = wheelRadiusM;
        _ticksPerRevolution = ticksPerRevolution;
        _baseSlipRatio = Math.Clamp(baseSlipRatio, 0.0, 0.6);
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
    }

    public double WheelRadiusMeters => _wheelRadiusM;
    public int TicksPerRevolution => _ticksPerRevolution;
    public SensorEnergyLedger Energy => _energy;

    public WheelOdometryOutput Sample(
        IWorldGeometryQuery world,
        Vec3 trueVehiclePosWorld,
        Vec3 trueVehicleVelWorld,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        WheelOdometryFaultOptions? fault = null)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        double latencyMs = _cfg.IdealReferenceMode ? 0.0 : (_cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs);
        var deliveryUtc = simCaptureUtc.AddMilliseconds(latencyMs);

        if ((fault?.EncoderOpenCircuit ?? false) || (!_cfg.IdealReferenceMode && _rng.NextBernoulli(_cfg.DropoutProbability)))
        {
            return new WheelOdometryOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
                Valid: false, _cumulativeTicks, 0, 0.0, 0.0, _cumulativeDistanceM,
                EffectiveSlipRatio: 0.0, TerrainSlopeDeg: 0.0, WheelSpinDetected: false,
                FaultReason: (fault?.EncoderOpenCircuit ?? false) ? "ENCODER_OPEN_CIRCUIT" : "STOCHASTIC_DROPOUT",
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
        }

        // Estimate local terrain slope along vehicle heading from IWorldGeometryQuery
        double yawRad = yawDeg * Math.PI / 180.0;
        double hx = Math.Cos(yawRad), hy = Math.Sin(yawRad);
        double h0 = world.GetTerrainHeightM(trueVehiclePosWorld.X, trueVehiclePosWorld.Y);
        double hAhead = world.GetTerrainHeightM(trueVehiclePosWorld.X + hx * 1.5, trueVehiclePosWorld.Y + hy * 1.5);
        double slopeRad = Math.Atan2(hAhead - h0, 1.5);
        double slopeDeg = slopeRad * 180.0 / Math.PI;

        // Encoder stuck fault -> zero delta ticks regardless of motion
        if (fault?.EncoderStuckFault ?? false)
        {
            return new WheelOdometryOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
                Valid: true, _cumulativeTicks, DeltaTicks: 0,
                MeasuredWheelRadSec: 0.0, MeasuredLinearSpeedMps: 0.0,
                CumulativeDistanceMeters: _cumulativeDistanceM,
                EffectiveSlipRatio: 1.0, TerrainSlopeDeg: slopeDeg, WheelSpinDetected: false,
                FaultReason: "ENCODER_STUCK",
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
        }

        // Project world velocity onto vehicle forward axis
        double trueForwardMps = trueVehicleVelWorld.X * hx + trueVehicleVelWorld.Y * hy;
        var weather = world.GetLocalWeather(trueVehiclePosWorld, simTimeSeconds);

        // Effective longitudinal slip increases with mud, rain, and uphill slope
        double mud = Math.Clamp(fault?.MudFactor01 ?? 0.0, 0.0, 1.0);
        double rainSlip = Math.Min(0.10, weather.RainRateMmPerHr * 0.004);
        double slopeSlip = Math.Max(0.0, Math.Sin(Math.Abs(slopeRad)) * 0.18);
        double effectiveSlip = _cfg.IdealReferenceMode
            ? 0.0
            : Math.Clamp(_baseSlipRatio + mud * 0.32 + rainSlip + slopeSlip, 0.0, 0.75);

        bool patinaj = fault?.WheelSpinPatinaj ?? false;
        double wheelLinearSpeedMps;
        if (patinaj)
        {
            // Wheel spin (patinaj): wheel turns much faster than true ground progress!
            wheelLinearSpeedMps = Math.Max(Math.Abs(trueForwardMps) * 2.8, 3.5) * (trueForwardMps >= 0 ? 1.0 : -1.0);
            effectiveSlip = 0.85;
        }
        else
        {
            // Slip causes wheels to turn faster than actual ground displacement: v_wheel = v_true / (1 - slip)
            double cosSlope = Math.Max(0.5, Math.Cos(slopeRad));
            wheelLinearSpeedMps = (trueForwardMps / cosSlope) / Math.Max(0.25, 1.0 - effectiveSlip);
            if (!_cfg.IdealReferenceMode)
                wheelLinearSpeedMps += _rng.NextGaussian(0.0, _cfg.NoiseStd);
        }

        // Discrete encoder tick quantization
        double exactDeltaRevs = (wheelLinearSpeedMps * Math.Max(1e-4, dtSeconds)) / (2.0 * Math.PI * _wheelRadiusM);
        double exactTicks = exactDeltaRevs * _ticksPerRevolution + _fractionalTicks;
        long deltaTicks = (long)Math.Truncate(exactTicks);
        _fractionalTicks = exactTicks - deltaTicks;
        _cumulativeTicks += deltaTicks;

        double quantizedDeltaAngleRad = (deltaTicks / (double)_ticksPerRevolution) * 2.0 * Math.PI;
        double quantizedWheelRadSec = quantizedDeltaAngleRad / Math.Max(1e-4, dtSeconds);
        double quantizedLinearMps = quantizedWheelRadSec * _wheelRadiusM;
        _cumulativeDistanceM += Math.Abs(quantizedDeltaAngleRad * _wheelRadiusM);

        return new WheelOdometryOutput(
            _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
            Valid: true,
            CumulativeTicks: _cumulativeTicks,
            DeltaTicks: deltaTicks,
            MeasuredWheelRadSec: quantizedWheelRadSec,
            MeasuredLinearSpeedMps: quantizedLinearMps,
            CumulativeDistanceMeters: _cumulativeDistanceM,
            EffectiveSlipRatio: effectiveSlip,
            TerrainSlopeDeg: slopeDeg,
            WheelSpinDetected: patinaj,
            FaultReason: patinaj ? "WHEEL_SPIN_PATINAJ" : null,
            CumulativeEnergyWh: _energy.TotalEnergyWh,
            Sequence: _sequence);
    }

    public SensorSample? ToCoreSensorSample(WheelOdometryOutput output, DateTime? publishUtcOverride = null)
    {
        if (!output.Valid) return null;

        var encData = new EncoderSampleData(
            ChannelId: _cfg.SensorId,
            Ticks: output.CumulativeTicks,
            PositionRad: (output.CumulativeTicks / (double)_ticksPerRevolution) * 2.0 * Math.PI,
            VelocityRadSec: output.MeasuredWheelRadSec,
            Rpm: output.MeasuredWheelRadSec * 60.0 / (2.0 * Math.PI),
            DistanceMeters: output.CumulativeDistanceMeters,
            DirectionKnown: true);

        var capture = DateTime.SpecifyKind(output.CaptureTimestampUtc, DateTimeKind.Utc);
        var publish = DateTime.SpecifyKind(publishUtcOverride ?? output.DeliveryTimestampUtc, DateTimeKind.Utc);
        if (publish < capture) publish = capture;

        var identity = SensorIdentity.Create(
            _cfg.SensorId, "p13_wheel_odometry", SensorDataKind.WheelEncoder, _cfg.CoordinateFrame, "P13 ARAZI Wheel Odometry");
        var source = SensorSourceInfo.Sim("p13_wheel_odometry");
        double conf = Math.Clamp(0.95 * (1.0 - output.EffectiveSlipRatio * 0.7), 0.25, 0.95);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "p13_wheel_odometry", simulated: true, confidence: conf)
            .WithTiming((publish - capture).TotalMilliseconds, Math.Max(0.0, _cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs), _cfg.RateHz, _cfg.RateHz);
        var timing = SensorTiming.FromCapture(capture, publish, publish, _cfg.RateHz, _cfg.RateHz);

        return SensorSample.Create(identity, source, output.Sequence, SensorDataKind.WheelEncoder, encData, quality, timing);
    }
}
