using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>Observed conversation deliveries only. A silent route has no inferred health.</summary>
public static class FleetTraffic
{
    public static string[] Routes(IReadOnlyList<FleetEventV1> events, int until, double now)
    {
        var edges = new Dictionary<(string From, string To, string Link), (int Ok, int Lost, double? Last, double? Ms)>();
        for (int i = until - 1; i >= Math.Max(0, until - 2048); i--)
        {
            var e = events[i];
            if (e.T < now - 120) break;
            if (e.T > now || e.Talk is not { At: { } receiver, State: "lost" or "unreachable" or "delivered" } t) continue;
            var key = (t.Via ?? t.From, receiver, t.Link);
            var edge = edges.GetValueOrDefault(key);
            if (t.State == "delivered")
            {
                edge.Ok++;
                if (edge.Last is null) (edge.Last, edge.Ms) = (e.T, t.LatencyMs);
            }
            else edge.Lost++;
            edges[key] = edge;
        }
        return edges.Select(pair =>
        {
            var (k, v) = pair;
            string age = v.Last is { } at ? $"{now-at:F0}s" : "—";
            string latency = v.Ms is { } ms ? $"{ms:F0} ms" : "—";
            return $"{(v.Ok == 0 ? "×" : "●")} {k.From} → {k.To} · {k.Link} · ✓ {v.Ok} × {v.Lost} · {latency} · Δt {age}";
        }).Take(24).ToArray();
    }
}
