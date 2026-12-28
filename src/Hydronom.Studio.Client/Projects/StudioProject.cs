using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Projects;

public sealed record PlanarPoint(double X, double Y);

/// <summary>One mission leg. Z is up; depth is negative. The Runtime ignores X and Y of vertical legs.</summary>
/// <param name="ToleranceM">Arrival distance. Null leaves it to the Runtime.</param>
public sealed record MissionPoint(double X, double Y, double Z = 0, SilLegKindV2 Kind = SilLegKindV2.Waypoint, double HoldSeconds = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ToleranceM = null)
{
    public SilLegV2 ToLeg() => new(Kind, X, Y, Z, HoldSeconds, ToleranceM);
}

/// <summary>
/// Project file. <see cref="Environment"/> reaches the Runtime physics; <see cref="Atmosphere"/> only changes the picture.
/// </summary>
public sealed record StudioProject
{
    public const string FileExtension = ".hydronom.json";

    public const int CurrentVersion = 3;

    public int Version { get; init; } = CurrentVersion;
    public string Name { get; init; } = "";
    public string ProfileId { get; init; } = "";
    public double GeofenceRadiusM { get; init; } = 40;
    public IReadOnlyList<MissionPoint> Waypoints { get; init; } = [];
    public double MinZ { get; init; } = -30;
    public double MaxZ { get; init; } = 60;
    public IReadOnlyList<WorldObject> World { get; init; } = [];
    /// <summary>Layers that are hidden or locked. A layer that is not listed is visible and open.</summary>
    public IReadOnlyList<WorldLayer> Layers { get; init; } = [];
    public WorldLayer LayerOf(WorldObject o) => Layers.FirstOrDefault(l => l.Name == o.Layer) ?? new(o.Layer);
    /// <summary>The part of <see cref="World"/> that the Runtime receives.</summary>
    [JsonIgnore] public IReadOnlyList<SilObstacleV1> Obstacles => World.Where(o => o.AffectsRuntime).Select(o => o.ToObstacle()).ToArray();
    public SilEnvironmentV1 Environment { get; init; } = new(0, 0);
    public ViewportAtmosphere Atmosphere { get; init; } = new();
    public string TwinMode { get; init; } = "Shadow";
    public Simulation.SimulationMode Mode { get; init; }
    public int Seed { get; init; } = 1337;
    public double TimeLimitSeconds { get; init; } = 600;

    public static StudioProject MaveraSample { get; } = new()
    {
        Name = "MAVERA", ProfileId = "hydronom_usv_mavera_2026", GeofenceRadiusM = 40,
        Waypoints = [new(12, 0), new(20, 8), new(12, 16), new(2, 12)],
        World = [WorldObject.Create(WorldObjectKind.Buoy, "buoy-1", 8, 5), WorldObject.Create(WorldObjectKind.Buoy, "buoy-2", 16, 12)]
    };

    /// <summary>First mission for a vehicle of the given medium. It is a request, not a promise that the vehicle can complete it.</summary>
    public static StudioProject StarterFor(string profileId, string name, VizSceneDomainV1 domain = VizSceneDomainV1.SurfaceSea, bool sails = false)
    {
        var basis = MaveraSample with { Name = name, ProfileId = profileId, World = [] };
        return domain switch
        {
            VizSceneDomainV1.Underwater => basis with
            {
                Waypoints = [new(0, 0, -5, SilLegKindV2.Vertical, 5), new(0, 0, -2, SilLegKindV2.Vertical, 5), new(0, 0, 0, SilLegKindV2.Vertical)],
                MaxZ = 1, TimeLimitSeconds = 120
            },
            VizSceneDomainV1.AerialSky => basis with
            {
                Waypoints = [new(0, 0, 10, SilLegKindV2.Takeoff), new(25, 0, 10), new(25, 20, 10), new(25, 20, 0, SilLegKindV2.Land)], TimeLimitSeconds = 120
            },
            VizSceneDomainV1.GroundTerrain => basis with { Waypoints = [new(10, 0), new(20, 5)], TimeLimitSeconds = 180 },
            _ => sails ? basis with { Environment = new(0, 0, 6), TimeLimitSeconds = 120 } : basis
        };
    }

    /// <param name="profilesRoot">Folder of a user package; null for a shipped one.</param>
    public SilMissionV2 ToMission(string? profilesRoot = null) => new(2, ProfileId, GeofenceRadiusM, MinZ, MaxZ, Waypoints.Select(p => p.ToLeg()).ToArray(),
        Environment, Obstacles.ToArray(), Seed, TwinMode, profilesRoot);

    /// <summary>Localisation keys of the problems that would stop a run, in display order.</summary>
    public IReadOnlyList<string> Problems()
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(ProfileId)) found.Add("problem.noVehicle");
        if (Waypoints.Count == 0) found.Add("problem.noWaypoints");
        if (Waypoints.Count > 256) found.Add("problem.tooManyWaypoints");
        if (!(double.IsFinite(GeofenceRadiusM) && GeofenceRadiusM > 0)) found.Add("problem.geofence");
        else if (Waypoints.Any(p => !p.ToLeg().IsVertical && !(Math.Sqrt(p.X * p.X + p.Y * p.Y) <= GeofenceRadiusM))) found.Add("problem.waypointOutside");
        if (!(MinZ <= 0 && MaxZ >= 0 && MinZ >= -SilMissionV2.ZLimitM && MaxZ <= SilMissionV2.ZLimitM)) found.Add("problem.verticalLimits");
        else if (Waypoints.Any(p => !(p.Z >= MinZ && p.Z <= MaxZ))) found.Add("problem.waypointHeight");
        if (Environment?.IsValid() != true) found.Add("problem.environment");
        var obstacles = Obstacles;
        if (World.Any(o => !o.IsValid()) || obstacles.Count > SilRouteV1.MaxObstacles || World.Count - obstacles.Count > WorldObject.MaxScenery ||
            World.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count() != World.Count) found.Add("problem.obstacles");
        else if (Waypoints.Any(p => !p.ToLeg().IsVertical && obstacles.Any(o => Math.Sqrt(Math.Pow(p.X - o.X, 2) + Math.Pow(p.Y - o.Y, 2)) <= o.RadiusM))) found.Add("problem.waypointInObstacle");
        if (found.Count == 0 && !ToMission().IsValid()) found.Add("problem.route");
        return found;
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };

    public void Save(string file) => AtomicFile.WriteAllText(file, JsonSerializer.Serialize(this, Options));

    public static StudioProject Load(string file)
    {
        if (new FileInfo(file).Length > 4 * 1024 * 1024) throw new InvalidDataException("Project file is too large");
        string text = File.ReadAllText(file);
        var p = JsonSerializer.Deserialize<StudioProject>(text, Options);
        if (p?.Version is 1 or 2)
        {
            // Version 1 had planar waypoints. Versions 1 and 2 knew only the obstacles that reach the Runtime.
            using var old = JsonDocument.Parse(text);
            var obstacles = old.RootElement.TryGetProperty("obstacles", out var list) ? list.Deserialize<SilObstacleV1?[]>(Options) ?? [] : [];
            if (obstacles.Any(o => o?.Id is null)) throw new InvalidDataException("The project file has an incomplete obstacle");
            p = p with { Version = CurrentVersion, World = obstacles.Select(o => WorldObject.From(o!)).ToArray() };
        }
        return p is { Version: CurrentVersion, Waypoints: not null, World: not null, Layers: not null, Environment: not null, Atmosphere: not null } &&
            !string.IsNullOrWhiteSpace(p.ProfileId) && p.Waypoints.All(w => w is not null) && p.World.All(o => o is not null) && p.Layers.All(l => l?.Name is not null)
            ? p : throw new InvalidDataException("Not a Hydronom Studio project (version 1 to 3)");
    }
}

public static class AtomicFile
{
    /// <summary>The path itself, or the first free numbered one, so that an export never replaces an older file or folder.</summary>
    public static string Unused(string path)
    {
        static bool Taken(string p) => File.Exists(p) || Directory.Exists(p);
        if (!Taken(path)) return path;
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path)), extension = Path.GetExtension(path);
        for (int i = 2; ; i++) if ($"{stem} ({i}){extension}" is var next && !Taken(next)) return next;
    }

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
    /// <summary>Title keys of the charts that the operator chose to see.</summary>
    public IReadOnlyList<string> Charts { get; init; } = ViewModels.TelemetryChartModel.DefaultKeys;
    public IReadOnlyList<string> RecentProjects { get; init; } = [];
    /// <summary>FFmpeg that encodes videos. Empty looks beside Studio and in PATH.</summary>
    public string FfmpegPath { get; init; } = "";

    public StudioPreferences WithRecent(string file) =>
        this with { RecentProjects = RecentProjects.Where(p => !string.Equals(p, file, StringComparison.OrdinalIgnoreCase)).Prepend(file).Take(8).ToArray() };

    public StudioPreferences WithDefaultLayout() => new() { Language = Language, RecentProjects = RecentProjects, FfmpegPath = FfmpegPath };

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
                BottomHeight = Bounded(p.BottomHeight, 120, 900, 240), RecentProjects = p.RecentProjects ?? [],
                Charts = p.Charts ?? ViewModels.TelemetryChartModel.DefaultKeys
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
    /// <summary>Vehicle packages that belong to the user. Shipped packages stay beside the Runtime.</summary>
    public string Vehicles => Path.Combine(Documents, "Vehicles");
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
