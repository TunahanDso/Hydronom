namespace Hydronom.Contracts;

/// <summary>
/// Distinguishes physical hardware data from simulation truth, simulation estimates, and replayed archives.
/// </summary>
public enum DataSourceDomainV1
{
    Unknown = 0,
    Physical = 1,
    SimulationTruth = 2,
    SimulationEstimated = 3,
    Replay = 4
}

/// <summary>
/// Distinguishes real wall-clock UTC from deterministic simulation and replay timelines.
/// </summary>
public enum ClockDomainV1
{
    Unknown = 0,
    RealUtc = 1,
    Simulation = 2,
    Replay = 3
}

/// <summary>
/// Versioned provenance metadata required on all shared Hydronom telemetry contracts.
/// Prevents silent mixing of physical, simulated truth, simulated estimated, and replayed data.
/// </summary>
public sealed record DomainProvenanceV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.domain_provenance.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required DataSourceDomainV1 SourceDomain { get; init; }
    public required ClockDomainV1 ClockDomain { get; init; }
    public required bool IsSimulated { get; init; }
    public required bool IsReplay { get; init; }
    public string? SourceSystem { get; init; }
    public string? TruthTraceId { get; init; }
    public string? ReplayRunId { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !Enum.IsDefined(SourceDomain) || SourceDomain == DataSourceDomainV1.Unknown ||
            !Enum.IsDefined(ClockDomain) || ClockDomain == ClockDomainV1.Unknown)
        {
            return false;
        }

        if (SourceSystem is not null && !ContractValidation.IsNonEmptyId(SourceSystem))
        {
            return false;
        }

        return SourceDomain switch
        {
            DataSourceDomainV1.Physical =>
                !IsSimulated &&
                !IsReplay &&
                ClockDomain == ClockDomainV1.RealUtc &&
                TruthTraceId is null &&
                ReplayRunId is null,

            DataSourceDomainV1.SimulationTruth =>
                IsSimulated &&
                !IsReplay &&
                ClockDomain == ClockDomainV1.Simulation &&
                ContractValidation.IsNonEmptyId(TruthTraceId) &&
                ReplayRunId is null,

            DataSourceDomainV1.SimulationEstimated =>
                IsSimulated &&
                !IsReplay &&
                ClockDomain == ClockDomainV1.Simulation &&
                ReplayRunId is null,

            DataSourceDomainV1.Replay =>
                IsReplay &&
                ClockDomain == ClockDomainV1.Replay &&
                ContractValidation.IsNonEmptyId(ReplayRunId),

            _ => false
        };
    }
}
