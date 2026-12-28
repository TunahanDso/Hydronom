using System.Text.Json.Serialization;

namespace Hydronom.Contracts;

// Local pipe protocol. No socket addresses, controller overrides or physical output fields.
// Optional members are additive: a V1 peer that omits them keeps its original behaviour.
public sealed record SilRouteV1(int Version, string ProfileId, double RadiusM, Vector3SiV1[] Points,
    SilEnvironmentV1? Environment = null, SilObstacleV1[]? Obstacles = null, int? Seed = null, string? TwinMode = null)
{
    public const int MaxObstacles = 64;

    public bool IsValid() => Version == 1 && !string.IsNullOrWhiteSpace(ProfileId) &&
        double.IsFinite(RadiusM) && RadiusM > 0 && Points is { Length: > 0 and <= 256 } &&
        Points.All(p => p != null && p.IsFinite() && p.Z == 0 && Math.Sqrt(p.X*p.X + p.Y*p.Y) <= RadiusM) &&
        Environment?.IsValid() != false && ObstaclesValid(Obstacles) && TwinModeValid(TwinMode);

    internal static bool ObstaclesValid(SilObstacleV1[]? obstacles) => obstacles is null ||
        (obstacles.Length <= MaxObstacles && obstacles.All(o => o?.IsValid() == true) &&
            obstacles.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count() == obstacles.Length);

    internal static bool TwinModeValid(string? mode) => mode is null or "Disabled" or "Shadow" or "PredictiveAdvisory";
}

/// <summary>Only quantities that the Runtime physics consumes. Waves, fog and light are visual and never travel here.</summary>
public sealed record SilEnvironmentV1(double CurrentEastMps, double CurrentNorthMps, double WindNorthMps = 0)
{
    public bool IsValid() => Bounded(CurrentEastMps, 3) && Bounded(CurrentNorthMps, 3) && Bounded(WindNorthMps, 30);
    private static bool Bounded(double value, double limit) => double.IsFinite(value) && Math.Abs(value) <= limit;
}

/// <summary>A circle that the Runtime senses and plans around. A no-go zone is avoided in the same way.</summary>
public sealed record SilObstacleV1(string Id, double X, double Y, double RadiusM, string Kind = SilObstacleV1.Obstacle)
{
    public const string Obstacle = "obstacle", Buoy = "buoy", NoGoZone = "no_go_zone";

    public bool IsValid() => Kind is Obstacle or Buoy or NoGoZone && !string.IsNullOrWhiteSpace(Id) && double.IsFinite(X) && double.IsFinite(Y) &&
        double.IsFinite(RadiusM) && RadiusM is > 0 and <= 50;
}

// Position and attitude are the simulated plant state. Detail.Estimate is what the autonomy believes.
public sealed record SilObservationV1(int Version, string ProfileId, string VehicleId, long Sequence,
    double Seconds, Vector3SiV1 Position, double RollDeg, double PitchDeg, double YawDeg, string ControlMode,
    SilDetailV1? Detail = null);

public sealed record SilDetailV1(
    Vector3SiV1 VelocityWorldMps, Vector3SiV1? AngularVelocityDegSec, Vector3SiV1 ForceBodyN, Vector3SiV1 TorqueBodyNm,
    SilEstimateV1? Estimate, SilTaskProgressV1 Task, SilThrusterV1[] Thrusters, SilTwinStateV1? Twin,
    string IntentKind, string IntentReason, double? SaturationRatio, double? StepComputeMs,
    SilGateV1? Gate = null, SilSailV1? Sail = null, SilEnergyV1? Energy = null)
{
    /// <summary>Wrench that the limiter passed on for allocation. An axis that the producer did not report is null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilWrenchV1? Requested { get; init; }
    /// <summary>Only from a session with a separate hydrust-host process.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilIntegratedV1? Integrated { get; init; }
    /// <summary>Quantities that this producer does not report although their members cannot be empty (true roll and pitch, for example).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Unreported { get; init; }
}

public sealed record SilWrenchV1(double? Fx, double? Fy, double? Fz, double? Tx, double? Ty, double? Tz);

/// <summary>Evidence of one tick from the Runtime and the hydrust-host process behind HydroLink HR/2. Null means not reported.</summary>
public sealed record SilIntegratedV1(long? RuntimePid, long? HydRustPid, long? HydRustCommands, long? CSharpAllocatorCalls, long? PhysicalOutputs,
    long? DecisionTruthReads, int? OutputDomain, int? Channels, bool? FaultLatched, bool? Neutralized, long? StepNanoseconds, string? Reason,
    string? TwinModelHash, string? TwinModelVersion, string? TwinModelArm, bool? ProposalEvaluated, string? ProposalCandidate, bool? ProposalChanged, string? ProposalReason);

/// <summary>Verdict of the mission observability gate for the active objective, with the evidence for each axis.</summary>
public sealed record SilGateV1(string Objective, bool Authorized, double Confidence, SilAxisEvidenceV1[] Axes, string Summary);

public sealed record SilAxisEvidenceV1(string Axis, bool Required, bool Capable, bool Valid, string Mode, double? AgeMs, string Reason);

/// <summary>Present only for vehicles with a sail. The Runtime does not report a sail angle.</summary>
public sealed record SilSailV1(double RudderDeg, double WindNorthMps);

/// <summary>Energy from the Runtime's SIL power model since the start. It is not a battery measurement.</summary>
public sealed record SilEnergyV1(double PropulsionWh, double ServoWh, double AvionicsWh)
{
    public double TotalWh => PropulsionWh + ServoWh + AvionicsWh;
}

public sealed record SilEstimateV1(Vector3SiV1 Position, double RollDeg, double PitchDeg, double YawDeg,
    Vector3SiV1 VelocityMps);

public sealed record SilTaskProgressV1(string Phase, string Reason, int WaypointIndex, int WaypointCount,
    double? DistanceToWaypointM, bool Completed);

public sealed record SilThrusterV1(string Id, double Command, double ThrustN, bool Healthy);

/// <summary>Accepted twin state at its own simulation time. It is not a forecast of future motion.</summary>
public sealed record SilTwinStateV1(string Mode, double Seconds, Vector3SiV1 Position, double YawDeg,
    double PositionStdM, double VelocityStdMps, bool IsFresh, string ModelHash);
