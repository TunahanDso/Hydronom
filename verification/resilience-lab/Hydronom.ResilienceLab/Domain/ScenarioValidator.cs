namespace Hydronom.ResilienceLab.Domain;

public sealed record ScenarioValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

public static class ScenarioValidator
{
    private static readonly HashSet<string> ValidFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mavera", "Derun", "ARAZI", "Demirag", "Yelkin"
    };

    private static readonly HashSet<string> ValidExecutionModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "sil_session",
        "sil_link_proxy",
        "live_process_supervision",
        "runtime_host_hydrust",
        "subsystem_simulation"
    };

    private static readonly HashSet<string> ValidFaultDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "sensor_gps",
        "sensor_imu",
        "sensor_depth",
        "sensor_lidar",
        "virtual_actuator",
        "process_link",
        "energy",
        "environment"
    };

    public static ScenarioValidationResult Validate(ScenarioDefinition? scenario)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (scenario is null)
        {
            return new ScenarioValidationResult(false, new[] { "Scenario document is null." }, warnings);
        }

        if (string.IsNullOrWhiteSpace(scenario.ScenarioId))
            errors.Add("scenarioId is required.");
        else if (scenario.ScenarioId.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '-' or '.')))
            errors.Add($"scenarioId '{scenario.ScenarioId}' contains invalid characters.");

        if (!string.Equals(scenario.SchemaVersion, ScenarioDefinition.CurrentSchemaVersion, StringComparison.Ordinal))
            errors.Add($"Unsupported schemaVersion '{scenario.SchemaVersion}'. Expected '{ScenarioDefinition.CurrentSchemaVersion}'.");

        if (string.IsNullOrWhiteSpace(scenario.VehicleFamily) || !ValidFamilies.Contains(scenario.VehicleFamily))
            errors.Add($"vehicleFamily '{scenario.VehicleFamily}' must be one of: {string.Join(", ", ValidFamilies)}.");

        if (string.IsNullOrWhiteSpace(scenario.VehicleProfile))
            errors.Add("vehicleProfile is required.");

        if (!ValidExecutionModes.Contains(scenario.ExecutionMode))
            errors.Add($"executionMode '{scenario.ExecutionMode}' must be one of: {string.Join(", ", ValidExecutionModes)}.");

        if (!double.IsFinite(scenario.SimulationDurationSec) || scenario.SimulationDurationSec <= 0.0 || scenario.SimulationDurationSec > 1800.0)
            errors.Add($"simulationDurationSec must be finite and in (0, 1800]. Got {scenario.SimulationDurationSec}.");

        if (scenario.TickMs < 10 || scenario.TickMs > 250)
            errors.Add($"tickMs must be in [10, 250]. Got {scenario.TickMs}.");

        if (scenario.Mission is null)
        {
            errors.Add("mission block is required.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(scenario.Mission.TaskName))
                errors.Add("mission.taskName is required.");

            if (scenario.Mission.Waypoints.Count == 0)
                errors.Add("mission.waypoints must contain at least one finite waypoint.");

            for (int i = 0; i < scenario.Mission.Waypoints.Count; i++)
            {
                var wp = scenario.Mission.Waypoints[i];
                if (!double.IsFinite(wp.X) || !double.IsFinite(wp.Y) || !double.IsFinite(wp.Z))
                    errors.Add($"mission.waypoints[{i}] contains non-finite coordinates.");
            }

            if (!double.IsFinite(scenario.Mission.ArrivalRadiusM) || scenario.Mission.ArrivalRadiusM <= 0.0)
                errors.Add("mission.arrivalRadiusM must be finite and positive.");

            if (scenario.Mission.HydRustReadTimeoutMs < 50 || scenario.Mission.HydRustReadTimeoutMs > 30_000)
                errors.Add("mission.hydRustReadTimeoutMs must be in [50, 30000].");
        }

        if (scenario.ExpectedBehavior is null || scenario.ExpectedBehavior.AllowedTerminalStatuses.Count == 0)
            errors.Add("expectedBehavior.allowedTerminalStatuses must specify at least one allowed terminal status.");

        var seenFaultIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < scenario.Faults.Count; i++)
        {
            var fault = scenario.Faults[i];
            if (string.IsNullOrWhiteSpace(fault.FaultId))
                errors.Add($"faults[{i}].faultId is required.");
            else if (!seenFaultIds.Add(fault.FaultId))
                errors.Add($"Duplicate faultId '{fault.FaultId}'.");

            if (!ValidFaultDomains.Contains(fault.Domain))
                errors.Add($"faults[{i}].domain '{fault.Domain}' is not recognized.");

            if (string.IsNullOrWhiteSpace(fault.FaultType))
                errors.Add($"faults[{i}].faultType is required.");

            if (fault.DurationSec is { } dur && (!double.IsFinite(dur) || dur < 0.0))
                errors.Add($"faults[{i}].durationSec must be finite and >= 0 when specified.");

            ValidateFaultTrigger(fault, i, errors);

            foreach (var kv in fault.Parameters)
            {
                if (!double.IsFinite(kv.Value))
                    errors.Add($"faults[{i}].parameters['{kv.Key}'] must be finite.");
            }
        }

        if (scenario.Faults.Count > 1 && !scenario.Tags.Contains("multi_fault", StringComparer.OrdinalIgnoreCase))
            warnings.Add("Scenario defines multiple faults without 'multi_fault' tag.");

        return new ScenarioValidationResult(errors.Count == 0, errors, warnings);
    }

    private static void ValidateFaultTrigger(FaultSpec fault, int index, List<string> errors)
    {
        if (fault.Start is null)
        {
            errors.Add($"faults[{index}].start is required.");
            return;
        }

        switch (fault.Start.TriggerKind)
        {
            case FaultTriggerKind.SimulationTimestamp:
                if (fault.Start.SimulationTimestampSec is not { } ts || !double.IsFinite(ts) || ts < 0.0)
                    errors.Add($"faults[{index}].start.simulationTimestampSec must be finite and >= 0.");
                break;
            case FaultTriggerKind.TickIndex:
                if (fault.Start.TickIndex is not { } tick || tick < 0)
                    errors.Add($"faults[{index}].start.tickIndex must be >= 0.");
                break;
            case FaultTriggerKind.MissionProgress:
                if (fault.Start.MissionProgressRatio is not { } ratio || !double.IsFinite(ratio) || ratio < 0.0 || ratio > 1.0)
                    errors.Add($"faults[{index}].start.missionProgressRatio must be in [0.0, 1.0].");
                break;
            case FaultTriggerKind.WaypointArrival:
                if (fault.Start.WaypointIndex is not { } wpIdx || wpIdx < 0)
                    errors.Add($"faults[{index}].start.waypointIndex must be >= 0.");
                break;
            case FaultTriggerKind.RuntimeEvent:
                if (string.IsNullOrWhiteSpace(fault.Start.RuntimeEventName))
                    errors.Add($"faults[{index}].start.runtimeEventName is required for RuntimeEvent trigger.");
                break;
            default:
                errors.Add($"faults[{index}].start.triggerKind '{fault.Start.TriggerKind}' is not supported.");
                break;
        }
    }
}
