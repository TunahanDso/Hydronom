using System;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Perception;

/// <summary>
/// Explicit modeling fidelity taxonomy for P13 sensor physics (Sections 4, 5, 8, 9).
/// </summary>
public enum SensorModelFidelity
{
    IdealReferenceOnly = 0,
    GeometricStatisticalApproximation = 1,
    PhenomenologicalModel = 2,
    PhysicalGeometricModel = 3
}

/// <summary>
/// Explicit detection maturity separation (Section 8).
/// Geometric simulation detections MUST NEVER claim TrainedModelInference or PhysicalCamera.
/// </summary>
public enum SensorDetectionLevel
{
    GeometryBasedDetection = 0,
    SyntheticObservation = 1,
    RenderedImage = 2,
    ImageProcessing = 3,
    TrainedModelInference = 4,
    PhysicalCamera = 5
}

/// <summary>
/// P13 Section 4: Common physical parameters shared by all simulated multimodal sensors.
/// </summary>
public sealed record SensorPhysicsParameters
{
    public string SensorId { get; init; } = "sensor_0";
    public string VehicleId { get; init; } = "vehicle_0";
    public string CoordinateFrame { get; init; } = "base_link";
    public double MinRangeM { get; init; } = 0.2;
    public double MaxRangeM { get; init; } = 100.0;
    public double HorizontalFovDeg { get; init; } = 360.0;
    public double VerticalFovDeg { get; init; } = 30.0;
    public double RateHz { get; init; } = 10.0;
    public double SampleLatencyMs { get; init; } = 15.0;
    public double TransmissionLatencyMs { get; init; } = 10.0;
    public double BaseUncertainty { get; init; } = 0.1;
    public double NoiseStd { get; init; } = 0.05;
    public double InitialBias { get; init; } = 0.0;
    public double DriftRatePerSec { get; init; } = 0.0;
    public double SaturationMin { get; init; } = -1e6;
    public double SaturationMax { get; init; } = 1e6;
    public double DropoutProbability { get; init; } = 0.005;
    public Vec3 MountOffsetBody { get; init; } = Vec3.Zero;
    public Vec3 MountRotationDeg { get; init; } = Vec3.Zero; // Roll, Pitch, Yaw in degrees
    public double PowerConsumptionWatts { get; init; } = 2.5;

    /// <summary>
    /// Ideal (zero-noise, zero-latency) mode is strictly disabled by default and permitted ONLY
    /// for explicitly tagged reference tests (P13 Section 4).
    /// </summary>
    public bool IdealReferenceMode { get; init; } = false;
    public string? IdealReferenceReasonTag { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SensorId))
            throw new ArgumentException("SensorId is required.");
        if (string.IsNullOrWhiteSpace(VehicleId))
            throw new ArgumentException("VehicleId is required.");
        if (string.IsNullOrWhiteSpace(CoordinateFrame))
            throw new ArgumentException("CoordinateFrame is required.");
        if (!double.IsFinite(MinRangeM) || !double.IsFinite(MaxRangeM) || MinRangeM < 0 || MaxRangeM <= MinRangeM)
            throw new ArgumentOutOfRangeException(nameof(MaxRangeM), "Invalid sensor range bounds.");
        if (!double.IsFinite(RateHz) || RateHz <= 0)
            throw new ArgumentOutOfRangeException(nameof(RateHz), "RateHz must be positive.");
        if (!double.IsFinite(PowerConsumptionWatts) || PowerConsumptionWatts < 0)
            throw new ArgumentOutOfRangeException(nameof(PowerConsumptionWatts), "PowerConsumptionWatts must be non-negative.");
        if (DropoutProbability is < 0.0 or > 1.0 || !double.IsFinite(DropoutProbability))
            throw new ArgumentOutOfRangeException(nameof(DropoutProbability), "DropoutProbability must be in [0,1].");
        if (IdealReferenceMode && string.IsNullOrWhiteSpace(IdealReferenceReasonTag))
            throw new InvalidOperationException(
                "IdealReferenceMode cannot be enabled without an explicit IdealReferenceReasonTag for tagged reference tests.");
    }
}

/// <summary>
/// Tracks per-sensor power draw and cumulative energy consumption (Wh).
/// </summary>
public sealed class SensorEnergyLedger
{
    public double PowerWatts { get; }
    public double ActiveTimeSeconds { get; private set; }
    public double TotalEnergyWh { get; private set; }
    public long SampleCount { get; private set; }

    public SensorEnergyLedger(double powerWatts)
    {
        PowerWatts = Math.Max(0.0, powerWatts);
    }

    public void RecordStep(double dtSeconds, bool producedSample = true)
    {
        if (!double.IsFinite(dtSeconds) || dtSeconds <= 0) return;
        ActiveTimeSeconds += dtSeconds;
        TotalEnergyWh += PowerWatts * (dtSeconds / 3600.0);
        if (producedSample) SampleCount++;
    }
}

/// <summary>
/// Seeded deterministic PRNG for reproducible sensor noise, jitter, dropouts, and multipath offsets.
/// </summary>
public sealed class DeterministicNoiseSource
{
    private readonly Random _rng;
    private bool _hasSpare;
    private double _spare;

    public int Seed { get; }

    public DeterministicNoiseSource(int seed)
    {
        Seed = seed;
        _rng = new Random(seed);
    }

    public double NextUniform01() => _rng.NextDouble();

    public double NextRange(double min, double max) => min + (max - min) * _rng.NextDouble();

    public bool NextBernoulli(double probability)
    {
        if (probability <= 0.0) return false;
        if (probability >= 1.0) return true;
        return _rng.NextDouble() < probability;
    }

    public double NextGaussian(double mean = 0.0, double stdDev = 1.0)
    {
        if (stdDev <= 0.0) return mean;
        if (_hasSpare)
        {
            _hasSpare = false;
            return mean + _spare * stdDev;
        }

        double u1 = Math.Max(1e-12, _rng.NextDouble());
        double u2 = _rng.NextDouble();
        double mag = Math.Sqrt(-2.0 * Math.Log(u1));
        double angle = 2.0 * Math.PI * u2;
        _spare = mag * Math.Sin(angle);
        _hasSpare = true;
        return mean + mag * Math.Cos(angle) * stdDev;
    }
}

/// <summary>
/// Common 3D rigid body &amp; mounting math helpers for sensor physics (FLU body -> ENU world).
/// </summary>
public static class SensorGeometryMath
{
    public static Vec3 RotateEulerDeg(Vec3 v, double rollDeg, double pitchDeg, double yawDeg)
    {
        double r = rollDeg * Math.PI / 180.0;
        double p = pitchDeg * Math.PI / 180.0;
        double y = yawDeg * Math.PI / 180.0;

        double cr = Math.Cos(r), sr = Math.Sin(r);
        double cp = Math.Cos(p), sp = Math.Sin(p);
        double cy = Math.Cos(y), sy = Math.Sin(y);

        // Z-Y-X intrinsic rotation (yaw -> pitch -> roll)
        double r00 = cy * cp;
        double r01 = cy * sp * sr - sy * cr;
        double r02 = cy * sp * cr + sy * sr;

        double r10 = sy * cp;
        double r11 = sy * sp * sr + cy * cr;
        double r12 = sy * sp * cr - cy * sr;

        double r20 = -sp;
        double r21 = cp * sr;
        double r22 = cp * cr;

        return new Vec3(
            r00 * v.X + r01 * v.Y + r02 * v.Z,
            r10 * v.X + r11 * v.Y + r12 * v.Z,
            r20 * v.X + r21 * v.Y + r22 * v.Z);
    }

    public static Vec3 BodyToWorldPoint(
        Vec3 vehicleWorldPos,
        double vehicleRollDeg,
        double vehiclePitchDeg,
        double vehicleYawDeg,
        Vec3 pointBody)
    {
        var rotated = RotateEulerDeg(pointBody, vehicleRollDeg, vehiclePitchDeg, vehicleYawDeg);
        return new Vec3(
            vehicleWorldPos.X + rotated.X,
            vehicleWorldPos.Y + rotated.Y,
            vehicleWorldPos.Z + rotated.Z);
    }

    public static Vec3 NormalizeOrDefault(Vec3 v, Vec3 fallback)
    {
        double mag = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        if (!double.IsFinite(mag) || mag < 1e-12) return fallback;
        return new Vec3(v.X / mag, v.Y / mag, v.Z / mag);
    }

    public static double Clamp(double v, double min, double max) =>
        v < min ? min : (v > max ? max : v);
}
