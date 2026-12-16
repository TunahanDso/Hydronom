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
    public bool EnableLidar { get; set; } = false;
    public bool EnableCamera { get; set; } = false;

    public static SensorRuntimeOptions Default() => new();
}
