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
    /// <summary>What covers the land and where the roads are, as the map from before the flood shows it. Null for an operation at sea.</summary>
    public FleetLandChartV1? Land { get; init; }
    /// <summary>Supply kits on board at the start.</summary>
    public int Kits { get; init; }
    /// <summary>What the battery holds at the start. Null: it is full.</summary>
    public double? StartWh { get; init; }
    /// <summary>The deck that this vehicle carries. Null without one.</summary>
    public FleetDeckSheetV1? Deck { get; init; }
    /// <summary>Power of the charger at the own place. Zero without one.</summary>
    public double HomeChargerW { get; init; }
}

/// <summary>Cover of the land on a grid, row after row from the south-west corner: 0 water, 1 meadow, 2 field, 3 forest, 4 rock, 5 asphalt, 6 dirt road, 7 village, 8 shore, 9 bridge.</summary>
public sealed record FleetLandChartV1(double MinX, double MinY, double StepM, int Columns, byte[] Cover)
{
    public FleetBridgeV1[] Bridges { get; init; } = [];
    /// <summary>Bridges that are said to be broken. Nobody knows what lies in the water under them.</summary>
    public FleetBridgeV1[] Doubtful { get; init; } = [];
}

/// <summary>A charted bridge from bank head to bank head. Whether it still stands is not in the chart.</summary>
public sealed record FleetBridgeV1(string Id, string Name, double AX, double AY, double BX, double BY, double HeadZ, double DeckZ)
{
    /// <summary>From the middle line to the edge of the deck.</summary>
    public double HalfWidthM { get; init; } = 3;
}

/// <summary>The ground under a wheeled or landed vehicle: its slope, and what a tyre finds on it.</summary>
public sealed record FleetGroundV1(double SlopeEast, double SlopeNorth, double Friction, double Rolling);

/// <summary>The water surface under a hull: how high it stands over its mean, its slope, and how fast it rises.</summary>
public sealed record FleetSurfaceV1(double Z, double SlopeEast, double SlopeNorth, double RateMps);

/// <summary>A deck near an aircraft, as the simulated world has it. It goes into the simulated body and nowhere else.</summary>
public sealed record FleetDeckV1(Vector3SiV1 Center, double RollDeg, double PitchDeg, double YawDeg, Vector3SiV1 Velocity, Vector3SiV1 AngularVelocityRad, double HalfLengthM, double HalfWidthM, double Friction, double ClampHoldN);

/// <summary>What stands on the deck of a boat presses on it. In a step for the boat the torque is in its body frame, in the report of the aircraft in the world frame, about the middle of the deck.</summary>
public sealed record FleetDeckLoadV1(Vector3SiV1 ForceWorldN, Vector3SiV1 TorqueBodyNm);

/// <summary>Charted height of the ground on a grid, row after row from the south-west corner. A chart has its own error; it is not the ground.</summary>
public sealed record FleetDepthChartV1(double MinX, double MinY, double StepM, int Columns, double[] GroundZ);

/// <summary>A charted obstacle, valid between two heights.</summary>
public sealed record FleetChartObjectV1(string Id, string Kind, double X, double Y, double RadiusM, double BottomZ, double TopZ);

/// <summary>The deck that a boat carries for an aircraft, as its own data sheet says.</summary>
public sealed record FleetDeckSheetV1(double LengthM, double WidthM, double HeightM, double PowerW, double Efficiency)
{
    public double MaxLoadKg { get; init; } = 15;
}

/// <summary>One echo or sight of a geometric sensor model, relative to the vehicle. It holds no position of the world.</summary>
public sealed record FleetReturnV1(string Sensor, string Kind, double RangeM, double BearingDeg, double ElevationDeg, double WidthM, double Score, string? Label)
{
    /// <summary>Heading of the thing relative to the own nose, where the sensor can tell: the marker on a deck.</summary>
    public double? TurnDeg { get; init; }
}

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
    public FleetGroundV1? Ground { get; init; }
    public FleetSurfaceV1? Surface { get; init; }
    public FleetDeckV1? Deck { get; init; }
    public FleetDeckLoadV1? DeckLoad { get; init; }
    /// <summary>Supply kits that the scale of the rack still shows. Null without a rack.</summary>
    public int? KitsLeft { get; init; }
    /// <summary>Energy that a charging contact puts into the battery in this step, or takes out of it (negative). Both sides measure their own share.</summary>
    public double ChargeWh { get; init; }
    /// <summary>Switches in the own deck: feet that stand on it, and closed clamps.</summary>
    public int DeckFeet { get; init; }
    public bool DeckClamped { get; init; }
    public bool Stop { get; init; }
}

/// <param name="Kind">Weak: <paramref name="Value"/> is the share of the order that is left. Stuck: the thrust in N, or none to keep the last one. Slow: seconds between order and thrust.</param>
public sealed record FleetDriveFaultV1(int Channel, string Kind, double? Value);

/// <param name="Shares">Share of its order that each drive gives, as the vehicle estimates it.</param>
/// <param name="StuckN">Thrust that a drive gives against its order.</param>
/// <param name="ClearanceM">Least distance on the way that the control has found while it cannot steer. Negative: it finds no way without a contact.</param>
public sealed record FleetDrivesV1(double[] Shares, double[] StuckN, bool CanSteer, double? ClearanceM);

public sealed record FleetInboxV1(string Link, string Text, bool Duplicate)
{
    /// <summary>The station or vehicle whose transmitter this came from. It is another than the author when somebody passed the words on.</summary>
    public string? Via { get; init; }
}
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
    /// <summary>Feet of the simulated body on a deck, and what they press on it. Null when none touches.</summary>
    public int FeetOnDeck { get; init; }
    public FleetDeckLoadV1? OnDeck { get; init; }
    /// <summary>What the vehicle orders its own equipment to do: "deck-open", "clamp", "release", "charge", "supply:&lt;id&gt;". The world carries it out as far as physics allows.</summary>
    public string[]? Orders { get; init; }
    /// <summary>State of a landing on another vehicle, as the aircraft decides it. A trial begins its trouble with it.</summary>
    public string? Docking { get; init; }
    /// <summary>Mean slip of the driven wheels, of the simulated body.</summary>
    public double? WheelSlip { get; init; }
}

public sealed record FleetEnergyV1(double InitialWh, double RemainingWh, double PropulsionWh, double SensorsWh, double ComputeWh, double CommsWh, double TwinWh, double LearningWh,
    double LostWh, double ReturnForecastWh, double ReserveWh, double AvailableSeconds)
{
    /// <summary>What a charger has put into the battery so far, or taken out of it for another vehicle (negative).</summary>
    public double ChargedWh { get; init; }
    /// <summary>What the servos of the control surfaces used. Null in records of before it was written down.</summary>
    public double? ServoWh { get; init; }
}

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
    /// <summary>Only in a rescue, and only every few seconds.</summary>
    public FleetReliefDetailV1? Relief { get; init; }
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
