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
        bool first = !_known.TryGetValue(frame.MessageId, out var talk);
        if (first) _known[frame.MessageId] = talk = Read(frame);
        if (talk is null) return null;
        if (state == "delivered" && _news.TryGetValue(frame.MessageId, out string? news)) _arrived.Add(news);
        return talk with
        {
            AidPayload = first || !_news.ContainsKey(frame.MessageId) ? talk.AidPayload : null, // In a rescue the content stands in the first step of a message only.
            Link = frame.Link, Via = frame.From == talk.From ? null : frame.From, State = state, At = receiver, LatencyMs = latencyS is { } s ? Math.Round(s * 1000, 1) : null
        };
    }

    // In a rescue nearly everything is said again and again until an answer comes. A message is a part of the conversation as long as nobody has got the same before.
    private readonly Dictionary<string, string> _news = new(StringComparer.Ordinal);
    private readonly HashSet<string> _arrived = new(StringComparer.Ordinal);

    private FleetTalkV1? Rescue(HydronomEnvelope e, FleetFrame frame)
    {
        static string Plain(string reason) => new([.. reason.Where(c => !char.IsAsciiDigit(c) && c != '.')]);
        static string Place(double x, double y, double cell) => FormattableString.Invariant($"{Math.Round(x / cell)}:{Math.Round(y / cell)}");
        (string News, string About, string? Call, long? Revision, string? Verdict)? said = e.Payload switch
        {
            SupportCall c => ($"{c.CallId}/{c.Revision}", c.CallId, c.CallId, c.Revision, null),
            SupportOffer o => ($"{o.CallId}/{o.Revision}/{Plain(o.Reason)}", o.CallId, o.CallId, o.Revision, o.Possible ? "accepted" : o.Reason),
            SupportAward a => ($"{a.Call.CallId}/{a.Call.Revision}/{a.Helper}", a.Call.CallId, a.Call.CallId, a.Call.Revision, null),
            SupportAnswer a => ($"{a.CallId}/{a.Revision}", a.CallId, a.CallId, a.Revision, a.Accepted ? "accepted" : a.Reason),
            SupportUpdate u => ($"{u.CallId}/{u.Revision}/{u.State}/{Plain(u.Reason)}", u.CallId, u.CallId, u.Revision, u.State.ToString()),
            SupportCancel c => ($"{c.CallId}/{c.Revision}", c.CallId, c.CallId, c.Revision, null),
            SupportReceipt r => ($"{r.CallId}/{r.Revision}", r.CallId, r.CallId, r.Revision, null),
            PersonReport p => ($"{p.Sensor}/{p.Supplied}/{Place(p.X, p.Y, 15)}", FormattableString.Invariant($"({p.X:F0}, {p.Y:F0})"), null, null, null),
            WayNotice w => ($"{w.Kind}/{w.For}/{Place(w.X, w.Y, 8)}", FormattableString.Invariant($"({w.X:F0}, {w.Y:F0})"), null, null, null),
            BasinBulletin b => (FormattableString.Invariant($"{Math.Round(b.RiseM / 0.25)}/{Math.Round(b.RainMmPerHour / 10)}"), FormattableString.Invariant($"{b.RiseM:F2} m"), null, null, null),
            DeckRequest d => ($"{d.CallId}/{d.State}/{d.Want}", d.CallId, d.CallId, null, null),
            DeckBeacon d when d.State.Length > 0 => ($"{d.CallId}/{d.State}/{Plain(d.Reason)}", d.CallId, d.CallId, null, null),
            _ => null
        };
        if (said is not { } s) return null;
        string news = $"{e.MessageType}/{e.SourceNodeId}/{e.TargetNodeId}/{s.News}";
        if (_arrived.Contains(news)) return null;
        _news[e.MessageId] = news;
        return new(e.MessageId, e.MessageType, e.SourceNodeId, e.TargetNodeId, frame.Link, "queued", s.About)
        {
            WireBytes = frame.Bytes, AidPayload = System.Text.Json.JsonSerializer.Serialize(e.Payload, e.Payload!.GetType()), Exchange = s.Call is { } call ? $"{runId}/{call}" : null, Sequence = s.Revision, Verdict = s.Verdict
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
            _ => Rescue(e, frame)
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
