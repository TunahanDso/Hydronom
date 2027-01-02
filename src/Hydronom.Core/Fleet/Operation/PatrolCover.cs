using System.Globalization;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>
/// What a camera near the ground has seen of an area. Unlike from the air, a hill or a bend hides whole parts, and much of it can never be reached. So each cell
/// keeps the chance that somebody there would still have been missed, and nothing counts as seen because somebody drove past it.
/// </summary>
public sealed class PatrolCover
{
    private const double CellM = 10, SeenBelow = 0.1;
    private readonly double _x, _y, _width, _height;
    private readonly int _columns, _rows;
    private readonly double[] _miss;
    private readonly bool[] _given;

    public PatrolCover(double x, double y, double width, double height)
    {
        (_x, _y, _width, _height) = (x, y, width, height);
        (_columns, _rows) = (Math.Max(1, (int)Math.Round(width / CellM)), Math.Max(1, (int)Math.Round(height / CellM)));
        _miss = new double[_columns * _rows];
        _given = new bool[_miss.Length];
        Array.Fill(_miss, 1);
    }

    public int Count => _miss.Length;
    /// <summary>Whoever looked has seen what can be seen from its ways.</summary>
    public bool Finished { get; set; }
    public bool Covers(double x, double y, double width, double height) => Math.Abs(x - _x) < 1 && Math.Abs(y - _y) < 1 && Math.Abs(width - _width) < 1 && Math.Abs(height - _height) < 1;
    /// <summary>Whether a box lies within this area.</summary>
    public bool Holds(double x, double y, double width, double height) =>
        Math.Abs(x - _x) + width / 2 < _width / 2 + 6 && Math.Abs(y - _y) + height / 2 < _height / 2 + 6;
    public (double X, double Y) Middle(int i) => (_x - _width / 2 + (i % _columns + 0.5) * _width / _columns, _y - _height / 2 + (i / _columns + 0.5) * _height / _rows);

    /// <param name="detection">Chance that this picture would have shown somebody at a place. 0 where the camera cannot look.</param>
    public void Frame(Func<double, double, double> detection)
    {
        for (int i = 0; i < _miss.Length; i++)
        {
            if (_miss[i] < 0.01) continue;
            var (x, y) = Middle(i);
            _miss[i] *= 1 - Math.Clamp(detection(x, y), 0, 1);
        }
    }

    public bool Seen(int i) => _miss[i] <= SeenBelow;
    /// <summary>Still worth a way.</summary>
    public bool Open(int i) => !Seen(i) && !_given[i];
    /// <summary>Not worth a way any more. It does not count as seen by that, but it still can be seen in passing.</summary>
    public void Give(int i) => _given[i] = true;
    public double Coverage => (double)Enumerable.Range(0, Count).Count(Seen) / Count;

    /// <summary>Share seen, and the smallest box that holds all the rest: middle, width and height.</summary>
    public Dictionary<string, string> Result()
    {
        var r = new Dictionary<string, string> { ["coverage"] = Coverage.ToString("0.##", CultureInfo.InvariantCulture) };
        var gaps = Enumerable.Range(0, Count).Where(i => !Seen(i)).Select(Middle).ToArray();
        if (gaps.Length == 0) return r;
        double west = gaps.Min(g => g.X), east = gaps.Max(g => g.X), south = gaps.Min(g => g.Y), north = gaps.Max(g => g.Y);
        r["gap"] = string.Join(',', new[] { (west + east) / 2, (south + north) / 2, east - west + CellM, north - south + CellM }.Select(v => v.ToString("0", CultureInfo.InvariantCulture)));
        return r;
    }
}
