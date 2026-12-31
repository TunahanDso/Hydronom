namespace Hydronom.Contracts;

/// <summary>
/// First line that a Runtime started with <c>--fleet-node</c> reads from its config file: who it is, how it is set up, and the chart it gets before the mission.
/// </summary>
public sealed record FleetNodeConfigV1(string VehicleId, string DisplayName, string ProfilesRoot, string ProfileId, string RunId, string ScenarioId, int Seed,
    Vector3SiV1 Start, double StartYawDeg, double BatteryWh, double CruiseMps, double SurgeForceShare, double HalfHeightM, string[] Links, Vector3SiV1 Home,
    FleetChartObjectV1[] Chart, double AreaHalfM, string TwinMode, string LearningMode, string HydRustHostPath, ulong SessionId, string GroundId, int DetailEvery = 5)
{
    /// <summary>Extra configuration keys of the Runtime, for example a learned dynamics model.</summary>
    public Dictionary<string, string>? Settings { get; init; }
    /// <summary>Depths of the sea chart. Null when the vehicle has none; then it knows no shallow water.</summary>
    public FleetDepthChartV1? Depths { get; init; }
}

/// <summary>Charted height of the ground on a grid, row after row from the south-west corner. A chart has its own error; it is not the ground.</summary>
public sealed record FleetDepthChartV1(double MinX, double MinY, double StepM, int Columns, double[] GroundZ);

/// <summary>A charted obstacle, valid between two heights.</summary>
public sealed record FleetChartObjectV1(string Id, string Kind, double X, double Y, double RadiusM, double BottomZ, double TopZ);

/// <summary>One echo or sight of a geometric sensor model, relative to the vehicle. It holds no position of the world.</summary>
public sealed record FleetReturnV1(string Sensor, string Kind, double RangeM, double BearingDeg, double ElevationDeg, double WidthM, double Score, string? Label);

/// <summary>What the shared world gives one vehicle for the next 50 ms step.</summary>
/// <param name="Force">Force on the hull in the world frame. It acts in the physics only.</param>
/// <param name="SensedAt">Simulation second in which the returns were taken. Late data keeps its own time.</param>
public sealed record FleetNodeStepV1(long Tick, double FlowEast, double FlowNorth, Vector3SiV1 Force, double GroundZ)
{
    public FleetReturnV1[]? Returns { get; init; }
    public string[]? Swept { get; init; }
    public double SensedAt { get; init; }
    /// <summary>How far a camera of the vehicle can see, measured in its own picture. Null: no camera looked, or it does not measure it.</summary>
    public double? VisibilityM { get; init; }
    public FleetInboxV1[]? Inbox { get; init; }
    public bool GnssBlocked { get; init; }
    public double GnssNoiseM { get; init; }
    /// <summary>Thruster channels that fail in the hardware of the simulation.</summary>
    public int[]? DeadThrusters { get; init; }
    /// <summary>Drives that do not do what they are told. The vehicle gets no word of it: they stand between its orders and the physics.</summary>
    public FleetDriveFaultV1[]? DriveFaults { get; init; }
    /// <summary>Energy that the battery loses in this step beyond the use of the vehicle.</summary>
    public double EnergyLossWh { get; init; }
    public bool Stop { get; init; }
}

/// <param name="Kind">Weak: <paramref name="Value"/> is the share of the order that is left. Stuck: the thrust in N, or none to keep the last one. Slow: seconds between order and thrust.</param>
public sealed record FleetDriveFaultV1(int Channel, string Kind, double? Value);

/// <param name="Shares">Share of its order that each drive gives, as the vehicle estimates it.</param>
/// <param name="StuckN">Thrust that a drive gives against its order.</param>
/// <param name="ClearanceM">Least distance on the way that the control has found while it cannot steer. Negative: it finds no way without a contact.</param>
public sealed record FleetDrivesV1(double[] Shares, double[] StuckN, bool CanSteer, double? ClearanceM);

public sealed record FleetInboxV1(string Link, string Text, bool Duplicate);
public sealed record FleetOutboxV1(string Id, string To, string Link, int Priority, int Bytes, string Type, string Text);

/// <summary>Answer of the Runtime after a step. The truth is for the shared world alone; nothing that decides may read it.</summary>
public sealed record FleetExecutionV1(string Vehicle, string Task, long Revision, double AtS, double? UntilS);

public sealed record FleetNodeReportV1(long Tick, Vector3SiV1 TruePosition, Vector3SiV1 TrueVelocity, double RollDeg, double PitchDeg, double YawDeg)
{
    public FleetAidV1[]? Assistance { get; init; }
    public FleetExecutionV1? Execution { get; init; }
    public FleetOutboxV1[]? Outbox { get; init; }
    public string[]? Log { get; init; }
    public FleetNodeDetailV1? Detail { get; init; }
    public string? Error { get; init; }
}

public sealed record FleetEnergyV1(double InitialWh, double RemainingWh, double PropulsionWh, double SensorsWh, double ComputeWh, double CommsWh, double TwinWh, double LearningWh,
    double LostWh, double ReturnForecastWh, double ReserveWh, double AvailableSeconds);

public sealed record FleetTwinStateV1(string Mode, Vector3SiV1? Forecast, double HorizonS, double? PositionStdM, double PredictedPowerW, double PredictedSpeedMps,
    double NominalPowerW, double NominalSpeedMps, double? LastErrorM, long Forecasts, bool Acts)
{
    /// <summary>The closest meeting that the twin foresees on the rest of the route. Null when it foresees none.</summary>
    public string? RiskWith { get; init; }
    public double? RiskInS { get; init; }
    public double? RiskDistanceM { get; init; }
    /// <summary>Share of the speed at which that meeting would pass well. It is only driven in the predictive mode.</summary>
    public double? AdvisedPace { get; init; }
    public int Interventions { get; init; }
}

public sealed record FleetNodeDetailV1(double TimeS, string ControlMode, string Activity, string? TaskId, long TaskRevision, double TaskProgress, string DecisionReason,
    Vector3SiV1? Estimate, double? EstimateYawDeg, double PositionStdM, string NavigationSource, double DesiredSpeedMps, Vector3SiV1? Target,
    FleetEnergyV1 Energy, double[] ThrustersN, bool[] ThrustersHealthy, double Saturation, FleetTwinStateV1 Twin, double ComputeMs)
{
    public Vector3SiV1[]? Route { get; init; }
    public Vector3SiV1[]? Way { get; init; }
    /// <summary>What the vehicle has found out about its drives. Null where it cannot tell.</summary>
    public FleetDrivesV1? Drives { get; init; }
    /// <summary>The chain from the sensors to the drives. Not in each report; null in records of older versions.</summary>
    public FleetCausalTraceV1? Trace { get; init; }
    public string[]? SensorHealth { get; init; }
    public double[]? PeersHeardS { get; init; }
    public string[]? Peers { get; init; }
    public double GroundHeardS { get; init; }
    public double? CrossTrackM { get; init; }
    public int LocalObservations { get; init; }
    public int SharedObservations { get; init; }
    public int RejectedObservations { get; init; }
    public long DecisionTruthReads { get; init; }
    public long PhysicalOutputs { get; init; }
    public long CSharpAllocations { get; init; }
    /// <summary>Commands handed to hydrust-host. It counts attempts, not successes.</summary>
    public long HydRustCommands { get; init; }
    /// <summary>The part of them that was not carried out. Null in records of older versions, which did not count it.</summary>
    public long? HydRustFailed { get; init; }
    public int? HydRustPid { get; init; }
    public int RuntimePid { get; init; }
    public double PowerW { get; init; }
    public int GcCollections { get; init; }
    public double WorkingSetMb { get; init; }
}
