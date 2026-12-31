using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

public sealed record FleetFrame(string From, string To, string Link, int Priority, int Bytes, string Text, double SentS, string MessageId, string Type);
public sealed record FleetDelivery(FleetFrame Frame, string Receiver, double AtS, bool Duplicate);

public sealed class FleetChannelStats
{
    public long Offered, Transmitted, Delivered, Lost, OutOfRange, Duplicates, QueueDrops, OutOfOrder;
    public readonly Dictionary<string, List<double>> LatencyS = [];
    public long BytesSent;
}

/// <summary>
/// The air and the water between the nodes. Every frame occupies the sender's transmitter for its real length, travels at the speed of the medium,
/// may be lost, doubled or overtaken, and is heard by every node in range with the same kind of link. Nobody is told that a frame was lost.
/// </summary>
public sealed class FleetChannel(IReadOnlyDictionary<string, FleetLinkSpec> links, int seed)
{
    private const int QueueLimit = 40;
    private readonly int _seed = seed;
    private readonly Random _random = new(seed);
    public bool PairedNoise { get; init; }

    // A common random field indexed by transmission slot, route and message family.
    // Changing traffic still changes queueing, but cannot shift the next unrelated draw.
    private Random Noise(FleetFrame frame, string receiver, double start)
    {
        if (!PairedNoise) return _random;
        int key = _seed;
        foreach (char c in $"{frame.From}/{receiver}/{frame.Link}/{frame.Type}")
            key = unchecked(key * 31 + c);
        return new Random(unchecked(key * 31 + (int)Math.Round(start * 1000)));
    }
    private readonly Dictionary<string, (Vec3 Position, string[] Links)> _nodes = [];
    private readonly HashSet<string> _sendOnly = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), (double FreeAt, List<FleetFrame> Queue)> _senders = [];
    private readonly List<FleetDelivery> _air = [];
    private readonly Dictionary<(string, string, string), double> _lastSent = [];
    private double _now;

    public FleetChannelStats Stats { get; } = new();
    /// <summary>Extra loss (0..1) on a link kind, or on "link/node" for one node. 1 is an outage.</summary>
    public Dictionary<string, double> Disturbance { get; } = [];
    /// <summary>Share of its range that a node with a damaged antenna has left. It weakens what the node sends and what it hears.</summary>
    public Dictionary<string, double> RangeShare { get; } = [];
    public Action<string, FleetFrame, string?>? Trace { get; set; }
    /// <summary>Loss in dB that the land between two antennas adds. Null for open water.</summary>
    public Func<Vec3, Vec3, double>? LandLossDb { get; set; }

    /// <param name="listens">False for a station that only transmits, such as the beacon of a boat.</param>
    public void Place(string node, Vec3 position, string[] nodeLinks, bool listens = true)
    {
        _nodes[node] = (position, nodeLinks);
        if (!listens) _sendOnly.Add(node);
    }

    // The antenna sits on top of the hull, the transducer below it. A splash must not switch them each tick.
    private static bool Wet(FleetLinkSpec link, double z) => link.Medium == "water" ? z < 0.3 : z > -0.35;

    public bool CanUse(string node, string link) => _nodes.TryGetValue(node, out var n) && n.Links.Contains(link) && Wet(links[link], n.Position.Z);

    public void Send(FleetFrame frame)
    {
        Stats.Offered++;
        if (!CanUse(frame.From, frame.Link)) { Stats.OutOfRange++; Trace?.Invoke("no-link", frame, null); return; }
        Trace?.Invoke("queued", frame, null);
        var key = (frame.From, frame.Link);
        if (!_senders.TryGetValue(key, out var s)) _senders[key] = s = (0, []);
        s.Queue.Add(frame);
        if (s.Queue.Count > QueueLimit)
        {
            // The least urgent and oldest frame makes room.
            var victim = s.Queue.OrderBy(f => f.Priority).ThenBy(f => f.SentS).First();
            s.Queue.Remove(victim);
            Stats.QueueDrops++;
            Trace?.Invoke("queue-drop", victim, null);
        }
    }

    /// <summary>Advances to a time and returns what arrives until then, in the order of arrival.</summary>
    public IReadOnlyList<FleetDelivery> Advance(double now)
    {
        foreach (var key in _senders.Keys.OrderBy(k => k.Item1, StringComparer.Ordinal).ThenBy(k => k.Item2, StringComparer.Ordinal).ToArray())
        {
            var (free, queue) = _senders[key];
            free = Math.Max(free, _now);
            while (queue.Count > 0 && free <= now)
            {
                var next = queue.OrderByDescending(f => f.Priority).ThenBy(f => f.SentS).First();
                queue.Remove(next);
                free = Transmit(next, Math.Max(free, next.SentS));
            }
            _senders[key] = (free, queue);
        }
        _now = now;
        var due = _air.Where(d => d.AtS <= now).OrderBy(d => d.AtS).ThenBy(d => d.Frame.MessageId, StringComparer.Ordinal).ThenBy(d => d.Receiver, StringComparer.Ordinal).ToArray();
        if (due.Length == 0) return due;
        _air.RemoveAll(d => d.AtS <= now);
        foreach (var d in due)
        {
            if (d.Duplicate) { Stats.Duplicates++; continue; }
            Stats.Delivered++;
            var order = (d.Frame.From, d.Receiver, d.Frame.Link);
            if (_lastSent.TryGetValue(order, out double last) && last > d.Frame.SentS) Stats.OutOfOrder++;
            _lastSent[order] = Math.Max(last, d.Frame.SentS);
            if (!Stats.LatencyS.TryGetValue(d.Frame.Link, out var l)) Stats.LatencyS[d.Frame.Link] = l = [];
            l.Add(d.AtS - d.Frame.SentS);
        }
        return due;
    }

    private double Transmit(FleetFrame frame, double start)
    {
        var link = links[frame.Link];
        double end = start + frame.Bytes * 8 / link.BitsPerSecond;
        Stats.Transmitted++;
        Trace?.Invoke("sent", frame, null);
        Stats.BytesSent += frame.Bytes;
        var from = _nodes[frame.From].Position;
        foreach (var (id, node) in _nodes.Where(n => !_sendOnly.Contains(n.Key)).OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            if (id == frame.From) continue;
            if (!CanUse(id, frame.Link)) { if (id == frame.To) Trace?.Invoke("unreachable", frame, id); continue; }
            double d = (node.Position - from).Length;
            double extra = Math.Max(Disturbance.GetValueOrDefault(frame.Link), Math.Max(Disturbance.GetValueOrDefault($"{frame.Link}/{id}"), Disturbance.GetValueOrDefault($"{frame.Link}/{frame.From}")));
            // Loss grows with the fourth power of the distance and is total at the edge of the range.
            // The same law takes the dB of a ridge as a longer way: forty of them are ten times the distance.
            double far = link.Medium == "air" && LandLossDb is { } land ? d * Math.Pow(10, land(from, node.Position) / 40) : d;
            if (link.Medium == "air") far /= Math.Clamp(Math.Min(RangeShare.GetValueOrDefault(id, 1), RangeShare.GetValueOrDefault(frame.From, 1)), 0.01, 1);
            double loss = 1 - (1 - link.BaseLoss) * (1 - Math.Min(1, Math.Pow(far / link.RangeM, 4))) * (1 - extra);
            var noise = Noise(frame, id, start);
            bool lost = noise.NextDouble() < loss, twice = noise.NextDouble() < link.DuplicateShare;
            double jitter = -Math.Log(1 - noise.NextDouble()) * link.JitterS, again = 0.2 + noise.NextDouble() * 1.5;
            if (lost)
            {
                if (id == frame.To || frame.To == "BROADCAST") { Stats.Lost++; Trace?.Invoke("lost", frame, id); }
                continue;
            }
            double at = end + d / link.PropagationMps + link.BaseLatencyS + jitter;
            _air.Add(new(frame, id, at, false));
            if (twice) _air.Add(new(frame, id, at + again, true));
        }
        return end;
    }
}
