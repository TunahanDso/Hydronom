namespace Hydronom.Contracts;

/// <summary>What does not change during an operation: the ground, the solids and who takes part. Sent once before the first frame.</summary>
public sealed record FleetSceneV1(string ScenarioId, string Name, string RunId, int Seed, double NominalSeconds, double MaxSeconds, double AreaHalfM,
    double GridMinX, double GridMinY, double GridStepM, int GridColumns, int GridRows, float[] GroundZ, FleetSceneSolidV1[] Solids, FleetSceneBoatV1[] Boats,
    FleetSceneSiteV1[] Sites, FleetSceneZoneV1[] Zones, FleetSceneVehicleV1[] Vehicles, Vector3SiV1 Base, Vector3SiV1 Pad, Vector3SiV1 Dock, Vector3SiV1 Recovery, string TwinMode, string LearningMode, string Commit)
{
    /// <summary>Sight under water at the start. Records of older versions do not have it.</summary>
    public double? WaterVisibilityM { get; init; }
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
}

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
