using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Imu.Models;

namespace Hydronom.Simulation.Perception;

public sealed record ImuFaultInjectionOptions(
    bool StuckMeasurement = false,
    bool ForceDropout = false,
    double ExtraGyroBiasRadSec = 0.0,
    double ExtraAccelBiasMps2 = 0.0,
    double ExtraVibrationAmplitudeMps2 = 0.0);

public sealed record ImuSensorOutput(
    string SensorId,
    string VehicleId,
    DateTime CaptureTimestampUtc,
    DateTime DeliveryTimestampUtc,
    bool Valid,
    Vec3 AccelBodyMps2,
    Vec3 GyroBodyRadSec,
    double RollDeg,
    double PitchDeg,
    double YawDeg,
    double TemperatureC,
    bool Saturated,
    bool WasStuckFault,
    bool WasDropout,
    double TimingJitterMs,
    double CumulativeGyroBiasRadSec,
    double CumulativeAccelBiasMps2,
    double CumulativeEnergyWh,
    long Sequence);

/// <summary>
/// P13 Section 6: Realistic 6-DOF MEMS IMU sensor model.
/// Models gyro/accel initial bias, random walk (ARW/VRW), temperature drift, mechanical vibration,
/// saturation clipping, 3D mounting misalignment, timing jitter, stuck measurements, and dropouts.
/// </summary>
public sealed class PhysicalImuSensorModel
{
    private readonly SensorPhysicsParameters _cfg;
    private readonly DeterministicNoiseSource _rng;
    private readonly SensorEnergyLedger _energy;
    private readonly double _accelNoiseStd;
    private readonly double _gyroNoiseStd;
    private readonly double _accelRandomWalkPerSqrtS;
    private readonly double _gyroRandomWalkPerSqrtS;
    private readonly double _tempGyroSlopeRadSecPerC;
    private readonly double _tempAccelSlopeMps2PerC;
    private readonly double _maxAccelMps2;
    private readonly double _maxGyroRadSec;
    private readonly double _timingJitterStdMs;

    private Vec3 _accelBias;
    private Vec3 _gyroBias;
    private ImuSensorOutput? _lastValidOutput;
    private long _sequence;

    public PhysicalImuSensorModel(
        SensorPhysicsParameters config,
        int seed = 6101,
        double accelNoiseStd = 0.04,
        double gyroNoiseStd = 0.0035,
        double accelRandomWalkPerSqrtS = 0.008,
        double gyroRandomWalkPerSqrtS = 0.0008,
        double tempGyroSlopeRadSecPerC = 0.00025,
        double tempAccelSlopeMps2PerC = 0.004,
        double maxAccelMps2 = 40.0,
        double maxGyroRadSec = 8.0,
        double timingJitterStdMs = 1.5)
    {
        _cfg = config ?? throw new ArgumentNullException(nameof(config));
        _cfg.Validate();
        _rng = new DeterministicNoiseSource(seed);
        _energy = new SensorEnergyLedger(_cfg.PowerConsumptionWatts);
        _accelNoiseStd = accelNoiseStd;
        _gyroNoiseStd = gyroNoiseStd;
        _accelRandomWalkPerSqrtS = accelRandomWalkPerSqrtS;
        _gyroRandomWalkPerSqrtS = gyroRandomWalkPerSqrtS;
        _tempGyroSlopeRadSecPerC = tempGyroSlopeRadSecPerC;
        _tempAccelSlopeMps2PerC = tempAccelSlopeMps2PerC;
        _maxAccelMps2 = maxAccelMps2;
        _maxGyroRadSec = maxGyroRadSec;
        _timingJitterStdMs = timingJitterStdMs;

        _accelBias = new Vec3(_cfg.InitialBias, -_cfg.InitialBias * 0.5, _cfg.InitialBias * 0.25);
        _gyroBias = new Vec3(_cfg.InitialBias * 0.01, _cfg.InitialBias * 0.01, _cfg.InitialBias * 0.02);
    }

    public SensorEnergyLedger Energy => _energy;

    public ImuSensorOutput Sample(
        Vec3 trueSpecificForceBodyMps2,
        Vec3 trueAngularRateBodyRadSec,
        double trueRollDeg,
        double truePitchDeg,
        double trueYawDeg,
        double ambientTemperatureC,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        ImuFaultInjectionOptions? fault = null)
    {
        _sequence++;
        _energy.RecordStep(dtSeconds, producedSample: true);

        if (_cfg.IdealReferenceMode)
        {
            var ideal = new ImuSensorOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, simCaptureUtc,
                Valid: true,
                AccelBodyMps2: trueSpecificForceBodyMps2,
                GyroBodyRadSec: trueAngularRateBodyRadSec,
                RollDeg: trueRollDeg, PitchDeg: truePitchDeg, YawDeg: trueYawDeg,
                TemperatureC: ambientTemperatureC,
                Saturated: false, WasStuckFault: false, WasDropout: false,
                TimingJitterMs: 0.0,
                CumulativeGyroBiasRadSec: 0.0, CumulativeAccelBiasMps2: 0.0,
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
            _lastValidOutput = ideal;
            return ideal;
        }

        // Dropout check
        if ((fault?.ForceDropout ?? false) || _rng.NextBernoulli(_cfg.DropoutProbability))
        {
            return new ImuSensorOutput(
                _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, simCaptureUtc.AddMilliseconds(_cfg.TransmissionLatencyMs),
                Valid: false,
                AccelBodyMps2: Vec3.Zero, GyroBodyRadSec: Vec3.Zero,
                RollDeg: double.NaN, PitchDeg: double.NaN, YawDeg: double.NaN,
                TemperatureC: ambientTemperatureC,
                Saturated: false, WasStuckFault: false, WasDropout: true,
                TimingJitterMs: 0.0,
                CumulativeGyroBiasRadSec: _gyroBias.Z, CumulativeAccelBiasMps2: _accelBias.X,
                CumulativeEnergyWh: _energy.TotalEnergyWh, Sequence: _sequence);
        }

        // Stuck measurement fault: freezes previous exact sensor reading while advancing sequence/timestamp
        if ((fault?.StuckMeasurement ?? false) && _lastValidOutput is not null)
        {
            double jitterStuck = _rng.NextGaussian(0.0, _timingJitterStdMs);
            var delivStuck = simCaptureUtc.AddMilliseconds(Math.Max(0.0, _cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs + jitterStuck));
            return _lastValidOutput with
            {
                CaptureTimestampUtc = simCaptureUtc,
                DeliveryTimestampUtc = delivStuck,
                WasStuckFault = true,
                TimingJitterMs = jitterStuck,
                CumulativeEnergyWh = _energy.TotalEnergyWh,
                Sequence = _sequence
            };
        }

        double safeDt = Math.Max(1e-4, dtSeconds);
        double sqrtDt = Math.Sqrt(safeDt);

        // Bias random walk + configured drift rate
        _accelBias = new Vec3(
            _accelBias.X + _rng.NextGaussian(0.0, _accelRandomWalkPerSqrtS * sqrtDt) + _cfg.DriftRatePerSec * safeDt,
            _accelBias.Y + _rng.NextGaussian(0.0, _accelRandomWalkPerSqrtS * sqrtDt),
            _accelBias.Z + _rng.NextGaussian(0.0, _accelRandomWalkPerSqrtS * sqrtDt));

        _gyroBias = new Vec3(
            _gyroBias.X + _rng.NextGaussian(0.0, _gyroRandomWalkPerSqrtS * sqrtDt),
            _gyroBias.Y + _rng.NextGaussian(0.0, _gyroRandomWalkPerSqrtS * sqrtDt),
            _gyroBias.Z + _rng.NextGaussian(0.0, _gyroRandomWalkPerSqrtS * sqrtDt) + _cfg.DriftRatePerSec * 0.05 * safeDt);

        // Mounting misalignment rotation
        var misalignedAccel = SensorGeometryMath.RotateEulerDeg(
            trueSpecificForceBodyMps2, _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);
        var misalignedGyro = SensorGeometryMath.RotateEulerDeg(
            trueAngularRateBodyRadSec, _cfg.MountRotationDeg.X, _cfg.MountRotationDeg.Y, _cfg.MountRotationDeg.Z);

        // Temperature-dependent bias shift (relative to 25 C nominal calibration)
        double deltaT = ambientTemperatureC - 25.0;
        double tempAccelShift = deltaT * _tempAccelSlopeMps2PerC;
        double tempGyroShift = deltaT * _tempGyroSlopeRadSecPerC;

        // Mechanical vibration (rotor / motor harmonic)
        double vibAmp = 0.08 + (fault?.ExtraVibrationAmplitudeMps2 ?? 0.0);
        double vibX = vibAmp * Math.Sin(2.0 * Math.PI * 37.0 * simTimeSeconds);
        double vibY = vibAmp * Math.Cos(2.0 * Math.PI * 41.0 * simTimeSeconds);
        double vibZ = vibAmp * 1.2 * Math.Sin(2.0 * Math.PI * 53.0 * simTimeSeconds);

        double extraAccel = fault?.ExtraAccelBiasMps2 ?? 0.0;
        double extraGyro = fault?.ExtraGyroBiasRadSec ?? 0.0;

        double ax = misalignedAccel.X + _accelBias.X + tempAccelShift + extraAccel + vibX + _rng.NextGaussian(0.0, _accelNoiseStd);
        double ay = misalignedAccel.Y + _accelBias.Y + tempAccelShift * 0.5 + vibY + _rng.NextGaussian(0.0, _accelNoiseStd);
        double az = misalignedAccel.Z + _accelBias.Z + vibZ + _rng.NextGaussian(0.0, _accelNoiseStd);

        double gx = misalignedGyro.X + _gyroBias.X + tempGyroShift + _rng.NextGaussian(0.0, _gyroNoiseStd);
        double gy = misalignedGyro.Y + _gyroBias.Y + tempGyroShift + _rng.NextGaussian(0.0, _gyroNoiseStd);
        double gz = misalignedGyro.Z + _gyroBias.Z + tempGyroShift + extraGyro + _rng.NextGaussian(0.0, _gyroNoiseStd);

        // Saturation clipping
        bool saturated = false;
        double Clip(double v, double max)
        {
            if (Math.Abs(v) > max) { saturated = true; return Math.Sign(v) * max; }
            return v;
        }
        ax = Clip(ax, _maxAccelMps2);
        ay = Clip(ay, _maxAccelMps2);
        az = Clip(az, _maxAccelMps2);
        gx = Clip(gx, _maxGyroRadSec);
        gy = Clip(gy, _maxGyroRadSec);
        gz = Clip(gz, _maxGyroRadSec);

        double jitterMs = _rng.NextGaussian(0.0, _timingJitterStdMs);
        double totalLatMs = Math.Max(0.0, _cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs + jitterMs);
        var deliveryUtc = simCaptureUtc.AddMilliseconds(totalLatMs);

        double rollMeas = trueRollDeg + _cfg.MountRotationDeg.X + _rng.NextGaussian(0.0, 0.35);
        double pitchMeas = truePitchDeg + _cfg.MountRotationDeg.Y + _rng.NextGaussian(0.0, 0.35);
        double yawMeas = trueYawDeg + _cfg.MountRotationDeg.Z + (_gyroBias.Z + tempGyroShift + extraGyro) * 180.0 / Math.PI * 1.5 + _rng.NextGaussian(0.0, 0.5);

        var output = new ImuSensorOutput(
            _cfg.SensorId, _cfg.VehicleId, simCaptureUtc, deliveryUtc,
            Valid: true,
            AccelBodyMps2: new Vec3(ax, ay, az),
            GyroBodyRadSec: new Vec3(gx, gy, gz),
            RollDeg: rollMeas, PitchDeg: pitchMeas, YawDeg: yawMeas,
            TemperatureC: ambientTemperatureC,
            Saturated: saturated,
            WasStuckFault: false,
            WasDropout: false,
            TimingJitterMs: jitterMs,
            CumulativeGyroBiasRadSec: _gyroBias.Z + tempGyroShift + extraGyro,
            CumulativeAccelBiasMps2: _accelBias.X + tempAccelShift + extraAccel,
            CumulativeEnergyWh: _energy.TotalEnergyWh,
            Sequence: _sequence);

        _lastValidOutput = output;
        return output;
    }

    public SensorSample? ToCoreSensorSample(ImuSensorOutput output, DateTime? publishUtcOverride = null)
    {
        if (!output.Valid) return null;

        var imuData = new ImuSampleData(
            Ax: output.AccelBodyMps2.X,
            Ay: output.AccelBodyMps2.Y,
            Az: output.AccelBodyMps2.Z,
            GxRadSec: output.GyroBodyRadSec.X,
            GyRadSec: output.GyroBodyRadSec.Y,
            GzRadSec: output.GyroBodyRadSec.Z,
            Mx: null, My: null, Mz: null,
            RollDeg: output.RollDeg,
            PitchDeg: output.PitchDeg,
            YawDeg: output.YawDeg,
            TemperatureC: output.TemperatureC);

        var capture = DateTime.SpecifyKind(output.CaptureTimestampUtc, DateTimeKind.Utc);
        var publish = DateTime.SpecifyKind(publishUtcOverride ?? output.DeliveryTimestampUtc, DateTimeKind.Utc);
        if (publish < capture) publish = capture;

        var identity = SensorIdentity.Create(
            _cfg.SensorId,
            "p13_physical_imu",
            SensorDataKind.Imu,
            _cfg.CoordinateFrame,
            "P13 Physical IMU Model");
        var source = SensorSourceInfo.Sim("p13_physical_imu");
        var quality = output.Saturated
            ? SensorQuality.Invalid("imu:saturated")
            : SensorQuality.Good(SensorBackendKind.Sim, "p13_physical_imu", simulated: true, confidence: 0.90)
                .WithTiming((publish - capture).TotalMilliseconds, Math.Max(0.0, _cfg.SampleLatencyMs + _cfg.TransmissionLatencyMs), _cfg.RateHz, _cfg.RateHz);
        var timing = SensorTiming.FromCapture(capture, publish, publish, _cfg.RateHz, _cfg.RateHz);

        return SensorSample.Create(identity, source, output.Sequence, SensorDataKind.Imu, imuData, quality, timing);
    }
}

/// <summary>
/// Inertial dead-reckoning helper used during GNSS outage to quantify realistic IMU drift accumulation (Section 6).
/// </summary>
public sealed class InertialDeadReckoningState
{
    public Vec3 EstimatedPositionWorld { get; private set; }
    public Vec3 EstimatedVelocityWorld { get; private set; }
    public double EstimatedYawRad { get; private set; }

    public InertialDeadReckoningState(Vec3 initialPositionWorld, Vec3 initialVelocityWorld, double initialYawDeg)
    {
        EstimatedPositionWorld = initialPositionWorld;
        EstimatedVelocityWorld = initialVelocityWorld;
        EstimatedYawRad = initialYawDeg * Math.PI / 180.0;
    }

    public void IntegrateImuStep(ImuSensorOutput imu, double dtSeconds)
    {
        if (!imu.Valid || dtSeconds <= 0) return;
        EstimatedYawRad += imu.GyroBodyRadSec.Z * dtSeconds;
        double cy = Math.Cos(EstimatedYawRad);
        double sy = Math.Sin(EstimatedYawRad);
        // Horizontal world acceleration from body linear acceleration (gravity already removed in specific-force minus g_z)
        double axW = cy * imu.AccelBodyMps2.X - sy * imu.AccelBodyMps2.Y;
        double ayW = sy * imu.AccelBodyMps2.X + cy * imu.AccelBodyMps2.Y;

        EstimatedVelocityWorld = new Vec3(
            EstimatedVelocityWorld.X + axW * dtSeconds,
            EstimatedVelocityWorld.Y + ayW * dtSeconds,
            EstimatedVelocityWorld.Z);
        EstimatedPositionWorld = new Vec3(
            EstimatedPositionWorld.X + EstimatedVelocityWorld.X * dtSeconds,
            EstimatedPositionWorld.Y + EstimatedVelocityWorld.Y * dtSeconds,
            EstimatedPositionWorld.Z);
    }
}
