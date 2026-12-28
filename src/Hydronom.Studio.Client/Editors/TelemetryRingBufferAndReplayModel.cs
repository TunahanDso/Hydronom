using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hydronom.Studio.Client.Editors;

/// <summary>
/// Fixed-capacity circular ring buffer guaranteeing O(1) insertion and bounded memory footprint
/// even across 100,000+ telemetry points (HYD-F08-05).
/// </summary>
public sealed class TelemetryRingBuffer<T>
{
    private readonly T[] _buffer;
    private int _head;
    private int _count;

    public int Capacity => _buffer.Length;
    public int Count => _count;
    public long TotalAppended { get; private set; }

    public TelemetryRingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new T[capacity];
    }

    public void Add(T item)
    {
        if (_count < _buffer.Length)
        {
            _buffer[(_head + _count) % _buffer.Length] = item;
            _count++;
        }
        else
        {
            _buffer[_head] = item;
            _head = (_head + 1) % _buffer.Length;
        }

        TotalAppended++;
    }

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _buffer[(_head + index) % _buffer.Length];
        }
    }

    public T[] ToArray()
    {
        var result = new T[_count];
        for (int i = 0; i < _count; i++)
        {
            result[i] = this[i];
        }

        return result;
    }
}

public sealed record TelemetryReplaySample(
    long Sequence,
    DateTimeOffset TimestampUtc,
    double PosX,
    double PosY,
    double PosZ,
    double SpeedMps,
    double SimulatedPosX,
    double SimulatedPosY,
    double SimulatedPosZ,
    double ActuatorForceN)
{
    public double TwinPositionErrorM
    {
        get
        {
            double dx = PosX - SimulatedPosX;
            double dy = PosY - SimulatedPosY;
            double dz = PosZ - SimulatedPosZ;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}

public sealed record SynchronizedReplayPanelView(
    DateTimeOffset CursorUtc,
    TelemetryReplaySample? Sample,
    double TwinPositionErrorM,
    bool IsPlaying,
    int CursorIndex,
    int TotalBufferedSamples);

/// <summary>
/// Scrub/play/pause/step replay controller keeping all Studio telemetry &amp; digital-twin error
/// panels synchronized to the exact same UTC cursor, plus CSV/JSON/Markdown report export (HYD-F08-05).
/// </summary>
public sealed class StudioReplayTimelineController
{
    private readonly TelemetryRingBuffer<TelemetryReplaySample> _ring;
    private int _cursorIndex = -1;

    public bool IsPlaying { get; private set; }
    public int Capacity => _ring.Capacity;
    public int BufferedCount => _ring.Count;
    public long TotalIngestedCount => _ring.TotalAppended;

    public StudioReplayTimelineController(int ringBufferCapacity = 4096)
    {
        _ring = new TelemetryRingBuffer<TelemetryReplaySample>(ringBufferCapacity);
    }

    public void Ingest(TelemetryReplaySample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _ring.Add(sample);
        if (_cursorIndex < 0)
        {
            _cursorIndex = 0;
        }
        else if (_cursorIndex >= _ring.Count)
        {
            _cursorIndex = _ring.Count - 1;
        }
    }

    public void Play() => IsPlaying = true;
    public void Pause() => IsPlaying = false;

    public SynchronizedReplayPanelView ScrubToIndex(int index)
    {
        if (_ring.Count == 0)
        {
            return new SynchronizedReplayPanelView(DateTimeOffset.MinValue, null, 0.0, IsPlaying, -1, 0);
        }

        _cursorIndex = Math.Clamp(index, 0, _ring.Count - 1);
        return GetCurrentSynchronizedView();
    }

    public SynchronizedReplayPanelView ScrubToUtc(DateTimeOffset targetUtc)
    {
        if (_ring.Count == 0)
        {
            return new SynchronizedReplayPanelView(targetUtc, null, 0.0, IsPlaying, -1, 0);
        }

        int bestIdx = 0;
        double bestDiff = double.PositiveInfinity;
        for (int i = 0; i < _ring.Count; i++)
        {
            double diff = Math.Abs((_ring[i].TimestampUtc - targetUtc).TotalMilliseconds);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }

        _cursorIndex = bestIdx;
        return GetCurrentSynchronizedView();
    }

    public SynchronizedReplayPanelView StepForward() => ScrubToIndex(_cursorIndex + 1);
    public SynchronizedReplayPanelView StepBackward() => ScrubToIndex(_cursorIndex - 1);

    public SynchronizedReplayPanelView GetCurrentSynchronizedView()
    {
        if (_ring.Count == 0 || _cursorIndex < 0)
        {
            return new SynchronizedReplayPanelView(DateTimeOffset.MinValue, null, 0.0, IsPlaying, -1, 0);
        }

        var sample = _ring[_cursorIndex];
        return new SynchronizedReplayPanelView(
            CursorUtc: sample.TimestampUtc,
            Sample: sample,
            TwinPositionErrorM: sample.TwinPositionErrorM,
            IsPlaying: IsPlaying,
            CursorIndex: _cursorIndex,
            TotalBufferedSamples: _ring.Count);
    }

    public string ExportCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("sequence,timestamp_utc,pos_x,pos_y,pos_z,speed_mps,sim_x,sim_y,sim_z,twin_error_m,actuator_force_n");
        for (int i = 0; i < _ring.Count; i++)
        {
            var s = _ring[i];
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "{0},{1:O},{2:F4},{3:F4},{4:F4},{5:F4},{6:F4},{7:F4},{8:F4},{9:F4},{10:F4}\n",
                s.Sequence, s.TimestampUtc, s.PosX, s.PosY, s.PosZ, s.SpeedMps,
                s.SimulatedPosX, s.SimulatedPosY, s.SimulatedPosZ, s.TwinPositionErrorM, s.ActuatorForceN);
        }

        return sb.ToString();
    }

    public string ExportJson() =>
        JsonSerializer.Serialize(_ring.ToArray(), new JsonSerializerOptions { WriteIndented = true });

    public string ExportMarkdownSummary(string runTitle)
    {
        double maxErr = 0.0;
        double sumErr = 0.0;
        for (int i = 0; i < _ring.Count; i++)
        {
            double e = _ring[i].TwinPositionErrorM;
            maxErr = Math.Max(maxErr, e);
            sumErr += e;
        }

        double meanErr = _ring.Count > 0 ? sumErr / _ring.Count : 0.0;
        return $"# Hydronom Telemetry Report: {runTitle}\n\n" +
               $"- Total samples ingested: {_ring.TotalAppended}\n" +
               $"- Ring buffer retained: {_ring.Count}/{_ring.Capacity}\n" +
               $"- Mean Digital Twin position error: {meanErr.ToString("F4", CultureInfo.InvariantCulture)} m\n" +
               $"- Max Digital Twin position error: {maxErr.ToString("F4", CultureInfo.InvariantCulture)} m\n";
    }
}
