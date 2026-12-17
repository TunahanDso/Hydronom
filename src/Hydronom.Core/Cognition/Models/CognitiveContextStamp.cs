namespace Hydronom.Core.Cognition.Models;

public enum CognitiveObservationDomain { Unknown, SimulationTruth, PhysicalEstimate, Replay }

/// <summary>
/// Read-only causal binding. Capture time of state and capture time of context are distinct.
/// Missing profile is explicitly null; no unknown energy or capability is invented.
/// </summary>
public readonly record struct CognitiveContextStamp(
    Guid RuntimeSessionId, string VehicleId, string? ProfileId, string FrameId,
    CognitiveObservationDomain Domain, long StateRevision, long TaskRevision, long WorldRevision,
    DateTime StateSampleUtc, DateTime ContextCapturedUtc)
{
    public bool IsValid => RuntimeSessionId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(VehicleId) && VehicleId.Length <= 128 &&
        (ProfileId is null || (!string.IsNullOrWhiteSpace(ProfileId) && ProfileId.Length <= 128)) &&
        !string.IsNullOrWhiteSpace(FrameId) && FrameId.Length <= 128 &&
        Enum.IsDefined(Domain) && Domain != CognitiveObservationDomain.Unknown &&
        StateRevision > 0 && TaskRevision >= 0 && WorldRevision >= 0 &&
        IsUtc(StateSampleUtc) && IsUtc(ContextCapturedUtc) && StateSampleUtc <= ContextCapturedUtc;

    /// <summary>Same prediction domain; a new state revision is expected for subsequent evidence.</summary>
    public bool SameEpoch(CognitiveContextStamp other) =>
        RuntimeSessionId == other.RuntimeSessionId && VehicleId == other.VehicleId &&
        ProfileId == other.ProfileId && FrameId == other.FrameId && Domain == other.Domain &&
        TaskRevision == other.TaskRevision && WorldRevision == other.WorldRevision;

    public bool IsAfter(CognitiveContextStamp other) =>
        RuntimeSessionId == other.RuntimeSessionId && VehicleId == other.VehicleId &&
        StateRevision > other.StateRevision && TaskRevision >= other.TaskRevision && WorldRevision >= other.WorldRevision &&
        StateSampleUtc > other.StateSampleUtc &&
        ContextCapturedUtc >= other.ContextCapturedUtc;

    public bool IsFreshAt(DateTime nowUtc, TimeSpan maximumAge) =>
        IsValid && IsUtc(nowUtc) && maximumAge > TimeSpan.Zero &&
        ContextCapturedUtc <= nowUtc && nowUtc - StateSampleUtc <= maximumAge;

    private static bool IsUtc(DateTime time) => time != default && time.Kind == DateTimeKind.Utc;
}
