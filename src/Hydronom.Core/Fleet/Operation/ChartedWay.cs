namespace Hydronom.Core.Fleet.Operation;

/// <summary>
/// How far it is to one place by the chart, around everything a vehicle cannot pass. It is a forecast for energy and time, not a route: the vehicle
/// still plans and avoids by itself. Pure and deterministic.
/// </summary>
public sealed class ChartedWay
{
    private const int MaxCells = 240;
    // Sixteen directions: with eight, a slanted way would count up to 8 % too long, with these less than 3 %.
    private static readonly (int X, int Y, double Length)[] Moves =
        [.. from x in Enumerable.Range(-2, 5) from y in Enumerable.Range(-2, 5) where Math.Max(Math.Abs(x), Math.Abs(y)) == 1 || Math.Abs(x * y) == 2 select (x, y, Math.Sqrt(x * x + y * y))];
    private readonly double[] _way;
    private readonly double _half, _cell;
    private readonly int _n;

    public ChartedWay(double targetX, double targetY, double areaHalfM, Func<double, double, bool> free)
    {
        (_half, _cell) = (areaHalfM, Math.Max(4, 2 * areaHalfM / MaxCells));
        _n = Math.Max(1, (int)Math.Ceiling(2 * areaHalfM / _cell));
        _way = new double[_n * _n];
        Array.Fill(_way, double.PositiveInfinity);
        var open = new PriorityQueue<int, (double, int)>();
        int start = Cell(targetX) + _n * Cell(targetY);
        _way[start] = 0;
        open.Enqueue(start, (0, start));
        var done = new bool[_way.Length];
        while (open.TryDequeue(out int i, out _))
        {
            if (done[i]) continue;
            done[i] = true;
            int x = i % _n, y = i / _n;
            foreach (var (dx, dy, length) in Moves)
            {
                int nx = x + dx, ny = y + dy, j = ny * _n + nx;
                if (nx < 0 || ny < 0 || nx >= _n || ny >= _n || done[j]) continue;
                double way = _way[i] + length * _cell;
                if (way >= _way[j] || !free(Middle(nx), Middle(ny)) || length > 2 && !free((Middle(x) + Middle(nx)) / 2, (Middle(y) + Middle(ny)) / 2)) continue;
                _way[j] = way;
                open.Enqueue(j, (way, j));
            }
        }
    }

    /// <summary>Meters from here, or nothing when the chart shows no way. A vehicle close to a rock counts from the nearest free water.</summary>
    public double? From(double x, double y)
    {
        int cx = Cell(x), cy = Cell(y);
        for (int r = 0; r <= 4; r++)
        {
            double best = double.PositiveInfinity;
            for (int ny = Math.Max(0, cy - r); ny <= Math.Min(_n - 1, cy + r); ny++)
                for (int nx = Math.Max(0, cx - r); nx <= Math.Min(_n - 1, cx + r); nx++)
                    best = Math.Min(best, _way[ny * _n + nx] + r * _cell);
            if (double.IsFinite(best)) return best;
        }
        return null;
    }

    private double Middle(int i) => -_half + (i + 0.5) * _cell;
    private int Cell(double v) => Math.Clamp((int)Math.Floor((v + _half) / _cell), 0, _n - 1);
}
