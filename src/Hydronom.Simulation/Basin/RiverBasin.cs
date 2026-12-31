using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Basin;

public enum BasinCover : byte { Water, Meadow, Field, Forest, Rock, Asphalt, Dirt, Village, Shore }

/// <param name="AlongX">Unit vector from the one bank to the other.</param>
/// <param name="HalfLengthM">Half of the way from bank head to bank head.</param>
public sealed record BasinBridge(string Id, string Name, string River, double X, double Y, double AlongX, double AlongY, double HalfLengthM, double HalfWidthM, double DeckZ, double HeadZ)
{
    /// <summary>The slab that carries the road from the bank head onto the bridge: the ground falls away already before the deck begins.</summary>
    public const double ApproachSlabM = 4;

    /// <summary>Height of the road on the bridge over the level of the river before the flood. Null beside it.</summary>
    public double? Deck(double x, double y, double margin = 0)
    {
        double u = (x - X) * AlongX + (y - Y) * AlongY, v = (y - Y) * AlongX - (x - X) * AlongY;
        if (Math.Abs(u) > HalfLengthM + ApproachSlabM || Math.Abs(v) > HalfWidthM + margin) return null;
        double k = Math.Min(1, Math.Abs(u) / HalfLengthM);
        return HeadZ + (DeckZ - HeadZ) * (1 - k * k);
    }
}

public sealed record BasinRoad(string Id, bool Asphalt, double[][] Line)
{
    public double HalfWidthM => Asphalt ? 3.6 : 2.4;
}

public sealed record BasinBuilding(string Id, double X, double Y, double RadiusM, double BaseZ, double HeightM);
public sealed record BasinPlace(string Id, string Name, string Kind, double X, double Y);
public sealed record BasinRock(string Id, double X, double Y, double RadiusM, double BottomZ, double TopZ, bool Charted);

/// <summary>
/// A mountain basin of 12 by 12 km with one river, seven arms, an island, bridges, roads and villages. It is made from one seed and is the same each time.
/// Heights count from the surface of the river around the great confluence before the flood; the confluence is the origin, x points east and y north.
/// The middle of 1.8 by 1.8 km is worked out finely, because the vehicles move there. The rest is coarse land around it.
/// </summary>
public sealed class RiverBasin
{
    public const double SpanM = 12000, FineHalfM = 900, FineStepM = 4, CoarseStepM = 40, FlowStepM = 6;
    private const int FineN = (int)(2 * FineHalfM / FineStepM) + 1, CoarseN = (int)(SpanM / CoarseStepM) + 1, FlowN = (int)(2 * FineHalfM / FlowStepM) + 1;
    private readonly RiverNetwork _net;
    private readonly BasinNoise _hills, _soil, _wood;
    private readonly float[] _fine = new float[FineN * FineN], _coarse = new float[CoarseN * CoarseN], _flowX = new float[FlowN * FlowN], _flowY = new float[FlowN * FlowN];
    private readonly byte[] _fineCover = new byte[FineN * FineN], _coarseCover = new byte[CoarseN * CoarseN];
    private readonly (double X, double Y, double Tx, double Ty, double A, double B) _island;

    public int Seed { get; }
    public IReadOnlyList<BasinRiver> Rivers => _net.Rivers;
    public IReadOnlyList<BasinBridge> Bridges { get; }
    public IReadOnlyList<BasinRoad> Roads { get; }
    public IReadOnlyList<BasinBuilding> Buildings { get; }
    public IReadOnlyList<BasinRock> Rocks { get; }
    public IReadOnlyList<BasinPlace> Places { get; }

    public RiverBasin(int seed)
    {
        Seed = seed;
        uint h = unchecked((uint)seed * 2654435761u + 97u);
        _net = new(h);
        (_hills, _soil, _wood) = (new(h ^ 0x51ED270Bu), new(h ^ 0x2C1B3C6Du), new(h ^ 0x9E3779B9u));
        var i = _net.At(RiverNetwork.Main, 500);
        // The island leaves a narrow deep arm on the right bank and a wide shallow one on the left.
        _island = (i.X + i.Ty * 11, i.Y - i.Tx * 11, i.Tx, i.Ty, 118, 32);
        Parallel.For(0, FineN, y => { for (int x = 0; x < FineN; x++) _fine[y * FineN + x] = (float)Land(-FineHalfM + x * FineStepM, -FineHalfM + y * FineStepM); });
        Bridges = [Bridge("cinar-koprusu", "Çınar Köprüsü", RiverNetwork.East, -470), Bridge("kirik-kopru", "Kırık Köprü", RiverNetwork.Main, -520), Bridge("tas-kopru", "Taş Köprü", RiverNetwork.North, -500), Bridge("guney-koprusu", "Güney Köprüsü", RiverNetwork.Main, 715)];
        Places = Settle();
        Roads = Build();
        // The rescue centre stands on made ground above the highest flood, and its roads lead up to it.
        var centre = Places.First(p => p.Id == "umut-istasyonu");
        Raise(centre.X, centre.Y, CentreZ, 32, 18);
        foreach (var road in Roads) Grade(road);
        Parallel.For(0, CoarseN, y => { for (int x = 0; x < CoarseN; x++) _coarse[y * CoarseN + x] = (float)Land(-SpanM / 2 + x * CoarseStepM, -SpanM / 2 + y * CoarseStepM); });
        RoadDistance(0, 0, out _); // Fills the cells before several threads ask.
        Buildings = House();
        Rocks = Scatter();
        Cover();
        Flow();
    }

    // ---- The land ----

    private static double Smooth(double a, double b, double v) { v = Math.Clamp((v - a) / (b - a), 0, 1); return v * v * (3 - 2 * v); }

    /// <summary>Way to the island's shore: negative on the island.</summary>
    private double Island(double x, double y)
    {
        double dx = x - _island.X, dy = y - _island.Y, u = dx * _island.Tx + dy * _island.Ty, v = dy * _island.Tx - dx * _island.Ty;
        return (Math.Sqrt(u * u / (_island.A * _island.A) + v * v / (_island.B * _island.B)) - 1) * _island.B;
    }

    /// <summary>The side arms join far outside the fine middle. In it only the three great rivers count.</summary>
    private int Reach(double x, double y) => Math.Abs(x) < FineHalfM + 60 && Math.Abs(y) < FineHalfM + 60 ? 3 : _net.Rivers.Count;

    /// <summary>The river is wider where the island lies in it.</summary>
    private static double Widened(in RiverView v) => v.At.HalfWidthM + (v.River == 0 && Math.Abs(v.At.S - 500) < 700 ? 46 * Math.Exp(-(v.At.S - 500) * (v.At.S - 500) / 28900) : 0);

    private double Land(double x, double y)
    {
        double edge = double.PositiveInfinity, bed = double.PositiveInfinity, level = 0, weight = 0;
        for (int r = 0, n = Reach(x, y); r < n; r++)
        {
            var v = _net.View(r, x, y);
            double half = Widened(v), e = v.Distance - half, g = Math.Max(0, e) + 40, w = 1 / (g * g * g);
            (level, weight) = (level + w * v.At.LevelM, weight + w);
            edge = Math.Min(edge, e);
            if (e >= 0) continue;
            double q = v.Distance / half, deep = v.At.DepthM * Math.Pow(1 - Math.Pow(q, 2.6), 0.8) * (1 + 0.12 * _soil.Sum(x, y, 46, 2));
            if (r == 0 && Island(x, y) is var i && i < 90)
            {
                // The wide arm east of the island is a shoal, the narrow one is scoured out.
                double beside = (x - _island.X) * -_island.Ty + (y - _island.Y) * _island.Tx, along = Math.Abs((x - _island.X) * _island.Tx + (y - _island.Y) * _island.Ty);
                double inArm = 1 - Smooth(_island.A - 10, _island.A + 50, along);
                if (beside > 0) deep = Math.Min(deep, deep + inArm * (Math.Min(deep, 1.25 + 0.3 * _soil.At(x, y, 27)) - deep));
                else deep *= 1 + 0.3 * inArm;
                deep = i <= 0 ? 0 : deep * Smooth(-4, 13, i);
            }
            bed = Math.Min(bed, v.At.LevelM - Math.Max(0.05, deep));
        }
        level /= weight;
        if (Island(x, y) is var inside && inside < 0) return Math.Min(3.4, 0.25 + 2.2 * (1 - Math.Exp(inside / 9)) + 0.3 * _soil.At(x, y, 30) * Smooth(0, 12, -inside));
        if (double.IsFinite(bed)) return bed;
        // Bank, flood plain, then the slopes. The plain is wide in the west, where the flood gathers.
        double plain = (edge < 0 ? 0 : 1) * (95 + 75 * (1 + _hills.Sum(x, y, 1500, 2)) + 260 * Smooth(-1200, -3200, x) * Smooth(1200, 300, Math.Abs(y + 1100)));
        double bank = 1.25 * (1 - Math.Exp(-edge / 4.5)) + 0.35 * Smooth(0, 40, edge), flat = 0.011 * Math.Min(edge, plain), up = Math.Max(0, edge - plain);
        double far = Smooth(900, 3600, Math.Sqrt(x * x + y * y)), tall = 150 + 720 * far;
        double ridge = _hills.Ridge(x, y, 2300, 4), rise = Smooth(0, 620 + 500 * far, up) * tall * (0.22 + 0.95 * ridge) + 0.03 * up;
        double rough = _soil.Sum(x, y, 90, 3) * (0.5 * Smooth(8, 60, edge) + 6 * Smooth(0, 400, up));
        return level + bank + flat + rise + rough;
    }

    // ---- Bridges, places and roads ----

    private BasinBridge Bridge(string id, string name, string river, double s)
    {
        var p = _net.At(river, s);
        double half = Widened(new(river == RiverNetwork.Main ? 0 : 1, 0, 0, p)) + 11;
        return new(id, name, river, p.X, p.Y, -p.Ty, p.Tx, half, 3.8, 7.6, 5.2);
    }

    /// <summary>A place on the bank: so far beyond the edge of the water, left or right of the river.</summary>
    private (double X, double Y) Bank(string river, double s, bool left, double beyond)
    {
        var p = _net.At(river, s);
        double d = (Widened(new(river == RiverNetwork.Main ? 0 : 1, 0, 0, p)) + beyond) * (left ? 1 : -1);
        return (p.X - p.Ty * d, p.Y + p.Tx * d);
    }

    private BasinPlace[] Settle()
    {
        BasinPlace P(string id, string name, string kind, (double X, double Y) at) => new(id, name, kind, Math.Round(at.X, 1), Math.Round(at.Y, 1));
        return
        [
            P("umut-istasyonu", "Umut İstasyonu", "rescue-centre", Bank(RiverNetwork.Main, 215, true, 46)),
            P("kayip-iskele", "Kayıp İskele", "pier", Bank(RiverNetwork.Main, 215, true, -13)),
            P("yamac-koyu", "Yamaç Köyü", "village", Bank(RiverNetwork.Main, -330, true, 120)),
            P("taskin-ovasi", "Taşkın Ovası", "farmland", Bank(RiverNetwork.Main, -430, false, 105)),
            P("karacam-koyu", "Karaçam Köyü", "village", Bank(RiverNetwork.Main, 330, false, 150)),
            P("cinar-adasi", "Çınar Adası", "island", (_island.X, _island.Y)),
            P("darbogaz", "Darboğaz", "narrows", (_island.X + _island.Ty * 62, _island.Y - _island.Tx * 62)),
            P("kayalik-gecit", "Kayalık Geçit", "shoal", (_island.X - _island.Ty * 72, _island.Y + _island.Tx * 72)),
            P("sessiz-kiyi", "Sessiz Kıyı", "sheltered-bay", Bank(RiverNetwork.North, -230, false, -9)),
            P("birlesim", "Birleşim Havzası", "confluence", (0, 0)),
            P("son-gecis", "Son Geçiş", "crossing", (_net.At(RiverNetwork.Main, 715).X, _net.At(RiverNetwork.Main, 715).Y)),
            P("karacam-vadisi", "Karaçam Vadisi", "valley", (2300, -2100)),
            P("sisli-gecit", "Sisli Geçit", "pass", (-3050, 1300))
        ];
    }

    private BasinPlace Place(string id) => Places.First(p => p.Id == id);

    private BasinRoad[] Build()
    {
        (double X, double Y) Head(int b, int side) => (Bridges[b].X + side * Bridges[b].AlongX * (Bridges[b].HalfLengthM + 6), Bridges[b].Y + side * Bridges[b].AlongY * (Bridges[b].HalfLengthM + 6));
        (double X, double Y) At(string id) => (Place(id).X, Place(id).Y);
        // Side +1 is the left bank, looking downstream.
        (string Id, bool Asphalt, (double X, double Y) A, (double X, double Y) B)[] plans =
        [
            ("yol-istasyon", true, At("umut-istasyonu"), Head(0, 1)), ("yol-yamac", true, Head(0, -1), At("yamac-koyu")), ("yol-kirik", true, At("yamac-koyu"), Head(1, 1)),
            ("yol-ova", true, Head(1, -1), At("taskin-ovasi")), ("yol-tas", false, At("taskin-ovasi"), Head(2, 1)), ("yol-karacam", false, Head(2, -1), At("karacam-koyu")),
            ("yol-bati", true, At("karacam-koyu"), Head(3, -1)), ("yol-guney", true, Head(3, 1), At("umut-istasyonu"))
        ];
        var roads = new List<BasinRoad>();
        foreach (var p in plans)
        {
            var line = Way(p.A, p.B, FineFree, -FineHalfM, 8, (int)(2 * FineHalfM / 8));
            if (line is not null) roads.Add(new(p.Id, p.Asphalt, line));
        }
        // From the villages out of the fine middle, over the passes to the edge of the basin.
        (string Id, (double X, double Y) A, (double X, double Y) B)[] far =
            [("yol-kuzeydogu", At("yamac-koyu"), (5900, 2700)), ("yol-bati-gecidi", At("karacam-koyu"), (-3050, 1300)), ("yol-sisli", (-3050, 1300), (-5900, 900)), ("yol-vadi", At("umut-istasyonu"), (2300, -2150)), ("yol-guneydogu", (2300, -2150), (4500, -5900)), ("yol-kuzey", At("taskin-ovasi"), (600, 5900))];
        foreach (var (id, a, b) in far)
            if (Way(a, b, (x, y) => Rough(x, y), -SpanM / 2, 60, (int)(SpanM / 60)) is { } line) roads.Add(new(id, false, line));
        return [.. roads];
    }

    private double? FineFree(double x, double y)
    {
        if (Math.Abs(x) > FineHalfM - 12 || Math.Abs(y) > FineHalfM - 12) return null;
        double z = Fine(_fine, x, y);
        if (z < 0.9) return null;
        double e = double.PositiveInfinity;
        for (int r = 0; r < 3; r++) if (_net.View(r, x, y) is var v) e = Math.Min(e, v.Distance - Widened(v));
        return z + (e < 16 ? 1000 : 0); // The cost of going along the very edge comes as a mark on the height.
    }

    private double? Rough(double x, double y)
    {
        double e = double.PositiveInfinity;
        for (int r = 0, n = Reach(x, y); r < n; r++) if (_net.View(r, x, y) is var v) e = Math.Min(e, v.Distance - Widened(v));
        return Math.Abs(x) > SpanM / 2 || Math.Abs(y) > SpanM / 2 ? null : Land(x, y) + (e < 25 ? 1000 : 0);
    }

    /// <summary>The cheapest way over the land: long rather than steep. Side arms may be forded far from the middle, at a high price.</summary>
    private static double[][]? Way((double X, double Y) from, (double X, double Y) to, Func<double, double, double?> land, double min, double cell, int n)
    {
        int Cell(double v) => Math.Clamp((int)((v - min) / cell), 0, n - 1);
        var z = new double?[n * n];
        var known = new bool[n * n];
        double? Z(int i) { if (!known[i]) (known[i], z[i]) = (true, land(min + (i % n + 0.5) * cell, min + (i / n + 0.5) * cell)); return z[i]; }
        int start = Cell(from.X) + n * Cell(from.Y), goal = Cell(to.X) + n * Cell(to.Y);
        var cost = new Dictionary<int, double> { [start] = 0 };
        var came = new Dictionary<int, int>();
        var open = new PriorityQueue<int, (double, int)>();
        var done = new HashSet<int>();
        open.Enqueue(start, (0, start));
        while (open.TryDequeue(out int i, out _))
        {
            if (!done.Add(i)) continue;
            if (i == goal) break;
            int cx = i % n, cy = i / n;
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int most = Math.Max(Math.Abs(dx), Math.Abs(dy)), x = cx + dx, y = cy + dy, j = y * n + x;
                    if (most == 0 || most == 2 && Math.Abs(dx * dy) != 2 || x < 0 || y < 0 || x >= n || y >= n || done.Contains(j) || (Z(j) is not { } zj && j != goal)) continue;
                    double length = Math.Sqrt(dx * dx + dy * dy) * cell, a = (Z(i) ?? 0) % 1000, b = (Z(j) ?? 0) % 1000, slope = Math.Abs(b - a) / length;
                    double c = cost[i] + length * (1 + Math.Pow(slope / 0.07, 2)) * ((Z(j) ?? 0) >= 1000 ? 3.5 : 1);
                    if (c >= cost.GetValueOrDefault(j, double.PositiveInfinity)) continue;
                    (cost[j], came[j]) = (c, i);
                    double hx = (goal % n - x) * cell, hy = (goal / n - y) * cell;
                    open.Enqueue(j, (c + Math.Sqrt(hx * hx + hy * hy), j));
                }
        }
        if (!came.ContainsKey(goal) && start != goal) return null;
        var line = new List<double[]> { new[] { to.X, to.Y } };
        for (int i = goal; came.TryGetValue(i, out int p) && p != start; i = p) line.Add([min + (p % n + 0.5) * cell, min + (p / n + 0.5) * cell]);
        line.Add([from.X, from.Y]);
        line.Reverse();
        // Corners become curves.
        for (int k = 0; k < 2; k++)
        {
            var round = new List<double[]> { line[0] };
            for (int i = 0; i + 1 < line.Count; i++)
            {
                double[] a = line[i], b = line[i + 1];
                if (i > 0) round.Add([a[0] * 0.75 + b[0] * 0.25, a[1] * 0.75 + b[1] * 0.25]);
                if (i + 2 < line.Count) round.Add([a[0] * 0.25 + b[0] * 0.75, a[1] * 0.25 + b[1] * 0.75]);
            }
            round.Add(line[^1]);
            line = round;
        }
        return [.. line.Select(p => new[] { Math.Round(p[0], 1), Math.Round(p[1], 1) })];
    }

    /// <summary>Cuts the road into the slope: along it no steeper than eight in a hundred, across it level, with shoulders. The heads of the bridges stay where they are.</summary>
    private void Grade(BasinRoad road)
    {
        var dense = new List<(double X, double Y)>();
        for (int i = 0; i + 1 < road.Line.Length; i++)
        {
            double[] a = road.Line[i], b = road.Line[i + 1];
            int n = Math.Max(1, (int)(Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[1] - a[1], 2)) / 3));
            for (int k = 0; k < n; k++) dense.Add((a[0] + (b[0] - a[0]) * k / n, a[1] + (b[1] - a[1]) * k / n));
        }
        dense.Add((road.Line[^1][0], road.Line[^1][1]));
        dense = [.. dense.TakeWhile(p => Math.Abs(p.X) < FineHalfM && Math.Abs(p.Y) < FineHalfM)];
        if (dense.Count < 3) return;
        double? Head((double X, double Y) p) => Bridges.FirstOrDefault(b => Math.Abs(Math.Sqrt(Math.Pow(p.X - b.X, 2) + Math.Pow(p.Y - b.Y, 2)) - b.HalfLengthM - 6) < 3)?.HeadZ;
        var z = dense.Select(p => Math.Max(1.7, (double)Fine(_fine, p.X, p.Y))).ToArray();
        double? first = Head(dense[0]), last = Head(dense[^1]);
        for (int round = 0; round < 60; round++)
        {
            for (int i = 1; i + 1 < z.Length; i++) z[i] = 0.25 * z[i - 1] + 0.5 * z[i] + 0.25 * z[i + 1];
            if (first is { } f) for (int i = 0; i < Math.Min(4, z.Length); i++) z[i] = f;
            if (last is { } l) for (int i = Math.Max(0, z.Length - 4); i < z.Length; i++) z[i] = l;
        }
        const double steep = 0.08 * 3.2;
        void Limit(int i, int from) => z[i] = Math.Clamp(z[i], z[from] - steep, z[from] + steep);
        if (first is not null || last is null) for (int i = 1; i < z.Length; i++) Limit(i, i - 1);
        if (last is not null) for (int i = z.Length - 2; i >= (first is null ? 0 : 1); i--) Limit(i, i + 1);
        // Each cell takes the height of the nearest piece of the road, less and less with the distance.
        double wide = road.HalfWidthM + 1.5, shoulder = wide + 11;
        var near = new Dictionary<int, (double D, double Z)>();
        for (int i = 0; i < dense.Count; i++)
        {
            int cx = (int)((dense[i].X + FineHalfM) / FineStepM), cy = (int)((dense[i].Y + FineHalfM) / FineStepM), r = (int)(shoulder / FineStepM) + 1;
            for (int y = Math.Max(0, cy - r); y <= Math.Min(FineN - 1, cy + r); y++)
                for (int x = Math.Max(0, cx - r); x <= Math.Min(FineN - 1, cx + r); x++)
                {
                    double d = Math.Sqrt(Math.Pow(-FineHalfM + x * FineStepM - dense[i].X, 2) + Math.Pow(-FineHalfM + y * FineStepM - dense[i].Y, 2));
                    if (d < shoulder && (!near.TryGetValue(y * FineN + x, out var known) || d < known.D)) near[y * FineN + x] = (d, z[i]);
                }
        }
        foreach (var (i, (d, height)) in near)
        {
            if (_fine[i] < 0.15f) continue; // The river keeps its bed.
            double k = 1 - Smooth(wide, shoulder, d);
            _fine[i] = (float)(_fine[i] + (height - _fine[i]) * k);
        }
    }

    /// <summary>Height of the rescue centre over the mean level of the river. The highest wave of all disasters stays more than a meter below it.</summary>
    public const double CentreZ = 3.8;

    private void Raise(double x, double y, double z, double flatM, double skirtM)
    {
        for (int j = 0; j < FineN; j++)
            for (int i = 0; i < FineN; i++)
            {
                double d = Math.Sqrt(Math.Pow(-FineHalfM + i * FineStepM - x, 2) + Math.Pow(-FineHalfM + j * FineStepM - y, 2));
                ref float at = ref _fine[j * FineN + i];
                if (d < flatM + skirtM && at >= 0.15f && at < z) at = (float)(at + (z - at) * (1 - Smooth(flatM, flatM + skirtM, d)));
            }
    }

    private const double NearRoadM = 60;
    private Dictionary<(int, int), List<(double[] A, double[] B, BasinRoad Road)>>? _roadCells;

    /// <summary>Way to the nearest road, as far as <see cref="NearRoadM"/>. Infinite beyond it.</summary>
    private double RoadDistance(double x, double y, out BasinRoad? nearest)
    {
        if (_roadCells is null)
        {
            var cells = new Dictionary<(int, int), List<(double[], double[], BasinRoad)>>();
            foreach (var road in Roads)
                for (int i = 0; i + 1 < road.Line.Length; i++)
                {
                    double[] a = road.Line[i], b = road.Line[i + 1];
                    for (int cy = (int)Math.Floor((Math.Min(a[1], b[1]) - NearRoadM) / NearRoadM); cy <= (int)Math.Floor((Math.Max(a[1], b[1]) + NearRoadM) / NearRoadM); cy++)
                        for (int cx = (int)Math.Floor((Math.Min(a[0], b[0]) - NearRoadM) / NearRoadM); cx <= (int)Math.Floor((Math.Max(a[0], b[0]) + NearRoadM) / NearRoadM); cx++)
                        {
                            if (!cells.TryGetValue((cx, cy), out var list)) cells[(cx, cy)] = list = [];
                            list.Add((a, b, road));
                        }
                }
            _roadCells = cells;
        }
        double best = NearRoadM * NearRoadM;
        nearest = null;
        foreach (var (a, b, road) in _roadCells.GetValueOrDefault(((int)Math.Floor(x / NearRoadM), (int)Math.Floor(y / NearRoadM))) ?? [])
        {
            double dx = b[0] - a[0], dy = b[1] - a[1], l = dx * dx + dy * dy;
            if (l < 1e-9) continue;
            double t = Math.Clamp(((x - a[0]) * dx + (y - a[1]) * dy) / l, 0, 1), d = Math.Pow(a[0] + t * dx - x, 2) + Math.Pow(a[1] + t * dy - y, 2);
            if (d < best) (best, nearest) = (d, road);
        }
        return nearest is null ? double.PositiveInfinity : Math.Sqrt(best);
    }

    /// <summary>Way to the nearest road within 60 m, infinite beyond it.</summary>
    public double ToRoad(double x, double y) => RoadDistance(x, y, out _);

    private BasinBuilding[] House()
    {
        var random = new Random(Seed * 48271 + 11);
        var all = new List<BasinBuilding>();
        foreach (var (id, count, spread) in new[] { ("yamac-koyu", 13, 95.0), ("karacam-koyu", 11, 85.0), ("taskin-ovasi", 5, 80.0), ("umut-istasyonu", 3, 34.0) })
        {
            var p = Place(id);
            for (int tries = 0, n = 0; tries < 900 && n < count; tries++)
            {
                double a = random.NextDouble() * 2 * Math.PI, d = Math.Sqrt(random.NextDouble()) * spread, x = p.X + Math.Cos(a) * d, y = p.Y + Math.Sin(a) * d, r = 3.2 + random.NextDouble() * 1.8;
                double z = Fine(_fine, x, y), road = RoadDistance(x, y, out _);
                if (z < 1.4 || road < r + 8 || road > NearRoadM || Slope(x, y) > 0.3 || all.Exists(o => Math.Sqrt(Math.Pow(o.X - x, 2) + Math.Pow(o.Y - y, 2)) < o.RadiusM + r + 7) || (id == "umut-istasyonu" && d < 20)) continue;
                all.Add(new($"ev-{id}-{++n}", Math.Round(x, 1), Math.Round(y, 1), Math.Round(r, 1), Math.Round(z, 1), Math.Round(4.5 + random.NextDouble() * 4, 1)));
            }
        }
        return [.. all];
    }

    /// <summary>Rocks in the shoal and along the banks. The old ones stand in the chart; the flood has brought others.</summary>
    private BasinRock[] Scatter()
    {
        var random = new Random(Seed * 69621 + 5);
        var all = new List<BasinRock>();
        void Try(string id, int count, Func<(double X, double Y)> where, double least, double most, bool charted, double apart)
        {
            for (int tries = 0, n = 0; tries < 2000 && n < count; tries++)
            {
                var (x, y) = where();
                double z = Fine(_fine, x, y), r = 0.6 + random.NextDouble() * 1.1;
                if (z > -least || z < -most || all.Exists(o => Math.Sqrt(Math.Pow(o.X - x, 2) + Math.Pow(o.Y - y, 2)) < o.RadiusM + r + apart) || Bridges.Any(b => Math.Sqrt(Math.Pow(b.X - x, 2) + Math.Pow(b.Y - y, 2)) < 30)) continue;
                all.Add(new($"{id}-{++n}", Math.Round(x, 1), Math.Round(y, 1), Math.Round(r, 1), Math.Round(z - 0.5, 1), Math.Round(-0.35 + random.NextDouble() * 1.3, 1), charted));
            }
        }
        (double, double) East() { double u = (random.NextDouble() * 2 - 1) * 125, v = 38 + random.NextDouble() * 75; return (_island.X + _island.Tx * u - _island.Ty * v, _island.Y + _island.Ty * u + _island.Tx * v); }
        (double, double) Side() { var river = _net.Rivers[random.Next(3)]; var p = river.Points[random.Next(river.Points.Length)]; double d = p.HalfWidthM * (random.NextDouble() < 0.5 ? -1 : 1) * (0.55 + 0.4 * random.NextDouble()); return (p.X - p.Ty * d, p.Y + p.Tx * d); }
        Try("kaya-gecit", 5, East, 0.4, 2, true, 13);
        Try("kaya-yeni", 3, East, 0.4, 2, false, 13);
        Try("kaya-kiyi", 9, Side, 0.6, 3.5, true, 30);
        return [.. all];
    }

    private void Cover()
    {
        BasinCover Of(double x, double y, double z, double slope, bool fine)
        {
            BasinRoad? which = null;
            double road = fine ? RoadDistance(x, y, out which) : double.PositiveInfinity;
            if (z < Level(x, y)) return BasinCover.Water;
            if (which is not null && road < which.HalfWidthM + 0.8) return which.Asphalt ? BasinCover.Asphalt : BasinCover.Dirt;
            if (z < Level(x, y) + 1.0) return BasinCover.Shore;
            if (slope > 0.62) return BasinCover.Rock;
            if (fine && road < NearRoadM && Buildings.Any(b => Math.Pow(b.X - x, 2) + Math.Pow(b.Y - y, 2) < 26 * 26)) return BasinCover.Village;
            double wood = _wood.Sum(x, y, 260, 3) + 0.35 * Smooth(10, 60, z - Level(x, y));
            if (wood > 0.16 && road > 12) return BasinCover.Forest;
            return slope < 0.09 && _wood.At(x + 5000, y, 210) > 0.05 ? BasinCover.Field : BasinCover.Meadow;
        }
        Parallel.For(0, FineN, j =>
        {
            for (int i = 0; i < FineN; i++)
            {
                double x = -FineHalfM + i * FineStepM, y = -FineHalfM + j * FineStepM;
                _fineCover[j * FineN + i] = (byte)Of(x, y, _fine[j * FineN + i], Slope(x, y), true);
            }
        });
        Parallel.For(0, CoarseN, j =>
        {
            for (int i = 0; i < CoarseN; i++)
            {
                double x = -SpanM / 2 + i * CoarseStepM, y = -SpanM / 2 + j * CoarseStepM, z = _coarse[j * CoarseN + i];
                double sx = _coarse[j * CoarseN + Math.Min(CoarseN - 1, i + 1)] - _coarse[j * CoarseN + Math.Max(0, i - 1)], sy = _coarse[Math.Min(CoarseN - 1, j + 1) * CoarseN + i] - _coarse[Math.Max(0, j - 1) * CoarseN + i];
                _coarseCover[j * CoarseN + i] = (byte)Of(x, y, z, Math.Sqrt(sx * sx + sy * sy) / (2 * CoarseStepM), false);
            }
        });
    }

    // ---- The water ----

    /// <summary>
    /// Mean flow over the depth, before the flood. Each river carries its water through the section that lies there. Within one section the speed goes with the
    /// two-thirds power of the depth (Manning, the same fall over the whole section), so it runs in the channel and rests over the shoal.
    /// </summary>
    private void Flow()
    {
        var carried = new double[3][];
        for (int r = 0; r < 3; r++)
        {
            var p = _net.Rivers[r].Points;
            carried[r] = new double[p.Length];
            Parallel.For(0, p.Length, i =>
            {
                if (Math.Max(Math.Abs(p[i].X), Math.Abs(p[i].Y)) > FineHalfM) return;
                double half = Widened(new(r, 0, 0, p[i])) + 4, k = 0;
                for (double n = -half; n <= half; n += 2) k += 2 * Math.Pow(Math.Max(0, -Fine(_fine, p[i].X - p[i].Ty * n, p[i].Y + p[i].Tx * n)), 5.0 / 3);
                carried[r][i] = k;
            });
        }
        double Discharge(int r, double s) => r > 0 ? _net.Rivers[r].DischargeM3s : _net.Rivers[0].DischargeM3s - (_net.Rivers[1].DischargeM3s + _net.Rivers[2].DischargeM3s) * (1 - Smooth(-60, 90, s));
        Parallel.For(0, FlowN, j =>
        {
            for (int i = 0; i < FlowN; i++)
            {
                double x = -FineHalfM + i * FlowStepM, y = -FineHalfM + j * FlowStepM, h = -Fine(_fine, x, y), vx = 0, vy = 0, sum = 0;
                if (h <= 0.05) continue;
                for (int r = 0; r < 3; r++)
                {
                    var v = _net.View(r, x, y);
                    double half = Widened(v), w = Math.Max(0, 1 - Math.Pow(v.Distance / half, 4));
                    if (w <= 0) continue;
                    var p = _net.Rivers[r].Points;
                    int at = Array.FindIndex(p, q => q.S >= v.At.S);
                    double k = 0;
                    int n = 0;
                    for (int q = Math.Max(0, at - 3); q <= Math.Min(p.Length - 1, at + 3); q++) if (carried[r][q] > 0) (k, n) = (k + carried[r][q], n + 1);
                    if (n == 0) continue;
                    double speed = Math.Min(2.5, Discharge(r, v.At.S) * Math.Pow(h, 2.0 / 3) / (k / n));
                    (vx, vy, sum) = (vx + w * speed * v.At.Tx, vy + w * speed * v.At.Ty, sum + w);
                }
                if (sum > 0) (_flowX[j * FlowN + i], _flowY[j * FlowN + i]) = ((float)(vx / sum), (float)(vy / sum));
            }
        });
    }

    // ---- What others ask ----

    private static double Grid(float[] g, int n, double half, double step, double x, double y)
    {
        double u = Math.Clamp((x + half) / step, 0, n - 1.000001), v = Math.Clamp((y + half) / step, 0, n - 1.000001);
        int i = (int)u, j = (int)v;
        double fx = u - i, fy = v - j;
        return (g[j * n + i] * (1 - fx) + g[j * n + i + 1] * fx) * (1 - fy) + (g[(j + 1) * n + i] * (1 - fx) + g[(j + 1) * n + i + 1] * fx) * fy;
    }

    private static double Fine(float[] g, double x, double y) => Grid(g, FineN, FineHalfM, FineStepM, x, y);
    private static bool InFine(double x, double y) => Math.Abs(x) < FineHalfM && Math.Abs(y) < FineHalfM;

    /// <summary>Height of the land or the bed, without bridges.</summary>
    public double GroundZ(double x, double y) => InFine(x, y) ? Fine(_fine, x, y) : Grid(_coarse, CoarseN, SpanM / 2, CoarseStepM, x, y);

    /// <summary>Rise of the ground to the east and to the north, per meter.</summary>
    public (double East, double North) Gradient(double x, double y)
    {
        double d = InFine(x, y) ? 1.0 : CoarseStepM / 2;
        return ((GroundZ(x + d, y) - GroundZ(x - d, y)) / (2 * d), (GroundZ(x, y + d) - GroundZ(x, y - d)) / (2 * d));
    }

    public double Slope(double x, double y) => Gradient(x, y) is var (e, n) ? Math.Sqrt(e * e + n * n) : 0;

    public BasinCover CoverAt(double x, double y)
    {
        var (g, n, half, step) = InFine(x, y) ? (_fineCover, FineN, FineHalfM, FineStepM) : (_coarseCover, CoarseN, SpanM / 2, CoarseStepM);
        int i = Math.Clamp((int)Math.Round((x + half) / step), 0, n - 1), j = Math.Clamp((int)Math.Round((y + half) / step), 0, n - 1);
        return (BasinCover)g[j * n + i];
    }

    /// <summary>Surface of the nearest river before the flood: zero around the confluence, higher up the valleys.</summary>
    public double Level(double x, double y)
    {
        if (InFine(x, y)) return 0;
        double level = 0, weight = 0;
        for (int r = 0; r < _net.Rivers.Count; r++)
        {
            var v = _net.View(r, x, y);
            double w = 1 / Math.Pow(Math.Max(0, v.Distance - Widened(v)) + 40, 3);
            (level, weight) = (level + w * v.At.LevelM, weight + w);
        }
        return level / weight;
    }

    /// <summary>Mean flow over the depth before the flood. Zero outside the fine middle.</summary>
    public (double East, double North) MeanFlow(double x, double y) => !InFine(x, y) ? (0, 0) : (Grid(_flowX, FlowN, FineHalfM, FlowStepM, x, y), Grid(_flowY, FlowN, FineHalfM, FlowStepM, x, y));

    /// <summary>Way to the edge of the nearest water, negative in the river.</summary>
    public double Shore(double x, double y)
    {
        double e = double.PositiveInfinity;
        for (int r = 0, n = Reach(x, y); r < n; r++) if (_net.View(r, x, y) is var v) e = Math.Min(e, v.Distance - Widened(v));
        return e < 0 && Island(x, y) is var i && i < 90 ? Math.Max(e, -i) : e;
    }

    public RiverPoint OnRiver(string river, double s) => _net.At(river, s);
    public (double X, double Y) OnBank(string river, double s, bool left, double beyond) => Bank(river, s, left, beyond);
    public double IslandShore(double x, double y) => Island(x, y);

    /// <summary>The heights of the whole basin on a coarse grid, for a view of it.</summary>
    public (double MinM, double StepM, int N, float[] Z, byte[] Cover) Overview() => (-SpanM / 2, CoarseStepM, CoarseN, _coarse, _coarseCover);
    public (double MinM, double StepM, int N, float[] Z, byte[] Cover) Middle() => (-FineHalfM, FineStepM, FineN, _fine, _fineCover);
}
