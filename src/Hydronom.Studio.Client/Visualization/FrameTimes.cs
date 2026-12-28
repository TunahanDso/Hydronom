namespace Hydronom.Studio.Client.Visualization;

/// <summary>Frame times of one viewport over its last frames. Missed refreshes are those that found the renderer still busy.</summary>
public sealed class FrameTimes(int capacity = 1200)
{
    public readonly record struct Quantiles(double P50, double P95, double P99);
    public readonly record struct Report(int Frames, Quantiles RenderMs, Quantiles IntervalMs, int MissedRefreshes);

    private readonly double[] _render = new double[capacity], _interval = new double[capacity];
    private readonly bool[] _missedBefore = new bool[capacity];
    private int _next, _count;
    private bool _missed;

    /// <summary>A display refresh passed without a new frame.</summary>
    public void Miss() => _missed = true;

    public void Add(double renderMs, double intervalMs)
    {
        (_render[_next], _interval[_next], _missedBefore[_next]) = (renderMs, intervalMs, _missed);
        _missed = false;
        _next = (_next + 1) % _render.Length;
        _count = Math.Min(_count + 1, _render.Length);
    }

    public void Clear() => (_next, _count, _missed) = (0, 0, false);

    /// <summary>Null until frames were shown.</summary>
    public Report? Summarize() => _count == 0 ? null : new(_count, Of(_render), Of(_interval), _missedBefore.AsSpan(0, _count).Count(true));

    private Quantiles Of(double[] values)
    {
        double[] sorted = values[.._count];
        Array.Sort(sorted);
        double At(double q) => sorted[(int)Math.Ceiling(q * _count) - 1];
        return new(At(0.50), At(0.95), At(0.99));
    }
}
