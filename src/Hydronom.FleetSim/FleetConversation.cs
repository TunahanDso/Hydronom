using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Simulation.Fleet;

namespace Hydronom.FleetSim;

/// <summary>
/// Writes down who said what to whom: requests, answers, orders and their results, warnings and first reports. Regular broadcasts are left to messages.jsonl, which
/// carries the same message ids. What became of a message is knowledge of the simulator. It goes to the record and to the screen, never to a vehicle or the station.
/// </summary>
public sealed class FleetConversation(string runId)
{
    private readonly Dictionary<string, FleetTalkV1?> _known = new(StringComparer.Ordinal);
    private readonly HashSet<string> _shared = new(StringComparer.Ordinal);

    /// <param name="state">queued, sent, delivered, lost, unreachable, relayed, no-link or queue-drop.</param>
    /// <returns>Null for a message that is no part of a conversation.</returns>
    public FleetTalkV1? Of(FleetFrame frame, string state, string? receiver = null, double? latencyS = null)
    {
        if (!_known.TryGetValue(frame.MessageId, out var talk)) _known[frame.MessageId] = talk = Read(frame);
        return talk is null ? null : talk with
        {
            Link = frame.Link, Via = frame.From == talk.From ? null : frame.From, State = state, At = receiver, LatencyMs = latencyS is { } s ? Math.Round(s * 1000, 1) : null
        };
    }

    private FleetTalkV1? Read(FleetFrame frame)
    {
        if (frame.Type is nameof(VehicleTrack) or nameof(FleetHeartbeat) or "AisPosition") return null;
        if (FleetWire.Decode(frame.Text) is not { } e) return null;
        FleetTalkV1 Say(string about, string? exchange = null, long? sequence = null, string? verdict = null) =>
            new(e.MessageId, e.MessageType, e.SourceNodeId, e.TargetNodeId, frame.Link, "queued", about) { WireBytes = frame.Bytes, AidPayload = e.Payload is AidRequest or AidAnswer or TrackQuery or HazardNotice or NavigationFix or TaskReceipt or SharedObservation ? System.Text.Json.JsonSerializer.Serialize(e.Payload) : null, Exchange = exchange, Sequence = sequence, Verdict = verdict };
        return e.Payload switch
        {
            FleetCommand c => Say($"{c.CommandType} {c.Args.GetValueOrDefault("missionId")}".Trim(), $"{runId}/{c.CommandId}", long.TryParse(c.Args.GetValueOrDefault("meta.revision"), out long r) ? r : null),
            FleetCommandResult a => Say("", $"{runId}/{a.CommandId}", verdict: a.Success ? "accepted" : a.FailureReason),
            TrackQuery q => Say("", Key(e.SourceNodeId, e.TargetNodeId, q.Sequence), q.Sequence),
            TrackAnswer a => Say(a.Track.Activity, Key(e.TargetNodeId, e.SourceNodeId, a.Sequence), a.Sequence),
            AidRequest a => Say(FormattableString.Invariant($"± {a.StdM:F1} m"), Key(e.SourceNodeId, e.TargetNodeId, a.Sequence, "aid"), a.Sequence),
            AidAnswer a => Say(a.Reason.Length == 0 ? FormattableString.Invariant($"{a.ArrivesInS:F0}") : "", Key(e.TargetNodeId, e.SourceNodeId, a.Sequence, "aid"), a.Sequence, a.Reason.Length == 0 ? "accepted" : a.Reason),
            HazardNotice h => Say(FormattableString.Invariant($"({h.X:F0}, {h.Y:F0})")),
            TaskReceipt t => Say(t.TaskId, null, t.Revision),
            FleetTaskReport { Outcome: { } outcome } t => Say(t.TaskId, null, t.Revision, outcome),
            NavigationFix f => Say(FormattableString.Invariant($"± {f.StdM:F1} m")),
            // A mark is news once for each vehicle that saw it.
            SharedObservation { LogLikelihoodRatio: > 0 } o when _shared.Add($"{o.SourceVehicleId}:{Math.Round(o.Position.X / 15)}:{Math.Round(o.Position.Y / 15)}") => Say(FormattableString.Invariant($"({o.Position.X:F0}, {o.Position.Y:F0})")),
            _ => null
        };
    }

    /// <summary>One request and its answer: who asked, who was asked, and the number that the asking vehicle gave it.</summary>
    private string Key(string asks, string answers, long sequence, string about = "track") => $"{runId}/{about}:{asks}>{answers}#{sequence}";

    /// <summary>What the asking vehicle did with an answer. It is told by the vehicle itself.</summary>
    public FleetTalkV1? Of(string vehicle, string note)
    {
        if (note.Split(' ') is not ["acoustic", "received" or "superseded" or "expired", _, _] p || !long.TryParse(p[3], out long sequence)) return null;
        return new("", nameof(TrackAnswer), p[2], vehicle, "acoustic", p[1] == "received" ? "accepted" : p[1], "") { Exchange = Key(vehicle, p[2], sequence), Sequence = sequence };
    }
}
