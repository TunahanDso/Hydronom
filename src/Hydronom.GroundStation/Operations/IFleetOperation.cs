using Hydronom.Core.Communication;

namespace Hydronom.GroundStation.Operations;

/// <summary>What every kind of joint operation shows to the one that runs and records it.</summary>
public interface IFleetOperation
{
    string Phase { get; }
    bool Finished { get; }
    string Outcome { get; }
    IReadOnlyList<OperationTask> Tasks { get; }
    IReadOnlyList<OperationCandidate> Candidates { get; }
    IReadOnlyList<OperationEvent> Events { get; }
    int Reassignments { get; }
    int Refusals { get; }
    int DuplicateOwnershipCount { get; }
    long StationDuplicates { get; }
    long StationExpired { get; }
    void Tick(double now);
    void Receive(HydronomEnvelope envelope, double now);
    (HydronomEnvelope[] Messages, OperationEvent[] Events) Drain();
}
