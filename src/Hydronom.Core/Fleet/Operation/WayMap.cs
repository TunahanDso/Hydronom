namespace Hydronom.Core.Fleet.Operation;

/// <summary>
/// Ways over a chart where not every meter costs the same: a road is faster than a field, and some ground cannot be passed at all. The cost of a place is the
/// time for one meter there. A field of costs to one target gives the time from everywhere, and the way itself with only the corners that it needs.
/// Pure and deterministic.
/// </summary>
public sealed class WayMap
{
    private static readonly (int X, int Y, double Length)[] Moves =
        [.. from x in Enumerable.Range(-2, 5) from y in Enumerable.Range(-2, 5) where Math.Max(Math.Abs(x), Math.Abs(y)) == 1 || Math.Abs(x * y) == 2 select (x, y, Math.Sqrt(x * x + y * y))];
    private readonly double _half, _cell;
    private readonly int _n;
    private readonly float[] _cost;
    private readonly Link[] _links;

    /// <summary>
    /// A bridge or a passage that is entered only at its ends and left only there: its line is the way itself. The ends lie before it, so whoever comes there is
    /// already in line with it.
    /// </summary>
    public readonly record struct Link(double AX, double AY, double BX, double BY, double HalfWidthM, double SecondsPerMeter)
    {
        public double LengthM => Math.Sqrt((BX - AX) * (BX - AX) + (BY - AY) * (BY - AY));
        /// <summary>Way from the first end when the place is on it. Null beside it.</summary>
        public double? On(double x, double y)
        {
            double l = LengthM, u = ((x - AX) * (BX - AX) + (y - AY) * (BY - AY)) / l, v = ((y - AY) * (BX - AX) - (x - AX) * (BY - AY)) / l;
            return u >= 0 && u <= l && Math.Abs(v) <= HalfWidthM ? u : null;
        }
    }

    /// <param name="secondsPerMeter">Infinite where the vehicle cannot be.</param>
    /// <param name="keepClearM">Near ground that cannot be passed a meter costs more, up to three times as much, so the way keeps this distance where there is room.</param>
    public WayMap(double areaHalfM, double cellM, Func<double, double, double> secondsPerMeter, double keepClearM = 0, IReadOnlyList<Link>? links = null)
    {
        _links = links is null ? [] : [.. links];
        (_half, _cell, _n) = (areaHalfM, cellM, Math.Max(2, (int)Math.Ceiling(2 * areaHalfM / cellM)));
        _cost = new float[_n * _n];
        for (int y = 0; y < _n; y++) for (int x = 0; x < _n; x++) _cost[y * _n + x] = (float)secondsPerMeter(Middle(x), Middle(y));
        if (keepClearM <= 0) return;
        int reach = (int)Math.Ceiling(keepClearM / cellM);
        var near = new float[_cost.Length];
        Array.Fill(near, float.PositiveInfinity);
        for (int y = 0; y < _n; y++)
            for (int x = 0; x < _n; x++)
            {
                if (float.IsFinite(_cost[y * _n + x])) continue;
                // Only the rim of a closed place matters.
                if (x > 0 && y > 0 && x < _n - 1 && y < _n - 1 && !float.IsFinite(_cost[y * _n + x - 1]) && !float.IsFinite(_cost[y * _n + x + 1]) && !float.IsFinite(_cost[(y - 1) * _n + x]) && !float.IsFinite(_cost[(y + 1) * _n + x])) continue;
                for (int j = Math.Max(0, y - reach); j <= Math.Min(_n - 1, y + reach); j++)
                    for (int i = Math.Max(0, x - reach); i <= Math.Min(_n - 1, x + reach); i++)
                        near[j * _n + i] = Math.Min(near[j * _n + i], (float)Math.Sqrt((i - x) * (i - x) + (j - y) * (j - y)) * (float)cellM);
            }
        for (int i = 0; i < _cost.Length; i++) if (near[i] < keepClearM) _cost[i] *= (float)(1 + 2 * (1 - near[i] / keepClearM));
    }

    public bool Free(double x, double y) => Math.Abs(x) < _half && Math.Abs(y) < _half && float.IsFinite(_cost[Cell(y) * _n + Cell(x)]);

    /// <summary>Nearest place that the vehicle can be at, within a radius. Null when there is none.</summary>
    public (double X, double Y)? NearestFree(double x, double y, double withinM)
    {
        int cx = Cell(x), cy = Cell(y), reach = (int)Math.Ceiling(withinM / _cell);
        (double, double)? best = null;
        double least = withinM * withinM;
        for (int j = Math.Max(0, cy - reach); j <= Math.Min(_n - 1, cy + reach); j++)
            for (int i = Math.Max(0, cx - reach); i <= Math.Min(_n - 1, cx + reach); i++)
            {
                double dx = Middle(i) - x, dy = Middle(j) - y, d = dx * dx + dy * dy;
                if (d < least && float.IsFinite(_cost[j * _n + i])) (least, best) = (d, (Middle(i), Middle(j)));
            }
        return best;
    }

    /// <summary>Whether a straight line stays on ground that the vehicle can be at.</summary>
    public bool FreeLine(double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / (0.5 * _cell)));
        for (int i = 0; i <= steps; i++) if (!Free(ax + dx * i / steps, ay + dy * i / steps)) return false;
        return true;
    }

    private double Middle(int i) => -_half + (i + 0.5) * _cell;
    private int Cell(double v) => Math.Clamp((int)Math.Floor((v + _half) / _cell), 0, _n - 1);

    /// <summary>The times to one target. The target itself may lie a little off the free ground; the way then ends at the nearest free place.</summary>
    public Field To(double x, double y, double snapM = 0)
    {
        // From the middle of a bridge the way goes on over its ends.
        if (!Free(x, y)) foreach (var l in _links) if (l.On(x, y) is { } u) return new(this, (x, y), (l, u));
        var goal = Free(x, y) ? (x, y) : NearestFree(x, y, Math.Max(snapM, 1.5 * _cell));
        return new(this, goal);
    }

    public sealed class Field
    {
        private readonly WayMap _map;
        private readonly double[] _time;
        private readonly int[] _next;
        /// <summary>The link that leads on from this cell, counted from 1, negative from its second end to its first. 0 for the ground.</summary>
        private readonly sbyte[] _over;
        private readonly bool _goalOnLink;
        public (double X, double Y)? Goal { get; }

        internal Field(WayMap map, (double X, double Y)? goal, (Link Link, double AtM)? on = null)
        {
            (_map, Goal) = (map, goal);
            int n = map._n;
            _time = new double[n * n];
            _next = new int[n * n];
            _over = new sbyte[n * n];
            Array.Fill(_time, double.PositiveInfinity);
            Array.Fill(_next, -1);
            if (goal is not { } g) return;
            var open = new PriorityQueue<int, (double, int)>();
            void Start(double x, double y, double seconds)
            {
                int i = map.Cell(x) + n * map.Cell(y);
                if (seconds >= _time[i]) return;
                _time[i] = seconds;
                open.Enqueue(i, (seconds, i));
            }
            _goalOnLink = on is not null;
            if (on is { } place)
            {
                var (link, at) = place;
                if (map.Free(link.AX, link.AY)) Start(link.AX, link.AY, at * link.SecondsPerMeter);
                if (map.Free(link.BX, link.BY)) Start(link.BX, link.BY, (link.LengthM - at) * link.SecondsPerMeter);
            }
            else Start(g.X, g.Y, 0);
            var done = new bool[_time.Length];
            var cost = map._cost;
            var ends = map._links.Select((l, k) => (A: map.Cell(l.AX) + n * map.Cell(l.AY), B: map.Cell(l.BX) + n * map.Cell(l.BY), Time: l.LengthM * l.SecondsPerMeter, K: (sbyte)(k + 1))).Where(l => float.IsFinite(cost[l.A]) && float.IsFinite(cost[l.B])).ToArray();
            while (open.TryDequeue(out int i, out _))
            {
                if (done[i]) continue;
                done[i] = true;
                foreach (var l in ends)
                {
                    if (i != l.A && i != l.B) continue;
                    int other = i == l.A ? l.B : l.A;
                    if (done[other] || _time[i] + l.Time >= _time[other]) continue;
                    (_time[other], _next[other], _over[other]) = (_time[i] + l.Time, i, other == l.A ? l.K : (sbyte)-l.K);
                    open.Enqueue(other, (_time[other], other));
                }
                int cx = i % n, cy = i / n;
                foreach (var (dx, dy, length) in Moves)
                {
                    int nx = cx + dx, ny = cy + dy, j = ny * n + nx;
                    if (nx < 0 || ny < 0 || nx >= n || ny >= n || done[j] || !float.IsFinite(cost[j])) continue;
                    double each = 0.5 * (cost[i] + cost[j]);
                    if (Math.Abs(dx * dy) == 1)
                    {
                        // Not between two closed corners.
                        if (!float.IsFinite(cost[cy * n + nx]) || !float.IsFinite(cost[ny * n + cx])) continue;
                    }
                    else if (length > 2)
                    {
                        // A knight's move passes over two cells.
                        int ax = cx + dx / 2, ay = cy + dy / 2, bx = nx - dx / 2, by = ny - dy / 2;
                        float a = cost[ay * n + ax], b = cost[by * n + bx];
                        if (!float.IsFinite(a) || !float.IsFinite(b)) continue;
                        each = 0.25 * (cost[i] + cost[j] + a + b);
                    }
                    double time = _time[i] + length * map._cell * each;
                    if (time >= _time[j]) continue;
                    (_time[j], _next[j], _over[j]) = (time, i, 0);
                    open.Enqueue(j, (time, j));
                }
            }
        }

        private int? From(double x, double y)
        {
            int cx = _map.Cell(x), cy = _map.Cell(y), n = _map._n;
            for (int r = 0; r <= 5; r++)
            {
                int best = -1;
                for (int j = Math.Max(0, cy - r); j <= Math.Min(n - 1, cy + r); j++)
                    for (int i = Math.Max(0, cx - r); i <= Math.Min(n - 1, cx + r); i++)
                        if (double.IsFinite(_time[j * n + i]) && (best < 0 || _time[j * n + i] < _time[best])) best = j * n + i;
                if (best >= 0) return best;
            }
            return null;
        }

        /// <summary>The nearest place within a radius from which there is a way to the goal.</summary>
        public (double X, double Y)? Nearest(double x, double y, double withinM)
        {
            int cx = _map.Cell(x), cy = _map.Cell(y), n = _map._n, reach = (int)Math.Ceiling(withinM / _map._cell);
            (double, double)? best = null;
            double least = withinM * withinM;
            for (int j = Math.Max(0, cy - reach); j <= Math.Min(n - 1, cy + reach); j++)
                for (int i = Math.Max(0, cx - reach); i <= Math.Min(n - 1, cx + reach); i++)
                {
                    double dx = _map.Middle(i) - x, dy = _map.Middle(j) - y, d = dx * dx + dy * dy;
                    if (d < least && double.IsFinite(_time[j * n + i])) (least, best) = (d, (_map.Middle(i), _map.Middle(j)));
                }
            return best;
        }

        /// <summary>Seconds from here at the speeds of the map. Null when the chart shows no way.</summary>
        public double? Seconds(double x, double y) => OnLink(x, y) is { } l ? l.Seconds : From(x, y) is { } i ? _time[i] : null;

        private const double BackToLineM = 10;

        /// <summary>The place on a line, some meters on, for somebody who is more than a meter beside it. Null in line with it or near its end.</summary>
        private static (double X, double Y)? BackToLine((double X, double Y) from, (double X, double Y) to, double x, double y)
        {
            double dx = to.X - from.X, dy = to.Y - from.Y, l = Math.Sqrt(dx * dx + dy * dy), u = ((x - from.X) * dx + (y - from.Y) * dy) / l, v = ((y - from.Y) * dx - (x - from.X) * dy) / l;
            double on = Math.Max(0, u) + BackToLineM;
            return Math.Abs(v) > 1 && on + BackToLineM < l ? (from.X + on / l * dx, from.Y + on / l * dy) : null;
        }

        /// <summary>Somebody on a bridge goes on to the end that is better, counted with the way to it.</summary>
        private (double Seconds, (double X, double Y)[] Way, int Cell)? OnLink(double x, double y)
        {
            (double, (double, double)[], int)? best = null;
            double least = double.PositiveInfinity;
            foreach (var l in _map._links)
            {
                if (l.On(x, y) is not { } u || _map.Free(x, y)) continue;
                foreach (var (ex, ey, way) in ((double, double, double)[])[(l.AX, l.AY, u), (l.BX, l.BY, l.LengthM - u)])
                {
                    int cell = _map.Cell(ex) + _map._n * _map.Cell(ey);
                    double s = _time[cell] + way * l.SecondsPerMeter;
                    if (s >= least) continue;
                    // Beside the middle it goes back to it first: the straight line to the far end would keep it near the edge for most of the way.
                    (least, best) = (s, (s, BackToLine((ex == l.BX && ey == l.BY ? l.AX : l.BX, ex == l.BX && ey == l.BY ? l.AY : l.BY), (ex, ey), x, y) is { } m ? [m, (ex, ey)] : [(ex, ey)], cell));
                }
            }
            return best;
        }

        /// <summary>The corners of the way from here to the goal, the goal last. Null when there is no way.</summary>
        public (double X, double Y)[]? Path(double x, double y)
        {
            var bridge = OnLink(x, y);
            if (Goal is not { } goal || (bridge?.Cell ?? From(x, y)) is not { } at) return null;
            int n = _map._n;
            var cells = new List<(double X, double Y)>();
            var time = new List<double>();
            // Where a link begins or ends the way has a corner of its own, at exactly that place.
            var fix = new HashSet<int>();
            (double X, double Y)? entry = null;
            for (int i = at; i >= 0; i = _next[i])
            {
                cells.Add((_map.Middle(i % n), _map.Middle(i / n)));
                time.Add(_time[i]);
                if (_over[i] == 0) continue;
                var l = _map._links[Math.Abs(_over[i]) - 1];
                var (from, to) = _over[i] > 0 ? ((l.AX, l.AY), (l.BX, l.BY)) : ((l.BX, l.BY), (l.AX, l.AY));
                if (cells.Count == 1 && bridge is null) entry = BackToLine(from, to, x, y);
                cells[^1] = from;
                fix.Add(cells.Count - 1);
                i = _next[i];
                cells.Add(to);
                time.Add(_time[i]);
                fix.Add(cells.Count - 1);
            }
            var corners = new List<(double, double)>();
            if (bridge is { } on) corners.AddRange(on.Way);
            if (entry is { } e) corners.Add(e);
            for (int i = 0; i < cells.Count - 1;)
            {
                int far = i + 1;
                if (fix.Contains(far)) { corners.Add(cells[far]); i = far; continue; }
                // As far ahead as a straight line is free and costs hardly more than the way along the cells.
                for (int j = i + 2; j < cells.Count && j <= i + 60; j++)
                {
                    if (Straight(cells[i], cells[j]) is { } cost && cost <= 1.03 * (time[i] - time[j]) + 0.2) far = j;
                    if (fix.Contains(j)) break;
                }
                corners.Add(cells[far]);
                i = far;
            }
            if (corners.Count > 0 && !_goalOnLink) corners.RemoveAt(corners.Count - 1);
            corners.Add(goal);
            return [.. corners];
        }

        private double? Straight((double X, double Y) a, (double X, double Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy), sum = 0;
            int steps = Math.Max(1, (int)Math.Ceiling(length / (0.5 * _map._cell)));
            for (int i = 0; i <= steps; i++)
            {
                float c = _map._cost[_map.Cell(a.Y + dy * i / steps) * _map._n + _map.Cell(a.X + dx * i / steps)];
                if (!float.IsFinite(c)) return null;
                sum += c;
            }
            return sum / (steps + 1) * length;
        }
    }
}

/// <summary>What a small wheeled vehicle does with the ground that a chart shows. Planning values, not measurements.</summary>
public static class LandTravel
{
    public const byte Water = 0, Meadow = 1, Field = 2, Forest = 3, Rock = 4, Asphalt = 5, Dirt = 6, Village = 7, Shore = 8, Bridge = 9;
    /// <summary>Steepest ground for the plan. The tyres hold more on dry ground and less in the mud.</summary>
    public const double MaxSlope = 0.30;

    /// <summary>
    /// Steepest ground for the plan when the soil holds this much water: a wheel in mud loses grip and sinks in at the same time. Half full makes no difference yet;
    /// in soaked fields and on soaked banks a small vehicle gets on only where it is level. Rough planning values, on the safe side of usual tyre figures.
    /// </summary>
    public static double SteepestOn(byte cover, double soilWater) => MaxSlope - Math.Clamp((soilWater - 0.45) / 0.5, 0, 1) * cover switch
    {
        Field or Shore => 0.30, Meadow => 0.20, Dirt or Village => 0.10, _ => 0
    };

    private const double WetBand = 0.05;

    public static double SecondsPerMeter(byte cover, double slope, double soilWater = 0)
    {
        double speed = cover switch { Asphalt or Bridge => 2.2, Dirt => 2.0, Village => 1.7, Meadow => 1.3, Field => 1.0, Rock => 0.9, Shore => 0.7, _ => 0 };
        if (speed <= 0) return double.PositiveInfinity;
        // Beyond the plan for wet soil the tyres still hold for a while, on a bank least of all. Such ground is dear: it is taken only where nothing else leads there, and whoever
        // sinks in goes back and marks the place.
        double over = cover == Bridge ? 0 : slope - SteepestOn(cover, soilWater), usual = (1 + 3 * Math.Max(0, slope - 0.05)) / speed;
        return over <= 0 ? usual : over <= WetBand && slope <= MaxSlope && cover != Shore ? 5 * usual : double.PositiveInfinity;
    }
}
