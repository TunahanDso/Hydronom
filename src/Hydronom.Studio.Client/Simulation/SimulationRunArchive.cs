using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Simulation;

public enum RunIntegrity { NotRecorded, Intact, Changed }

/// <summary>
/// Run files: <c>run.json</c> (request, session and result) and the raw samples, which are <c>observations.ndjson</c>, or
/// <c>trace.ndjson</c> exactly as the Runtime wrote it in an integrated session.
/// </summary>
public static class SimulationRunArchive
{
    public const string ManifestName = "run.json", ObservationsName = "observations.ndjson";
    internal const string Unfinished = ".partial";
    public const long MaxObservationBytes = 256L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public sealed record Manifest(int Version, string ProfileId, DateTimeOffset StartedUtc, double CollisionRadiusM, SilRouteV1? Route,
        SimulationResult Result, int ObservationCount, SilMissionV2? Mission = null, IReadOnlyList<WorldObject>? World = null)
    {
        public SessionRecord? Session { get; init; }
        public string? DataFile { get; init; }
        public string? DataSha256 { get; init; }
        public string? PartOf { get; init; }
        /// <summary>Version 1 recordings hold a planar route; it reads as the same mission.</summary>
        [JsonIgnore] public SilMissionV2? Request => Mission ?? (Route is { } r ? SilMissionV2.FromV1(r) : null);
        [JsonIgnore] public string Data => DataFile ?? ObservationsName;
    }

    public sealed record Entry(string Directory, Manifest? Manifest, string? Error);

    public static string Save(SimulationRun run, string root)
    {
        if (run.Count == 0) throw new InvalidOperationException("Nothing was recorded");
        var recorder = RunRecorder.Begin(run, root);
        for (int i = 0, n = run.Count; i < n; i++) recorder.Append(run[i]);
        return recorder.Complete(run)!;
    }

    internal static void WriteManifest(SimulationRun run, string folder, string data, string? sha256)
    {
        var manifest = new Manifest(3, run.Mission.ProfileId, run.StartedUtc, run.CollisionRadiusM, null, run.Summarize(), run.Count, run.Mission, run.World)
        { Session = run.Session, DataFile = data, DataSha256 = sha256, PartOf = run.PartOf };
        File.WriteAllText(Path.Combine(folder, ManifestName), JsonSerializer.Serialize(manifest, Options));
    }

    /// <summary>Windows refuses to rename a folder while a virus scanner or an indexer has one of its new files open. They let go after a moment.</summary>
    internal static void MoveFolder(string from, string to)
    {
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); ; Thread.Sleep(25))
            try { Directory.Move(from, to); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && waited.ElapsedMilliseconds < 3000 && Directory.Exists(from) && !Directory.Exists(to)) { }
    }

    internal static string HashOf(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static IReadOnlyList<Entry> List(string root) => !Directory.Exists(root) ? [] :
        Directory.EnumerateDirectories(root).Where(d => !d.EndsWith(Unfinished, StringComparison.Ordinal)).OrderDescending(StringComparer.Ordinal).Select(d =>
        {
            try { return new Entry(d, ReadManifest(d), null); }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return new Entry(d, null, e.Message); }
        }).ToArray();

    private static Manifest ReadManifest(string directory, bool unfinished = false)
    {
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(directory, ManifestName)), Options);
        return m is { Version: >= 1 and <= 3, ObservationCount: <= SimulationRun.MaxObservations } && (unfinished || m.ObservationCount > 0) && m.Request?.IsValid() == true &&
            m.World?.All(o => o?.IsValid() == true) != false && m.Result is not null && m.Data is ObservationsName or IntegratedSilSession.TraceName
            ? m : throw new InvalidDataException("Invalid recording manifest");
    }

    /// <summary>Loads and re-checks every sample. The result is recomputed from the samples.</summary>
    /// <param name="keepReadable">Keeps the samples before the first damaged record and names it in <see cref="SimulationRun.Damage"/>, instead of failing.</param>
    public static SimulationRun Load(string directory, bool keepReadable = false)
    {
        var m = ReadManifest(directory);
        string file = Path.Combine(directory, m.Data);
        if (new FileInfo(file).Length > MaxObservationBytes) throw new InvalidDataException("Recording is too large");
        var run = Open(m);
        run.Integrity = m.DataSha256 is null ? RunIntegrity.NotRecorded : HashOf(file) == m.DataSha256 ? RunIntegrity.Intact : RunIntegrity.Changed;
        try
        {
            Read(run, m, File.ReadLines(file));
            if (run.Count != m.ObservationCount) throw new InvalidDataException($"The recording has {run.Count} of {m.ObservationCount} observations");
        }
        catch (Exception e) when (keepReadable && run.Count > 0 && e is InvalidDataException)
        {
            run.Damage = e.Message;
            run.Outcome = SimulationOutcome.Interrupted;
        }
        return run;
    }

    private static SimulationRun Open(Manifest m) => new(m.Request!, m.CollisionRadiusM, m.StartedUtc) { Outcome = m.Result.Outcome, Error = m.Result.Error, World = m.World ?? [], Session = m.Session, PartOf = m.PartOf };

    private static void Read(SimulationRun run, Manifest m, IEnumerable<string> lines)
    {
        var trace = m.Data == IntegratedSilSession.TraceName ? new SilSessionTrace(run.Mission) : null;
        foreach (var (observation, error) in trace is null ? Decode(lines) : lines.Select(line => Decode(() => trace.Read(line))))
        {
            if (error != null) throw new InvalidDataException($"Observation {run.Count + 1} cannot be read: {error.Message}", error);
            if (trace?.Terminal is { } end) { run.Terminal = end with { Evidence = m.Session?.Evidence ?? end.Evidence }; continue; }
            var s = observation;
            if (s is not { Version: 1 } || s.ProfileId != m.ProfileId || s.Position?.IsFinite() != true || !double.IsFinite(s.Seconds) ||
                !double.IsFinite(s.RollDeg) || !double.IsFinite(s.PitchDeg) || !double.IsFinite(s.YawDeg))
                throw new InvalidDataException($"Invalid observation {run.Count + 1}");
            run.Append(s);
        }
    }

    private static (SilObservationV1?, JsonException?) Decode(Func<SilObservationV1?> read)
    {
        try { return (read(), null); }
        catch (JsonException e) { return (null, e); }
    }

    /// <summary>Decodes the lines on several threads and returns them in their order. Equal texts share one string, because every sample repeats the same names.</summary>
    private static IEnumerable<(SilObservationV1?, JsonException?)> Decode(IEnumerable<string> lines)
    {
        var options = new JsonSerializerOptions { Converters = { new SharedText() } };
        foreach (string[] block in lines.Chunk(512))
        {
            var decoded = new (SilObservationV1?, JsonException?)[block.Length];
            Parallel.For(0, block.Length, i => decoded[i] = Decode(() => JsonSerializer.Deserialize<SilObservationV1>(block[i], options)));
            foreach (var d in decoded) yield return d;
        }
    }

    private sealed class SharedText : System.Text.Json.Serialization.JsonConverter<string>
    {
        private const int MaxTexts = 4096;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _texts = new();
        private int _count;

        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            string text = reader.GetString()!;
            if (_texts.TryGetValue(text, out string? known)) return known;
            if (Volatile.Read(ref _count) < MaxTexts && _texts.TryAdd(text, text)) Interlocked.Increment(ref _count);
            return text;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    /// <summary>
    /// Closes recordings that a crash left open and returns their folders. Samples up to the last complete line are kept. A folder that
    /// another Studio is still writing is left alone.
    /// </summary>
    public static IReadOnlyList<string> Recover(string root)
    {
        var recovered = new List<string>();
        if (!Directory.Exists(root)) return recovered;
        foreach (string folder in Directory.EnumerateDirectories(root, "*" + Unfinished))
            try
            {
                var m = ReadManifest(folder, unfinished: true);
                string file = Path.Combine(folder, m.Data), target = folder[..^Unfinished.Length];
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                var run = Open(m);
                try { Read(run, m, File.ReadLines(file)); }
                catch (Exception e) when (e is JsonException or InvalidDataException) { } // The line that was being written.
                if (run.Count == 0 || Directory.Exists(target)) continue;
                run.Outcome = SimulationOutcome.Interrupted;
                if (run.Session is { } s) run.Session = s with { State = SessionState.Disconnected, TerminalReason = "STUDIO_ENDED_UNEXPECTEDLY", SimulatedSeconds = run.EndSeconds };
                Trim(file, run.Count + (run.Terminal is null ? 0 : 1));
                WriteManifest(run, folder, m.Data, HashOf(file));
                MoveFolder(folder, target);
                recovered.Add(target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return recovered;
    }

    private static void Trim(string file, int lines)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var buffer = new byte[1 << 16];
        long at = 0;
        for (int n; lines > 0 && (n = stream.Read(buffer)) > 0; at += n)
            for (int i = 0; i < n; i++)
                if (buffer[i] == '\n' && --lines == 0) { stream.SetLength(at + i + 1); return; }
    }
}

/// <summary>
/// Writes a recording while the session runs, into a folder that ends in <c>.partial</c> until it is closed. What was written
/// survives a crash of Studio or of the graphics driver.
/// </summary>
public sealed class RunRecorder
{
    private readonly string _target, _data;
    private readonly FileStream? _stream; // An integrated session writes its own trace.
    private int _unflushed;

    public string Folder { get; }

    private RunRecorder(string target, string folder, string data, FileStream? stream) => (_target, Folder, _data, _stream) = (target, folder, data, stream);

    public static RunRecorder Begin(SimulationRun run, string root)
    {
        // Sessions may start in the same millisecond, so the name has the session ID.
        string id = run.Session?.SessionId ?? Guid.NewGuid().ToString("N")[..8];
        string target = Path.Combine(root, $"{run.StartedUtc:yyyyMMdd-HHmmss-fff}_{run.Mission.ProfileId}_{id}");
        if (Directory.Exists(target) || Directory.Exists(target + SimulationRunArchive.Unfinished)) throw new IOException($"Recording already exists: {target}");
        string folder = target + SimulationRunArchive.Unfinished;
        Directory.CreateDirectory(folder);
        bool integrated = run.Session?.Mode == SimulationMode.HydRustIntegratedSil;
        string data = integrated ? IntegratedSilSession.TraceName : SimulationRunArchive.ObservationsName;
        SimulationRunArchive.WriteManifest(run, folder, data, null);
        return new(target, folder, data, integrated ? null : new FileStream(Path.Combine(folder, data), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16));
    }

    public void Append(SilObservationV1 sample)
    {
        if (_stream is null) return;
        JsonSerializer.Serialize(_stream, sample);
        _stream.WriteByte((byte)'\n');
        if (++_unflushed < 20) return;
        _unflushed = 0;
        _stream.Flush();
    }

    /// <summary>Closes the recording and returns its folder. A session without any sample leaves none.</summary>
    public string? Complete(SimulationRun run)
    {
        _stream?.Dispose();
        if (run.Count == 0)
        {
            foreach (string file in Directory.GetFiles(Folder)) File.Delete(file);
            Directory.Delete(Folder);
            return null;
        }
        SimulationRunArchive.WriteManifest(run, Folder, _data, SimulationRunArchive.HashOf(Path.Combine(Folder, _data)));
        SimulationRunArchive.MoveFolder(Folder, _target);
        return _target;
    }
}
