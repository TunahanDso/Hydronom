namespace Hydronom.Core.Time;

/// <summary>
/// Authoritative clock domain for Hydronom autonomy, simulation, sensor, fusion,
/// mission execution, AI, and replay pipelines.
///
/// Simulation and Replay timestamps must never be mislabeled as real wall-clock UTC.
/// </summary>
public enum TimeDomainKind
{
    RealUtc = 0,
    Simulation = 1,
    Replay = 2
}
