using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Projects;

public sealed record PlanarPoint(double X, double Y);

/// <summary>
/// Project file. <see cref="Environment"/> reaches the Runtime physics; <see cref="Atmosphere"/> only changes the picture.
/// </summary>
public sealed record StudioProject
{
    public const string FileExtension = ".hydronom.json";

    public int Version { get; init; } = 1;
    public string Name { get; init; } = "";
    public string ProfileId { get; init; } = "";
    public double GeofenceRadiusM { get; init; } = 40;
    public IReadOnlyList<PlanarPoint> Waypoints { get; init; } = [];
    public IReadOnlyList<SilObstacleV1> Obstacles { get; init; } = [];
    public SilEnvironmentV1 Environment { get; init; } = new(0, 0);
    public ViewportAtmosphere Atmosphere { get; init; } = new();
    public string TwinMode { get; init; } = "Shadow";
    public int Seed { get; init; } = 1337;
    public double TimeLimitSeconds { get; init; } = 600;

    public static StudioProject MaveraSample { get; } = new()
    {
        Name = "MAVERA", ProfileId = "hydronom_usv_mavera_2026", GeofenceRadiusM = 40,
        Waypoints = [new(12, 0), new(20, 8), new(12, 16), new(2, 12)],
        Obstacles = [new("buoy-1", 8, 5, 0.4), new("buoy-2", 16, 12, 0.4)]
    };

    public static StudioProject StarterFor(string profileId, string name) => MaveraSample with
    {
        Name = name, ProfileId = profileId, Obstacles = []
    };

    public SilRouteV1 ToRoute() => new(1, ProfileId, GeofenceRadiusM, Waypoints.Select(p => new Vector3SiV1(p.X, p.Y, 0)).ToArray(),
        Environment, Obstacles.ToArray(), Seed, TwinMode);

    /// <summary>Localisation keys of the problems that would stop a run, in display order.</summary>
    public IReadOnlyList<string> Problems()
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(ProfileId)) found.Add("problem.noVehicle");
        if (Waypoints.Count == 0) found.Add("problem.noWaypoints");
        if (Waypoints.Count > 256) found.Add("problem.tooManyWaypoints");
        if (!(double.IsFinite(GeofenceRadiusM) && GeofenceRadiusM > 0)) found.Add("problem.geofence");
        else if (Waypoints.Any(p => !(Math.Sqrt(p.X * p.X + p.Y * p.Y) <= GeofenceRadiusM))) found.Add("problem.waypointOutside");
        if (Environment?.IsValid() != true) found.Add("problem.environment");
        if (Obstacles.Any(o => o?.IsValid() != true) || Obstacles.Count > SilRouteV1.MaxObstacles ||
            Obstacles.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count() != Obstacles.Count) found.Add("problem.obstacles");
        else if (Waypoints.Any(p => Obstacles.Any(o => Math.Sqrt(Math.Pow(p.X - o.X, 2) + Math.Pow(p.Y - o.Y, 2)) <= o.RadiusM))) found.Add("problem.waypointInObstacle");
        if (found.Count == 0 && !ToRoute().IsValid()) found.Add("problem.route");
        return found;
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public void Save(string file) => AtomicFile.WriteAllText(file, JsonSerializer.Serialize(this, Options));

    public static StudioProject Load(string file)
    {
        if (new FileInfo(file).Length > 4 * 1024 * 1024) throw new InvalidDataException("Project file is too large");
        var p = JsonSerializer.Deserialize<StudioProject>(File.ReadAllText(file), Options);
        return p is { Version: 1, Waypoints: not null, Obstacles: not null, Environment: not null, Atmosphere: not null } &&
            !string.IsNullOrWhiteSpace(p.ProfileId) && p.Waypoints.All(w => w is not null) && p.Obstacles.All(o => o is not null)
            ? p : throw new InvalidDataException("Not a Hydronom Studio project (version 1)");
    }
}

public static class AtomicFile
{
    public static void WriteAllText(string file, string text)
    {
        string full = Path.GetFullPath(file), temporary = full + $".{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, full, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

/// <summary>Per-user settings. A damaged file falls back to defaults and is reported, never fatal.</summary>
public sealed record StudioPreferences
{
    public string Language { get; init; } = "";
    public double LeftWidth { get; init; } = 230;
    public double RightWidth { get; init; } = 310;
    public double BottomHeight { get; init; } = 240;
    public bool ShowLeft { get; init; } = true;
    public bool ShowRight { get; init; } = true;
    public bool ShowBottom { get; init; } = true;
    public uint Layers { get; init; } = (uint)ViewportLayers.Default;
    public IReadOnlyList<string> RecentProjects { get; init; } = [];

    public StudioPreferences WithRecent(string file) =>
        this with { RecentProjects = RecentProjects.Where(p => !string.Equals(p, file, StringComparison.OrdinalIgnoreCase)).Prepend(file).Take(8).ToArray() };

    public StudioPreferences WithDefaultLayout() => new() { Language = Language, RecentProjects = RecentProjects };

    public void Save(string file) => AtomicFile.WriteAllText(file, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    public static StudioPreferences Load(string file, out string? problem)
    {
        problem = null;
        if (!File.Exists(file)) return new();
        try
        {
            var p = JsonSerializer.Deserialize<StudioPreferences>(File.ReadAllText(file)) ?? new();
            return p with
            {
                Language = p.Language ?? "",
                LeftWidth = Bounded(p.LeftWidth, 160, 600, 230), RightWidth = Bounded(p.RightWidth, 220, 700, 310),
                BottomHeight = Bounded(p.BottomHeight, 120, 900, 240), RecentProjects = p.RecentProjects ?? []
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { problem = e.Message; return new(); }
    }

    private static double Bounded(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
}

/// <summary>Folders used by Studio. <c>HYDRONOM_STUDIO_HOME</c> relocates all of them.</summary>
public sealed record StudioPaths(string Documents, string PreferencesFile)
{
    public string Recordings => Path.Combine(Documents, "Recordings");
    public string Projects => Path.Combine(Documents, "Projects");
    public string Videos => Path.Combine(Documents, "Videos");

    public static StudioPaths Resolve()
    {
        if (Environment.GetEnvironmentVariable("HYDRONOM_STUDIO_HOME") is { Length: > 0 } home)
            return new(Path.GetFullPath(home), Path.Combine(Path.GetFullPath(home), "preferences.json"));
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Hydronom Studio"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hydronom", "Studio", "preferences.json"));
    }

    /// <summary>Finds the Runtime next to Studio, or in a source checkout built with the same configuration.</summary>
    public static string LocateRuntime(string baseDirectory)
    {
        string packaged = Path.Combine(baseDirectory, "sil", "Hydronom.Runtime.dll");
        if (File.Exists(packaged)) return packaged;
        var bin = new DirectoryInfo(baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return Path.GetFullPath(Path.Combine(bin.FullName, "../../../../Hydronom.Runtime/bin", bin.Parent!.Name, bin.Name, "Hydronom.Runtime.dll"));
    }
}
