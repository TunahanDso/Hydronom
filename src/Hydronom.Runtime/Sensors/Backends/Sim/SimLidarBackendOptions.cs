namespace Hydronom.Runtime.Sensors.Backends.Sim;

/// <summary>
/// Sim/real LiDAR backend ayarları.
/// Şimdilik SimLidarBackend tarafından kullanılır.
/// </summary>
public sealed class SimLidarBackendOptions
{
    public string SensorId { get; set; } = "lidar0";

    public string Source { get; set; } = "sim_lidar";

    public string FrameId { get; set; } = "lidar_link";

    public string CalibrationId { get; set; } = "sim_lidar_uncalibrated";

    public double RateHz { get; set; } = 10.0;

    public double RangeMinMeters { get; set; } = 0.05;

    public double RangeMaxMeters { get; set; } = 30.0;

    public double FovDeg { get; set; } = 180.0;

    public int BeamCount { get; set; } = 181;

    public double NoiseMeters { get; set; } = 0.0;

    public bool UseWorldModel { get; set; } = true;

    public int? RandomSeed { get; set; }

    public static SimLidarBackendOptions Default()
    {
        return new SimLidarBackendOptions();
    }

    public SimLidarBackendOptions CloneValidated()
    {
        if (string.IsNullOrWhiteSpace(SensorId))
            throw new ArgumentException("Sim LiDAR SensorId is required.", nameof(SensorId));
        if (string.IsNullOrWhiteSpace(Source))
            throw new ArgumentException("Sim LiDAR Source is required.", nameof(Source));
        if (string.IsNullOrWhiteSpace(FrameId))
            throw new ArgumentException("Sim LiDAR FrameId is required.", nameof(FrameId));
        if (string.IsNullOrWhiteSpace(CalibrationId))
            throw new ArgumentException("Sim LiDAR CalibrationId is required.", nameof(CalibrationId));
        if (!double.IsFinite(RateHz) || RateHz <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RateHz), "Sim LiDAR RateHz must be finite and positive.");
        if (!double.IsFinite(RangeMinMeters) || RangeMinMeters <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RangeMinMeters), "RangeMinMeters must be finite and positive.");
        if (!double.IsFinite(RangeMaxMeters) || RangeMaxMeters <= RangeMinMeters)
            throw new ArgumentOutOfRangeException(nameof(RangeMaxMeters), "RangeMaxMeters must be finite and greater than RangeMinMeters.");
        if (!double.IsFinite(FovDeg) || FovDeg <= 0.0 || FovDeg > 360.0)
            throw new ArgumentOutOfRangeException(nameof(FovDeg), "FovDeg must be finite and within (0, 360].");
        if (BeamCount < 2 || BeamCount > 4096)
            throw new ArgumentOutOfRangeException(nameof(BeamCount), "Simulation LiDAR BeamCount must be within [2, 4096].");
        if (!double.IsFinite(NoiseMeters) || NoiseMeters < 0.0)
            throw new ArgumentOutOfRangeException(nameof(NoiseMeters), "NoiseMeters must be finite and non-negative.");

        return new SimLidarBackendOptions
        {
            SensorId = SensorId.Trim(),
            Source = Source.Trim(),
            FrameId = FrameId.Trim(),
            CalibrationId = CalibrationId.Trim(),
            RateHz = RateHz,
            RangeMinMeters = RangeMinMeters,
            RangeMaxMeters = RangeMaxMeters,
            FovDeg = FovDeg,
            BeamCount = BeamCount,
            NoiseMeters = NoiseMeters,
            UseWorldModel = UseWorldModel,
            RandomSeed = RandomSeed
        };
    }

    public SimLidarBackendOptions Sanitized()
    {
        if (BeamCount > 4096)
            throw new ArgumentOutOfRangeException(nameof(BeamCount), "Simulation LiDAR supports at most 4096 beams per scan.");
        var rangeMin = SafePositive(RangeMinMeters, 0.05);
        var rangeMax = SafePositive(RangeMaxMeters, 30.0);

        if (rangeMax < rangeMin)
        {
            (rangeMin, rangeMax) = (rangeMax, rangeMin);
        }

        return new SimLidarBackendOptions
        {
            SensorId = Normalize(SensorId, "lidar0"),
            Source = Normalize(Source, "sim_lidar"),
            FrameId = Normalize(FrameId, "lidar_link"),
            CalibrationId = Normalize(CalibrationId, "sim_lidar_uncalibrated"),
            RateHz = SafePositive(RateHz, 10.0),
            RangeMinMeters = rangeMin,
            RangeMaxMeters = rangeMax,
            FovDeg = Clamp(SafePositive(FovDeg, 180.0), 1.0, 360.0),
            BeamCount = BeamCount < 2 ? 2 : BeamCount,
            NoiseMeters = SafeNonNegative(NoiseMeters),
            UseWorldModel = UseWorldModel,
            RandomSeed = RandomSeed
        };
    }

    private static string Normalize(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static double SafePositive(double value, double fallback)
    {
        if (!double.IsFinite(value))
        {
            return fallback;
        }

        return value <= 0.0 ? fallback : value;
    }

    private static double SafeNonNegative(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        return value < 0.0 ? 0.0 : value;
    }

    private static double Clamp(double value, double min, double max)
    {
        if (value < min)
        {
            return min;
        }

        if (value > max)
        {
            return max;
        }

        return value;
    }
}