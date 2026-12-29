using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Runtime.Sensors.Runtime;

/// <summary>Host-side sensor ingestion configuration; physical acquisition belongs to HydRust.</summary>
public sealed class SensorRuntimeOptions
{
    public SensorRuntimeMode Mode { get; set; } = SensorRuntimeMode.CSharpPrimary;
    public double RuntimeRateHz { get; set; } = 20.0;
    public double StaleSampleMs { get; set; } = 750.0;
    public int ConsecutiveFailureWarningThreshold { get; set; } = 3;
    public int ConsecutiveFailureCriticalThreshold { get; set; } = 8;

    /// <summary>Explicit permission to construct simulated backends, never a physical observation.</summary>
    public bool EnableDefaultSimSensors { get; set; } = false;
    public bool EnableImu { get; set; } = true;
    public bool EnableGps { get; set; } = true;
    public bool EnableDepth { get; set; } = false;
    public bool EnableDvl { get; set; } = false;
    public bool EnableLidar { get; set; } = false;
    public bool EnableCamera { get; set; } = false;

    public static SensorRuntimeOptions Default() => new();

    public SensorRuntimeOptions CloneValidated()
    {
        if (!Enum.IsDefined(Mode))
            throw new ArgumentOutOfRangeException(nameof(Mode), $"Unsupported sensor runtime mode '{Mode}'.");
        if (!double.IsFinite(RuntimeRateHz) || RuntimeRateHz <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RuntimeRateHz), "RuntimeRateHz must be finite and positive.");
        if (!double.IsFinite(StaleSampleMs) || StaleSampleMs <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(StaleSampleMs), "StaleSampleMs must be finite and positive.");
        if (ConsecutiveFailureWarningThreshold <= 0)
            throw new ArgumentOutOfRangeException(nameof(ConsecutiveFailureWarningThreshold), "ConsecutiveFailureWarningThreshold must be positive.");
        if (ConsecutiveFailureCriticalThreshold < ConsecutiveFailureWarningThreshold)
            throw new ArgumentOutOfRangeException(nameof(ConsecutiveFailureCriticalThreshold), "ConsecutiveFailureCriticalThreshold must be >= ConsecutiveFailureWarningThreshold.");

        return new SensorRuntimeOptions
        {
            Mode = Mode,
            RuntimeRateHz = RuntimeRateHz,
            StaleSampleMs = StaleSampleMs,
            ConsecutiveFailureWarningThreshold = ConsecutiveFailureWarningThreshold,
            ConsecutiveFailureCriticalThreshold = ConsecutiveFailureCriticalThreshold,
            EnableDefaultSimSensors = EnableDefaultSimSensors,
            EnableImu = EnableImu,
            EnableGps = EnableGps,
            EnableDepth = EnableDepth,
            EnableDvl = EnableDvl,
            EnableLidar = EnableLidar,
            EnableCamera = EnableCamera
        };
    }
}
