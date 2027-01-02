namespace Hydronom.Contracts;

/// <summary>What does not change during an operation: the ground, the solids and who takes part. Sent once before the first frame.</summary>
public sealed record FleetSceneV1(string ScenarioId, string Name, string RunId, int Seed, double NominalSeconds, double MaxSeconds, double AreaHalfM,
    double GridMinX, double GridMinY, double GridStepM, int GridColumns, int GridRows, float[] GroundZ, FleetSceneSolidV1[] Solids, FleetSceneBoatV1[] Boats,
    FleetSceneSiteV1[] Sites, FleetSceneZoneV1[] Zones, FleetSceneVehicleV1[] Vehicles, Vector3SiV1 Base, Vector3SiV1 Pad, Vector3SiV1 Dock, Vector3SiV1 Recovery, string TwinMode, string LearningMode, string Commit)
{
    /// <summary>Sight under water at the start. Records of older versions do not have it.</summary>
    public double? WaterVisibilityM { get; init; }
    /// <summary>Null for an operation at sea.</summary>
    public FleetSceneBasinV1? Basin { get; init; }
}

public sealed record FleetSceneSolidV1(string Id, string Kind, double X, double Y, double RadiusM, double BottomZ, double TopZ, bool Charted);
public sealed record FleetSceneBoatV1(string Id, string Kind, double LengthM, double BeamM, double HeightM);
/// <summary>True content of a site. It is for the viewer and for the evaluation after the run; no vehicle gets it.</summary>
public sealed record FleetSceneSiteV1(string Id, string Zone, double X, double Y, double GroundZ, string MarkKind, string ObjectKind, double MarkRadiusM, bool FalseMark)
{
    /// <summary>World event that brings the site. Null when it is there from the start.</summary>
    public string? AppearsWith { get; init; }
}
public sealed record FleetSceneZoneV1(string Id, double X, double Y, double WidthM, double HeightM);
public sealed record FleetSceneVehicleV1(string Id, string Name, string Medium, string ProfileId, double RadiusM, string[] Sensors);

public sealed record FleetFrameV1(double T, string Phase, string Outcome, FleetVehicleFrameV1[] Vehicles, FleetBoatFrameV1[] Boats, FleetSeaV1 Sea, FleetLinkFrameV1 Links, FleetScoreV1 Score)
{
    public FleetTaskV1[]? Tasks { get; init; }
    public FleetCandidateV1[]? Candidates { get; init; }
    public FleetEventV1[]? Events { get; init; }
    public FleetSensingV1[]? Sensing { get; init; }
    public string[]? ActiveEvents { get; init; }
    public FleetPerformanceV1? Performance { get; init; }
    public FleetBasinFrameV1? Basin { get; init; }
    /// <summary>The cases of the station. Those of the vehicles are in their own details.</summary>
    public FleetSupportV1[]? Supports { get; init; }
    public FleetDockFrameV1[]? Docks { get; init; }
}

/// <summary>A deck and the aircraft on or near it, by the true state of both. The energies are sums since the start.</summary>
public sealed record FleetDockFrameV1(string Boat, string Aircraft, bool Open, bool Clamped, bool Charging, int Feet, double OffM, double EdgeM, double HeightM, double FromWh, double ToWh, double HeatWh);

public sealed record FleetVehicleFrameV1(string Id, Vector3SiV1 Position, Vector3SiV1 Velocity, double RollDeg, double PitchDeg, double YawDeg, bool Online, FleetNodeDetailV1? Detail,
    double? EstimateErrorM, double? CrossTrackM, double DistanceM, double GroundZ);
public sealed record FleetBoatFrameV1(string Id, double X, double Y, double YawDeg, double SpeedMps);
public sealed record FleetWaveV1(double AmplitudeM, double WavelengthM, double DirectionRad, double PhaseRad);
public sealed record FleetSeaV1(double WindEast, double WindNorth, double CurrentEast, double CurrentNorth, double SignificantWaveM, double VisibilityM, FleetWaveV1[]? Waves);
public sealed record FleetLinkFrameV1(long Sent, long Delivered, long Lost, long Duplicates, long QueueDrops, long OutOfOrder, double RfLatencyMs, double AcousticLatencyMs, bool RfOutage, bool AcousticNoise);
public sealed record FleetScoreV1(int Collisions, int NearMisses, double? MinVehicleSeparationM, double? MinObstacleSeparationM, int Reassignments, int Refusals, int FalsePositives, int Inspected, int Candidates, double Progress);
public sealed record FleetTaskV1(string Id, string Kind, string Domain, string State, string? Owner, long Revision, double Progress, string Reason, double X, double Y, double Z, string[] DependsOn, double CreatedS, double? StartedS, double? EndedS);
public sealed record FleetCandidateV1(string Id, double X, double Y, double StdM, string Status, double Confidence, string FirstSeenBy, double FirstSeenS, string? ObjectKind);
public sealed record FleetEventV1(double T, string Source, string Kind, string Subject, string Text)
{
    /// <summary>Set when the event is about a message between two nodes. Older records have none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FleetTalkV1? Talk { get; init; }
}

/// <summary>One step in the life of a message. The message id is the one of messages.jsonl.</summary>
/// <param name="To">A node, or BROADCAST.</param>
/// <param name="State">queued, sent, delivered, lost, no-link or queue-drop from the medium; unreachable when the receiver has no such link at that time, relayed when a boat heard it for the receiver; accepted, superseded or expired from the vehicle that asked.</param>
public sealed record FleetTalkV1(string MessageId, string Type, string From, string To, string Link, string State, string About)
{
    /// <summary>The same for a request and its answer: run, who asked, who was asked, sequence. For an order: run and order.</summary>
    public int? WireBytes { get; init; }
    public string? AidPayload { get; init; }
    public string? Exchange { get; init; }
    public long? Sequence { get; init; }
    /// <summary>The node that passed the message on, when it did not come from the speaker directly.</summary>
    public string? Via { get; init; }
    /// <summary>Who got it or missed it.</summary>
    public string? At { get; init; }
    /// <summary>What an answer says: accepted, or the reason of a refusal; the outcome of a task.</summary>
    public string? Verdict { get; init; }
    public double? LatencyMs { get; init; }
}
/// <summary>Returns of the geometric sensor models in the last tenth of a second, in the vehicle frame.</summary>
public sealed record FleetSensingV1(string VehicleId, FleetReturnV1[] Returns, string[] Swept);
public sealed record FleetPerformanceV1(double StepWallMs, double StepWallP95Ms, double RealTimeFactor, double CpuPercent, double RuntimeMb, double ManagerMb);

public sealed record FleetStreamLineV1(string Type)
{
    public FleetSceneV1? Scene { get; init; }
    public FleetFrameV1? Frame { get; init; }
    public string? State { get; init; }
    public double Speed { get; init; }
    public string? Error { get; init; }
    public string? Folder { get; init; }
}

// ---- The rescue in the basin ----

/// <summary>What the map of the basin shows besides heights: cover, roads, bridges, places. Cover codes as in <see cref="FleetLandChartV1"/>.</summary>
public sealed record FleetSceneBasinV1(int Seed, string Variant, double StartHour, double CoverStepM, int CoverColumns, byte[] Cover, FleetSceneBridgeV1[] Bridges, FleetSceneRoadV1[] Roads, FleetScenePlaceV1[] Places, FleetSceneBuildingV1[] Buildings, string ReliefMode);
public sealed record FleetSceneBridgeV1(string Id, string Name, double X, double Y, double AlongX, double AlongY, double HalfLengthM, double HalfWidthM, double DeckZ, double HeadZ);
public sealed record FleetSceneRoadV1(string Id, string Kind, double WidthM, double[][] Line);
public sealed record FleetScenePlaceV1(string Id, string Name, double X, double Y);
public sealed record FleetSceneBuildingV1(string Id, double X, double Y, double RadiusM, double HeightM, double BaseZ);

/// <summary>Weather, water and people of the simulated world now. No vehicle and no station receives any of it.</summary>
public sealed record FleetBasinFrameV1(double RiseM, double RainMmPerHour, double SoilWater, double VisibilityM, double WaterVisibilityM, double SunElevationDeg, double SunAzimuthDeg, double LightLux, double CloudShare,
    FleetPersonFrameV1[] People, string[] BridgesDown, string[] Slides)
{
    /// <summary>Water in the rivers against an ordinary day. Null in records from before.</summary>
    public double? FlowFactor { get; init; }
}
/// <summary>The land of a basin as a picture needs it: finer than the grid of a scene, with the mountains around it. The seed makes it, so records do not carry it.</summary>
/// <param name="Flow">On an ordinary day. The speeds grow with the power 0.4 of the flow factor of a frame.</param>
public sealed record FleetLandV1(int Seed, FleetLandGridV1 Near, FleetLandGridV1 Far, FleetFlowGridV1 Flow);
/// <param name="HeightsCm">Little-endian 32-bit numbers, row by row from the south-west.</param>
public sealed record FleetLandGridV1(double MinM, double StepM, int N, byte[] HeightsCm, byte[] Cover);
/// <param name="EastNorthMmps">Little-endian 16-bit pairs: mean flow over the depth on an ordinary day.</param>
public sealed record FleetFlowGridV1(double MinM, double StepM, int N, byte[] EastNorthMmps);
public sealed record FleetPersonFrameV1(string Id, double X, double Y, double Z, bool Drifts, double? SuppliedS);

/// <summary>One request for support with the offers that came and the state it is in, as the one who asked knows it.</summary>
public sealed record FleetSupportV1(string Id, long Revision, string Caller, string Kind, double X, double Y, double Urgency, string State, string? Helper, string Reason, double OpenedS, double UntilS, double Progress, FleetSupportOfferV1[] Offers);
/// <param name="Cost">What the caller compares. Less is better. Null for a refusal.</param>
public sealed record FleetSupportOfferV1(string Helper, string Reason, double ArrivesInS, double WorkS, double EnergyWh, double ReserveAfterWh, double OwnImportance, double Confidence, double? Cost);
public sealed record FleetKnownPersonV1(string Id, double X, double Y, double StdM, double LogOdds, double SpeedMps, bool Supplied, string[] SeenBy);
public sealed record FleetKnownWayV1(string Id, string Kind, string For, double X, double Y, double RadiusM, double WidthM, string SeenBy);
/// <summary>What a vehicle itself knows and has in a rescue.</summary>
public sealed record FleetReliefDetailV1(int Kits, double RiseM, bool SeeksGround, long Relayed, string? Queued, FleetKnownPersonV1[] People, FleetKnownWayV1[] Ways, FleetSupportV1[] Calls)
{
    public FleetDockingV1? Docking { get; init; }
}

/// <summary>Energy from boat to aircraft as one of the two sees it. Values that this side has not measured are null.</summary>
/// <param name="Role">aircraft or boat.</param>
/// <param name="Want">What the aircraft wants from the boat now.</param>
public sealed record FleetDockingV1(string CallId, string Boat, string Aircraft, string Role, string State, double SinceS, int Attempts, string Want, string Reason, double? OffM, double? RelativeMps, double? UpM, int? LooksIn2S,
    double? DeckTurnDegS, double? DeckRollDeg, double? DeckPitchDeg, double GivenWh, FleetEnergyOptionV1[]? Options, FleetDockStepV1[]? Steps);
/// <param name="Kind">base, boat, handover, less or stop.</param>
public sealed record FleetEnergyOptionV1(string Kind, bool Possible, string Reason, double? ReadyInS, double EnergyWh, double GainWh);
public sealed record FleetDockStepV1(double AtS, string State, string Reason, Dictionary<string, double>? Figures);
