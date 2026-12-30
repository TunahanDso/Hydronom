namespace Hydronom.Core.Fleet.Operation;

/// <summary>Optional state attached to the sender's track. Never inferred from vehicle names.</summary>
public sealed record AssistanceOffer(bool PositionFix, double SpareWh, double CruiseMps, string? Task, string? Restriction);

/// <summary>Single coordinator, common SIL clock. Losing a session cannot revoke remote execution.</summary>
public sealed class ExecutionWindows
{
    private readonly Dictionary<string, (long Revision, double Until)> _windows = new(StringComparer.Ordinal);

    // A terminal report or refusal for this exact issue permits immediate reassignment.
    public void Closed(string task, long revision, double now)
    {
        if (_windows.TryGetValue(task, out var w) && w.Revision == revision && double.IsFinite(now))
            _windows[task] = (revision, Math.Min(w.Until, now));
    }

    public bool Available(string task, double now) =>
        !_windows.TryGetValue(task, out var w) || now > w.Until;

    public void Issue(string task, long revision, double now, double until)
    {
        if (!double.IsFinite(now + until) || until <= now || !Available(task, now) ||
            (_windows.TryGetValue(task, out var w) && w.Revision >= revision))
            throw new InvalidOperationException("Overlapping or stale execution window");
        _windows[task] = (revision, until);
    }
}

/// <summary>Use the same 25% return margin and 90 s delay as the mission clock.</summary>
public static class ReliefPolicy
{
    public static double BufferWh(double returnWh, double movingW) =>
        double.IsFinite(returnWh + movingW) && returnWh >= 0 && movingW > 0
            ? 0.25 * returnWh + movingW * 90 / 3600
            : double.PositiveInfinity;
}

public sealed class AssistanceInbox
{
    private readonly Dictionary<string, long> _seen = new(StringComparer.Ordinal);

    public string? Check(string source, long sequence, double sent, double now, bool known)
    {
        if (!known || string.IsNullOrWhiteSpace(source)) return "UNKNOWN_PEER";
        if (!(now - sent is >= 0 and < 60)) return "EXPIRED";
        if (sequence <= _seen.GetValueOrDefault(source)) return "STALE_SEQUENCE";
        _seen[source] = sequence;
        return null;
    }

    // All terms in seconds. Prefer short travel, fresh positions and low spatial uncertainty.
    public static double Bid(AssistanceOffer? offer, double distance, double sigma, double age)
    {
        if (offer is not { PositionFix: true, Restriction: null, SpareWh: > 0, CruiseMps: > 0 } ||
            !double.IsFinite(offer.SpareWh + offer.CruiseMps + distance + sigma + age) ||
            distance < 0 || sigma is < 0 or > 2.5 || age is < 0 or >= 45) return double.PositiveInfinity;
        return (distance + 2 * sigma) / offer.CruiseMps + age;
    }
}
