using Hydronom.Core.Communication;
using Hydronom.Core.Fleet;

namespace Hydronom.Runtime.Fleet;

public sealed partial class FleetVehicleAgent
{
    // ---- Orders on their way into the water ----
    // An order for a submerged vehicle takes two hops. When the second one loses it, the station learns of it only by silence and sends it over both hops again.
    // The relay has the order in its hands, so it repeats it on the hop that lost it, until it hears the answer.

    /// <summary>An answer takes about two seconds under water. The pause leaves room for it and for the position fixes between them.</summary>
    private const double RepeatOrderS = 7;
    private const int MostOrderRepeats = 3;

    private readonly Dictionary<string, (HydronomEnvelope Order, string Link, int Repeats, double LastS)> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HydronomEnvelope> _answersHeard = new(StringComparer.Ordinal);

    /// <summary>True when the order needs no way into the water any more, because its answer is known here.</summary>
    private bool AnswersFor(HydronomEnvelope envelope, string arrivedOn)
    {
        if (envelope.Payload is not FleetCommand c || arrivedOn == "acoustic" || !_answersHeard.TryGetValue(c.CommandId, out var answer)) return false;
        // The answer was lost on its way to the station, not the order.
        Forward(answer with { MessageId = $"{answer.MessageId}+{++_messageNumber}" }, [arrivedOn]);
        return true;
    }

    private void Hold(HydronomEnvelope envelope, string link)
    {
        if (link != "acoustic" || envelope.Payload is not FleetCommand c) return;
        // A later word about the same task makes the earlier one void. It must not come after it.
        string task = c.Args.GetValueOrDefault("missionId") ?? "";
        foreach (string old in _held.Where(h => h.Key != c.CommandId && h.Value.Order.TargetNodeId == envelope.TargetNodeId && ((FleetCommand)h.Value.Order.Payload!).Args.GetValueOrDefault("missionId") == task).Select(h => h.Key).ToArray()) _held.Remove(old);
        _held[c.CommandId] = (envelope, link, 0, Now);
    }

    private void HearAnswer(HydronomEnvelope envelope, string arrivedOn)
    {
        if (arrivedOn != "acoustic" || envelope.Payload is not FleetCommandResult r) return;
        _held.Remove(r.CommandId);
        _answersHeard[r.CommandId] = envelope;
    }

    private void RepeatOrders()
    {
        foreach (var (id, h) in _held.Where(h => Now - h.Value.LastS >= RepeatOrderS).ToArray())
        {
            if (!Relays || h.Repeats >= MostOrderRepeats || ((FleetCommand)h.Order.Payload!).IsExpired(new DateTimeOffset(_body.NowUtc, TimeSpan.Zero))) { _held.Remove(id); continue; }
            if (!LinksNow.Contains(h.Link)) continue;
            _held[id] = h with { Repeats = h.Repeats + 1, LastS = Now };
            Forward(h.Order with { MessageId = $"{h.Order.MessageId}+{h.Repeats + 1}" }, [h.Link]);
        }
    }
}
