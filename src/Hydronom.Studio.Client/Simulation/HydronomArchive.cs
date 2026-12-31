using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

public sealed record ArchiveEvent(long Sequence, DateTime TimestampUtc, string Category, string Severity, string Code, string Message, string? DataJson = null);

/// <summary>
/// Reads and writes the published folder format <c>hydronom.run_archive.v1</c> of Hydronom.Data: a manifest with a digest of itself and of every file,
/// telemetry envelopes with a time index, events and decisions. Frames are read one at a time through the index, so a long archive is not
/// loaded as a whole. An archive is never changed.
/// </summary>
public sealed class HydronomArchive : IDisposable
{
    public const string SchemaId = "hydronom.run_archive.v1", ObservationSchema = "hydronom.sil_observation.v1", MissionTag = "studio.sil_mission_v2", RadiusTag = "studio.collision_radius_m";
    private const string ManifestFile = "manifest.json", TelemetryFile = "telemetry.ndjson", IndexFile = "telemetry.index.bin", EventsFile = "events.ndjson", DecisionsFile = "decisions.ndjson";
    private const int IndexRecord = 24;
    private const long MaxIndexBytes = 256L * 1024 * 1024, MaxFrameBytes = 16 * 1024 * 1024;
    private static readonly string[] Files = [TelemetryFile, IndexFile, EventsFile, DecisionsFile];
    private static readonly JsonSerializerOptions Lines = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly FileStream _telemetry;
    private readonly byte[] _index;

    private HydronomArchive(string directory, JsonObject manifest, FileStream telemetry, byte[] index, IReadOnlyList<string> changed) =>
        (Directory, Manifest, _telemetry, _index, ChangedFiles) = (directory, manifest, telemetry, index, changed);

    public string Directory { get; }
    public JsonObject Manifest { get; }
    public int FrameCount => _index.Length / IndexRecord;
    /// <summary>Files whose content is not the content that was sealed. The manifest is listed when its own digest is wrong.</summary>
    public IReadOnlyList<string> ChangedFiles { get; }
    public string RunId => Value("runId");
    public string ProfileId => Value("profileId");
    public string VehicleId => Value("vehicleId");
    private string Value(string name) => Manifest[name]?.ToString() ?? "";

    public static bool IsArchive(string directory) => File.Exists(Path.Combine(directory, ManifestFile)) && File.Exists(Path.Combine(directory, IndexFile));

    public static HydronomArchive Open(string directory)
    {
        string full = Path.GetFullPath(directory), manifestFile = Path.Combine(full, ManifestFile);
        if (new FileInfo(manifestFile).Length > MaxFrameBytes) throw new InvalidDataException("Archive manifest is too large");
        JsonObject manifest;
        try { manifest = JsonNode.Parse(File.ReadAllText(manifestFile)) as JsonObject ?? throw new InvalidDataException("Archive manifest is not an object"); }
        catch (JsonException e) { throw new InvalidDataException("Archive manifest is malformed: " + e.Message, e); }
        if (manifest["schemaId"]?.ToString() != SchemaId || manifest["schemaVersion"]?.ToString() != "1") throw new InvalidDataException($"Unsupported archive schema '{manifest["schemaId"]}@{manifest["schemaVersion"]}'");
        var changed = new List<string>();
        if (DigestOf(manifest) != manifest["manifestDigestSha256"]?.ToString().ToLowerInvariant()) changed.Add(ManifestFile);
        foreach (string name in Files)
        {
            string file = Path.Combine(full, name);
            if (!File.Exists(file)) throw new InvalidDataException($"Archive file is missing: {name}");
            var digest = manifest["files"]?[name];
            if (digest?["sizeBytes"]?.ToString() != new FileInfo(file).Length.ToString(System.Globalization.CultureInfo.InvariantCulture) || digest["sha256Hex"]?.ToString().ToLowerInvariant() != SimulationRunArchive.HashOf(file)) changed.Add(name);
        }
        string indexFile = Path.Combine(full, IndexFile);
        if (new FileInfo(indexFile).Length is var size && (size % IndexRecord != 0 || size > MaxIndexBytes)) throw new InvalidDataException("Archive time index is damaged");
        return new(full, manifest, new(Path.Combine(full, TelemetryFile), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess), File.ReadAllBytes(indexFile), changed);
    }

    /// <summary>The format defines the digest over the compact manifest with an empty digest field.</summary>
    private static string DigestOf(JsonObject manifest)
    {
        var copy = manifest.DeepClone().AsObject();
        copy["manifestDigestSha256"] = "";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(copy.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.Default })))).ToLowerInvariant();
    }

    private ReadOnlySpan<byte> Entry(int i) => _index.AsSpan(i * IndexRecord, IndexRecord);
    public DateTime TimeOf(int frame) => new(BinaryPrimitives.ReadInt64LittleEndian(Entry(frame)), DateTimeKind.Utc);

    /// <summary>First frame at or after a time, or the last one. Uses the index only.</summary>
    public int Seek(DateTime utc)
    {
        int lo = 0, hi = Math.Max(0, FrameCount - 1);
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (TimeOf(mid) < utc) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    public TelemetryEnvelopeV1 Read(int frame)
    {
        if (frame < 0 || frame >= FrameCount) throw new ArgumentOutOfRangeException(nameof(frame));
        long offset = BinaryPrimitives.ReadInt64LittleEndian(Entry(frame)[8..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(Entry(frame)[16..]);
        if (offset < 0 || length <= 0 || length > MaxFrameBytes || offset + length > _telemetry.Length) throw new InvalidDataException($"Archive frame {frame + 1}: the index entry is damaged");
        var buffer = new byte[length];
        _telemetry.Position = offset;
        _telemetry.ReadExactly(buffer);
        TelemetryEnvelopeV1? envelope;
        try { envelope = JsonSerializer.Deserialize<TelemetryEnvelopeV1>(buffer, HydronomContractJson.DefaultOptions); }
        catch (JsonException e) { throw new InvalidDataException($"Archive frame {frame + 1} cannot be read: {e.Message}", e); }
        return envelope?.IsValid() == true ? envelope : throw new InvalidDataException($"Archive frame {frame + 1} is not a valid telemetry envelope");
    }

    public IReadOnlyList<ArchiveEvent> ReadEvents() => File.ReadLines(Path.Combine(Directory, EventsFile)).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<ArchiveEvent>(l, Lines)!).ToArray();

    /// <summary>
    /// The frames from <paramref name="first"/> on as a run, at most <see cref="SimulationRun.MaxObservations"/>. Only frames that hold SIL observations have a vehicle state
    /// that Studio can show; other payloads are refused by name.
    /// </summary>
    public SimulationRun ToRun(int first = 0, int count = SimulationRun.MaxObservations)
    {
        if (FrameCount == 0) throw new InvalidDataException("The archive has no telemetry");
        var kind = Read(first);
        if (kind.PayloadSchemaId != ObservationSchema || kind.PayloadSchemaVersion != 1) throw new InvalidDataException($"The archive holds '{kind.PayloadSchemaId}', which has no vehicle state that Studio can show");
        var tags = Manifest["tags"] as JsonObject;
        var mission = tags?[MissionTag]?.ToString() is { } text ? JsonSerializer.Deserialize<SilMissionV2>(text) : null;
        if (mission?.IsValid() != true) throw new InvalidDataException("The archive does not name its mission");
        double radius = double.TryParse(tags![RadiusTag]?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double r) && r > 0 ? r : 0;
        var run = new SimulationRun(mission, radius, DateTime.TryParse(Value("createdUtc"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var created) ? created : TimeOf(0))
        { Outcome = Enum.TryParse(tags["studio.outcome"]?.ToString(), out SimulationOutcome outcome) ? outcome : SimulationOutcome.Unfinished, Integrity = ChangedFiles.Count == 0 ? RunIntegrity.Intact : RunIntegrity.Changed };
        for (int i = first, end = (int)Math.Min(FrameCount, (long)first + Math.Min(count, SimulationRun.MaxObservations)); i < end; i++)
        {
            var s = Read(i).Payload.Deserialize<SilObservationV1>();
            if (s is not { Version: 1 } || s.ProfileId != mission.ProfileId || s.Position?.IsFinite() != true || !double.IsFinite(s.Seconds)) throw new InvalidDataException($"Archive frame {i + 1} is not a valid observation");
            run.Append(s);
        }
        return run;
    }

    /// <summary>
    /// Writes observations of a run between two times as a new archive. The folder must not exist. Times are the simulated clock on the start time of the run.
    /// Quantities that Studio does not know are written as <c>unreported</c>.
    /// </summary>
    public static string Write(SimulationRun run, string directory, IEnumerable<RunMarker> markers, double from = 0, double to = double.MaxValue)
    {
        int first = Enumerable.Range(0, run.Count).FirstOrDefault(i => run[i].Seconds >= from - 1e-9, -1), end = first;
        while (end >= 0 && end < run.Count && run[end].Seconds <= to + 1e-9) end++;
        if (first < 0 || end <= first) throw new InvalidOperationException("The range has no samples");
        string full = Path.GetFullPath(directory), work = full + SimulationRunArchive.Unfinished;
        if (System.IO.Directory.Exists(full) || System.IO.Directory.Exists(work)) throw new IOException($"Archive already exists: {full}");
        System.IO.Directory.CreateDirectory(work);
        try
        {
            var origin = run.StartedUtc.UtcDateTime;
            DateTime At(double seconds) => origin.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
            string runId = run.Session?.RunId ?? Path.GetFileName(full), vehicle = run[first].VehicleId;
            var provenance = new DomainProvenanceV1
            {
                SchemaVersion = 1, SchemaId = DomainProvenanceV1.SchemaIdValue, SourceDomain = DataSourceDomainV1.SimulationTruth, ClockDomain = ClockDomainV1.Simulation, IsSimulated = true, IsReplay = false,
                SourceSystem = "Hydronom.Studio", TruthTraceId = runId
            };
            using (var telemetry = File.Create(Path.Combine(work, TelemetryFile)))
            using (var index = File.Create(Path.Combine(work, IndexFile)))
            {
                var entry = new byte[IndexRecord];
                for (int i = first; i < end; i++)
                {
                    var s = run[i];
                    var envelope = new TelemetryEnvelopeV1
                    {
                        SchemaVersion = 1, SchemaId = TelemetryEnvelopeV1.SchemaIdValue, MessageId = $"{runId[..Math.Min(80, runId.Length)]}-{s.Sequence}", VehicleId = s.VehicleId, Sequence = s.Sequence, Provenance = provenance,
                        DomainTimestampUtc = At(s.Seconds), SimulationElapsedSeconds = s.Seconds, PayloadSchemaId = ObservationSchema, PayloadSchemaVersion = 1, Payload = JsonSerializer.SerializeToElement(s)
                    };
                    if (!envelope.IsValid()) throw new InvalidDataException($"Observation {s.Sequence} does not fit the archive format");
                    byte[] line = JsonSerializer.SerializeToUtf8Bytes(envelope, HydronomContractJson.DefaultOptions);
                    BinaryPrimitives.WriteInt64LittleEndian(entry, At(s.Seconds).Ticks);
                    BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(8), telemetry.Position);
                    BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(16), line.Length);
                    index.Write(entry);
                    telemetry.Write(line);
                    telemetry.WriteByte((byte)'\n');
                }
            }
            var marks = markers.Where(m => m.Seconds >= from - 1e-9 && m.Seconds <= to + 1e-9).OrderBy(m => m.Seconds).ToArray();
            using (var events = File.Create(Path.Combine(work, EventsFile)))
                for (int i = 0; i < marks.Length; i++)
                {
                    JsonSerializer.Serialize(events, new ArchiveEvent(i, At(marks[i].Seconds), marks[i].Kind == MarkerKind.Bookmark ? "bookmark" : "run", marks[i].Kind == MarkerKind.Rejected ? "warning" : "info", marks[i].Kind.ToString(), marks[i].Text), Lines);
                    events.WriteByte((byte)'\n');
                }
            // The decision chain is a part of every observation, so it is not written a second time.
            File.WriteAllBytes(Path.Combine(work, DecisionsFile), []);

            const string unreported = "unreported";
            string missionText = JsonSerializer.Serialize(run.Mission with { ProfilesRoot = null });
            var tags = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [MissionTag] = missionText, [RadiusTag] = run.CollisionRadiusM.ToString("R", System.Globalization.CultureInfo.InvariantCulture), ["studio.outcome"] = run.Outcome.ToString(), ["studio.twin_mode"] = run.Mission.TwinMode ?? "Shadow",
                ["studio.source_range_s"] = FormattableString.Invariant($"{run[first].Seconds:0.###}-{run[end - 1].Seconds:0.###} of {run.EndSeconds:0.###}")
            };
            var manifest = JsonSerializer.SerializeToNode(new
            {
                SchemaVersion = 1, SchemaId, RunId = runId, VehicleId = vehicle, ProfileId = run.Mission.ProfileId, ProfileDigest = unreported, ScenarioId = SessionRecord.ScenarioOf(run.Mission),
                ScenarioDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(missionText))).ToLowerInvariant(), GitCommitSha = unreported, SoftwareVersion = run.Session?.RuntimeVersion ?? unreported,
                RandomSeed = (ulong)(run.Mission.Seed ?? 1337), ClockDomain = (int)ClockDomainV1.Simulation, CreatedUtc = origin, SealedUtc = At(run[end - 1].Seconds), FrameCount = (long)(end - first), EventCount = (long)marks.Length, DecisionCount = 0L,
                FirstTimestampUtc = At(run[first].Seconds), LastTimestampUtc = At(run[end - 1].Seconds), Tags = tags,
                Files = new SortedDictionary<string, object>(Files.ToDictionary(f => f, f => (object)new { SizeBytes = new FileInfo(Path.Combine(work, f)).Length, Sha256Hex = SimulationRunArchive.HashOf(Path.Combine(work, f)) }), StringComparer.Ordinal),
                ManifestDigestSha256 = ""
            }, Lines)!.AsObject();
            manifest["manifestDigestSha256"] = DigestOf(manifest);
            File.WriteAllText(Path.Combine(work, ManifestFile), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            SimulationRunArchive.MoveFolder(work, full);
            return full;
        }
        catch
        {
            if (System.IO.Directory.Exists(work)) System.IO.Directory.Delete(work, true);
            throw;
        }
    }

    public void Dispose() => _telemetry.Dispose();
}
