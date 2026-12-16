namespace Hydronom.Core.Sensors.Common.Models
{
    /// <summary>Sensor runtime mode identifiers; unimplemented modes must be rejected by the runtime.</summary>
    public enum SensorRuntimeMode
    {
        Disabled = 0,
        CSharpPrimary = 10,
        // Value 20 retired; never reuse.
        CompareOnly = 30,
        Replay = 40,
        Simulation = 50,
        HybridDebug = 60
    }
}
