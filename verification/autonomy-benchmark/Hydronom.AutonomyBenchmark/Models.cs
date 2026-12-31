using System.Text.Json.Serialization;

namespace Hydronom.AutonomyBenchmark;

public sealed class ScenarioDefinition
{
    public string ScenarioId { get; set; } = "";
    public int Family { get; set; }
    public string FamilyName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> RequiredInterfaces { get; set; } = [];
    public List<string> RequiredCapabilities { get; set; } = [];
    public List<string> AnyCapabilities { get; set; } = [];
    public List<string> ExcludedCapabilities { get; set; } = [];
    public double? ChannelInnerWidthM { get; set; }
    public MissionSpec Mission { get; set; } = new();
    public EnvironmentSpec Environment { get; set; } = new();
    public EnergySpec? Energy { get; set; }
    public FaultSpec? Faults { get; set; }
    public List<WaypointSpec>? AerialWaypoints { get; set; }
    public AcceptanceSpec Acceptance { get; set; } = new();
    public UnsupportedSpec? UnsupportedOnBase { get; set; }
}

public sealed class MissionSpec
{
    public string TaskName { get; set; } = "StudioRoute";
    public double MaxSimSeconds { get; set; } = 40;
    public double ArrivalRadiusM { get; set; } = 0.75;
    public double VerticalArrivalRadiusM { get; set; } = 0.75;
    public double StationHoldSeconds { get; set; }
    public int AbortAtTick { get; set; } = -1;
    public List<WaypointSpec> Waypoints { get; set; } = [];
    public List<ObstacleSpec> Obstacles { get; set; } = [];
}

public sealed class WaypointSpec
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}

public sealed class ObstacleSpec
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double RadiusM { get; set; } = 1.0;
    public double? VelocityXMps { get; set; }
    public double? VelocityYMps { get; set; }
}

public sealed class EnvironmentSpec
{
    public double CurrentEastMps { get; set; }
    public double CurrentNorthMps { get; set; }
    public double CurrentOscillationAmpMps { get; set; }
    public double WindNorthMps { get; set; }
    public double WindOscillationAmpMps { get; set; }
    public double? VisibilityMeters { get; set; }
}

public sealed class EnergySpec
{
    public double InitialBatteryWh { get; set; }
    public double MinReserveBatteryWh { get; set; } = 10.0;
}

public sealed class FaultSpec
{
    public bool GpsStaticLoss { get; set; }
    public bool EnforceObservability { get; set; } = true;
}

public sealed class AcceptanceSpec
{
    public string SuccessKind { get; set; } = "reach_goal";
    public double? MaxFinalPositionErrorM { get; set; }
    public double? MaxVerticalErrorM { get; set; }
    public double? MaxArrivalSpeedMps { get; set; }
    public double? MinClearanceM { get; set; }
    public int? MaxCollisions { get; set; }
    public double? MaxAbsCrossTrackM { get; set; }
    public double? HoldSeconds { get; set; }
    public bool RequireNoFalseCompletion { get; set; }
    public bool RequireEnclosedChannel { get; set; }
    public bool RequirePathIntersection { get; set; }
}

public sealed class UnsupportedSpec
{
    public string MissingInterface { get; set; } = "";
    public string Probe { get; set; } = "";
}

public sealed class VehicleCapability
{
    public string ProfileId { get; set; } = "";
    public string VehicleId { get; set; } = "";
    public string PlatformKind { get; set; } = "";
    public string FamilyName { get; set; } = "";
    public double CollisionRadiusM { get; set; }
    public bool HasGps { get; set; }
    public bool HasLidar { get; set; }
    public bool HasDepth { get; set; }
    public bool HasVertical { get; set; }
    public bool HasHorizontal { get; set; }
    public bool CanReverse { get; set; }
    public bool CanStop { get; set; }
    public bool IsWater { get; set; }
    public bool IsAerial { get; set; }
    public bool IsGround { get; set; }
    public bool IsSail { get; set; }
    public HashSet<string> Capabilities { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class InterfaceSurface
{
    public string CheckoutRoot { get; set; } = "";
    public string CommitSha { get; set; } = "";
    public Dictionary<string, bool> Supported { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Missing { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TickSample
{
    public int Tick { get; set; }
    public double SimTimeSec { get; set; }
    public double? PosX { get; set; }
    public double? PosY { get; set; }
    public double? PosZ { get; set; }
    public double? VelX { get; set; }
    public double? VelY { get; set; }
    public double? VelZ { get; set; }
    public double? EstX { get; set; }
    public double? EstY { get; set; }
    public double? EstZ { get; set; }
    public string ControlMode { get; set; } = "";
    public string ConsumedIntentKind { get; set; } = "";
    public string ConsumedIntentReason { get; set; } = "";
    public double? EnergyStepWh { get; set; }
    public int HydRustCommandCount { get; set; }
    public int? HydRustPid { get; set; }
    public int DecisionTruthReadCount { get; set; }
}

public sealed class ProductionSummary
{
    public string TerminalStatus { get; set; } = "";
    public string TerminalReason { get; set; } = "";
    public bool MissionCompleted { get; set; }
    public double? MissionDurationSec { get; set; }
    public double? EnergyConsumedWh { get; set; }
    public int? CollisionCount { get; set; }
    public int? ReplanCount { get; set; }
    public int HydRustCommandCount { get; set; }
    public int? HydRustPid { get; set; }
    public int DecisionTruthReadCount { get; set; }
}

public sealed class MetricSet
{
    public bool? MissionCompletion { get; set; }
    public double? MinimumClearanceM { get; set; }
    public int? CollisionCount { get; set; }
    public int? GroundingCount { get; set; }
    public double? PathEfficiency { get; set; }
    public double? CrossTrackErrorM { get; set; }
    public double? TimeToCompletionSec { get; set; }
    public double? EnergyConsumptionWh { get; set; }
    public int? ReplanningCount { get; set; }
    public double? RecoveryTimeSec { get; set; }
    public double? UnnecessaryHoldSec { get; set; }
    public double? StalledDurationSec { get; set; }
    public double? FinalPositionErrorM { get; set; }
    public double? FinalVelocityMps { get; set; }
}

public sealed class EvaluationResult
{
    public bool IndependentSuccess { get; set; }
    public string IndependentReason { get; set; } = "";
    public bool ProductionClaimedSuccess { get; set; }
    public bool Disagreement { get; set; }
    public string DisagreementDetail { get; set; } = "";
    public MetricSet Metrics { get; set; } = new();
}

public sealed class RunRecord
{
    public string RunId { get; set; } = "";
    public string ScenarioId { get; set; } = "";
    public int Family { get; set; }
    public string ProfileId { get; set; } = "";
    public string VehicleFamily { get; set; } = "";
    public int Seed { get; set; }
    public string CommitSha { get; set; } = "";
    public string CheckoutRoot { get; set; } = "";
    public string Status { get; set; } = "";
    public string? UnsupportedReason { get; set; }
    public string? MissingInterface { get; set; }
    public string ConfigDigest { get; set; } = "";
    public Dictionary<string, object?> Configuration { get; set; } = [];
    public ProductionSummary? Production { get; set; }
    public EvaluationResult? Evaluation { get; set; }
    public string? FailureExample { get; set; }
    public double WallSeconds { get; set; }
    public int ExitCode { get; set; }
}

public sealed class CampaignSpec
{
    public string CampaignId { get; set; } = "";
    public string Description { get; set; } = "";
    public List<int> Seeds { get; set; } = [];
    public List<string> ScenarioIds { get; set; } = [];
    public List<string> ProfileIds { get; set; } = [];
    public int MaxRuns { get; set; } = 200;
}

[JsonSerializable(typeof(ScenarioDefinition))]
[JsonSerializable(typeof(List<ScenarioDefinition>))]
[JsonSerializable(typeof(CampaignSpec))]
[JsonSerializable(typeof(RunRecord))]
[JsonSerializable(typeof(List<RunRecord>))]
internal partial class BenchJsonContext : JsonSerializerContext
{
}
