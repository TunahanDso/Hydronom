namespace Hydronom.FleetAcceptance;

public sealed record AcceptanceCase(
    int Number,
    string Id,
    string Title,
    string LiveKey,
    bool RequiresFullMission);

public static class CaseCatalog
{
    public static readonly AcceptanceCase[] All =
    [
        new(1, "BH-01", "Three independent Runtime processes", "nominal-90", false),
        new(2, "BH-02", "Three independent HydRust hosts", "nominal-90", false),
        new(3, "BH-03", "Shared simulation clock", "nominal-90", false),
        new(4, "BH-04", "Vehicle identity isolation", "nominal-90", false),
        new(5, "BH-05", "Telemetry mixing prevention", "nominal-90", false),
        new(6, "BH-06", "Mission transfer", "nominal-150", false),
        new(7, "BH-07", "Observation source validation", "nominal-150", false),
        new(8, "BH-08", "Communication delay", "nominal-90", false),
        new(9, "BH-09", "Packet loss", "loss-40", false),
        new(10, "BH-10", "Vehicle disconnect", "outage-100", false),
        new(11, "BH-11", "Vehicle reconnect", "outage-100", false),
        new(12, "BH-12", "Mission ownership change", "outage-100", false),
        new(13, "BH-13", "Operation with a missing vehicle", "crash-90", false),
        new(14, "BH-14", "Minimum distance between vehicles", "nominal-90", false),
        new(15, "BH-15", "Joint mission success", "full-s1", true),
        new(16, "BH-16", "Record and replay consistency", "nominal-90", false),
        new(17, "BH-17", "Repeatability", "repeat-40", false),
        new(18, "BH-18", "Process shutdown", "nominal-90", false),
        new(19, "BH-19", "Accelerated simulation", "nominal-90", false),
        new(20, "BH-20", "Correct classification of an unfinished operation", "stop-25", false)
    ];
}

public sealed record CaseResult(
    string Id,
    int Number,
    string Title,
    string Status,
    string Evidence,
    string? BlockedReason,
    string? ProductionHookNeeded,
    string? RunFolder,
    IndependentVerdict? Verdict);
