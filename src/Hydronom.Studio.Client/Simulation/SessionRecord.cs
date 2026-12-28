using System.Diagnostics;
using System.Security.Cryptography;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>Who executes the simulation. Physics, sensing and decisions are those of the Runtime in both modes.</summary>
public enum SimulationMode
{
    /// <summary><c>--sil-route</c>: one Runtime process that answers one tick for each request.</summary>
    StandaloneSil,
    /// <summary><c>--sil-session</c>: Runtime connected over HydroLink HR/2 to a separate hydrust-host process. Runs as a batch.</summary>
    HydRustIntegratedSil
}

public enum SessionState
{
    Created, Validating, Initializing, WaitingForRuntime, WaitingForHydRust, Running, Paused, Stopping, Completed, Failed, Aborted, TimedOut, Disconnected
}

/// <summary>Identity and life of one session. Null means that nobody reported the value.</summary>
public sealed record SessionRecord
{
    public required string SessionId { get; init; }
    public required string RunId { get; init; }
    public string? VehicleId { get; init; }
    public required string ProfileId { get; init; }
    /// <summary>Hash of the mission request. Two sessions with one scenario ID ran the same request, apart from seed and twin mode.</summary>
    public required string ScenarioId { get; init; }
    public string ScenarioName { get; init; } = "";
    public int Seed { get; init; }
    public SimulationMode Mode { get; init; }
    public string TwinMode { get; init; } = "Shadow";
    public string? RuntimeVersion { get; init; }
    /// <summary>hydrust-host does not report a version, so its file is identified by hash.</summary>
    public string? RustHostVersion { get; init; }
    public DateTimeOffset StartedUtc { get; init; }
    public double SimulatedSeconds { get; init; }
    public double WallSeconds { get; init; }
    public SessionState State { get; init; }
    public string? TerminalReason { get; init; }
    public IntegratedEvidence? Evidence { get; init; }

    public static bool IsTerminal(SessionState s) => s >= SessionState.Completed;
    public bool Ended => IsTerminal(State);

    public static string ScenarioOf(SilMissionV2 mission) =>
        Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(mission with { Seed = null, TwinMode = null, ProfilesRoot = null }));

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..12].ToLowerInvariant();

    internal static string? VersionOf(string? program)
    {
        if (program is null || !File.Exists(program)) return null;
        string? version = FileVersionInfo.GetVersionInfo(program).ProductVersion;
        if (!string.IsNullOrWhiteSpace(version)) return version;
        using var stream = File.OpenRead(program);
        return "sha256:" + Convert.ToHexString(SHA256.HashData(stream))[..16].ToLowerInvariant();
    }
}

public enum EvidenceStatus { Proven, Violated, Missing }

/// <summary>
/// What the production output says about process separation and authority. A value that was not in the output stays null and
/// counts as missing. It is never taken as zero.
/// </summary>
public sealed record IntegratedEvidence(int? RuntimePid = null, int? HydRustPid = null, long? HydRustCommands = null, long? DecisionTruthReads = null,
    long? CSharpAllocatorCalls = null, long? PhysicalOutputs = null, int? StartedRuntimePid = null, int? AnnouncedHydRustPid = null, bool FromSummary = false)
{
    public IReadOnlyList<(string Key, string Value, EvidenceStatus Status)> Checks =>
    [
        ("runtimePid", Show(RuntimePid), Judge(RuntimePid, v => v > 0 && (StartedRuntimePid is null || v == StartedRuntimePid))),
        ("hydRustPid", Show(HydRustPid), Judge(HydRustPid, v => v > 0 && (AnnouncedHydRustPid is null || v == AnnouncedHydRustPid))),
        ("separate", RuntimePid is null || HydRustPid is null ? "—" : RuntimePid != HydRustPid ? "≠" : "=",
            RuntimePid is null || HydRustPid is null ? EvidenceStatus.Missing : RuntimePid != HydRustPid ? EvidenceStatus.Proven : EvidenceStatus.Violated),
        ("commands", Show(HydRustCommands), Judge(HydRustCommands, v => v > 0)),
        ("truthReads", Show(DecisionTruthReads), Judge(DecisionTruthReads, v => v == 0)),
        ("allocatorCalls", Show(CSharpAllocatorCalls), Judge(CSharpAllocatorCalls, v => v == 0)),
        ("physicalOutputs", Show(PhysicalOutputs), Judge(PhysicalOutputs, v => v == 0))
    ];

    public EvidenceStatus Verdict => Checks.Any(c => c.Status == EvidenceStatus.Violated) ? EvidenceStatus.Violated
        : Checks.Any(c => c.Status == EvidenceStatus.Missing) ? EvidenceStatus.Missing : EvidenceStatus.Proven;

    private static string Show<T>(T? v) where T : struct => v?.ToString() ?? "—";
    private static EvidenceStatus Judge<T>(T? v, Func<T, bool> proven) where T : struct =>
        v is not { } x ? EvidenceStatus.Missing : proven(x) ? EvidenceStatus.Proven : EvidenceStatus.Violated;
}

/// <summary>Last record of a batch session, as the Runtime wrote it.</summary>
public sealed record SessionTerminal(string Status, bool? MissionCompleted, int? WaypointsCompleted, int? WaypointsTotal, double? DurationSeconds,
    double? EnergyWh, int? Collisions, double? MeanCrossTrackM, int? Replans, double? FinalDistanceM, IntegratedEvidence Evidence);
