namespace Hydronom.FleetAcceptance;

/// <summary>
/// Streaming statistics with a fixed histogram and a ring of recent samples.
/// Memory stays bounded no matter how many ticks a 24-hour run produces.
/// </summary>
public sealed class BoundedStats
{
    public const int DefaultBuckets = 64;
    public const int DefaultRing = 512;

    private readonly double[] _edges;
    private readonly long[] _counts;
    private readonly double[] _ring;
    private int _ringCount, _ringAt;
    private double _min = double.PositiveInfinity, _max = double.NegativeInfinity, _sum, _sumSq;

    public BoundedStats(double maxValue, int buckets = DefaultBuckets, int ring = DefaultRing)
    {
        if (maxValue <= 0) throw new ArgumentOutOfRangeException(nameof(maxValue));
        _edges = new double[buckets];
        _counts = new long[buckets];
        _ring = new double[ring];
        for (int i = 0; i < buckets; i++) _edges[i] = maxValue * (i + 1) / buckets;
        MaxValue = maxValue;
    }

    public double MaxValue { get; }
    public long Count { get; private set; }
    public double Min => Count == 0 ? double.NaN : _min;
    public double Max => Count == 0 ? double.NaN : _max;
    public double Mean => Count == 0 ? double.NaN : _sum / Count;
    public double Sum => _sum;
    public int RingCapacity => _ring.Length;
    public int StoredSamples => Math.Min(_ringCount, _ring.Length);

    public void Add(double value)
    {
        if (!double.IsFinite(value)) return;
        Count++;
        _sum += value;
        _sumSq += value * value;
        if (value < _min) _min = value;
        if (value > _max) _max = value;
        int bucket = _edges.Length - 1;
        for (int i = 0; i < _edges.Length; i++)
        {
            if (value <= _edges[i]) { bucket = i; break; }
        }
        _counts[bucket]++;
        _ring[_ringAt] = value;
        _ringAt = (_ringAt + 1) % _ring.Length;
        if (_ringCount < _ring.Length) _ringCount++;
    }

    public double Percentile(double p)
    {
        if (Count == 0) return double.NaN;
        p = Math.Clamp(p, 0, 1);
        long target = Math.Max(1, (long)Math.Ceiling(p * Count));
        long seen = 0;
        for (int i = 0; i < _counts.Length; i++)
        {
            seen += _counts[i];
            if (seen >= target) return _edges[i];
        }
        return _max;
    }

    public double[] Recent()
    {
        var copy = new double[_ringCount];
        int start = _ringCount < _ring.Length ? 0 : _ringAt;
        for (int i = 0; i < _ringCount; i++) copy[i] = _ring[(start + i) % _ring.Length];
        return copy;
    }
}

/// <summary>Heap and RSS slope from a bounded window of samples, never from cumulative allocation.</summary>
public sealed class MemoryTrend
{
    private readonly List<(double Hours, double HeapMb, double RssMb)> _samples = [];
    public const int MaxSamples = 4096;

    public void Add(double wallSeconds, double? heapMb, double rssMb)
    {
        if (_samples.Count >= MaxSamples) _samples.RemoveAt(0);
        _samples.Add((wallSeconds / 3600.0, heapMb ?? double.NaN, rssMb));
    }

    public int Count => _samples.Count;

    public double? HeapSlopeMbPerHour => Slope(s => s.HeapMb);
    public double? RssSlopeMbPerHour => Slope(s => s.RssMb);

    public (double HeapMb, double RssMb)? Last =>
        _samples.Count == 0 ? null : (_samples[^1].HeapMb, _samples[^1].RssMb);

    private double? Slope(Func<(double Hours, double HeapMb, double RssMb), double> pick)
    {
        var pts = _samples.Where(s => double.IsFinite(pick(s))).ToArray();
        if (pts.Length < 2) return null;
        double n = pts.Length, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var p in pts)
        {
            double x = p.Hours, y = pick(p);
            sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        double den = n * sxx - sx * sx;
        return Math.Abs(den) < 1e-18 ? 0 : (n * sxy - sx * sy) / den;
    }
}
