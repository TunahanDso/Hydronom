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
    /// <summary>Wrench that the controller asked for, before the limiter.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilWrenchV1? Commanded { get; init; }
    /// <summary>Wrench that the limiter passed on for allocation. An axis that the producer did not report is null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilWrenchV1? Requested { get; init; }
    /// <summary>Only from a session with a separate hydrust-host process.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilIntegratedV1? Integrated { get; init; }
    /// <summary>Limiter actions of this tick, such as <c>RateLimitedTz</c>. Empty means that nothing was limited.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Limits { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilAllocationV1? Allocation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilSensorV1[]? Sensors { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilFusionV1? Fusion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilIntentV1? Intent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilDecisionChainV1? Chain { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilProposalV1? Proposal { get; init; }
    /// <summary>Why this tick has no <see cref="Proposal"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ProposalSkipped { get; init; }
    /// <summary>Forecasts that the Runtime made in this tick. Empty members were not computed: no Runtime mode has an uncertainty or a confidence today.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilForecastV1[]? Forecasts { get; init; }
    /// <summary>Way that the planner chose, or why there is none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilPlanV1? Plan { get; init; }
    /// <summary>What the arrival rule measured for the active point in this tick. Absent when it judged nothing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilArrivalV1? Arrival { get; init; }
    /// <summary>Distance that the vehicle expects to keep from obstacles, and what follows from it. Absent when it was not evaluated.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilClearanceV1? Clearance { get; init; }
    /// <summary>Quantities that this producer does not report although their members cannot be empty (true roll and pitch, for example).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Unreported { get; init; }
}

public sealed record SilWrenchV1(double? Fx, double? Fy, double? Fz, double? Tx, double? Ty, double? Tz);

/// <param name="Status">Direct, Around, NoRoute, TargetOccupied, or the reason why there is no plan.</param>
/// <param name="Revision">Counts the decisions for another way.</param>
/// <param name="Points">Points of the way in the plane of the map, at the height of the target.</param>
/// <param name="ClearanceM">Smallest distance between hull and obstacle on the way. Null without an obstacle.</param>
/// <param name="MarginM">Distance that the way was planned with.</param>
/// <param name="AgeMs">Time since the plan was made.</param>
public sealed record SilPlanV1(bool Valid, string Status, int Revision, Vector3SiV1[] Points, double? ClearanceM, double? MarginM, string? BlockedBy,
    double Risk, bool SlowMode, double? AgeMs, long? TaskRevision, long? WorldRevision);

/// <param name="Kind">FlyThrough, Arrive or HoldPosition (docs/autonomy/ARRIVAL_RULE.md).</param>
/// <param name="SpeedLimitMps">Null when the rule sets no limit for this vehicle or point.</param>
public sealed record SilArrivalV1(string Kind, double ErrorM, double ToleranceM, double? VerticalErrorM, double? VerticalToleranceM, double? HeadingErrorDeg,
    double SpeedMps, double? SpeedLimitMps, bool Satisfied);

/// <param name="PredictedM">Least distance of the predicted turn. Null when no turn was predicted.</param>
/// <param name="ToContactM">Way left until contact on the present course. Null when nothing is in the way.</param>
/// <param name="TurnAllowed">False: the vehicle stops because its turn would come too close. Null: no turn was judged.</param>
public sealed record SilClearanceV1(double? PredictedM, double? ToContactM, bool? TurnAllowed, bool NoTurningRoom);

/// <summary>What the allocation made of <see cref="SilDetailV1.Requested"/>. The residual is requested minus achieved.</summary>
public sealed record SilAllocationV1(bool Success, string Reason, SilWrenchV1 Achieved, SilWrenchV1 Residual, double NormalizedError,
    int ActiveActuators, int HealthyActuators, bool Saturated, bool AuthorityLimited, int ReverseClamps);

/// <summary>State of one simulated sensor. <see cref="Measurement"/> is what it delivered in this tick, and null when it delivered nothing.</summary>
/// <param name="SampleSeconds">Simulated time of the last measurement. Null before the first one.</param>
/// <param name="UsedByFusion">The estimator used a sample of this sensor in this tick.</param>
public sealed record SilSensorV1(string Id, string Kind, string Health, double? SampleSeconds, double RateHz, int Errors, string? LastError, bool? UsedByFusion)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilMeasurementV1? Measurement { get; init; }
}

/// <summary>One measurement as the sensor delivered it, in the frame that it names. Absent quantities were not measured.</summary>
public sealed record SilMeasurementV1(double Seconds, string Frame)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3SiV1? PositionM { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3SiV1? AccelerationMps2 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3SiV1? AngularVelocityDegSec { get; init; }
    /// <summary>Roll, pitch and yaw in degrees.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3SiV1? AttitudeDeg { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DepthM { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? PressureKPa { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? AltitudeM { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilScanV1? Scan { get; init; }
}

/// <summary>Planar range scan. A beam without a return is null.</summary>
public sealed record SilScanV1(double FirstAngleDeg, double StepDeg, double MinRangeM, double MaxRangeM, double?[] RangesM);

public sealed record SilFusionV1(string Engine, int Samples, int Used, int Rejected, double Confidence);

/// <summary>Motion target that the controller consumed in this tick.</summary>
public sealed record SilIntentV1(Vector3SiV1 TargetPosition, double TargetHeadingDeg, double ForwardSpeedMps, double DepthM, double AltitudeM,
    bool HoldHeading, bool HoldDepth, bool AllowReverse, double Risk);

/// <summary>
/// Verdict of the decision chain guard and the revisions that it compared. The revisions tie an estimate, a plan, a target and
/// the actuation of one tick together.
/// </summary>
public sealed record SilDecisionChainV1(bool? Authorized, string Reason, string[] Mismatched, long AuthorityEpoch, long TaskRevision, long PlanRevision,
    long WorldRevision, long EstimateRevision, string? StateSource, string? StateReason, long? DecisionTruthReads)
{
    /// <summary>Simulated time of the state that the decision read or refused, its age then, and the largest age allowed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? StateSeconds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? StateAgeMs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? StateAgeLimitMs { get; init; }
    /// <summary>Why an existing estimate was refused: STALE, FROM_THE_FUTURE or NOT_FINITE.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? StateRejection { get; init; }
    /// <summary>The measurement behind each part of that state.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilObservationRefV1[]? Observations { get; init; }
}

/// <summary>Which measurement one part of the estimate rests on. A held or missing part says so in <see cref="Mode"/>.</summary>
/// <param name="Mode">Measured, Derived, Held or Unavailable.</param>
/// <param name="Seconds">Simulated time at which the sensor took the measurement, not the time of the estimate.</param>
public sealed record SilObservationRefV1(string Part, string Mode, string? SensorId, string? Kind, double? Seconds, double? AgeMs);

/// <summary>Predictive motion target. It exists only in the twin mode PredictiveAdvisory.</summary>
public sealed record SilProposalV1(string Candidate, bool Changed, bool UsedReference, string? Divergence, string Explanation)
{
    /// <summary>Stable code of the explanation, such as STALE_OBSERVATION or REFERENCE_FEASIBLE.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Code { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ObservationSeconds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ObservationAgeMs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ObservationAgeLimitMs { get; init; }
    /// <summary>Delay that the experiment added to the age on purpose (ActiveDigitalTwin:ObservedAgeBiasMs). Absent without one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? InjectedDelayMs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? EstimateRevision { get; init; }
    /// <summary>What the forecast said about every candidate, with the reason why one was not feasible.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SilCandidateV1[]? Considered { get; init; }
}

public sealed record SilCandidateV1(string Id, bool Reference, bool Selected, string Status, string Reason, double? EnergyWh, double? RemainingWh, double? ClearanceM);

/// <summary>A prediction for <see cref="TargetSeconds"/> that was made at <see cref="CreatedSeconds"/>. It is compared with the state at the target time only.</summary>
public sealed record SilForecastV1(double CreatedSeconds, double TargetSeconds, Vector3SiV1 Position, double? YawDeg, Vector3SiV1? VelocityMps,
    double? PositionStdM, string Model, string? ModelVersion, double? Confidence);

/// <summary>Evidence of one tick from the Runtime and the hydrust-host process behind HydroLink HR/2. Null means not reported.</summary>
public sealed record SilIntegratedV1(long? RuntimePid, long? HydRustPid, long? HydRustCommands, long? CSharpAllocatorCalls, long? PhysicalOutputs,
    long? DecisionTruthReads, int? OutputDomain, int? Channels, bool? FaultLatched, bool? Neutralized, long? StepNanoseconds, string? Reason,
    string? TwinModelHash, string? TwinModelVersion, string? TwinModelArm, bool? ProposalEvaluated, string? ProposalCandidate, bool? ProposalChanged, string? ProposalReason);

/// <summary>Verdict of the mission observability gate for the active objective, with the evidence for each axis.</summary>
public sealed record SilGateV1(string Objective, bool Authorized, double Confidence, SilAxisEvidenceV1[] Axes, string Summary);

public sealed record SilAxisEvidenceV1(string Axis, bool Required, bool Capable, bool Valid, string Mode, double? AgeMs, string Reason)
{
    /// <summary>Whether the vehicle can move in this axis, apart from measuring it. Null when unknown or from an older Runtime.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Controllable { get; init; }
}

/// <summary>Present only for vehicles with a sail. The Runtime does not report a sail angle.</summary>
public sealed record SilSailV1(double RudderDeg, double WindNorthMps)
{
    /// <summary>Course that the sail guidance chose, how, and its angle to the wind. Absent when it gave none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Maneuver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? HeadingDeg { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? WindAngleDeg { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? LeewayDeg { get; init; }
}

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
