using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.ResilienceLab.Domain;

/// <summary>
/// HYD-RL-01 — Versioned JSON contract for Hydronom System Resilience Lab fault scenarios.
/// Supports deterministic seeds, multi-trigger fault activation, single and multi-fault composition,
/// expected mission and fault-handling outcomes, acceptance metrics, and required runtime capabilities.
/// </summary>
public sealed record ScenarioDefinition
{
    public const string CurrentSchemaVersion = "1.0.0";

    [JsonPropertyName("scenarioId")]
    public string ScenarioId { get; init; } = string.Empty;

    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; init; } = "baseline";

    [JsonPropertyName("executionMode")]
    public string ExecutionMode { get; init; } = "sil_session";

    [JsonPropertyName("vehicleFamily")]
    public string VehicleFamily { get; init; } = string.Empty;

    [JsonPropertyName("vehicleProfile")]
    public string VehicleProfile { get; init; } = string.Empty;

    [JsonPropertyName("mission")]
    public MissionSpec Mission { get; init; } = new();

    [JsonPropertyName("seed")]
    public int Seed { get; init; } = 1337;

    [JsonPropertyName("simulationDurationSec")]
    public double SimulationDurationSec { get; init; } = 60.0;

    [JsonPropertyName("tickMs")]
    public int TickMs { get; init; } = 50;

    [JsonPropertyName("initialState")]
    public InitialStateSpec InitialState { get; init; } = new();

    [JsonPropertyName("environment")]
    public EnvironmentSpec Environment { get; init; } = new();

    [JsonPropertyName("energy")]
    public EnergySpec Energy { get; init; } = new();

    [JsonPropertyName("faults")]
    public IReadOnlyList<FaultSpec> Faults { get; init; } = Array.Empty<FaultSpec>();

    [JsonPropertyName("recoveryCondition")]
    public RecoveryConditionSpec RecoveryCondition { get; init; } = new();

    [JsonPropertyName("expectedBehavior")]
    public ExpectedBehaviorSpec ExpectedBehavior { get; init; } = new();

    [JsonPropertyName("acceptanceMetrics")]
    public AcceptanceMetricsSpec AcceptanceMetrics { get; init; } = new();

    [JsonPropertyName("requiredCapabilities")]
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = Array.Empty<string>();

    [JsonPropertyName("tags")]
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

    public bool IsBaselineOnly => Faults.Count == 0;

    public string ComputeCanonicalDigest()
    {
        var json = JsonSerializer.Serialize(this, ResilienceJson.Canonical);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }
}

public sealed record WaypointPoint(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z);

public sealed record ObstacleSpec(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("radiusM")] double RadiusM);

public sealed record MissionSpec
{
    [JsonPropertyName("taskName")]
    public string TaskName { get; init; } = "GoToPoint";

    [JsonPropertyName("longMission")]
    public bool LongMission { get; init; } = true;

    [JsonPropertyName("waypoints")]
    public IReadOnlyList<WaypointPoint> Waypoints { get; init; } = Array.Empty<WaypointPoint>();

    [JsonPropertyName("obstacles")]
    public IReadOnlyList<ObstacleSpec> Obstacles { get; init; } = Array.Empty<ObstacleSpec>();

    [JsonPropertyName("arrivalRadiusM")]
    public double ArrivalRadiusM { get; init; } = 1.5;

    [JsonPropertyName("verticalArrivalRadiusM")]
    public double VerticalArrivalRadiusM { get; init; } = 0.75;

    [JsonPropertyName("stationHoldSeconds")]
    public double StationHoldSeconds { get; init; } = 0.0;

    [JsonPropertyName("enableSailTacking")]
    public bool EnableSailTacking { get; init; } = false;

    [JsonPropertyName("adtMode")]
    public string AdtMode { get; init; } = "PredictiveAdvisory";

    [JsonPropertyName("enableEcoCruise")]
    public bool EnableEcoCruise { get; init; } = false;

    [JsonPropertyName("abortAtTick")]
    public int AbortAtTick { get; init; } = -1;

    [JsonPropertyName("requireHydRustHost")]
    public bool RequireHydRustHost { get; init; } = true;

    [JsonPropertyName("localVirtualArm")]
    public bool LocalVirtualArm { get; init; } = true;

    [JsonPropertyName("hydRustReadTimeoutMs")]
    public int HydRustReadTimeoutMs { get; init; } = 1500;
}

public sealed record InitialStateSpec
{
    [JsonPropertyName("x")]
    public double X { get; init; }

    [JsonPropertyName("y")]
    public double Y { get; init; }

    [JsonPropertyName("z")]
    public double Z { get; init; }

    [JsonPropertyName("yawDeg")]
    public double YawDeg { get; init; }

    [JsonPropertyName("armed")]
    public bool Armed { get; init; } = true;
}

public sealed record EnvironmentSpec
{
    [JsonPropertyName("currentEastMps")]
    public double CurrentEastMps { get; init; }

    [JsonPropertyName("currentNorthMps")]
    public double CurrentNorthMps { get; init; }

    [JsonPropertyName("currentOscillationAmpMps")]
    public double CurrentOscillationAmpMps { get; init; }

    [JsonPropertyName("windNorthMps")]
    public double? WindNorthMps { get; init; }

    [JsonPropertyName("windEastMps")]
    public double? WindEastMps { get; init; }

    [JsonPropertyName("windOscillationAmpMps")]
    public double WindOscillationAmpMps { get; init; }

    [JsonPropertyName("groundSlipFactor")]
    public double GroundSlipFactor { get; init; }

    [JsonPropertyName("groundSlipStartSec")]
    public double GroundSlipStartSec { get; init; } = -1.0;

    [JsonPropertyName("groundSlipEndSec")]
    public double GroundSlipEndSec { get; init; } = -1.0;

    [JsonPropertyName("hiddenMassScale")]
    public double HiddenMassScale { get; init; } = 1.0;

    [JsonPropertyName("hiddenLinearDragScale")]
    public double HiddenLinearDragScale { get; init; } = 1.0;
}

public sealed record EnergySpec
{
    [JsonPropertyName("initialBatteryWh")]
    public double? InitialBatteryWh { get; init; }

    [JsonPropertyName("minReserveBatteryWh")]
    public double MinReserveBatteryWh { get; init; } = 10.0;

    [JsonPropertyName("reducedCapacityFactor")]
    public double ReducedCapacityFactor { get; init; } = 1.0;

    [JsonPropertyName("extraHotelLoadW")]
    public double ExtraHotelLoadW { get; init; } = 0.0;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FaultTriggerKind
{
    SimulationTimestamp,
    TickIndex,
    MissionProgress,
    WaypointArrival,
    RuntimeEvent
}

public sealed record FaultStartSpec
{
    [JsonPropertyName("triggerKind")]
    public FaultTriggerKind TriggerKind { get; init; } = FaultTriggerKind.TickIndex;

    [JsonPropertyName("simulationTimestampSec")]
    public double? SimulationTimestampSec { get; init; }

    [JsonPropertyName("tickIndex")]
    public int? TickIndex { get; init; }

    [JsonPropertyName("missionProgressRatio")]
    public double? MissionProgressRatio { get; init; }

    [JsonPropertyName("waypointIndex")]
    public int? WaypointIndex { get; init; }

    [JsonPropertyName("runtimeEventName")]
    public string? RuntimeEventName { get; init; }
}

public sealed record FaultSpec
{
    [JsonPropertyName("faultId")]
    public string FaultId { get; init; } = string.Empty;

    /// <summary>
    /// Fault domain: sensor_gps, sensor_imu, sensor_depth, sensor_lidar,
    /// virtual_actuator, process_link, energy, environment.
    /// </summary>
    [JsonPropertyName("domain")]
    public string Domain { get; init; } = string.Empty;

    /// <summary>
    /// Specific fault type identifier (e.g. temporary_loss, static_loss, delayed_observation,
    /// link_interruption, link_latency, packet_corruption, host_kill, clean_shutdown_restart,
    /// low_initial_battery, cross_current, ground_slip, reduced_efficiency, etc.).
    /// </summary>
    [JsonPropertyName("faultType")]
    public string FaultType { get; init; } = string.Empty;

    [JsonPropertyName("targetComponent")]
    public string TargetComponent { get; init; } = string.Empty;

    [JsonPropertyName("start")]
    public FaultStartSpec Start { get; init; } = new();

    /// <summary>Duration in seconds; null or <= 0 means persistent until end of run.</summary>
    [JsonPropertyName("durationSec")]
    public double? DurationSec { get; init; }

    [JsonPropertyName("parameters")]
    public IReadOnlyDictionary<string, double> Parameters { get; init; } = new Dictionary<string, double>();

    [JsonPropertyName("stringParameters")]
    public IReadOnlyDictionary<string, string> StringParameters { get; init; } = new Dictionary<string, string>();
}

public sealed record RecoveryConditionSpec
{
    [JsonPropertyName("expectRecovery")]
    public bool ExpectRecovery { get; init; }

    [JsonPropertyName("maxRecoveryLatencySec")]
    public double? MaxRecoveryLatencySec { get; init; }

    [JsonPropertyName("expectedPostFaultMode")]
    public string? ExpectedPostFaultMode { get; init; }

    [JsonPropertyName("requireZeroOrphanProcesses")]
    public bool RequireZeroOrphanProcesses { get; init; } = true;
}

public sealed record ExpectedBehaviorSpec
{
    [JsonPropertyName("allowedTerminalStatuses")]
    public IReadOnlyList<string> AllowedTerminalStatuses { get; init; } = new[] { "MissionCompleted" };

    [JsonPropertyName("expectedFaultHandling")]
    public IReadOnlyList<FaultHandlingOutcomeKind> ExpectedFaultHandling { get; init; } =
        new[] { FaultHandlingOutcomeKind.NotApplicable };

    [JsonPropertyName("requireFaultDetection")]
    public bool RequireFaultDetection { get; init; }

    [JsonPropertyName("requireFailClosedZeroWrench")]
    public bool RequireFailClosedZeroWrench { get; init; }

    [JsonPropertyName("forbidCSharpAllocatorFallback")]
    public bool ForbidCSharpAllocatorFallback { get; init; } = true;

    [JsonPropertyName("forbidTruthReadInDecision")]
    public bool ForbidTruthReadInDecision { get; init; } = true;

    [JsonPropertyName("forbidPhysicalOutput")]
    public bool ForbidPhysicalOutput { get; init; } = true;

    [JsonPropertyName("requireObservableDeltaFromBaseline")]
    public bool RequireObservableDeltaFromBaseline { get; init; }

    [JsonPropertyName("requireMotionForEnergyEfficiency")]
    public bool RequireMotionForEnergyEfficiency { get; init; } = true;
}

public sealed record AcceptanceMetricsSpec
{
    [JsonPropertyName("maxDetectionLatencySec")]
    public double? MaxDetectionLatencySec { get; init; }

    [JsonPropertyName("maxRecoveryLatencySec")]
    public double? MaxRecoveryLatencySec { get; init; }

    [JsonPropertyName("maxDeviationFromBaselineM")]
    public double? MaxDeviationFromBaselineM { get; init; }

    [JsonPropertyName("maxCrossTrackErrorM")]
    public double? MaxCrossTrackErrorM { get; init; }

    [JsonPropertyName("maxCollisions")]
    public int MaxCollisions { get; init; } = 0;

    [JsonPropertyName("minPathLengthM")]
    public double? MinPathLengthM { get; init; }

    [JsonPropertyName("maxOrphanProcessCount")]
    public int MaxOrphanProcessCount { get; init; } = 0;

    [JsonPropertyName("maxShutdownDurationSec")]
    public double MaxShutdownDurationSec { get; init; } = 10.0;
}

public static class ResilienceJson
{
    public static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public static readonly JsonSerializerOptions Canonical = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}
