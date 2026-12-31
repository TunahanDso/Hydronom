using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>
/// Reads the records that <c>--sil-session</c> writes. A record of an older Runtime has no <c>detail</c>. True roll and pitch, single actuator
/// outputs, the twin state and the active waypoint are then absent and named in <see cref="SilDetailV1.Unreported"/>.
/// </summary>
public sealed class SilSessionTrace(SilMissionV2 mission)
{
    private static readonly string[] Unreported = ["Roll", "Pitch", "AngularVelocity", "ActiveWaypoint", "Thrusters", "Twin", "Gate", "Saturation"];
    private double _propulsion, _servo, _avionics;
    private bool _energy = true;

    public SessionTerminal? Terminal { get; private set; }

    /// <summary>One observation, or null for the closing summary, which is then in <see cref="Terminal"/>.</summary>
    public SilObservationV1? Read(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            var r = json.RootElement;
            if (r.TryGetProperty("recordType", out var type))
            {
                if (type.GetString() != "mission_summary") throw new InvalidDataException($"Unknown session record '{type}'");
                Terminal = Summary(r);
                return null;
            }
            return Observation(r);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"Unreadable session record: {e.Message}", e);
        }
    }

    private SilObservationV1 Observation(JsonElement r)
    {
        double Need(string name) => r.GetProperty(name).GetDouble();
        double seconds = Need("simTimeSec");
        string profile = r.GetProperty("profileId").GetString()!, vehicle = r.GetProperty("vehicleId").GetString()!;
        if (profile != mission.ProfileId || string.IsNullOrWhiteSpace(vehicle)) throw new InvalidDataException("The session runs another vehicle");
        var estimate = Number(r, "estX") is { } ex && Number(r, "estY") is { } ey && Number(r, "estZ") is { } ez && Number(r, "estYawDeg") is { } eyaw
            ? new SilEstimateV1(new(ex, ey, ez), Number(r, "estRollDeg") ?? 0, Number(r, "estPitchDeg") ?? 0, eyaw,
                new(Number(r, "estVx") ?? 0, Number(r, "estVy") ?? 0, Number(r, "estVz") ?? 0))
            : null;
        _energy &= Number(r, "propulsionEnergyStepWh") is not null;
        _propulsion += Number(r, "propulsionEnergyStepWh") ?? 0;
        _servo += Number(r, "servoEnergyStepWh") ?? 0;
        _avionics += Number(r, "avionicsEnergyStepWh") ?? 0;
        var integrated = Integrated(r);
        var detail = r.TryGetProperty("detail", out var full) && full.ValueKind == JsonValueKind.Object
            ? full.Deserialize<SilDetailV1>()! with { Integrated = integrated }
            : new SilDetailV1(new(Need("velX"), Need("velY"), Need("velZ")), null,
            new(Need("achievedFx"), Need("achievedFy"), Need("achievedFz")), new(Need("achievedTx"), Need("achievedTy"), Need("achievedTz")),
            estimate, new SilTaskProgressV1("—", "—", -1, mission.Legs.Length, null, false), [], null,
            Text(r, "consumedIntentKind") ?? "—", Text(r, "consumedIntentReason") ?? "—", null, null,
            Energy: _energy ? new(_propulsion, _servo, _avionics) : null)
        {
            Unreported = Unreported,
            Requested = new(Number(r, "desiredFx"), Number(r, "desiredFy"), Number(r, "desiredFz"), null, null, Number(r, "desiredTz")),
            Integrated = integrated
        };
        return new(1, profile, vehicle, r.GetProperty("tick").GetInt64() + 1, seconds, new(Need("posX"), Need("posY"), Need("posZ")),
            Number(r, "rollDeg") ?? 0, Number(r, "pitchDeg") ?? 0, Need("yawDeg"), Text(r, "controlMode") ?? "—", detail);
    }

    private static SilIntegratedV1 Integrated(JsonElement r) => new(Whole(r, "runtimePid"), Whole(r, "hydRustPid"), Whole(r, "hydRustCommandCount"), Whole(r, "csharpAllocatorCallCount"),
                Whole(r, "physicalOutputCount"), Whole(r, "decisionTruthReadCount"), (int?)Whole(r, "outputDomainCode"), (int?)Whole(r, "hydRustChannelCount"),
                Flag(r, "hydRustFaultLatched"), Flag(r, "hydRustNeutralized"), Whole(r, "hydRustStepNs"), Text(r, "hydRustReason"),
                Text(r, "activeTwinModelHash"), Text(r, "activeTwinModelVersion"), Text(r, "activeTwinModelArm"), Flag(r, "silProposalEvaluated"),
                Text(r, "silProposalCandidateId"), Flag(r, "silProposalChanged"), Text(r, "silProposalReason"));

    private static SessionTerminal Summary(JsonElement r) => new(r.GetProperty("terminalStatus").GetString()!, Flag(r, "missionCompleted"),
        (int?)Whole(r, "waypointsCompleted"), (int?)Whole(r, "waypointsTotal"), Number(r, "missionDurationSec"), Number(r, "energyConsumedWh"),
        (int?)Whole(r, "collisionCount"), Number(r, "meanCrossTrackErrorM"), (int?)Whole(r, "replanCount"), Number(r, "finalDistanceToTargetM"),
        new((int?)Whole(r, "runtimePid"), (int?)Whole(r, "hydRustPid"), Whole(r, "hydRustCommandCount"), Whole(r, "decisionTruthReadCount"),
            Whole(r, "csharpAllocatorCallCount"), Whole(r, "physicalOutputCount"), FromSummary: true));

    /// <summary>Evidence of an unfinished session: the values of its last tick.</summary>
    public static IntegratedEvidence? EvidenceOf(SilIntegratedV1? i) => i is null ? null
        : new((int?)i.RuntimePid, (int?)i.HydRustPid, i.HydRustCommands, i.DecisionTruthReads, i.CSharpAllocatorCalls, i.PhysicalOutputs);

    private static double? Number(JsonElement r, string name) =>
        r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
    private static long? Whole(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;
    private static bool? Flag(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private static string? Text(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
