namespace Hydronom.Core.Fleet.Operation;

/// <summary>Life of one request for support, from the one who asks to its end.</summary>
public enum SupportState { Requested, Received, Evaluating, Offered, Negotiating, Accepted, Assigned, EnRoute, Assisting, Completed, Rejected, Cancelled, Expired, Failed, Reassigned }

/// <summary>Somebody needs something done and asks who can. The station asks in the same words as a vehicle does.</summary>
/// <param name="Kind">search, sweep, deliver, scout, sound, charge, relay or return.</param>
/// <param name="StdM">How well the place is known.</param>
/// <param name="Urgency">0 to 1. It weighs against what the helper is doing.</param>
/// <param name="AnswerByS">Second at which the caller decides.</param>
public sealed record SupportCall(string CallId, long Revision, string Caller, string Kind, double X, double Y, double Z, double StdM, double Urgency, double AnswerByS, double DeadlineS)
{
    /// <summary>What a kind needs beside its place: size of an area, corners of a way, the call it belongs to.</summary>
    public Dictionary<string, string>? With { get; init; }
}

/// <param name="Reason">Empty when the vehicle can do it. Otherwise why not.</param>
/// <param name="ReserveAfterWh">Energy above the own reserve that is left after the work and the way home.</param>
/// <param name="OwnImportance">Urgency of what the helper would leave for it. 0 when it is free.</param>
/// <param name="Confidence">How likely the helper reaches the place and can do it, by its own chart and sensors.</param>
public sealed record SupportOffer(string CallId, long Revision, string Helper, string Reason, double ArrivesInS, double WorkS, double EnergyWh, double ReserveAfterWh, double OwnImportance, double Confidence)
{
    public bool Possible => Reason.Length == 0;
    /// <summary>What belongs to the offer beside its figures, such as the place where a boat can take an aircraft.</summary>
    public Dictionary<string, string>? With { get; init; }
}

/// <summary>The caller gives the work to one helper until a time. A later one with the same revision makes that time longer.</summary>
public sealed record SupportAward(SupportCall Call, string Helper, double UntilS);

public sealed record SupportAnswer(string CallId, long Revision, string Helper, bool Accepted, string Reason);

/// <summary>State of a support as the helper reports it. An end is repeated until a receipt comes.</summary>
public sealed record SupportUpdate(string CallId, long Revision, string Helper, SupportState State, double AtS, double Progress01, double ArrivesInS, string Reason)
{
    public Dictionary<string, string>? Result { get; init; }
}

public sealed record SupportCancel(string CallId, long Revision, string Reason);
public sealed record SupportReceipt(string CallId, long Revision);

public readonly record struct SupportStep(double AtS, SupportState State, string By, string Reason);

/// <summary>One request with everything that happened to it, as its caller knows it.</summary>
public sealed class SupportCase
{
    public required SupportCall Call { get; set; }
    public SupportState State { get; internal set; } = SupportState.Requested;
    public string? Helper { get; internal set; }
    public double UntilS { get; internal set; }
    public double HeardS { get; internal set; }
    public double Progress { get; internal set; }
    public double ArrivesInS { get; internal set; }
    public string Reason { get; internal set; } = "";
    public double OpenedS { get; internal init; }
    public double? AwardedS { get; internal set; }
    public double? EndedS { get; internal set; }
    public int Awards { get; internal set; }
    public Dictionary<string, string>? Result { get; internal set; }
    public List<SupportOffer> Offers { get; } = [];
    /// <summary>The offer that the work was given for.</summary>
    public SupportOffer? Taken { get; internal set; }
    public List<SupportStep> Steps { get; } = [];
    /// <summary>Who refused or failed, and until when it is not asked again.</summary>
    internal Dictionary<string, double> NotBefore { get; } = [];
    /// <summary>Only this vehicle can mean it, such as its own return. There is nothing to compare then.</summary>
    public string? Directed { get; init; }
    /// <summary>How long its holder may work on without a word. Longer when nobody else could take over: then waiting for the radio costs nobody anything.</summary>
    internal double LeaseS { get; set; }
    internal double DecideAtS, AskAgainAtS, RepeatAtS;
    internal bool Asked;
    public bool IsOpen => State is not (SupportState.Completed or SupportState.Rejected or SupportState.Cancelled or SupportState.Failed);
    public bool IsHeld => State is SupportState.Negotiating or SupportState.Accepted or SupportState.Assigned or SupportState.EnRoute or SupportState.Assisting;

    internal void To(double at, SupportState state, string by, string reason = "")
    {
        if (Steps.Count > 0 && Steps[^1] is var last && last.State == state && last.By == by && last.Reason == reason) return;
        (State, Reason) = (state, reason);
        Steps.Add(new(at, state, by, reason));
    }
}

/// <summary>
/// The side that asks. It sends a call, collects offers, gives the work to the best one for a limited time and takes it back only when that time is over. So two
/// vehicles never hold the same work, also when nobody hears anybody. It works the same in the station and in a vehicle, and knows nothing about places.
/// </summary>
/// <param name="answerS">How long offers may take.</param>
/// <param name="leaseS">How long a helper may work without hearing from the caller.</param>
public sealed class SupportDesk(string self, double answerS = 4, double leaseS = 150)
{
    /// <summary>The clocks agree to this much, and a message may be under way for so long.</summary>
    private const double GraceS = 6, MostLeaseS = 600, RepeatS = 3;
    private readonly List<SupportCase> _cases = [];
    private readonly List<(string To, object Message)> _out = [];

    public IReadOnlyList<SupportCase> Cases => _cases;
    /// <summary>Called for each change of a case, for the record.</summary>
    public Action<SupportCase>? Changed { get; set; }
    /// <summary>How well an offer fits. Less is better. The default weighs time, energy, what else suffers, and doubt.</summary>
    public Func<SupportCall, SupportOffer, double> Weigh { get; set; } = Weight;
    /// <summary>Why the caller would rather not take even the best offer. Null: it takes it.</summary>
    public Func<SupportCall, SupportOffer, string?>? Declines { get; set; }
    /// <summary>Work that changed hands because the time of its holder ran out or it gave up.</summary>
    public int Reassignments { get; private set; }
    /// <summary>Awards that went out again because no answer came.</summary>
    public int Repeats { get; private set; }

    public static double Weight(SupportCall call, SupportOffer o) =>
        o.ArrivesInS + 0.5 * o.WorkS + 240 * o.OwnImportance + 400 * (1 - o.Confidence) + 90 * o.EnergyWh / Math.Max(5, o.EnergyWh + o.ReserveAfterWh);

    public (string To, object Message)[] Drain()
    {
        if (_out.Count == 0) return [];
        var all = _out.ToArray();
        _out.Clear();
        return all;
    }

    public SupportCase? Find(string id) => _cases.Find(c => c.Call.CallId == id);

    /// <param name="directed">Gives the work to this vehicle without asking anybody else.</param>
    public SupportCase Open(double now, SupportCall call, string? directed = null)
    {
        var known = Find(call.CallId);
        if (known is { IsOpen: true }) return known;
        // The same need again after a failure: a new life of the same case, with a higher revision, so nothing old can speak for it.
        if (known is not null) _cases.Remove(known);
        var c = new SupportCase { Call = call with { Caller = self, Revision = (known?.Call.Revision ?? 0) + 1 }, OpenedS = now, Directed = directed };
        c.To(now, SupportState.Requested, self);
        _cases.Add(c);
        Changed?.Invoke(c);
        return c;
    }

    /// <summary>The place or the urgency is known better now. The holder is told with its next lease.</summary>
    public void Refine(SupportCase c, double x, double y, double z, double std, double urgency, Dictionary<string, string>? with = null) =>
        c.Call = c.Call with { X = x, Y = y, Z = z, StdM = std, Urgency = urgency, With = with ?? c.Call.With };

    public void Cancel(double now, SupportCase c, string reason)
    {
        if (!c.IsOpen) return;
        if (c.Helper is { } helper) _out.Add((helper, new SupportCancel(c.Call.CallId, c.Call.Revision, reason)));
        End(now, c, SupportState.Cancelled, self, reason);
    }

    private void End(double now, SupportCase c, SupportState state, string by, string reason)
    {
        c.EndedS = now;
        c.To(now, state, by, reason);
        Changed?.Invoke(c);
    }

    public void Tick(double now)
    {
        foreach (var c in _cases)
        {
            if (!c.IsOpen) continue;
            if (c.IsHeld)
            {
                if (c.State == SupportState.Negotiating && now > c.DecideAtS) { Release(now, c, "NO_ANSWER_TO_AWARD", c.UntilS); continue; }
                // One lost frame must not cost the whole lease: the same award goes out again until its answer is there.
                if (c.State == SupportState.Negotiating && now >= c.RepeatAtS)
                {
                    c.RepeatAtS = now + RepeatS;
                    _out.Add((c.Helper!, new SupportAward(c.Call, c.Helper!, Math.Round(c.UntilS, 1))));
                    Repeats++;
                }
                if (c.State != SupportState.Negotiating && now > c.UntilS + GraceS) Release(now, c, "LEASE_ENDED", 0);
                continue;
            }
            if (now > c.Call.DeadlineS) { End(now, c, SupportState.Failed, self, c.Offers.Count > 0 ? "NOBODY_CAN" : "NOBODY_ANSWERED"); continue; }
            if (c.Directed is { } only && now >= c.AskAgainAtS) Award(now, c, only, 0);
            else if (!c.Asked && now >= c.AskAgainAtS)
            {
                c.Asked = true;
                c.Offers.Clear();
                c.Call = c.Call with { AnswerByS = Math.Round(now + answerS, 1) };
                c.DecideAtS = now + answerS;
                _out.Add(("BROADCAST", c.Call));
                if (c.State != SupportState.Requested) { c.To(now, SupportState.Requested, self, "ASKS_AGAIN"); Changed?.Invoke(c); }
            }
            else if (c.Asked && now >= c.DecideAtS) Decide(now, c);
        }
    }

    private void Decide(double now, SupportCase c)
    {
        var best = c.Offers.Where(o => o.Possible && now >= c.NotBefore.GetValueOrDefault(o.Helper)).OrderBy(o => Weigh(c.Call, o)).ThenBy(o => o.Helper, StringComparer.Ordinal).FirstOrDefault();
        if (best is null)
        {
            // Nobody can now. The world may change: ask again after a while.
            (c.Asked, c.AskAgainAtS) = (false, now + 25);
            c.To(now, SupportState.Evaluating, self, c.Offers.Count == 0 ? "NO_OFFER" : string.Join(' ', c.Offers.Select(o => $"{o.Helper}:{o.Reason}")));
            Changed?.Invoke(c);
            return;
        }
        if (Declines?.Invoke(c.Call, best) is { } better) { End(now, c, SupportState.Rejected, self, better); return; }
        c.Taken = best;
        c.LeaseS = c.Offers.Count(o => o.Possible) == 1 ? Math.Clamp(best.ArrivesInS + best.WorkS + 90, leaseS, Math.Max(leaseS, MostLeaseS)) : leaseS;
        Award(now, c, best.Helper, best.ArrivesInS);
    }

    private void Award(double now, SupportCase c, string helper, double arrivesInS)
    {
        (c.Helper, c.UntilS, c.DecideAtS, c.AwardedS, c.HeardS, c.ArrivesInS) = (helper, now + leaseS, now + 3 * answerS, now, now, arrivesInS);
        c.Awards++;
        c.RepeatAtS = now + RepeatS;
        c.To(now, SupportState.Negotiating, helper);
        _out.Add((helper, new SupportAward(c.Call, helper, Math.Round(c.UntilS, 1))));
        Changed?.Invoke(c);
    }

    /// <param name="notBefore">An award may have arrived although its answer did not. Then nobody else gets the work before that lease is over.</param>
    private void Release(double now, SupportCase c, string reason, double notBefore)
    {
        if (c.Helper is { } was)
        {
            c.NotBefore[was] = now + 60;
            _out.Add((was, new SupportCancel(c.Call.CallId, c.Call.Revision, reason)));
        }
        if (reason == "LEASE_ENDED") { c.To(now, SupportState.Expired, c.Helper ?? self, reason); Changed?.Invoke(c); }
        c.To(now, SupportState.Reassigned, c.Helper ?? self, reason);
        Reassignments++;
        (c.Helper, c.Asked, c.AskAgainAtS) = (null, false, Math.Max(now + 1, notBefore > 0 ? notBefore + GraceS : 0));
        c.Call = c.Call with { Revision = c.Call.Revision + 1 };
        Changed?.Invoke(c);
    }

    public void Receive(double now, object message)
    {
        switch (message)
        {
            case SupportOffer o when Find(o.CallId) is { IsOpen: true, IsHeld: false } c && o.Revision == c.Call.Revision && !c.Offers.Exists(k => k.Helper == o.Helper):
                c.Offers.Add(o);
                c.To(now, o.Possible ? SupportState.Offered : SupportState.Evaluating, o.Helper, o.Reason);
                Changed?.Invoke(c);
                break;
            case SupportAnswer a when Find(a.CallId) is { State: SupportState.Negotiating } c && a.Revision == c.Call.Revision && a.Helper == c.Helper:
                c.HeardS = now;
                if (a.Accepted) { c.To(now, SupportState.Accepted, a.Helper); Changed?.Invoke(c); }
                else { c.NotBefore[a.Helper] = now + 45; Release(now, c, "REFUSED_" + a.Reason, 0); }
                break;
            case SupportUpdate u when Find(u.CallId) is { } c: Hear(now, c, u); break;
        }
    }

    private void Hear(double now, SupportCase c, SupportUpdate u)
    {
        bool over = u.State is SupportState.Completed or SupportState.Failed or SupportState.Cancelled or SupportState.Expired;
        if (over) _out.Add((u.Helper, new SupportReceipt(u.CallId, u.Revision)));
        if (!c.IsOpen) return;
        bool holds = u.Helper == c.Helper && u.Revision == c.Call.Revision;
        // What is done is done, also when the lease ran out before the word came through. Whoever holds the work now is called off.
        if (u.State == SupportState.Completed)
        {
            if (!holds && c.Helper is { } other) _out.Add((other, new SupportCancel(c.Call.CallId, c.Call.Revision, "DONE_BY_" + u.Helper)));
            (c.Helper, c.Result, c.Progress) = (u.Helper, u.Result, 1);
            End(now, c, SupportState.Completed, u.Helper, u.Reason);
            return;
        }
        if (!holds) return; // An old authority says nothing any more.
        (c.HeardS, c.Progress, c.ArrivesInS) = (now, u.Progress01, u.ArrivesInS);
        if (over)
        {
            c.Result = u.Result ?? c.Result;
            // Who has been there and found no way, or nobody, will not do better in a minute.
            c.NotBefore[u.Helper] = now + (u.Reason.StartsWith("NOT_FOUND", StringComparison.Ordinal) || u.Reason.StartsWith("NO_WAY", StringComparison.Ordinal) ? 600 : 90);
            c.To(now, SupportState.Failed, u.Helper, u.Reason);
            Changed?.Invoke(c);
            c.EndedS = null;
            Release(now, c, "HELPER_GAVE_UP " + u.Reason, 0);
            return;
        }
        if (u.State is SupportState.Assigned or SupportState.EnRoute or SupportState.Assisting && (u.State != c.State || u.Reason != c.Reason)) { c.To(now, u.State, u.Helper, u.Reason); Changed?.Invoke(c); }
        // Each word from the holder makes its time longer.
        double lease = Math.Max(leaseS, c.LeaseS);
        if (c.UntilS - now < lease * 0.75)
        {
            c.UntilS = now + lease;
            _out.Add((u.Helper, new SupportAward(c.Call, u.Helper, Math.Round(c.UntilS, 1))));
        }
    }
}
