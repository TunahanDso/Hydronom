using System.Globalization;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;

namespace Hydronom.GroundStation.Operations;

/// <summary>How much the vehicles do together. The world, the vehicles and the calls are the same in each mode.</summary>
public enum ReliefMode
{
    /// <summary>Each call goes to one carrier that has to find the place alone. What a vehicle learns stays with it.</summary>
    Independent,
    /// <summary>Sights, blocked roads and measured passages are told to all, and the station divides search and delivery.</summary>
    Sharing,
    /// <summary>The vehicles also ask each other for support and pass messages on.</summary>
    Support,
    /// <summary>The aircraft may also take energy from the boat with the deck.</summary>
    Energy
}

/// <summary>A call for help as it reaches the station. Nobody knows yet whether it is true.</summary>
/// <param name="Adrift">The caller says that it is on the water and drifts.</param>
public sealed record ReliefCall(string Id, double X, double Y, double StdM, string Text, int People, double Urgency, bool Adrift = false);

/// <summary>A place on the river that the chart marks as doubtful. A boat may only pass when somebody measured a gap.</summary>
public sealed record DoubtfulPassage(string Id, string Name, double X, double Y, double AlongX, double AlongY, double HalfWidthM);

public sealed record ReliefPlan(string OperationId, ReliefMode Mode, string[] Vehicles, IReadOnlyDictionary<string, Vec3> Homes, double NominalS, double MaxS, SurveyArea[] Areas, DoubtfulPassage[] Passages)
{
    /// <summary>The station keeps its people out for at least this long, because calls may still come.</summary>
    public double WatchS { get; init; } = 1800;
    /// <summary>Mean current of the river at a place, from its chart. It says where something that drifts may be by now. Null: nobody knows it.</summary>
    public Func<double, double, (double East, double North)>? Current { get; init; }
    /// <summary>Time that everybody needs to come home before the end.</summary>
    public double RecallBeforeEndS { get; init; } = 700;
}

/// <summary>
/// Leads the rescue in the basin. It starts with nothing but the map and hears of people by calls and by what the vehicles see. From what is missing about each
/// case follows what is asked for: a place that is only roughly known has to be searched, a known one needs somebody who can carry supplies there. Who does it
/// is decided by the offers of the vehicles. No step of the story is laid down here.
/// </summary>
public sealed class ReliefOperation : IFleetOperation
{
    private const double KnownPlaceM = 14, SearchPatienceS = 200, QuietS = 240, LostS = 300;

    private sealed class Casualty
    {
        public required OperationCandidate Shown;
        public ReliefCall? Call;
        public double X, Y, StdM, Urgency, SinceS;
        public string? PersonId;
        public bool Located, Closed;
        public double? NoSearcherSinceS;
        public int Refuted, Searches;
        public double ToldWay;
        /// <summary>Where somebody who called from the water lies still, and since when they were seen there.</summary>
        public double RestX, RestY, RestFromS = double.NaN;
        public bool Aground;
        /// <summary>Tracks that were this one before the river carried it out of their reach.</summary>
        public readonly HashSet<string> Was = new(StringComparer.Ordinal);
        /// <summary>What a search found belongs to somebody else who called. This one is still to be looked for.</summary>
        public bool Again;
        /// <summary>The last word of a carrier that was already used.</summary>
        public Dictionary<string, string>? Used;
    }

    private readonly ReliefPlan _plan;
    private readonly DateTime _epoch;
    private readonly string _me;
    private readonly SupportDesk _desk;
    private readonly PersonTracker _people = new();
    private readonly List<Casualty> _cases = [];
    private readonly List<OperationTask> _tasks = [];
    private readonly List<OperationCandidate> _candidates = [];
    private readonly List<OperationEvent> _events = [], _newEvents = [];
    private readonly List<HydronomEnvelope> _out = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal), _lost = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double At, FleetHeartbeat Beat)> _heard = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WayNotice> _ways = new(StringComparer.Ordinal);
    private double _now, _lastTick = double.NegativeInfinity, _busyS;
    private long _messages;
    private int _found, _doubles;
    private bool _recalled;

    public ReliefOperation(ReliefPlan plan, DateTime epochUtc, string groundId = "GROUND")
    {
        (_plan, _epoch, _me) = (plan, epochUtc, groundId);
        _desk = new(groundId) { Changed = Show };
    }

    public string Phase { get; private set; } = "Initialization";
    public bool Finished { get; private set; }
    public string Outcome { get; private set; } = "Running";
    public IReadOnlyList<OperationTask> Tasks => _tasks;
    public IReadOnlyList<OperationCandidate> Candidates => _candidates;
    public IReadOnlyList<OperationEvent> Events => _events;
    public IReadOnlyList<SupportCase> Supports => _desk.Cases;
    public int Reassignments => _desk.Reassignments;
    public int Refusals { get; private set; }
    public int DuplicateOwnershipCount => 0; // One case has one holder by construction; the referee checks the vehicles themselves.
    public long StationDuplicates => _doubles + _people.Doubles;
    public long StationExpired => 0;

    private DateTime Utc => _epoch.AddSeconds(_now);
    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static double Read(Dictionary<string, string>? r, string key, double otherwise) => double.TryParse(r?.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : otherwise;

    private void Tell(string kind, string subject, string text)
    {
        var e = new OperationEvent(Math.Round(_now, 2), kind, subject, text);
        _events.Add(e);
        _newEvents.Add(e);
    }

    private void Enter(string phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        Tell("phase", phase, "");
    }

    private void Send(string to, object payload, MessagePriority priority) => _out.Add(FleetWire.Envelope(_me, to, payload, Utc, priority, $"{_plan.OperationId}-{++_messages}"));

    public (HydronomEnvelope[] Messages, OperationEvent[] Events) Drain()
    {
        foreach (var (to, message) in _desk.Drain()) Send(to, message, message is SupportCall ? MessagePriority.Normal : MessagePriority.High);
        var r = (_out.ToArray(), _newEvents.ToArray());
        _out.Clear();
        _newEvents.Clear();
        return r;
    }

    // ---- What the station hears ----

    /// <summary>Somebody called. The station writes it down as a case and nothing more.</summary>
    public void Take(ReliefCall call, double now)
    {
        _now = now;
        Tell("call", call.Id, $"({N(call.X)},{N(call.Y)}) ±{N(call.StdM)} m, {call.People} kişi, aciliyet {N(call.Urgency)}: {call.Text}");
        var known = _cases.Find(c => !c.Closed && c.Call is null && Far(c, call.X, call.Y) < 2 * call.StdM);
        if (known is not null) { known.Call = call; known.Urgency = Math.Max(known.Urgency, call.Urgency); Tell("call-known", call.Id, $"belongs to {known.Shown.Id}"); return; }
        var (x, y) = Stated(call);
        Add(call.Id, call, x, y, call.StdM, call.Urgency, "call");
    }

    /// <summary>A caller is some tens of meters wrong. Who drifts is on the river all the same, so a place on the bank cannot be right.</summary>
    private (double X, double Y) Stated(ReliefCall call) => call.Adrift ? OnTheRiver(call.X, call.Y, call.StdM) : (call.X, call.Y);

    /// <summary>The likeliest place on moving water for somebody who is said to be here. The same place when the chart has no current near it.</summary>
    private (double X, double Y) OnTheRiver(double x, double y, double stdM)
    {
        if (_plan.Current is not { } river) return (x, y);
        double Pace(double px, double py) { var (east, north) = river(px, py); return Math.Sqrt(east * east + north * north); }
        if (Pace(x, y) > MovesMps) return (x, y);
        double std = Math.Max(10, stdM), step = std / 8, most = 0;
        var best = (x, y);
        for (int j = -32; j <= 32; j++)
            for (int i = -32; i <= 32; i++)
            {
                double dx = i * step, dy = j * step, pace = Pace(x + dx, y + dy), w = pace * Math.Exp(-(dx * dx + dy * dy) / (2 * std * std));
                if (pace > MovesMps && w > most) (most, best) = (w, (x + dx, y + dy));
            }
        return best;
    }

    /// <summary>Slower than this is the edge of the river and not its stream.</summary>
    private const double MovesMps = 0.1;

    public void Read(BasinBulletin bulletin, double now)
    {
        _now = now;
        Send("BROADCAST", bulletin, MessagePriority.Normal);
    }

    private static double Far(Casualty c, double x, double y) => Math.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y));

    private Casualty Add(string id, ReliefCall? call, double x, double y, double std, double urgency, string by)
    {
        var shown = new OperationCandidate { Id = id, Position = new(x, y, 0), StdM = std, FirstSeenBy = by, FirstSeenS = _now, Confidence = 0.5, Status = "Called" };
        _candidates.Add(shown);
        var c = new Casualty { Shown = shown, Call = call, X = x, Y = y, StdM = std, Urgency = urgency, SinceS = _now };
        _cases.Add(c);
        _busyS = _now;
        return c;
    }

    private readonly Dictionary<string, (double AtS, Vec3 P)> _places = new(StringComparer.Ordinal);
    private const double SilentS = 45;

    /// <summary>A vehicle at work that is not heard any more is behind a mountain or in trouble. From high above it the aircraft hears both sides and passes the words on.</summary>
    private void AskForRelay()
    {
        foreach (var (id, (at, p)) in _places)
        {
            if (_now - at is < SilentS or > LostS || _heard.TryGetValue(id, out var h) && _now - h.At < SilentS) continue;
            if (!_desk.Cases.Any(c => c.Helper == id && c.IsHeld && c.Call.Kind is "deliver" or "return")) continue;
            if (_desk.Find("role-" + id) is { } before && (before.IsOpen || _now - (before.EndedS ?? 0) < 120)) continue;
            _desk.Open(_now, new($"role-{id}", 0, _me, "relay", Math.Round(p.X, 1), Math.Round(p.Y, 1), 0, 60, 0.65, 0, _now + 240) { With = new() { ["vehicle"] = id } });
        }
    }

    public void Receive(HydronomEnvelope envelope, double now)
    {
        _now = now;
        if (!_seen.Add(envelope.MessageId)) { _doubles++; return; }
        string from = envelope.SourceNodeId;
        switch (envelope.Payload)
        {
            case FleetHeartbeat h:
                if (_lost.Remove(from)) Tell("reconnected", from, "");
                _heard[from] = (now, h);
                break;
            case SupportOffer o when envelope.TargetNodeId == _me:
                if (!o.Possible) Refusals++;
                Tell(o.Possible ? "offer" : "refusal", o.CallId, o.Possible ? $"{o.Helper}: {N(o.ArrivesInS)} s, {N(o.EnergyWh)} Wh, {N(o.ReserveAfterWh)} Wh left, confidence {N(o.Confidence)}" : $"{o.Helper}: {o.Reason}");
                _desk.Receive(now, o);
                break;
            case SupportAnswer or SupportUpdate when envelope.TargetNodeId == _me: _desk.Receive(now, envelope.Payload); break;
            case VehicleTrack t: _places[from] = (now, t.At(now)); break;
            case PersonReport p when _plan.Mode != ReliefMode.Independent: _people.Add(p, "kisi"); break;
            case WayNotice w when _plan.Mode != ReliefMode.Independent:
                if (_ways.TryAdd(w.NoticeId, w)) Tell("way", w.NoticeId, $"{w.Kind} for {w.For} at ({N(w.X)},{N(w.Y)}), seen by {w.SeenBy}");
                break;
        }
    }

    // ---- What follows from it ----

    public void Tick(double now)
    {
        _now = now;
        if (Finished || now - _lastTick < 1 - 1e-6) return;
        _lastTick = now;
        if (Phase == "Initialization")
        {
            if (_heard.Count < _plan.Vehicles.Length && now < 30) return;
            Enter("Response");
            foreach (var a in _plan.Areas)
                _desk.Open(now, new($"tara-{a.Id}", 0, _me, "sweep", a.X, a.Y, 0, 0, 0.25, 0, _plan.MaxS - _plan.RecallBeforeEndS - 200) { With = new() { ["width"] = N(a.WidthM), ["height"] = N(a.HeightM) } });
            foreach (var p in _plan.Passages)
                _desk.Open(now, new($"olc-{p.Id}", 0, _me, "sound", p.X, p.Y, 0, 0, 0.6, 0, _plan.MaxS - _plan.RecallBeforeEndS - 400)
                { With = new() { ["alongX"] = p.AlongX.ToString("0.####", CultureInfo.InvariantCulture), ["alongY"] = p.AlongY.ToString("0.####", CultureInfo.InvariantCulture), ["half"] = N(p.HalfWidthM), ["passage"] = p.Id } });
        }
        foreach (string id in _plan.Vehicles)
            if (now - (_heard.TryGetValue(id, out var h) ? h.At : 0) > LostS && _lost.Add(id)) Tell("lost", id, $"not heard for {LostS} s");
        foreach (var c in _cases)
        {
            if (c.Call is not { Adrift: true } || c.Closed && c.Shown.Status != "Served") continue;
            Ground(c);
            if (c.Located && SeenAgo(c) < 12) continue;
            Drift(c);
            // Seen once, but the river has carried it on since. Beyond this doubt somebody has to look for it again before a boat finds it.
            if (!c.Closed && c.Located && c.StdM > 35 && _desk.Find("ulastir-" + c.Shown.Id) is not { IsHeld: true }) (c.Located, c.Again, c.Searches) = (false, true, Math.Min(c.Searches, 1));
        }
        Match();
        foreach (var c in _cases) if (!c.Closed && !_recalled) Need(c);
        if (_plan.Mode is ReliefMode.Support or ReliefMode.Energy && !_recalled) AskForRelay();
        if (_plan.Mode != ReliefMode.Independent && Every(ref _toldWays, 60)) foreach (var w in _ways.Values) Send("BROADCAST", w, MessagePriority.Normal);
        _desk.Tick(now);
        End();
    }

    private double _toldWays;
    private bool Every(ref double last, double s) { if (_now - last < s) return false; last = _now; return true; }

    /// <summary>What the vehicles saw goes to the call that it fits, or is a new case.</summary>
    private void Match()
    {
        foreach (var p in _people.People)
        {
            var (x, y) = p.At(_now);
            var held = _cases.Where(c => c.PersonId is { } id && _people.Resolve(id) == p.Id).ToArray();
            // Two calls that were given two tracks of one person: the one who was called for nearer to there keeps them, the other is looked for again.
            foreach (var other in held.Length < 2 ? [] : held.OrderBy(c => c.Shown.Status == "Served" ? 0 : 1).ThenBy(c => c.Call is { } q ? Math.Sqrt(Math.Pow(q.X - x, 2) + Math.Pow(q.Y - y, 2)) / q.StdM : 9).Skip(1))
                Mistaken(other, held[0].Shown.Id);
            var own = _cases.Find(c => c.PersonId is { } id && _people.Resolve(id) == p.Id);
            if (own is not null) own.PersonId = p.Id;
            if (own is null)
            {
                if (p.LogOdds < PersonTracker.Likely || _cases.Exists(c => c.Was.Contains(p.Id))) continue;
                // On the water, where the river has carried somebody who was seen before: the same one, also after the hand-over.
                if (_plan.Current is { } river && river(x, y) is var flow && Math.Abs(flow.East) + Math.Abs(flow.North) > 0.03 &&
                    _cases.Find(c => c.Call is { Adrift: true } && c.PersonId is not null && SeenAgo(c) > 12 && Far(c, x, y) < 2.5 * c.StdM + 25) is { } drifter)
                {
                    Tell("case-followed", drifter.Shown.Id, $"seen again at ({N(x)},{N(y)}), {N(Far(drifter, x, y))} m from where the river should have it");
                    drifter.Was.Add(_people.Resolve(drifter.PersonId!));
                    drifter.PersonId = p.Id;
                    (drifter.X, drifter.Y, drifter.StdM) = (x, y, p.StdAt(_now));
                    continue;
                }
                if (_cases.Exists(c => c.PersonId is not null && Far(c, x, y) < 6 + 2 * p.StdAt(_now))) continue; // Beside somebody who is known: it will turn out to be the same one.
                own = _cases.Where(c => c.PersonId is null && (!c.Closed || c.Shown.Status == "NothingThere") && Far(c, x, y) < 2.5 * c.StdM + 15).OrderBy(c => Far(c, x, y)).FirstOrDefault();
                // Two tracks of one person: the known one is as near as both doubts allow.
                if (own is null && _cases.Exists(c => c.PersonId is not null && Far(c, x, y) < 12 + 2 * p.StdAt(_now))) continue;
                own ??= Add($"bulunan-{++_found}", null, x, y, p.StdM, 0.8, p.SeenBy.First());
                if (own.Closed) Tell("case-again", own.Shown.Id, $"{p.Id} was seen there after all");
                (own.PersonId, own.Closed) = (p.Id, false);
                Tell("located", own.Shown.Id, $"at ({N(x)},{N(y)}) ±{N(p.StdM)} m by {string.Join(", ", p.SeenBy)}");
                _busyS = _now;
            }
            if (own.Closed) continue;
            if (own.Call is { Adrift: true } && own.Located && _now - p.AtS >= 12) continue; // The river says more about it now than the last look.
            if (p.LogOdds < 0) { Unsee(own, "looks speak against it"); continue; }
            (own.X, own.Y, own.StdM, own.Located) = (x, y, p.StdAt(_now), true);
            (own.Shown.Position, own.Shown.StdM, own.Shown.Confidence) = (new(x, y, 0), own.StdM, 1 / (1 + Math.Exp(-p.LogOdds)));
            if (own.Shown.Status is "Called" or "NothingThere") own.Shown.Status = "Located";
            if (p.Supplied) Close(own, "Served", "kits were handed over");
        }
    }

    private double SeenAgo(Casualty c) => c.PersonId is { } id && _people.People.FirstOrDefault(p => p.Id == _people.Resolve(id)) is { } p ? _now - p.AtS : double.PositiveInfinity;

    /// <summary>
    /// The river does not carry everybody on: a bank, a shoal or a wreck may hold them. Whoever was seen at the same place for a while, where the chart has a current, lies
    /// aground. Then the way of the river says nothing about them, and somebody on wheels may reach them too. One look that shows them moving ends it.
    /// </summary>
    private void Ground(Casualty c)
    {
        if (c.PersonId is not { } id || !c.Located || _plan.Current is not { } river || _people.People.FirstOrDefault(p => p.Id == _people.Resolve(id)) is not { } p) { (c.Aground, c.RestFromS) = (false, double.NaN); return; }
        if (_now - p.AtS > 3) return;
        if (p.Moves || double.IsNaN(c.RestFromS) || Math.Pow(p.X - c.RestX, 2) + Math.Pow(p.Y - c.RestY, 2) > 25)
        {
            if (c.Aground) Tell("adrift", c.Shown.Id, "the river carries them on");
            (c.RestX, c.RestY, c.RestFromS, c.Aground) = (p.X, p.Y, p.AtS, false);
            return;
        }
        var (east, north) = river(p.X, p.Y);
        if (c.Aground || p.AtS - c.RestFromS < 20 || Math.Sqrt(east * east + north * north) * (p.AtS - c.RestFromS) < 8) return;
        c.Aground = true;
        Tell("aground", c.Shown.Id, $"lies still at ({N(p.X)},{N(p.Y)}) for {N(p.AtS - c.RestFromS)} s");
    }

    private void Mistaken(Casualty c, string of)
    {
        if (c.Closed) { c.PersonId = null; return; }
        Tell("case-again", c.Shown.Id, $"what was found there is the person of {of}");
        (c.PersonId, c.Located, c.Again, c.Shown.Status) = (null, false, true, "Called");
        if (c.Call is { } call)
        {
            var (x, y) = Stated(call);
            (c.X, c.Y, c.StdM) = (x, y, call.StdM);
        }
        if (_desk.Find("ulastir-" + c.Shown.Id) is { IsOpen: true } s) _desk.Cancel(_now, s, "WRONG_PERSON");
        if (c.Call is { Adrift: true }) for (double t = c.SinceS; t < _now; t += 1) Drift(c);
    }

    /// <summary>Somebody without an engine goes where the river goes. The chart knows its mean current; what it does not know makes the place less certain.</summary>
    private void Drift(Casualty c)
    {
        if (_plan.Current is not { } river) return;
        // Aground they stay, but the water may rise and take them along.
        if (c.Aground) { c.StdM = Math.Min(150, c.StdM + 0.02); return; }
        // The line that the chart gives may end at a bank. The river goes on beside it.
        (c.X, c.Y) = OnTheRiver(c.X, c.Y, Math.Min(25, c.StdM));
        var (east, north) = river(c.X, c.Y);
        double pace = Math.Sqrt(east * east + north * north);
        (c.X, c.Y, c.StdM) = (c.X + east, c.Y + north, Math.Min(150, c.StdM + 0.25 * pace));
        if (!c.Closed) (c.Shown.Position, c.Shown.StdM) = (new(c.X, c.Y, 0), c.StdM); // The record of who was served names the place where the kit was handed over.
    }

    /// <summary>The line on which the river carries it, from behind to ahead of where it should be when somebody gets there.</summary>
    private string? Stream(Casualty c)
    {
        if (_plan.Current is not { } river || c.Call is not { Adrift: true } || c.Aground) return null;
        const double lead = 100;
        List<Vec3> Follow(double way, int sign)
        {
            var line = new List<Vec3>();
            double x = c.X, y = c.Y;
            for (double done = 0, step = 5; done < way; done += step)
            {
                var (east, north) = river(x, y);
                double pace = Math.Sqrt(east * east + north * north);
                if (pace < 0.03) break;
                (x, y) = (x + sign * east / pace * step, y + sign * north / pace * step);
                if (done % 40 < step) line.Add(new(x, y, 0));
            }
            return line;
        }
        var (e, n) = river(c.X, c.Y);
        var back = Follow(1.6 * c.StdM, -1);
        back.Reverse();
        var all = back.Append(new Vec3(c.X, c.Y, 0)).Concat(Follow(1.6 * c.StdM + lead * Math.Sqrt(e * e + n * n), 1)).ToArray();
        return all.Length < 2 ? null : string.Join(';', all.Select(p => $"{N(Math.Round(p.X))},{N(Math.Round(p.Y))}"));
    }

    private string Pace(Casualty c) => _plan.Current!(c.X, c.Y) is var (e, n) ? N(Math.Round(Math.Sqrt(e * e + n * n), 2)) : "0";

    private void Unsee(Casualty c, string why)
    {
        (c.PersonId, c.Located) = (null, false);
        if (++c.Refuted >= 1) Close(c, "NothingThere", why);
    }

    private void Close(Casualty c, string status, string why)
    {
        if (c.Closed) return;
        (c.Closed, c.Shown.Status) = (true, status);
        if (status == "Served") c.Shown.Confidence = 1;
        Tell("case-closed", c.Shown.Id, $"{status}: {why}");
        foreach (string kind in (string[])["bul-", "ulastir-"]) if (_desk.Find(kind + c.Shown.Id) is { IsOpen: true } s) _desk.Cancel(_now, s, status.ToUpperInvariant());
        _busyS = _now;
    }

    /// <summary>Whoever waits for long is in more danger than the first word said, and must not be put off for ever by newer calls.</summary>
    private double Urgency(Casualty c) => Math.Round(Math.Min(1, c.Urgency + Math.Min(0.3, (_now - c.SinceS) / 3000)), 2);

    private void Need(Casualty c)
    {
        SupportCase Ask(string prefix, string kind)
        {
            // Whoever goes there has to know who was found already, so that nobody is taken for somebody else.
            var with = new Dictionary<string, string>();
            string known = string.Join(';', _cases.Where(q => q != c && q.PersonId is not null && Far(q, c.X, c.Y) < 4 * c.StdM + 80).Select(q => $"{N(q.X)},{N(q.Y)}"));
            if (known.Length > 0) with["known"] = known;
            if (Stream(c) is { } line) (with["way"], with["mps"]) = (line, Pace(c));
            return _desk.Open(_now, new(prefix + c.Shown.Id, 0, _me, kind, Math.Round(c.X, 1), Math.Round(c.Y, 1), 0, Math.Round(c.StdM, 1), Urgency(c), 0, _plan.MaxS - _plan.RecallBeforeEndS - 120) { With = with.Count > 0 ? with : null });
        }
        var search = _desk.Find("bul-" + c.Shown.Id);
        var deliver = _desk.Find("ulastir-" + c.Shown.Id);
        // One new way for both of them. Whoever searched used to get it alone, and whoever brought the kits went on along the old one.
        string? stream = c.Call is { Adrift: true } && !c.Aground && Every(ref c.ToldWay, 15) ? Stream(c) : null;
        // Whoever is found is not to be looked for any more. Only the river may take somebody away again.
        if (search is { IsOpen: true, IsHeld: false } && c is { Located: true, Call: not { Adrift: true } }) _desk.Cancel(_now, search, "FOUND");
        foreach (var s in (SupportCase?[])[search, deliver]) if (s is { IsOpen: true })
            {
                var with = s.Call.With;
                if (c.Aground && with?.ContainsKey("way") == true) with = with.Where(q => q.Key is not ("way" or "mps")).ToDictionary();
                else if (stream is not null) with = new(with ?? []) { ["way"] = stream, ["mps"] = Pace(c) };
                _desk.Refine(s, Math.Round(c.X, 1), Math.Round(c.Y, 1), 0, Math.Round(c.StdM, 1), Urgency(c), with);
            }
        if (deliver?.State == SupportState.Completed)
        {
            if (deliver.Result is { } met && met.ContainsKey("x")) (c.Shown.Position, c.Shown.StdM) = (new(Read(met, "x", c.X), Read(met, "y", c.Y), 0), Read(met, "std", c.StdM));
            Close(c, "Served", $"by {deliver.Helper}");
            return;
        }
        // Somebody stood there and looked at all of it.
        if (deliver is { Result: { } said } && !ReferenceEquals(said, c.Used) && said.GetValueOrDefault("verdict") == "nothing") { c.Used = said; Unsee(c, $"nobody there, says {deliver.Helper}"); return; }
        bool known = c.Located || c.StdM <= KnownPlaceM;
        if (!known && _plan.Mode != ReliefMode.Independent)
        {
            if (search is null || c.Again && !search.IsOpen) { c.Again = false; c.Searches++; Ask("bul-", "search"); return; }
            if (search.State == SupportState.Completed)
            {
                // On a river "nothing there" is already old when it is said. Another look goes to where it should be by now.
                if (c.Call is { Adrift: true } && c.Searches < 3) { c.Again = true; return; }
                if (search.Result?.GetValueOrDefault("verdict") == "nothing" && Read(search.Result, "coverage", 0) >= 0.85) { Close(c, "NothingThere", $"{search.Helper} saw {N(100 * Read(search.Result, "coverage", 0))} % of the place"); return; }
                known = true; // The search left it open. Whoever brings the kits looks from close by.
            }
            else if (search.IsHeld) c.NoSearcherSinceS = null;
            else if (_now - (c.NoSearcherSinceS ??= _now) > SearchPatienceS || !search.IsOpen) known = true;
        }
        else known = true;
        if (known && deliver is null) { Ask("ulastir-", "deliver"); Enter("Relief"); }
        if (deliver is { IsOpen: false }) Close(c, "Unreached", deliver.Reason);
    }

    private readonly Dictionary<Casualty, double> _finishing = [];
    private SupportCase? Delivery(Casualty c) => _desk.Find("ulastir-" + c.Shown.Id);

    private void Recall(string id)
    {
        var home = _plan.Homes[id];
        _desk.Open(_now, new($"don-{id}", 0, _me, "return", home.X, home.Y, home.Z, 1, 1, 0, _plan.MaxS), id);
    }

    /// <summary>Who is far away on a slow way has to turn round before the others.</summary>
    private void RecallEarly()
    {
        foreach (var (id, (_, beat)) in _heard)
            if (_desk.Find("don-" + id) is null && Read(beat.Metadata as Dictionary<string, string> ?? new(beat.Metadata), "homeS", 0) is var way && way > 0 && _now > _plan.MaxS - 1.25 * way - 90 && _plan.Homes.ContainsKey(id))
            {
                Tell("recall", id, $"needs {N(way)} s to come home");
                Recall(id);
            }
    }

    private void End()
    {
        if (!_recalled) RecallEarly();
        bool open = _cases.Exists(c => !c.Closed) || _desk.Cases.Any(c => c.IsOpen && c.Call.Kind is "sweep");
        if (open) _busyS = _now;
        if (!_recalled && ((_now >= _plan.WatchS && _now - _busyS > QuietS) || _now >= _plan.MaxS - _plan.RecallBeforeEndS))
        {
            _recalled = true;
            Enter("Return");
            // A hand-over that is under way takes seconds. Nobody turns round a few metres before somebody who waits.
            foreach (var c in _cases.Where(c => !c.Closed && Delivery(c) is { State: SupportState.Assisting, Reason: "Approach" or "HandOver" })) _finishing[c] = _now + 150;
            var last = _finishing.Keys.Select(Delivery).ToHashSet();
            foreach (var c in _desk.Cases.Where(c => c.IsOpen && !last.Contains(c)).ToArray()) _desk.Cancel(_now, c, "RECALL");
            foreach (var c in _cases) if (!_finishing.ContainsKey(c)) Close(c, "Unreached", "the operation ends");
            foreach (string id in _plan.Vehicles) Recall(id);
        }
        if (!_recalled) return;
        foreach (var (c, until) in _finishing.ToArray())
        {
            if (Delivery(c) is { State: SupportState.Completed }) Need(c);
            else if (Delivery(c) is not { IsHeld: true } || _now > until) Close(c, "Unreached", "the operation ends");
            if (c.Closed) _finishing.Remove(c);
        }
        var ways = _desk.Cases.Where(c => c.Call.Kind == "return").ToArray();
        if (ways.All(c => !c.IsOpen || _lost.Contains(c.Directed!)) || _now >= _plan.MaxS - 5)
        {
            Outcome = ways.All(c => c.State == SupportState.Completed) && _cases.All(c => c.Shown.Status is "Served" or "NothingThere") ? "Completed" : "Partial";
            Finished = true;
            Enter("Finished");
            Tell("outcome", Outcome, $"{_cases.Count(c => c.Shown.Status == "Served")} served, {_cases.Count(c => c.Shown.Status == "NothingThere")} without anybody, {_cases.Count(c => c.Shown.Status == "Unreached")} not reached");
        }
    }

    // ---- The record ----

    private void Show(SupportCase s)
    {
        // Whoever looked at a part of an area says what is left of it. Only that is asked for again.
        if (s.State == SupportState.Failed && s.Call.Kind == "sweep" && s.Result?.GetValueOrDefault("gap")?.Split(',') is { Length: 4 } gap)
        {
            double[] g = [.. gap.Select(v => double.Parse(v, CultureInfo.InvariantCulture))];
            _desk.Refine(s, g[0], g[1], 0, s.Call.StdM, s.Call.Urgency, new() { ["width"] = gap[2], ["height"] = gap[3] });
        }
        var t = _tasks.Find(q => q.Id == s.Call.CallId);
        if (t is null) _tasks.Add(t = new() { Id = s.Call.CallId, Kind = s.Call.Kind, Domain = "any", CreatedS = _now });
        var before = t.State;
        t.State = s.State switch
        {
            SupportState.Completed => OperationTaskState.Completed, SupportState.Failed when !s.IsOpen => OperationTaskState.Failed, SupportState.Cancelled => OperationTaskState.Cancelled,
            SupportState.Negotiating => OperationTaskState.Offered, SupportState.Accepted or SupportState.Assigned => OperationTaskState.Authorized,
            SupportState.EnRoute or SupportState.Assisting => OperationTaskState.Active, SupportState.Requested => OperationTaskState.Waiting, _ => OperationTaskState.Ready
        };
        if (t.Owner is not null && s.Helper is not null && t.Owner != s.Helper) t.Handovers++;
        (t.Owner, t.Revision, t.Reason, t.Progress, t.Target) = (s.IsHeld || !s.IsOpen ? s.Helper : null, s.Call.Revision, s.Reason, s.Progress, new(s.Call.X, s.Call.Y, s.Call.Z));
        if (t.State == OperationTaskState.Active) t.StartedS ??= _now;
        if (!t.IsOpen) t.EndedS = _now;
        if (s.Result is { } r) t.Result = r;
        Tell("support", s.Call.CallId, $"{s.State} r{s.Call.Revision}{(s.Helper is { } h ? " " + h : "")}{(s.Reason.Length > 0 ? " " + s.Reason : "")}");
    }
}
