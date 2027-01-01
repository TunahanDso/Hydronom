using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>A recorded operation. Frames are read from the file when they are shown; only the columns of the charts stay in memory.</summary>
public sealed class FleetRecording : IDisposable
{
    private readonly FileStream _file;
    private readonly (long Start, int Bytes)[] _lines;
    private readonly int[] _lastFull;
    private readonly object _reading = new();

    private FleetRecording(string folder, FleetSceneV1 scene, FleetHistory history, FileStream file, (long, int)[] lines, int[] lastFull, JsonDocument? summary)
    {
        (Folder, Scene, History, _file, _lines, _lastFull, Summary) = (folder, scene, history, file, lines, lastFull, summary);
    }

    public string Folder { get; }
    public FleetSceneV1 Scene { get; }
    public FleetHistory History { get; }
    /// <summary>Evaluation written at the end of the run. A run that broke off has none.</summary>
    public JsonDocument? Summary { get; }
    public int Count => History.T.Count;
    /// <summary>Frames in a simulated second, from the usual distance between two frames.</summary>
    public double RateHz => Count > 2 ? Math.Round(1 / Math.Max(1e-3, History.T[Count / 2] - History.T[Count / 2 - 1]), 1) : 0;

    public static bool IsRecording(string folder) => File.Exists(Path.Combine(folder, "scene.json")) && FramesOf(folder) is not null;
    /// <summary>The file with the frames, which a campaign packs. Null when there is none.</summary>
    public static string? FramesOf(string folder) => new[] { "frames.jsonl", "frames.jsonl.gz" }.Select(f => Path.Combine(folder, f)).FirstOrDefault(File.Exists);

    /// <summary>Frames are read at any place of the file. A packed one is unpacked into a file that goes when the record is closed.</summary>
    private static FileStream OpenFrames(string file, CancellationToken stop)
    {
        if (!file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        var plain = new FileStream(Path.Combine(Path.GetTempPath(), $"hydronom-frames-{Guid.NewGuid():N}.jsonl"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose);
        try
        {
            using var packed = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            var buffer = new byte[1 << 20];
            for (int n; (n = packed.Read(buffer)) > 0;) { stop.ThrowIfCancellationRequested(); plain.Write(buffer, 0, n); }
            plain.Position = 0;
            return plain;
        }
        catch { plain.Dispose(); throw; }
    }

    /// <exception cref="InvalidDataException">The folder holds no complete record.</exception>
    public static FleetRecording Load(string folder, CancellationToken stop = default)
    {
        if (!IsRecording(folder)) throw new InvalidDataException($"No fleet record in {folder}");
        var scene = JsonSerializer.Deserialize<FleetSceneV1>(File.ReadAllBytes(Path.Combine(folder, "scene.json"))) ?? throw new InvalidDataException("scene.json is empty");
        var file = OpenFrames(FramesOf(folder)!, stop);
        try
        {
            var offsets = FindLines(file, stop);
            var history = new FleetHistory(scene);
            var (lines, full) = (new List<(long, int)>(offsets.Length), new List<int>(offsets.Length));
            int last = -1;
            const int block = 512;
            for (int start = 0; start < offsets.Length - 1; start += block)
            {
                stop.ThrowIfCancellationRequested();
                int count = Math.Min(block, offsets.Length - 1 - start);
                var bytes = new byte[offsets[start + count] - offsets[start]];
                file.Position = offsets[start];
                file.ReadExactly(bytes);
                var frames = new FleetFrameV1?[count];
                Parallel.For(0, count, i => frames[i] = Parse(bytes.AsSpan((int)(offsets[start + i] - offsets[start]), (int)(offsets[start + i + 1] - offsets[start + i]))));
                for (int i = 0; i < count; i++)
                {
                    int before = history.T.Count;
                    var f = frames[i] ?? throw new InvalidDataException($"Frame {start + i} cannot be read");
                    history.Add(f);
                    if (history.T.Count == before) continue; // The first and the final frame may repeat a time.
                    if (f.Tasks is not null) last = lines.Count;
                    lines.Add((offsets[start + i], (int)(offsets[start + i + 1] - offsets[start + i])));
                    full.Add(last);
                }
            }
            string events = Path.Combine(folder, "events.jsonl"), summary = Path.Combine(folder, "summary.json");
            if (File.Exists(events))
                foreach (string line in File.ReadLines(events, Encoding.UTF8))
                    if (line.Length > 0 && JsonSerializer.Deserialize<FleetEventV1>(line) is { } e) history.Events.Add(e);
            return new(folder, scene, history, file, [.. lines], [.. full], File.Exists(summary) ? JsonDocument.Parse(File.ReadAllBytes(summary)) : null);
        }
        catch (Exception e)
        {
            file.Dispose();
            if (e is JsonException) throw new InvalidDataException($"The record cannot be read: {e.Message}", e);
            throw;
        }
    }

    /// <summary>The frame with this index, completed by the last task and candidate lists before it.</summary>
    public FleetFrameV1 Frame(int index)
    {
        var frame = Read(index);
        if (frame.Tasks is not null || _lastFull[index] < 0) return frame;
        var full = Read(_lastFull[index]);
        return frame with { Supports = frame.Supports ?? full.Supports, Tasks = full.Tasks, Candidates = full.Candidates, Performance = full.Performance, Sea = frame.Sea with { Waves = full.Sea.Waves } };
    }

    /// <summary>The last chain from the sensors to the drives that a vehicle had told at a time.</summary>
    public (double T, FleetCausalTraceV1 Trace)? TraceAt(string vehicle, double t)
    {
        if (History.Tracks.FirstOrDefault(k => k.Id == vehicle) is not { } track) return null;
        int i = track.Traces.FindLastIndex(x => x.T <= t);
        return i >= 0 && Array.Find(Read(track.Traces[i].Frame).Vehicles, v => v.Id == vehicle)?.Detail?.Trace is { } trace ? (track.Traces[i].T, trace) : null;
    }

    /// <summary>The file with every packet that went on the air. Null when the run kept none.</summary>
    public string? MessagesFile => new[] { "messages.jsonl", "messages.jsonl.gz" }.Select(f => Path.Combine(Folder, f)).FirstOrDefault(File.Exists);

    /// <summary>All lines of the record about one message, as they were written: the packet itself and what became of it.</summary>
    public IReadOnlyList<string> Packet(string messageId, double sentS, CancellationToken stop = default)
    {
        if (MessagesFile is not { } file || messageId.Length == 0) return [];
        using var raw = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        using Stream plain = file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(raw, CompressionMode.Decompress) : raw;
        using var reader = new StreamReader(plain, Encoding.UTF8);
        var found = new List<string>();
        string part = $"\"MessageId\":\"{messageId}\"";
        for (string? line; (line = reader.ReadLine()) is not null;)
        {
            stop.ThrowIfCancellationRequested();
            if (line.Contains(part, StringComparison.Ordinal)) found.Add(line);
            // A packet is on the air for seconds. Long after it was sent nothing more comes about it.
            if (found.Count > 0 && line.StartsWith("{\"t\":", StringComparison.Ordinal) && line.IndexOf(',') is > 5 and var end
                && double.TryParse(line.AsSpan(5, end - 5), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double t) && t > sentS + 60) break;
        }
        return found;
    }

    private (int Index, FleetFrameV1 Frame)[] _recent = [];

    private FleetFrameV1 Read(int index)
    {
        lock (_reading)
        {
            foreach (var r in _recent) if (r.Index == index) return r.Frame;
            var bytes = new byte[_lines[index].Bytes];
            _file.Position = _lines[index].Start;
            _file.ReadExactly(bytes);
            var frame = Parse(bytes) ?? throw new InvalidDataException($"Frame {index} cannot be read");
            _recent = [(index, frame), .. _recent.Take(3)];
            return frame;
        }
    }

    private static FleetFrameV1? Parse(ReadOnlySpan<byte> line) => JsonSerializer.Deserialize<FleetFrameV1>(line);

    /// <summary>Start of every line and the end of the last complete one. A line without an end belongs to a run that broke off.</summary>
    private static long[] FindLines(FileStream file, CancellationToken stop)
    {
        var starts = new List<long> { 0 };
        var buffer = new byte[1 << 20];
        long at = 0;
        for (int n; (n = file.Read(buffer)) > 0; at += n)
        {
            stop.ThrowIfCancellationRequested();
            for (int i = 0; i < n;)
            {
                int found = buffer.AsSpan(i, n - i).IndexOf((byte)'\n');
                if (found < 0) break;
                i += found + 1;
                starts.Add(at + i);
            }
        }
        if (starts.Count < 2) throw new InvalidDataException("frames.jsonl holds no frame");
        return [.. starts];
    }

    public void Dispose()
    {
        _file.Dispose();
        Summary?.Dispose();
    }
}
