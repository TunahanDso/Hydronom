using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

public enum MarkerKind { Bookmark, Waypoint, Mode, Rejected, Saturated, End }

/// <param name="Text">Reported text, or the name that the operator gave.</param>
public sealed record RunMarker(MarkerKind Kind, double Seconds, string Text);

/// <summary>Marks on the time line. Bookmarks live in a file of their own beside the recording, so the recorded data never changes.</summary>
public static class RunMarkers
{
    public const string FileName = "bookmarks.json";
    public const int MaxBookmarks = 500;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private sealed record Bookmark(double Seconds, string Text);

    /// <summary>Events of the samples from <paramref name="from"/> on. Repeated samples of one state give one mark.</summary>
    public static IEnumerable<RunMarker> Events(SimulationRun run, int from)
    {
        for (int i = Math.Max(1, from); i < run.Count; i++)
        {
            var (a, b) = (run[i - 1], run[i]);
            if (a.ControlMode != b.ControlMode) yield return new(MarkerKind.Mode, b.Seconds, b.ControlMode);
            if (a.Detail is not { } x || b.Detail is not { } y) continue;
            if (y.Unreported?.Contains("ActiveWaypoint") != true)
            {
                int before = x.Task.Completed ? run.Mission.Legs.Length : x.Task.WaypointIndex, now = y.Task.Completed ? run.Mission.Legs.Length : y.Task.WaypointIndex;
                if (now > before) yield return new(MarkerKind.Waypoint, b.Seconds, $"{now} / {run.Mission.Legs.Length}");
            }
            if (x.Chain?.Authorized != false && y.Chain is { Authorized: false } chain) yield return new(MarkerKind.Rejected, b.Seconds, chain.Reason);
            if (Full(y) is { } id && Full(x) is null) yield return new(MarkerKind.Saturated, b.Seconds, id);
        }
    }

    private static string? Full(SilDetailV1 d) => d.Unreported?.Contains("Thrusters") == true ? null : d.Thrusters.FirstOrDefault(t => Math.Abs(t.Command) >= SimulationScene.SaturatedCommand)?.Id;

    public static IReadOnlyList<RunMarker> LoadBookmarks(string? directory)
    {
        if (directory is null || Path.Combine(directory, FileName) is var file && !File.Exists(file)) return [];
        if (new FileInfo(file).Length > 1 << 20) throw new InvalidDataException("Bookmark file is too large");
        var read = JsonSerializer.Deserialize<Bookmark[]>(File.ReadAllText(file)) ?? [];
        return read.Where(b => b is { Text: not null } && double.IsFinite(b.Seconds) && b.Seconds >= 0).Take(MaxBookmarks).Select(b => new RunMarker(MarkerKind.Bookmark, b.Seconds, b.Text)).OrderBy(b => b.Seconds).ToArray();
    }

    public static void SaveBookmarks(string directory, IEnumerable<RunMarker> marks) =>
        Projects.AtomicFile.WriteAllText(Path.Combine(directory, FileName), JsonSerializer.Serialize(marks.Where(m => m.Kind == MarkerKind.Bookmark).Select(m => new Bookmark(m.Seconds, m.Text)), Options));
}
