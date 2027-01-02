using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Client.Fleet;

public enum FleetTalkTone { Neutral, Good, Waiting, Bad }

/// <summary>One message as the operator reads it. The words are made from the type and the content of the message; the tip names the original.</summary>
public sealed record FleetTalkRow(string Key, double T, string Time, string From, string To, string Channel, string Kind, string Sequence, string Words, string State, FleetTalkTone Tone, string Tip, string Color)
{
    public string? Exchange { get; init; }
    public string MessageType { get; init; } = "";
    public string MessageId { get; init; } = "";
    public double SentS => T;
    public bool IsAid => MessageType is "AidRequest" or "AidAnswer" or "TrackQuery" or "TrackAnswer" || MessageType.StartsWith("Support", StringComparison.Ordinal) || MessageType == "DeckRequest";
    public string StateColor => Tone switch { FleetTalkTone.Good => "#3FB37F", FleetTalkTone.Waiting => "#E0A93B", FleetTalkTone.Bad => "#E5605B", _ => "#93A1B1" };
}

/// <summary>
/// Puts the steps of each message together: one row for each message and way, with the state that it had at the shown time. What a record does not say is shown
/// as not recorded. Nothing here is made up: a row exists only for a message, or a note of a vehicle about one, that stands in the events of the run.
/// </summary>
public static class FleetConversationLog
{
    public const string Everybody = "", AnyChannel = "";
    private const int Longest = 400;

    private sealed class Entry
    {
        public required FleetTalkV1 Talk;
        public double T;
        public bool Old;
        public string State = "";
        public string? Verdict;
        public double? LatencyMs;
        public string? Relay;
        public readonly SortedSet<string> Got = new(StringComparer.Ordinal), Missed = new(StringComparer.Ordinal);
    }

    public static bool IsPart(FleetEventV1 e) => e.Talk is not null || Older(e) is not null;

    /// <param name="until">Number of events up to the shown time.</param>
    /// <param name="who">Id of a node, or empty for all.</param>
    /// <returns>The newest first.</returns>
    public static IReadOnlyList<FleetTalkRow> At(IReadOnlyList<FleetEventV1> events, int until, string who, string channel, FleetSceneV1 scene, Localizer text,
        string sender = "", string receiver = "", string type = "", string? exchange = null)
    {
        bool structured = false;
        for (int i = 0; i < events.Count && !structured; i++) structured = events[i].Talk is { MessageId.Length: > 0 };
        var rows = new List<Entry>();
        var known = new Dictionary<(string, string), Entry>();
        var requests = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
        var contents = new Dictionary<string, string>(StringComparer.Ordinal); // It stands in the first step of a message only.
        for (int i = 0; i < until; i++)
        {
            var e = events[i];
            if (!structured)
            {
                if (Older(e) is { } old) rows.Add(new() { Talk = old, T = e.T, Old = true, State = old.State, Verdict = old.Verdict });
                continue;
            }
            if (e.Talk is not { } talk) continue;
            if (talk.MessageId.Length == 0)
            {
                // The asking vehicle says what it did: with the answer, or with the question that nobody answered.
                if (talk.Exchange is null || !requests.TryGetValue(talk.Exchange, out var both)) continue;
                foreach (var b in both.Where(b => (b.Talk.From == talk.To) == (talk.State == "expired"))) b.State = talk.State;
                continue;
            }
            // A message that takes two ways is two rows: one can arrive while the other is lost.
            var key = (talk.MessageId, talk.Link + "/" + talk.Via);
            if (talk.AidPayload is { } content) contents[talk.MessageId] = content;
            else if (contents.TryGetValue(talk.MessageId, out string? before)) talk = talk with { AidPayload = before };
            if (!known.TryGetValue(key, out var row))
            {
                known[key] = row = new() { Talk = talk, T = e.T };
                rows.Add(row);
                if (talk.Exchange is { } x) (requests.TryGetValue(x, out var list) ? list : requests[x] = []).Add(row);
            }
            if (talk.At is { } at && talk.State == "delivered") { row.Got.Add(at); row.Missed.Remove(at); row.LatencyMs ??= talk.LatencyMs; }
            else if (talk.At is { } missed && talk.State == "lost") { if (!row.Got.Contains(missed)) row.Missed.Add(missed); }
            if (talk.State == "relayed") row.Relay = talk.At;
            row.State = row.Got.Count > 0 ? "delivered" : row.Relay is not null ? "relayed" : talk.State;
            row.Verdict = talk.Verdict;
            // An order or a request for help is taken or refused at the moment when the answer arrives.
            if (talk is { State: "delivered", Verdict: { } said, Exchange: { } about, Type: "FleetCommandResult" or "AidAnswer" })
                foreach (var asked in requests[about].Where(q => q.Talk.From == talk.To)) (asked.State, asked.Verdict) = (said == "accepted" ? "accepted" : "refused", said);
            // In a rescue several vehicles answer one call. What counts is the word of the one that was given the work.
            if (talk is { State: "delivered", Verdict: { } answered, Exchange: { } work, Type: "SupportAnswer" })
                foreach (var asked in requests[work].Where(q => q.Talk.Type == "SupportAward" && q.Talk.From == talk.To && q.Talk.To == talk.From)) (asked.State, asked.Verdict) = (answered == "accepted" ? "accepted" : "refused", answered);
        }
        var shown = new List<FleetTalkRow>();
        for (int i = rows.Count - 1; i >= 0 && shown.Count < Longest; i--)
        {
            var t = rows[i].Talk;
            if (sender.Length > 0 && t.From != sender || receiver.Length > 0 && t.To != receiver &&
                !rows[i].Got.Contains(receiver) && !rows[i].Missed.Contains(receiver) ||
                type.Length > 0 && t.Type != type || exchange is not null && t.Exchange != exchange) continue;
            if (channel.Length > 0 && t.Link != channel) continue;
            if (who.Length > 0 && t.From != who && t.To != who && t.Via != who && !rows[i].Got.Contains(who)) continue;
            shown.Add(Row(rows[i], scene, text));
        }
        return shown;
    }

    private static FleetTalkRow Row(Entry e, FleetSceneV1 scene, Localizer text)
    {
        var t = e.Talk;
        string Name(string id) => scene.Vehicles.FirstOrDefault(v => v.Id == id)?.Name ?? id switch { "GROUND" => text["fleet.source.operation"], "BROADCAST" => text["fleet.talk.everybody"], "" => "—", _ => id.Replace("contact:ais-", "") };
        string about = Said(t.About, text), kind = text.Find("fleet.talk.type." + t.Type) ?? t.Type;
        // An answer that says no reads differently from one that says yes.
        string? verdict = t.Verdict is null or "accepted" ? null : Reason(t.Verdict, text);
        string words = verdict is not null && text.Find($"fleet.talk.say.{t.Type}.no") is { } no ? string.Format(CultureInfo.InvariantCulture, no, about, verdict)
            : text.Find("fleet.talk.say." + t.Type) is { } yes ? string.Format(CultureInfo.InvariantCulture, yes, about, verdict ?? "") : about;
        if (t.Type == "AidAnswer" && t.Verdict == "accepted" && t.About.Length > 0)
            words += " · " + text.Format("fleet.talk.eta", t.About);
        if (ReliefText.Words(t, scene, text) is { } told) words = told;
        else if (ReliefText.IsRescue(t.Type)) words = ReliefText.Call(t.About, scene, text) ?? t.About;
        string Because(string code) => scene.Basin is null ? Reason(code, text) : ReliefText.Reason(code, scene, text);
        string state = e.State == "relayed" ? text.Format("fleet.talk.state.relayed", Name(e.Relay!)) : text["fleet.talk.state." + e.State];
        if (e.State == "refused" && e.Verdict is { } why) state += ": " + Because(why);
        if (e.LatencyMs is { } ms && e.State == "delivered") state += FormattableString.Invariant($" · {ms / 1000:F1} s");
        if (t.To == "BROADCAST" && !e.Old && e.Got.Count + e.Missed.Count > 0)
            state = (e.Got.Count > 0 ? text.Format("fleet.talk.got", string.Join(", ", e.Got.Select(Name))) : "") + (e.Missed.Count > 0 ? (e.Got.Count > 0 ? " · " : "") + text.Format("fleet.talk.missed", string.Join(", ", e.Missed.Select(Name))) : "");
        var tone = e.State switch
        {
            "accepted" => FleetTalkTone.Good, "delivered" => e.Missed.Count > 0 && t.To == "BROADCAST" ? FleetTalkTone.Waiting : FleetTalkTone.Good,
            "queued" or "sent" or "superseded" or "relayed" => FleetTalkTone.Waiting, "unknown" => FleetTalkTone.Neutral, _ => FleetTalkTone.Bad
        };
        int vehicle = Array.FindIndex(scene.Vehicles, v => v.Id == t.From);
        string from = Name(t.From) + (t.Via is { } via ? $" ({Name(via)})" : "");
        string tip = string.Join('\n', new[] { t.Type, t.MessageId, t.Exchange, t.WireBytes is { } bytes ? $"{bytes} B" : null, e.Verdict, t.AidPayload }.Where(s => !string.IsNullOrEmpty(s)));
        return new($"{t.MessageId}/{t.Link}/{t.Via}/{(e.Old ? $"{e.T}/{t.Type}/{t.Sequence}" : "")}", e.T, FleetViewModel.Clock(e.T), from, Name(t.To), t.Link.Length > 0 ? text.Find("fleet.talk.link." + t.Link) ?? t.Link : "—", kind,
            t.Sequence is { } n ? "#" + n.ToString(CultureInfo.InvariantCulture) : "", words, state, tone, tip, vehicle >= 0 ? FleetSceneBuilder.ColorOf(vehicle) : "#93A1B1") { MessageType = t.Type, Exchange = t.Exchange, MessageId = t.MessageId };
    }

    private static string Said(string about, Localizer text) => string.Join(' ', about.Split(' ').Select(w => w.Contains(':') ? FleetViewModel.TaskName(w, text) : text.Find("fleet.talk.word." + w) ?? text.Find("fleet.activity." + w) ?? w));

    private static string Reason(string code, Localizer text)
    {
        string[] parts = code.Split(' ', 2);
        string head = text.Find("fleet.talk.why." + parts[0]) ?? (parts[0].StartsWith("ENERGY_", StringComparison.Ordinal) ? text["fleet.talk.why.ENERGY"] : text.Find("fleet.outcome." + parts[0]) ?? parts[0]);
        return parts.Length < 2 ? head : $"{head} ({Said(parts[1], text)})";
    }

    /// <summary>What records from before the message steps tell: notes of a vehicle. They do not say whether a message arrived.</summary>
    private static FleetTalkV1? Older(FleetEventV1 e)
    {
        string[] p = e.Text.Split(' ');
        if (e.Kind == "vehicle" && p is ["acoustic", _, var peer, var number] && long.TryParse(number, out long n))
            return p[1] switch
            {
                "ask" => new("", "TrackQuery", e.Source, peer, "acoustic", "unknown", "") { Sequence = n },
                "answer" => new("", "TrackAnswer", e.Source, peer, "acoustic", "unknown", "") { Sequence = n },
                "received" or "superseded" => new("", "TrackAnswer", peer, e.Source, "acoustic", p[1] == "received" ? "accepted" : "superseded", "") { Sequence = n },
                "expired" => new("", "TrackQuery", e.Source, peer, "acoustic", "expired", "") { Sequence = n },
                _ => null
            };
        if (e.Kind == "vehicle" && p is ["position", "fix", "from", var by, ..]) return new("", "NavigationFix", by.TrimEnd(':'), e.Source, "acoustic", e.Text.Contains(": accepted", StringComparison.Ordinal) ? "accepted" : "refused", "") { Verdict = p.ElementAtOrDefault(4) };
        if (e.Kind == "vehicle" && p is ["order", var task, var r, ..] && r.StartsWith('r') && long.TryParse(r[1..].TrimEnd(':'), out long revision))
        {
            int at = e.Text.IndexOf("refused, ", StringComparison.Ordinal);
            return new("", "FleetCommand", "GROUND", e.Source, "", at < 0 ? "accepted" : "refused", task) { Sequence = revision, Verdict = at < 0 ? "accepted" : e.Text[(at + 9)..] };
        }
        return null;
    }
}
