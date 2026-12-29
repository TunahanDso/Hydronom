using Hydronom.Contracts;
using Hydronom.Runtime.Sensors.Faults;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Dedicated partial extension for scheduled simulation sensor fault configuration and fail-closed
    /// startup validation. Isolated from <c>Program.SilSession.cs</c> to prevent cross-team merge conflicts.
    /// </summary>
    private static SensorFaultScheduleConfig ParseAndValidateSimSensorFaultSchedule(IConfiguration config)
    {
        var schedule = SensorFaultScheduleConfig.ParseFromConfiguration(config);
        SensorFaultScheduleConfig.ValidateSimulationOnlyModeOrThrow(config, schedule);
        return schedule;
    }

    internal sealed partial class RuntimeHostEngine
    {
        public SensorFaultAuditRecorder? SensorFaultAudit => _runtimeTelemetryRuntime?.FaultAudit;

        public SensorFaultTelemetrySnapshotV1? CaptureSensorFaultTelemetrySnapshot() =>
            _runtimeTelemetryRuntime?.FaultAudit?.BuildSnapshot(_timeSource.Elapsed.TotalSeconds);
    }
}
