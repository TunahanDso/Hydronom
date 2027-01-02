namespace Hydronom.Simulation.Basin;

/// <param name="S">Way along the river in meters. It grows downstream and is 0 at the mouth of a side arm, or at the great confluence for the main river.</param>
/// <param name="LevelM">Height of the water surface before the flood.</param>
public readonly record struct RiverPoint(double X, double Y, double S, double HalfWidthM, double DepthM, double LevelM, double Tx, double Ty);

/// <param name="DischargeM3s">Water that it carries before the flood, at its lower end.</param>
public sealed record BasinRiver(string Name, string Joins, double DischargeM3s, RiverPoint[] Points);

/// <summary>The nearest place on a river, seen from somewhere in the basin.</summary>
internal readonly record struct RiverView(int River, double Distance, double Side, RiverPoint At)
{
    /// <summary>Way to the edge of the water: negative inside the river.</summary>
    public double Edge => Distance - At.HalfWidthM;
}

/// <summary>
/// One main river with seven arms. Which river joins which is fixed, so the places keep their names; bends, widths and depths come from the seed.
/// </summary>
internal sealed class RiverNetwork
{
    /// <summary>Around the great confluence the river is slow and its surface counts as level.</summary>
    public const double LevelReachM = 1250;
    public const string Main = "Birleşen Irmak", North = "Kuzey Kolu", East = "Doğu Kolu";

    private sealed record Plan(string Name, string Joins, double Q, double UpperWidth, double LowerWidth, double UpperDepth, double LowerDepth, double[][] Way);

    // Width and depth are those at the ends; near the confluence the plan adds its own bends.
    private static readonly Plan[] Plans =
    [
        new(Main, "", 320, 60, 118, 2.6, 7.2, [[3800, 6000], [3050, 4300], [1750, 3100], [1500, 2000], [760, 1240], [440, 720], [170, 340], [0, 0], [-110, -250], [-190, -520], [-330, -840], [-800, -1700], [-620, -2900], [-1700, -4200], [-1900, -6000]]),
        new(North, Main, 92, 34, 84, 1.8, 5.2, [[-3600, 6000], [-2600, 4200], [-1900, 2900], [-1120, 1720], [-690, 960], [-400, 470], [-150, 170], [0, 0]]),
        new(East, Main, 64, 30, 72, 1.6, 4.6, [[6000, 1300], [4200, 900], [2700, -200], [1500, -330], [860, -230], [430, -190], [120, -130], [-60, -130]]),
        new("Karaçam Deresi", East, 14, 14, 30, 0.8, 2.0, [[4200, -6000], [3400, -3900], [2300, -2100], [1700, -1100], [1500, -330]]),
        new("Sisli Çay", North, 17, 16, 34, 0.9, 2.2, [[-6000, 3300], [-4700, 3500], [-3200, 2700], [-1900, 2900]]),
        new("Taşkın Kolu", Main, 25, 20, 44, 1.0, 2.6, [[-6000, -900], [-4400, -1300], [-2700, -1000], [-1700, -1500], [-800, -1700]]),
        new("Güney Kolu", Main, 21, 18, 38, 1.0, 2.4, [[2200, -6000], [1500, -4600], [700, -3600], [-620, -2900]]),
        new("Yukarı Kol", Main, 28, 22, 44, 1.2, 2.8, [[6000, 3800], [4700, 3300], [3200, 2500], [1500, 2000]])
    ];

    public IReadOnlyList<BasinRiver> Rivers { get; }

    public RiverNetwork(uint seed)
    {
        var rivers = new List<BasinRiver>();
        for (int i = 0; i < Plans.Length; i++) rivers.Add(Build(Plans[i], new(seed + 7919u * (uint)(i + 1)), rivers));
        Rivers = rivers;
    }

    private static BasinRiver Build(Plan plan, BasinNoise noise, List<BasinRiver> before)
    {
        // A smooth line through the points of the plan, then bends to the side that fade out at both ends of the plan and at the confluence.
        var line = new List<(double X, double Y)>();
        var way = plan.Way;
        for (int i = 0; i + 1 < way.Length; i++)
        {
            double[] a = way[Math.Max(0, i - 1)], b = way[i], c = way[i + 1], d = way[Math.Min(way.Length - 1, i + 2)];
            int n = Math.Max(2, (int)(Math.Sqrt(Math.Pow(c[0] - b[0], 2) + Math.Pow(c[1] - b[1], 2)) / 16));
            for (int k = 0; k < n; k++)
            {
                double t = (double)k / n, t2 = t * t, t3 = t2 * t;
                double P(int j) => 0.5 * (2 * b[j] + (c[j] - a[j]) * t + (2 * a[j] - 5 * b[j] + 4 * c[j] - d[j]) * t2 + (3 * b[j] - a[j] - 3 * c[j] + d[j]) * t3);
                line.Add((P(0), P(1)));
            }
        }
        line.Add((way[^1][0], way[^1][1]));
        var s = Along(line);
        double mouth = plan.Joins.Length == 0 ? s[line.FindIndex(p => p.X * p.X + p.Y * p.Y < 1)] : s[^1], end = s[^1];
        var bent = new List<(double X, double Y)>();
        for (int i = 0; i < line.Count; i++)
        {
            var (x, y) = line[i];
            double dx = line[Math.Min(line.Count - 1, i + 1)].X - line[Math.Max(0, i - 1)].X, dy = line[Math.Min(line.Count - 1, i + 1)].Y - line[Math.Max(0, i - 1)].Y, l = Math.Sqrt(dx * dx + dy * dy);
            double off = Math.Abs(s[i] - mouth), fade = Math.Clamp(off / 500, 0, 1) * Math.Clamp((end - s[i]) / 300 + (plan.Joins.Length == 0 ? 1 : 0), 0, 1);
            double bend = fade * (off < LevelReachM ? 26 : 26 + Math.Min(120, (off - LevelReachM) * 0.1)) * noise.Sum(s[i], 0, off < LevelReachM ? 420 : 760, 2);
            bent.Add((x - dy / l * bend, y + dx / l * bend));
        }
        s = Along(bent);
        mouth = plan.Joins.Length == 0 ? s[Enumerable.Range(0, bent.Count).MinBy(i => bent[i].X * bent[i].X + bent[i].Y * bent[i].Y)] : s[^1];
        double floor = 0;
        if (plan.Joins.Length > 0)
        {
            var (x, y) = bent[^1];
            floor = before.First(r => r.Name == plan.Joins).Points.MinBy(p => Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2)).LevelM;
        }
        var points = new RiverPoint[bent.Count];
        for (int i = 0; i < bent.Count; i++)
        {
            var (x, y) = bent[i];
            var (p, q) = (bent[Math.Max(0, i - 1)], bent[Math.Min(bent.Count - 1, i + 1)]);
            double l = Math.Sqrt(Math.Pow(q.X - p.X, 2) + Math.Pow(q.Y - p.Y, 2)), at = s[i] - mouth, share = Math.Clamp(at < 0 ? 1 + at / mouth : 1, 0, 1);
            double width = (plan.UpperWidth + (plan.LowerWidth - plan.UpperWidth) * Math.Pow(share, 1.5)) * (1 + 0.14 * noise.At(s[i], 300, 330));
            double depth = (plan.UpperDepth + (plan.LowerDepth - plan.UpperDepth) * Math.Pow(share, 1.5)) * (1 + 0.16 * noise.At(s[i], 900, 210));
            // Around the confluence the surface is level. Above that reach it climbs by a few meters per kilometer, below it falls again.
            bool great = plan.Name is Main or North or East;
            double beyond = Math.Max(0, Math.Abs(at) - (great ? LevelReachM : 0)), level = floor + (at > 0 ? -0.002 : great ? 0.005 : 0.007) * beyond;
            points[i] = new(x, y, at, width / 2, depth, level, (q.X - p.X) / l, (q.Y - p.Y) / l);
        }
        return new(plan.Name, plan.Joins, plan.Q, points);
    }

    private static double[] Along(List<(double X, double Y)> line)
    {
        var s = new double[line.Count];
        for (int i = 1; i < s.Length; i++) s[i] = s[i - 1] + Math.Sqrt(Math.Pow(line[i].X - line[i - 1].X, 2) + Math.Pow(line[i].Y - line[i - 1].Y, 2));
        return s;
    }

    /// <summary>The nearest place of one river. <see cref="RiverView.Side"/> is positive on the left bank, looking downstream.</summary>
    public RiverView View(int river, double x, double y)
    {
        var p = Rivers[river].Points;
        double best = double.PositiveInfinity, share = 0;
        int at = 0;
        // First every eighth point, then the pieces around the nearest of them.
        for (int i = 0; i < p.Length; i += 8)
        {
            double ex = p[i].X - x, ey = p[i].Y - y, d = ex * ex + ey * ey;
            if (d < best) (best, at) = (d, i);
        }
        int from = Math.Max(0, at - 9), to = Math.Min(p.Length - 1, at + 9);
        best = double.PositiveInfinity;
        for (int i = from; i < to; i++)
        {
            double dx = p[i + 1].X - p[i].X, dy = p[i + 1].Y - p[i].Y, t = Math.Clamp(((x - p[i].X) * dx + (y - p[i].Y) * dy) / (dx * dx + dy * dy), 0, 1);
            double ex = p[i].X + t * dx - x, ey = p[i].Y + t * dy - y, d = ex * ex + ey * ey;
            if (d < best) (best, at, share) = (d, i, t);
        }
        var (a, b) = (p[at], p[at + 1]);
        double M(double u, double v) => u + (v - u) * share;
        double tx = M(a.Tx, b.Tx), ty = M(a.Ty, b.Ty), l = Math.Sqrt(tx * tx + ty * ty);
        var here = new RiverPoint(M(a.X, b.X), M(a.Y, b.Y), M(a.S, b.S), M(a.HalfWidthM, b.HalfWidthM), M(a.DepthM, b.DepthM), M(a.LevelM, b.LevelM), tx / l, ty / l);
        double side = (y - here.Y) * here.Tx - (x - here.X) * here.Ty;
        return new(river, Math.Sqrt(best), side, here);
    }

    /// <summary>A place on a river by its name and its way from the confluence or mouth.</summary>
    public RiverPoint At(string river, double s)
    {
        var p = Rivers.First(r => r.Name == river).Points;
        int i = Math.Clamp(Array.FindIndex(p, q => q.S >= s), 1, p.Length - 1);
        double k = Math.Clamp((s - p[i - 1].S) / Math.Max(1e-9, p[i].S - p[i - 1].S), 0, 1);
        double M(double a, double b) => a + (b - a) * k;
        double tx = M(p[i - 1].Tx, p[i].Tx), ty = M(p[i - 1].Ty, p[i].Ty), l = Math.Sqrt(tx * tx + ty * ty);
        return new(M(p[i - 1].X, p[i].X), M(p[i - 1].Y, p[i].Y), s, M(p[i - 1].HalfWidthM, p[i].HalfWidthM), M(p[i - 1].DepthM, p[i].DepthM), M(p[i - 1].LevelM, p[i].LevelM), tx / l, ty / l);
    }
}
