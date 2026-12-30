using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Fleet;

public sealed record TrafficEdge(string From, string To, string Link, bool Relay, int Delivered, int Lost,
    int Unreachable, long? ReceivedBytes, double? LastS, double? LatencyMs)
{
    public double? Loss => Delivered + Lost == 0 ? null : (double)Lost / (Delivered + Lost);
    public string Describe(double now)
    {
        string age = LastS is { } at ? $"{now-at:F1}s" : "—";
        string latency = LatencyMs is { } ms ? $"{ms:F0} ms" : "—";
        string bytes = ReceivedBytes is { } b ? $"{b} B" : "—";
        string loss = Loss is { } p ? $"{p:P1}" : "—";
        return $"{From} → {To} · {Link}{(Relay ? " ↪" : "")} · ✓ {Delivered} × {Lost} ⊘ {Unreachable} · {loss} · {latency} · Δt {age} · {bytes}";
    }
}

/// <summary>Conversation samples only. Unreachable is distinct from packet loss.</summary>
public static class FleetTraffic
{
    public static TrafficEdge[] Edges(IReadOnlyList<FleetEventV1> events, int until, double now)
    {
        var edges = new Dictionary<(string, string, string, bool), TrafficEdge>();
        for (int i = Math.Min(until, events.Count) - 1; i >= Math.Max(0, until - 2048); i--)
        {
            var e = events[i];
            if (e.T < now - 120) break;
            if (e.T > now || e.Talk is not { At: { } receiver, State: "lost" or "unreachable" or "delivered" } t) continue;
            var key = (t.Via ?? t.From, receiver, t.Link, t.Via is not null);
            var row = edges.GetValueOrDefault(key) ?? new TrafficEdge(key.Item1, receiver, t.Link, key.Item4, 0, 0, 0, 0, null, null);
            edges[key] = t.State switch
            {
                "delivered" => row with { Delivered = row.Delivered + 1, ReceivedBytes = row.ReceivedBytes + t.WireBytes,
                    LatencyMs = row.LastS is null ? t.LatencyMs : row.LatencyMs, LastS = row.LastS ?? e.T },
                "lost" => row with { Lost = row.Lost + 1 },
                _ => row with { Unreachable = row.Unreachable + 1 }
            };
        }
        return edges.Values.Take(48).ToArray();
    }

    public static string[] Routes(IReadOnlyList<FleetEventV1> events, int until, double now) =>
        [.. Edges(events, until, now).Select(e => e.Describe(now))];
}
